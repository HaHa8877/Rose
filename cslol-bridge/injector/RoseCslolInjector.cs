using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Threading;
using RoseCslol;

// Rose cslol injector.
//
// Talks to Rose over two channels:
//   * push server  (HTTP 127.0.0.1:47312/?champ=&skin=)  - the client plugin / Rose
//   * pending.json (%LOCALAPPDATA%\Rose\cslol-bridge)   - extras Rose builds for us
//
// Every overlay is cached per champion+skin under overlay-cache\<champ>\<skin>, so
// switching skins mid champ-select re-injects a ready-made overlay instead of
// rebuilding the whole thing (the rebuild used to take 10-25 s and lose the race
// with the game start, which is why the previous pick showed up instead).

static class Injector
{
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string RoseDir = Path.Combine(Local, "Rose");
    static readonly string ToolsDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    static readonly string ModTools = Path.Combine(ToolsDir, "mod-tools.exe");
    // wad-extract.exe is gone (006 T008): its only job was naming entries through
    // hashes.game.txt, which no longer ships. wad-make.exe stays: it packs the sndfix archive
    // that mkoverlay consumes, and that archive is never mounted by the game (research R3).
    static readonly string WadMake = Path.Combine(ToolsDir, "wad-make.exe");
    static readonly string BridgeDir = Path.Combine(RoseDir, "cslol-bridge");
    static readonly string Overlay = Path.Combine(BridgeDir, "overlay");
    // The directory runoverlay is pointed at. It is a hard-linked copy of one cached
    // overlay, so a new pick can be swapped in while the game is running: the hook
    // resolves every path on the next wad open, and a hard link costs no bytes.
    static readonly string Live = Path.Combine(BridgeDir, "live");
    static readonly string OverlayCache = Path.Combine(BridgeDir, "overlay-cache");
    static readonly string Work = Path.Combine(BridgeDir, "work");
    static readonly string LogPath = Path.Combine(BridgeDir, "injector.log");
    static readonly string PendingPath = Path.Combine(BridgeDir, "pending.json");

    /// <summary>Pick the fixed drive that has room for a build. A single overlay build
    /// writes a full copy of the champion wad and, when mod-tools decides to rewrite
    /// them, both shipping maps: budget 6 GB. Returns null when the current drive
    /// already has headroom or nothing better exists.</summary>
    static string PickCacheDrive()
    {
        try
        {
            DriveInfo here = new DriveInfo(Path.GetPathRoot(Local));
            long hereFree = here.IsReady ? here.AvailableFreeSpace : 0;
            string best = null;
            long bestFree = 0;
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                long free = d.AvailableFreeSpace;
                if (free < hereFree + 8L * 1024 * 1024 * 1024) continue;
                if (free < 10L * 1024 * 1024 * 1024) continue;
                if (free > bestFree) { bestFree = free; best = d.RootDirectory.FullName; }
            }
            return best;
        }
        catch { return null; }
    }

    /// <summary>Move the two multi-gigabyte build trees onto a roomier drive and leave a
    /// junction behind, so every existing path keeps working and live/ stays on the same
    /// volume as the overlay it hard-links from. A full disk used to make mod-tools fail
    /// halfway and hand the game a truncated wad.</summary>
    static void EnsureCacheOnRoomiestDrive()
    {
        try
        {
            string drive = PickCacheDrive();
            if (drive == null) return;
            string root = Path.Combine(drive, "RoseCache");
            Directory.CreateDirectory(root);
            foreach (string name in new[] { "overlay-cache", "live" })
            {
                string from = Path.Combine(BridgeDir, name);
                if (Directory.Exists(from))
                {
                    FileAttributes a = File.GetAttributes(from);
                    if ((a & FileAttributes.ReparsePoint) != 0) continue;
                }
                string to = Path.Combine(root, name);
                Directory.CreateDirectory(to);
                if (Directory.Exists(from))
                {
                    foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            string rel = f.Substring(from.Length).TrimStart('\\');
                            string dst = Path.Combine(to, rel);
                            Directory.CreateDirectory(Path.GetDirectoryName(dst));
                            File.Move(f, dst);
                        }
                        catch { }
                    }
                    try { Directory.Delete(from, true); } catch { continue; }
                }
                string cmd = string.Format("/c mklink /J \"{0}\" \"{1}\"", from, to);
                var psi = new ProcessStartInfo("cmd.exe", cmd);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(); }
                if (Directory.Exists(from)) Log("cache moved to {0}: {1} is now a junction", to, name);
                else Log("cache move failed for {0}: could not create the junction", name);
            }
        }
        catch (Exception ex) { Log("cache move skipped: {0}", ex.Message); }
    }

    /// <summary>True when the given drive can take a build of the given size, with a 25% margin.</summary>
    static bool HasRoomFor(string path, long bytes)
    {
        try
        {
            DriveInfo d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path)));
            if (!d.IsReady) return false;
            return d.AvailableFreeSpace > (long)(bytes * 1.25);
        }
        catch { return true; }
    }

    static readonly object LogLock = new object();
    static readonly object BuildLock = new object();
    static readonly object QueueLock = new object();

    static readonly List<KeyValuePair<string, int[]>> Queue = new List<KeyValuePair<string, int[]>>();
    static string LastInjected = null;
    // The pick the player wants right now; a build that finishes after a newer pick
    // arrived is stale and must not reach the game (that used to flash the old skin).
    static string WantedKey = null;
    static DateTime WantedAt = DateTime.UtcNow;
    // League's skin carousel is a pager: clicking the far edge both picks a skin and
    // scrolls to the next page, so browsing produces a burst of picks about a second
    // apart. Paying for an overlay build on each of them is what made a match start
    // with the skin from two pages ago, so a pick has to stand still first.
    const int SettleMs = 1200;
    // An overlay is a 135 MB-3.4 GB copy of a champion (and its maps) that can be rebuilt
    // in 20-40 s, so the cache keeps the pick in use plus the previous one and no more.
    // An overlay is a 106 MB-204 MB copy of a champion (maps are stripped right after the build),
    // rebuildable in about a second now that entries are read by hash. The whole rebuildable cache
    // has to fit in 800 MB (006 spec US2), work\ and live take about 300 MB of that, so overlays get 400.
    const int KeepOverlays = 16;
    // 400 MB was the arithmetic (800 - 300 for work and live) but overlays come in 73-204 MB
    // chunks, so "spent + size <= budget" let a fourth one in and the total landed at 814 MB.
    // 330 MB leaves room for the rounding, which is what the probe was catching.
    const long OverlayBudgetBytes = 330L * 1024 * 1024;
    // work/entries holds the banks read straight out of the champion wad. Each one is a
    // few megabytes and takes 1-2 ms to re-read, but nothing used to bound them: a single
    // suite run pushed the working set from 684 MB to 809 MB and busted the 800 MB budget.
    const long EntryBudgetBytes = 120L * 1024 * 1024;
    // US2 in the 006 spec: everything the app can throw away and rebuild stays under 800 MB, and the
    // installed tree stays under 100 MB (it is 67.8 MB once the 223 MB table is gone). Both are
    // reported by --footprint so a probe can fail on the real number instead of a copy of the rule.
    const long RebuildableBudgetBytes = 800L * 1024 * 1024;
    const long InstallBudgetBytes = 100L * 1024 * 1024;
    static string LastPushed = null;
    // The client re-pushes the same pick every couple of seconds while the player is in
    // champ select, so a repeated complaint is collapsed to one line per revision.
    static string LastStaleNotice = null;
    static string LastMissingSkin = null;
    static string LastNestedFantome = null;
    static string LastBaseNotice = null;

    static volatile bool _stop;
    static bool _loggedProfile;
    static StreamWriter _logWriter;

    // One writer for the whole process: opening/closing the file per line keeps
    // re-creating the directory and used to emit a BOM that broke grep.
    static void Log(string fmt, params object[] a)
    {
        try {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | " + string.Format(fmt, a);
            lock (LogLock) {
                if (_logWriter == null) {
                    Directory.CreateDirectory(BridgeDir);
                    _logWriter = new StreamWriter(new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                                                  new UTF8Encoding(false));
                    _logWriter.AutoFlush = true;
                }
                _logWriter.WriteLine(line);
            }
        } catch { }
    }

    static RosePaths.Profile _profile;

    // Resolved once per process: config, game, client, lockfile, tools, pending, overlay.
    static RosePaths.Profile Profile()
    {
        if (_profile == null) _profile = RosePaths.Resolve(ToolsDir);
        return _profile;
    }

    static void LogProfile()
    {
        lock (LogLock) { if (_loggedProfile) return; _loggedProfile = true; }
        foreach (string line in Profile().Lines()) Log(line);
    }

    // Everything below derives from RosePaths.Profile(): no install path is guessed
    // in this file any more (spec 002 US1).
    static Dictionary<string, string> ReadIni()
    {
        return RosePaths.ReadIni(Profile().Config);
    }

    static string FindGameDir()
    {
        return Profile().Game;
    }

    static string LeagueRootFromConfig()
    {
        string game = Profile().Game;
        if (game == null) return null;
        try { return Directory.GetParent(game).FullName; } catch { return game; }
    }

    static string FindLockfile()
    {
        return Profile().Lockfile;
    }

    static int[] ReadLcuAuth(string lockfile)
    {
        try {
            string[] parts = File.ReadAllText(lockfile).Split(':');
            int port; int.TryParse(parts[2], out port);
            return new[] { port, 0 };
        } catch { return new[] { 0, 0 }; }
    }

    static string LcuGet(string lockfile, string path)
    {
        try {
            string[] parts = File.ReadAllText(lockfile).Split(':');
            int port; if (!int.TryParse(parts[2], out port)) return null;
            string auth = "riot:" + parts[3];
            string url = "https://127.0.0.1:" + port + path;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.ServerCertificateValidationCallback = delegate { return true; };
            req.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(auth));
            req.Timeout = 1500;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream()))
                return sr.ReadToEnd();
        } catch { return null; }
    }

    static int ChampionInSelect(string lockfile)
    {
        try {
            string json = LcuGet(lockfile, "/lol-champ-select/v1/session");
            if (json == null) return 0;
            int i = json.IndexOf("\"championId\":");
            if (i < 0) return 0;
            i += 13;
            int j = i;
            while (j < json.Length && (char.IsDigit(json[j]) || json[j] == '-')) j++;
            int id; if (int.TryParse(json.Substring(i, j - i), out id)) return id;
        } catch { }
        return 0;
    }

    static Dictionary<int, int> ReadHistoric()
    {
        var map = new Dictionary<int, int>();
        try {
            string f = Path.Combine(RoseDir, "historic.json");
            if (!File.Exists(f)) return map;
            string json = File.ReadAllText(f, Encoding.UTF8);
            int i = 0;
            while (true) {
                i = json.IndexOf('"', i);
                if (i < 0) break;
                int e = json.IndexOf('"', i + 1);
                if (e < 0) break;
                string key = json.Substring(i + 1, e - i - 1);
                int c = json.IndexOf(':', e);
                if (c < 0) break;
                int v = c + 1;
                while (v < json.Length && (json[v] == ' ' || json[v] == '\t')) v++;
                int vb = v;
                while (v < json.Length && (char.IsDigit(json[v]) || json[v] == '-')) v++;
                int champId, skinId;
                if (int.TryParse(key, out champId) && int.TryParse(json.Substring(vb, v - vb), out skinId) && skinId > 0)
                    map[champId] = skinId;
                i = v;
            }
        } catch { }
        return map;
    }

    // ---- pending.json: extras Rose built for the current pick -----------------

    // ---- historic.json: the pick Rose will inject -----------------------------

    // Rose's Python side decides which skin to inject from historic.json. The bridge
    // learns the player's carousel click first, so writing that pick back is what makes
    // Rose build the loading-screen name for it (it is the only code path that can
    // produce the stringtable mod).
    static void SaveHistoric(int champ, int skin)
    {
        try {
            var map = ReadHistoric();
            int old;
            if (map.TryGetValue(champ, out old) && old == skin) return;
            map[champ] = skin;
            var sb = new StringBuilder("{\n");
            bool first = true;
            foreach (var kv in map) {
                if (!first) sb.Append(",\n");
                first = false;
                sb.Append("  \"").Append(kv.Key).Append("\": ").Append(kv.Value);
            }
            sb.Append("\n}\n");
            string f = Path.Combine(RoseDir, "historic.json");
            string tmp = f + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(f)) File.Delete(f);
            File.Move(tmp, f);
            Log("historic: champ={0} -> skin={1} (Rose will build the loading name)", champ, skin);
        } catch (Exception ex) { Log("historic write failed: {0}", ex.Message); }
    }

    static void LogPendingStale(string reason)
    {
        string sig = null;
        try {
            var fi = new FileInfo(PendingPath);
            if (fi.Exists) sig = fi.LastWriteTimeUtc.Ticks + "/" + fi.Length;
        } catch { }
        sig = reason + "@" + sig;
        if (sig == LastStaleNotice) return;
        LastStaleNotice = sig;
        Log("pending.json ignored (stale: {0})", reason);
    }

    static List<string> ReadPendingExtras(int champ, int skin)
    {
        var list = new List<string>();
        try {
            if (!File.Exists(PendingPath)) return list;
            string json = File.ReadAllText(PendingPath, Encoding.UTF8);
            int version = IndexOfInt(json, "\"version\":");
            // A request without a version is the pre-002 shape, so it is stale too.
            // Rose rewrites this file on every pick, so the notice is logged once per
            // file revision instead of on every rebuild.
            if (version != 2) {
                LogPendingStale("version=" + version);
                return list;
            }
            int c = IndexOfInt(json, "\"champ\":");
            int s = IndexOfInt(json, "\"skin\":");
            if (c != champ || s != skin) {
                // A name request for an earlier pick must never decorate this one.
                LogPendingStale("champ/skin mismatch " + c + "/" + s + " != " + champ + "/" + skin);
                return list;
            }
            int arr = json.IndexOf("\"extras\"", StringComparison.OrdinalIgnoreCase);
            if (arr < 0) return list;
            int lb = json.IndexOf('[', arr), rb = json.IndexOf(']', lb + 1);
            if (lb < 0 || rb < 0) return list;
            string body = json.Substring(lb + 1, rb - lb - 1);
            foreach (string piece in body.Split(',')) {
                string t = piece.Trim().Trim('"');
                if (t.Length > 0) list.Add(t);
            }
        } catch { }
        return list;
    }

    static int IndexOfInt(string json, string key)
    {
        int i = json.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return -1;
        i += key.Length;
        while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
        int b = i;
        while (i < json.Length && (char.IsDigit(json[i]) || json[i] == '-')) i++;
        int v; return int.TryParse(json.Substring(b, i - b), out v) ? v : -1;
    }

    // ---- push server ---------------------------------------------------------

    static void StartPushServer()
    {
        var th = new Thread(delegate () {
            var listener = new HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:47312/");
            try { listener.Start(); Log("push server listening on 127.0.0.1:47312"); }
            catch (Exception ex) { Log("push server failed: {0}", ex.Message); return; }
            while (!_stop) {
                try {
                    var ctx = listener.GetContext();
                    ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
                    ctx.Response.Headers["Access-Control-Allow-Headers"] = "*";
                    if (ctx.Request.HttpMethod == "OPTIONS") { ctx.Response.StatusCode = 204; ctx.Response.Close(); continue; }
                    int champ = QueryInt(ctx.Request.Url.Query, "champ");
                    int skin = QueryInt(ctx.Request.Url.Query, "skin");
                    string src = QueryStr(ctx.Request.Url.Query, "src");
                    // Reply first, build later: mkoverlay took 10-25 s and the client's
                    // fetch gave up long before that, so the second pick was lost.
                    string body = "ok";
                    if (champ > 0) body = Enqueue(champ, skin, src);
                    byte[] buf = Encoding.UTF8.GetBytes(body);
                    ctx.Response.ContentType = "text/plain; charset=utf-8";
                    ctx.Response.OutputStream.Write(buf, 0, buf.Length);
                    ctx.Response.Close();
                } catch (Exception ex) { if (!_stop) Log("push error: {0}", ex.Message); }
            }
        });
        th.IsBackground = true; th.Start();
    }

    // Rose records the pick in pending.json (written by the client panel) while the
    // champ-select session still reports skin id 0 -> "<champ>000", the base skin. The
    // base skin has no fantome at all, so trusting the session alone made every Rose
    // pick look "not downloaded". Read the pick here and let it win over a base skin.
    static int ReadPendingSkin(int champ)
    {
        try {
            if (!File.Exists(PendingPath)) return 0;
            string json = File.ReadAllText(PendingPath, Encoding.UTF8);
            if (IndexOfInt(json, "\"version\":") != 2) return 0;
            if (IndexOfInt(json, "\"champ\":") != champ) return 0;
            int s = IndexOfInt(json, "\"skin\":");
            return s > 0 ? s : 0;
        } catch { return 0; }
    }

    static string Enqueue(int champ, int skin)
    {
        return Enqueue(champ, skin, null);
    }

    static string Enqueue(int champ, int skin, string src)
    {
        // The champion is known before the skin is chosen, so the expensive part of the
        // sound fix (extracting the champion's game wad) starts right here, in the
        // background, instead of sitting on the injection path 15 s later.
        WarmChampion(champ);

        bool fromPlayer = src == "click";
        // Rose echoes its own remembered pick right after the player clicks something
        // else, and that echo used to win the race and inject the previous skin. Only a
        // click from the carousel may change the remembered pick; anything else for the
        // same champion is replaced by it.
        if (champ != _userChamp && fromPlayer) { _userChamp = champ; _userSkin = 0; }
        if (!fromPlayer && champ == _userChamp && _userSkin > 0 && skin > 0 && skin % 1000 != 0 && skin != _userSkin) {
            Log("push: champ={0} skin={1} ignored (player picked {2})", champ, skin, _userSkin);
            skin = _userSkin;
        }

        // No library scan, no "newest skin" fallback: the injector only applies a skin
        // the player actually chose (carousel click, Rose's memory or pending.json).
        // Only a carousel click may overwrite the remembered pick and Rose's historic
        // file: a session echo that also wrote historic.json was what made the
        // loading-name request describe the previous skin.
        if (fromPlayer && skin > 0 && skin % 1000 != 0) {
            _userChamp = champ; _userSkin = skin; SaveHistoric(champ, skin);
        } else if (skin > 0 && skin % 1000 != 0 && champ == _userChamp && _userSkin == 0) {
            // A session echo may fill in the champion's last known skin once, but it
            // must never become a sticky "player pick": the client keeps echoing the
            // skin Rose forced, so a later real pick would be ignored.
            _userSkin = skin;
        }
        if (skin <= 0) {
            if (_userChamp == champ && _userSkin > 0) skin = _userSkin;
            else {
                var hist = ReadHistoric();
                if (!hist.TryGetValue(champ, out skin)) skin = 0;
            }
        }
        // skin % 1000 == 0 is the base skin: champ-select reports it whenever the
        // selection has not been forced through the LCU yet.
        if (skin > 0 && skin % 1000 == 0) {
            // Rose also remembers the last pick per champion in historic.json; the client
            // reports the base skin while it shows Rose's "vanilla" selection, so that
            // memory is the only place the real pick can come from when no name request
            // has been written yet.
            int pick = ReadPendingSkin(champ);
            if (pick <= 0 && _userChamp == champ) pick = _userSkin;
            if (pick <= 0) {
                var hist = ReadHistoric();
                int remembered;
                if (hist.TryGetValue(champ, out remembered) && remembered > 0 && remembered % 1000 != 0) pick = remembered;
            }
            if (pick > 0 && pick % 1000 != 0) {
                // The client polls every 2 s while the selection is still the base skin,
                // so this notice is logged once per (champion, pick) instead of per push.
                string note = champ + "/" + pick;
                if (note != LastBaseNotice) {
                    LastBaseNotice = note;
                    Log("push: champ={0} base skin {1} -> using Rose's pick {2}", champ, skin, pick);
                }
                skin = pick;
            } else {
                if (champ + "/0" != LastBaseNotice) {
                    LastBaseNotice = champ + "/0";
                    Log("push: champ={0} base skin {1} - nothing to inject", champ, skin);
                }
                return "base";
            }
        }
        if (skin <= 0) return "no-skin";
        string key = champ + "/" + skin;
        if (key != LastPushed) {
            if (DisabledByConfig()) {
            Log("push: champ={0} skin={1} ignored (injection is disabled in config.ini)", champ, skin);
            return "disabled";
        }
        Log("push: champ={0} skin={1}", champ, skin);
            LastPushed = key;
        }
        WantedKey = key;
        WantedAt = DateTime.UtcNow;
        if (key == LastInjected) return "already";
        lock (QueueLock) {
            Queue.Add(new KeyValuePair<string, int[]>(key, new[] { champ, skin }));
        }
        return "queued";
    }

    static string QueryStr(string query, string key)
    {
        try {
            foreach (string kv in query.TrimStart('?').Split('&')) {
                int i = kv.IndexOf('=');
                if (i > 0 && kv.Substring(0, i).Equals(key, StringComparison.OrdinalIgnoreCase))
                    return kv.Substring(i + 1);
            }
        } catch { }
        return null;
    }

    static int QueryInt(string query, string key)
    {
        try {
            foreach (string kv in query.TrimStart('?').Split('&')) {
                int i = kv.IndexOf('=');
                if (i > 0 && kv.Substring(0, i).Equals(key, StringComparison.OrdinalIgnoreCase)) {
                    int v; if (int.TryParse(kv.Substring(i + 1), out v)) return v;
                }
            }
        } catch { }
        return 0;
    }

    // ---- worker: build (cached) then inject ----------------------------------

    static void StartWorker()
    {
        var th = new Thread(delegate () {
            while (!_stop) {
                KeyValuePair<string, int[]> job = default(KeyValuePair<string, int[]>);
                bool have = false;
                lock (QueueLock) {
                    if (Queue.Count > 0) {
                        job = Queue[Queue.Count - 1];   // latest pick wins, older ones are stale
                        Queue.Clear();
                        have = true;
                    }
                }
                if (!have) { Thread.Sleep(120); continue; }
                string key = job.Key;
                int champ = job.Value[0], skin = job.Value[1];

                // Hold the build until the carousel stops moving. Each new pick restarts the
                // clock, so paging through skins costs nothing but a cheap HTTP reply.
                int settled = 0;
                while (!_stop) {
                    string latest = WantedKey;
                    if (latest == null) break;
                    if (latest != key) { key = latest; settled++; }
                    int waited = (int)(DateTime.UtcNow - WantedAt).TotalMilliseconds;
                    if (waited >= SettleMs) break;
                    int rest = SettleMs - waited;
                    Thread.Sleep(rest > 150 ? 150 : (rest > 10 ? rest : 10));
                }
                if (_stop) break;
                {
                    int slash = key.IndexOf('/');
                    if (slash > 0) {
                        int c2, s2;
                        if (int.TryParse(key.Substring(0, slash), out c2) && int.TryParse(key.Substring(slash + 1), out s2)) {
                            champ = c2; skin = s2;
                        }
                    }
                }
                if (settled > 0) Log("pick settled: {0} (carousel moved {1} time(s) first)", key, settled);
                try {
                    var sw = Stopwatch.StartNew();
                    string ov = BuildOverlay(champ, skin);
                    if (ov == null) continue;
                    sw.Stop();
                    string newer = WantedKey;
                    if (newer != null && newer != key) {
                        // Building takes tens of seconds; the player often picks again meanwhile.
                        // The overlay stays cached, so the next job is instant.
                        Log("dropped stale build {0}: {1} is waiting", key, newer);
                        continue;
                    }
                    if (key == LastInjected) continue;
                    if (_gameLive) {
                        // The game is already reading wads through the hook, and killing
                        // that runoverlay would drop the skin it loaded. Swapping the
                        // files under the live overlay instead lets the remaining wad
                        // opens (loading screen assets) pick up the new skin, while
                        // assets already loaded simply keep the previous one.
                        if (PopulateLive(ov)) {
                            LastInjected = key;
                            _injectedSig = SigOf(key);
                            Log("live overlay swapped: champ={0} skin={1} (game already running)", champ, skin);
                        }
                        continue;
                    }
                    if (!PopulateLive(ov)) continue;
                    long pid = StartInjector(Live);
                    if (pid > 0) {
                        LastInjected = key;
                        _injectedSig = SigOf(key);
                        Log("injected champ={0} skin={1} in {2} ms", champ, skin, sw.ElapsedMilliseconds);
                    }
                } catch (Exception ex) { Log("job failed: {0}", ex.Message); }
            }
        });
        th.IsBackground = true; th.Start();
    }

    // ---- historic prefetch ----------------------------------------------------

    // Every skin Rose remembers is built while nothing else is going on, so a pick lands on
    // a cache hit instead of a 15-30 s build. It waits for the game to be down and for the
    // injector to be idle, and it builds one overlay per pass: a pick that arrives mid-sweep
    // gets the machine back immediately (BuildLock is held during a build).
    static readonly HashSet<string> _prefetched = new HashSet<string>();
    // Set while a hover build is waiting. The prefetcher starts nothing new and abandons the
    // overlay it is about to write, so the pick never queues behind an idle sweep.
    static volatile bool _yieldToPick = false;
    // True only on the idle sweep's own thread, so a build can tell "this is speculative work
    // nobody asked for" from "a player is hovering this champion right now".
    [ThreadStatic] static bool _idlePrefetch;
    static void StartPrefetcher()
    {
        var th = new Thread(delegate () {
            while (!_stop) {
                Thread.Sleep(3000);
                try { PrefetchOne(); } catch (Exception ex) { Log("prefetch sweep failed: {0}", ex.Message); }
            }
        });
        th.IsBackground = true; th.Start();
    }

    static void PrefetchOne()
    {
        if (IsGameRunning()) return;
        if (_yieldToPick) return;
        lock (QueueLock) { if (Queue.Count > 0) return; }
        string want = WantedKey;
        if (want != null && want != LastInjected) return;
        foreach (KeyValuePair<int, int> kv in ReadHistoric()) {
            int champ = kv.Key, skin = kv.Value;
            if (champ <= 0 || skin <= 0 || skin % 1000 == 0) continue;
            string key = champ + "/" + skin;
            if (_prefetched.Contains(key)) continue;
            _prefetched.Add(key);
            string fantome = ResolveFantome(champ, skin);
            if (!File.Exists(fantome)) { Log("prefetch overlay: {0} is not downloaded yet, skipped", key); continue; }
            if (_yieldToPick) { Log("prefetch overlay: {0} skipped, a pick is waiting", key); return; }
            string ov;
            _idlePrefetch = true;
            try { ov = BuildOverlay(champ, skin); } finally { _idlePrefetch = false; }
            if (ov != null) Log("prefetch overlay: {0} ready", key);
            return;
        }
    }

    // ---- overlay build (cached per champion+skin) ----------------------------

    // The cache folder carries the extras signature: a skin built without a name
    // must never be reused for the same skin once the name arrives (that was the
    // "loading screen keeps the champion name" bug).
            // The mirror is named in English, while the client pushes localized names
    // ("盲僧" / "防弹武僧 李青"). Data Dragon is the only offline-sized source that
    // maps a skin id to its English name, so resolve the pair there first.

                                static string CacheDir(int champ, int skin, string extrasSig)
    {
        string dir = Path.Combine(OverlayCache, champ.ToString(), skin.ToString());
        return string.IsNullOrEmpty(extrasSig) ? dir : dir + "-n" + extrasSig;
    }

    static string ExtrasSig8(List<string> extras)
    {
        if (extras == null || extras.Count == 0) return "";
        try {
            using (var sha = System.Security.Cryptography.SHA1.Create()) {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(ExtrasSignature(extras)));
                var sb = new StringBuilder();
                for (int i = 0; i < 4; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        } catch { return ""; }
    }

    // Rose does not keep every skin at skins\<champ>\<skin>\<skin>.fantome: an import that
    // carries a bundle (a chroma set, a skin plus its variants) lands one level deeper as
    // skins\<champ>\<bundle>\<skin>\<skin>.fantome. Measured on this library: 1,966 skins
    // sit at the shallow path and 7,189 at the deep one, so reading only the shallow path
    // made 78% of the library look "not downloaded".
    static string ResolveFantome(int championId, int skinId)
    {
        string champDir = Path.Combine(RoseDir, "skins", championId.ToString());
        string canonical = Path.Combine(champDir, skinId.ToString(), skinId + ".fantome");
        if (File.Exists(canonical)) return canonical;
        try {
            if (Directory.Exists(champDir)) {
                string name = skinId + ".fantome";
                foreach (string f in Directory.GetFiles(champDir, name, SearchOption.AllDirectories)) {
                    string parent = Path.GetFileName(Path.GetDirectoryName(f));
                    if (!string.Equals(parent, skinId.ToString(), StringComparison.OrdinalIgnoreCase)) continue;
                    if (f != LastNestedFantome) {
                        LastNestedFantome = f;
                        Log("skin {0} is inside a bundle folder: {1}", skinId, f);
                    }
                    return f;
                }
            }
        } catch { }
        return canonical;
    }

    static string BuildOverlay(int championId, int skinId)
    {
        string fantome = ResolveFantome(championId, skinId);
        if (!File.Exists(fantome)) {
            // Strict mode: the pick is exactly what Rose recorded, so a skin that is not
            // in the library is reported and nothing is injected - substituting another
            // skin behind the user's back is what made a second pick look like the first.
            // The notice is deduplicated per (champion, skin) so the 2 s poll stays quiet.
            string missingKey = championId + "/" + skinId;
            if (missingKey != LastMissingSkin) {
                LastMissingSkin = missingKey;
                Log("skin not downloaded: {0} (champion {1}) - import it in Rose first", fantome, championId);
                Log("皮肤未下载 skin={0}（英雄 {1}），请在 Rose 里导入后再选", skinId, championId);
            }
            return null;
        }

        // The skin itself is built once per (champion, skin) and never rebuilt: the
        // loading-screen name used to change the cache key, which forced mkoverlay to
        // rewrite the champion's 60-100 MB wad every time the name arrived late.
        string baseDir = BuildBaseOverlay(championId, skinId, fantome);
        if (baseDir == null) return null;

        var extras = ReadPendingExtras(championId, skinId);
        string sig = ExtrasSig8(extras);
        if (sig.Length == 0) return baseDir;
        string nameMarker = Path.Combine(baseDir, ".name-" + sig);
        if (!File.Exists(nameMarker)) {
            if (MergeLoadingName(championId, skinId, extras, sig, baseDir))
                File.WriteAllText(nameMarker, sig);
        } else {
            Log("loading name: already merged sig={0}", sig);
        }
        return baseDir;
    }

    // A name-only overlay is tiny (one localized wad), so merging it into the finished
    // skin overlay costs a file copy instead of a full rebuild.
    static bool MergeLoadingName(int championId, int skinId, List<string> extras, string sig, string baseDir)
    {
        if (extras.Count == 0) return false;
        string game = FindGameDir();
        if (game == null || !File.Exists(ModTools)) return false;
        string nameMod = "namemod_" + skinId;
        string nameModDir = Path.Combine(Work, "mods", nameMod);
        try {
            if (Directory.Exists(nameModDir)) Directory.Delete(nameModDir, true);
            Directory.CreateDirectory(nameModDir);
            ApplyLoadingName(nameModDir, extras);
            string outDir = Path.Combine(OverlayCache, championId.ToString(), skinId + "-name-" + sig);
            if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
            int rc = RunTool(ModTools, string.Format(
                "mkoverlay mods \"{0}\" --game:\"{1}\" --mods:{2} --noTFT --ignoreConflict",
                outDir, game, nameMod), Work, 180);
            if (rc != 0) Log("loading name: mkoverlay failed (exit={0}) for mod {1}: the skin still applies, only the name is missing", rc, nameMod);
            else Log("loading name: mkoverlay exit=0");
            string src = Path.Combine(outDir, "DATA", "FINAL", "Localized");
            if (!Directory.Exists(src)) { Log("loading name: no localized wad produced"); return false; }
            string dst = Path.Combine(baseDir, "DATA", "FINAL", "Localized");
            Directory.CreateDirectory(dst);
            int copied = 0;
            foreach (string f in Directory.GetFiles(src)) {
                File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
                Log("loading name: merged {0}", Path.GetFileName(f));
                copied++;
            }
            return copied > 0;
        } catch (Exception ex) { Log("loading name merge failed: {0}", ex.Message); return false; }
    }

    // What used to be here (and why it was wrong):
    //
    // StripModEvents() dropped the events bank a skin mod ships, on the theory that "the
    // game's own events bank already knows how to play this champion". It does - but it
    // knows the *base* media ids, while the audio bank we then wrote into the base slot
    // holds the *skin's* ids. Measured on Yone 16.23: the events bank asks for 78 ids and
    // the replaced bank contains 0 of them, so every skill went silent while the skin
    // itself rendered fine. The mod's own events bank is the other half of the pair, not
    // damage to repair. See specs/004-sound-pairing/research.md (R1, R2).
    //
    // Mods extracted by an older build have already lost that bank, so they are re-read
    // from the fantome instead of being patched in place: the wad itself must never be
    // rewritten again (research R6 - a wad-extract/wad-make round trip re-hashes entries
    // whose path is not in hashes.game.txt, which silently loses them).
    static bool ModWasStripped(int skinId)
    {
        try {
            return File.Exists(Path.Combine(Work, "mods", "rose_" + skinId, "rose-events.txt"));
        } catch { return false; }
    }

    // mod-tools echoes the entire game tree back out - the two map wads alone are 3.4 GB -
    // when a mod wad was packed by a different tool than the one that made the game's wads.
    // It is not wrong, just blind: it cannot tell which wads the mod really touches, so it
    // rewrites all of them. Repacking the same entries with wad-make makes it able to tell,
    // and every entry comes back byte for byte identical (Orianna 61040: 10/10 sha256 match,
    // mkoverlay 8,787 ms -> 724 ms, 0 MB of maps instead of 3,391 MB).
    // A mod carrying entries with no path name - a bare 16-hex filename, meaning the path is
    // absent from hashes.game.txt - cannot survive a repack (research R6), so those wads are
    // left exactly as shipped and simply pay the slower build.
    //
    // Some mods also ship folders for bodies that live inside the champion's own wad without
    // having a wad of their own: Orianna's ball is assets/characters/oriannaball/, not a
    // oriannaball.wad.client. mkoverlay maps an entry by reading the first folder after
    // characters/, finds no such wad, and falls back to rewriting the whole game tree - the two
    // map wads alone are 3.4 GB, so a 300 ms build becomes a 9 second one (measured: 6,536 ms
    // with only those six files, 797 ms without them). Those folders are dropped so the mod
    // builds fast; the game keeps its own copy of that body.
    // Nothing to normalise any more.
    //
    // The overlay is now built by BuildChampionOverlay, which reads the mod wad entry by
    // entry and keys every write on the entry hash. That removes the only two reasons this
    // function existed: mod-tools needed path names to place an entry, so the wad had to be
    // repacked (2.3-2.6 s, because wad-extract re-reads the 233 MB hash table on every
    // call), and folders for bodies without their own wad had to be dropped so mod-tools
    // would stop rewriting the whole game tree. A hash that no game path can ask for now
    // simply lands in the overlay and is never requested.
    static void NormaliseModWad(string modDir, int championId, int skinId)
    {
        // mod-tools decides which game wads a mod touches by reading the character folder
        // name out of each entry path. `<champ>_base.skl` does not match a game wad name,
        // so for LeeSin and Diana it falls back to rewriting every wad it can reach - both
        // maps included, 3.4 GB, 8-16 s. Adding one entry under `<champ>.skl` (the name it
        // does recognise) settles the question: measured 16,502 ms / 3 wads without the
        // anchor against 858-1,882 ms / 1 wad with it, same payloads otherwise.
        //
        // The anchor never reaches the game as anything but an extra hash in the overlay,
        // which the game ignores because no path asks for it. It costs 100 bytes and the
        // ~40 ms it takes to rewrite the mod wad with our own writer.
        try {
            string champ = ChampionName(championId);
            if (champ == null) return;
            string wadDir = Path.Combine(modDir, "WAD");
            if (!Directory.Exists(wadDir)) return;
            string[] wads = Directory.GetFiles(wadDir, "*.wad.client");
            if (wads.Length != 1) return;
            string wad = wads[0];

            string statePath = Path.Combine(Work, "modnorm", skinId + ".state");
            string key = new FileInfo(wad).Length + ":" + File.GetLastWriteTimeUtc(wad).Ticks;
            string stamp = "anchor:" + key;
            try {
                if (File.Exists(statePath) && File.ReadAllText(statePath).Trim() == stamp) return;
            } catch { }

            var src = RoseCslol.WadArchive.Open(wad);
            if (src == null) return;
            try {
                string low = champ.ToLowerInvariant();
                string anchorRel = "assets/characters/" + low + "/skins/base/" + low + ".skl";
                ulong anchorHash = RoseCslol.PathHash.Of(anchorRel);
                // The mesh is the entry that actually trips mod-tools. A wad carrying
                // `<champ>_base.skn` and no `<champ>.skn` is still unmappable, and one
                // unmappable entry is enough for the tool to rewrite the whole game tree -
                // LeeSin and Diana did exactly that with a 100-byte `.skl` anchor in place.
                string anchorSknRel = "assets/characters/" + low + "/skins/base/" + low + ".skn";
                ulong anchorSknHash = RoseCslol.PathHash.Of(anchorSknRel);
                if (src.Contains(anchorHash) && src.Contains(anchorSknHash)) {
                    // The mod already carries both names mod-tools looks for.
                    Directory.CreateDirectory(Path.GetDirectoryName(statePath));
                    File.WriteAllText(statePath, stamp);
                    return;
                }
                string baseRel = "assets/characters/" + low + "/skins/base/" + low + "_base.skl";
                if (!src.Contains(RoseCslol.PathHash.Of(baseRel))) return;

                string why;
                var b = RoseCslol.WadBuilder.FromTemplate(src, out why);
                if (b == null) return;
                foreach (var e in src.Entries) b.AddFrom(src, e);
                b.AddBytes(anchorHash, new byte[100], 100, 0, 0);
                if (!src.Contains(anchorSknHash)) b.AddBytes(anchorSknHash, new byte[100], 100, 0, 0);

                string tmp = wad + ".anchored";
                b.Write(tmp);
                src.Close();
                File.Delete(wad);
                File.Move(tmp, wad);
                Directory.CreateDirectory(Path.GetDirectoryName(statePath));
                File.WriteAllText(statePath, stamp);
                Log("mod wad anchored for {0}: added {1} so mod-tools stops rewriting every map", champ, anchorRel);
            } finally {
                try { src.Close(); } catch { }
            }
        } catch (Exception ex) {
            Log("mod wad anchor failed: {0}", ex.Message);
        }
    }

    // Kept for the record: what the repack used to do and why it is gone.
    //
    // mod-tools echoed the entire game tree back out - the two map wads alone are 3.4 GB -
    // when a mod wad was packed by a different tool than the one that made the game's wads.

    // Dead code removed in 006 T004. It repacked a mod wad so mod-tools could tell which
    // wads the mod touched. Research R19 then showed the trigger is the mod content, not the
    // packing (Diana and LeeSin rewrite the maps from a mod carrying 100 bytes; Aatrox and
    // Akali do not, with identical paths, hashes, sizes and wad format), and 006 stopped
    // merging overlays itself as well, so nothing was left that needed the repack.

    // T057: config.ini's "disabled" is what the player's stop button writes, and until now nothing on
    // this side read it. A switch the worker cannot see is not a switch.
    static bool DisabledByConfig()
    {
        try {
            string cfg = RosePaths.FindConfig(ToolsDir);
            if (cfg == null) return false;
            var ini = RosePaths.ReadIni(cfg);
            string v;
            if (!ini.TryGetValue("disabled", out v)) return false;
            if (v == null) return false;
            v = v.Trim();
            return v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
        } catch { return false; }
    }

    static string BuildBaseOverlay(int championId, int skinId, string fantome)
    {
        if (DisabledByConfig()) {
            // Say it with the reason, so --status can explain a skin that "did nothing" (FR-019).
            Log("disabled by config.ini: not building {0}/{1}, the game keeps its own skin", championId, skinId);
            return null;
        }
        string cached = CacheDir(championId, skinId, "");
        string marker = Path.Combine(cached, ".ok");
        // A patch replaces DATA/FINAL/Champions/<champ>.wad.client, and every cached
        // overlay was built from the previous one; its banks no longer match what the game
        // will load, so an overlay keyed to the old file must be rebuilt.
        string gkey = SoundMarker.GameWadKey(GameWadPath(championId));
        // An overlay built before voice lines existed looks perfectly complete: same champion
        // wad, same sound pair. Only the count of voice instructions tells them apart.
        int voiceWant = VoiceFix.ReadLocalizedCopies(Path.Combine(Work, "mods", "rose_" + skinId)).Count;
        if (voiceWant > 0 && ReadOverlayVoice(marker) != voiceWant) {
            try { if (File.Exists(marker)) File.Delete(marker); } catch { }
            Log("overlay cache stale champ={0} skin={1}: the skin carries {2} voice line(s) this overlay does not have, rebuilding",
                championId, skinId, voiceWant);
        }
        if (CacheMatches(marker, cached, skinId, gkey)) {
            string state, reason, markerGame;
            SoundMarker.TryRead(marker, out state, out reason, out markerGame);
            // A skin with an incomplete pair is not a dead end: the mod may since have been
            // re-extracted or the game patched, so the verdict is re-checked instead of
            // being trusted forever (spec 004, R8).
            try {
                string modDirCached = Path.Combine(Work, "mods", "rose_" + skinId);
                if (state != "ok" && state != "same" && Directory.Exists(modDirCached)) {
                    SoundPair again;
                    string got = ApplySoundFix(modDirCached, championId, skinId, out again);
                    if (got == "ok" || (got == "same" && state != "same")) {
                        // The overlay on disk was built without the audio wad, so it has to
                        // go: dropping the marker is what actually forces the rebuild.
                        File.Delete(marker);
                        Log("overlay cache stale champ={0} skin={1}: the sound pair is complete now, rebuilding", championId, skinId);
                    } else {
                        WriteOverlayMarker(marker, got, again.Reason, again.EventsSha, again.AudioSha, gkey, ReadOverlayVoice(marker));
                        Log("overlay cache hit champ={0} skin={1} (sound {2}: {3})", championId, skinId, got, again.Reason);
                        return cached;
                    }
                } else if (!Directory.Exists(modDirCached)) {
                    File.Delete(marker);
                    Log("overlay cache stale champ={0} skin={1}: the skin mod was pruned, rebuilding", championId, skinId);
                } else { Log("overlay cache hit champ={0} skin={1}", championId, skinId); return cached; }
            } catch (Exception ex) { Log("overlay cache check failed: {0}", ex.Message); return cached; }
        }
        lock (BuildLock) {
            if (CacheMatches(marker, cached, skinId, gkey)) return cached;
            // The build has to land before the game reads its archives, and nothing here controls
            // that window. The reference launcher pauses the game for exactly this long (research
            // R1); Acquire declines with a reason instead of throwing, and Release sits in finally
            // so no exit path can leak a frozen game.
            string suspendWhy;
            RoseCslol.SuspendWindow pause = RoseCslol.GameSuspend.Acquire(SuspendDeadlineMs, out suspendWhy);
            // US1 + FR-006: a build that starts here may or may not beat the loading screen, and a
            // player who is not told cannot tell a slow feature from a broken one. When the pause is
            // declined, say so once per skin rather than only in the log's noise.
            if (pause == null) {
                LogReadyOnce("ready:" + skinId,
                    string.Format("ready: {0} skin {1} has to be built while the game runs ({2}); the loading screen may still show the old skin",
                        ChampionName(championId), skinId, suspendWhy));
            }
            try {
                string modName = "rose_" + skinId;
                string modDir = Path.Combine(Work, "mods", modName);
                string modMarker = Path.Combine(modDir, ".ok");
                // A mod extracted by a build that stripped its events bank is re-read from
                // the fantome: the pair cannot be restored by editing the wad (research R6).
                if (Directory.Exists(modDir) && ModWasStripped(skinId)) {
                    Log("soundfix: skin {0} was extracted by a build that dropped its events bank, re-reading the fantome", skinId);
                    Directory.Delete(modDir, true);
                }
                if (!File.Exists(modMarker) || !Directory.Exists(Path.Combine(modDir, "WAD"))) {
                    if (Directory.Exists(modDir)) Directory.Delete(modDir, true);
                    Directory.CreateDirectory(modDir);
                    string stage = Path.Combine(Work, "stage_" + skinId);
                    if (Directory.Exists(stage)) Directory.Delete(stage, true);
                    Log("extracting {0}.fantome", skinId);
                    ZipFile.ExtractToDirectory(fantome, stage);
                    Directory.CreateDirectory(Path.Combine(modDir, "WAD"));
                    // The mod wad is copied verbatim, events bank included: it is half of the
                    // pair and nothing here may rewrite it.
                    foreach (string f in Directory.GetFiles(Path.Combine(stage, "WAD"), "*.wad.client")) {
                        string dst = Path.Combine(modDir, "WAD", Path.GetFileName(f));
                        File.Copy(f, dst, true);
                    }
                    string metaSrc = Path.Combine(stage, "META");
                    if (Directory.Exists(metaSrc)) {
                        Directory.CreateDirectory(Path.Combine(modDir, "META"));
                        foreach (string f in Directory.GetFiles(metaSrc))
                            File.Copy(f, Path.Combine(modDir, "META", Path.GetFileName(f)), true);
                    }
                    Directory.Delete(stage, true);
                    File.WriteAllText(modMarker, "base");
                }

                // The audio wad is cached per (champion, skin) and keyed on the mod wad
                // length, so this is cheap, and it also repairs mods extracted by an older
                // build whose sound fix wrote banks to the wrong path.
                NormaliseModWad(modDir, championId, skinId);
                SoundPair sound;
                string soundState = ApplySoundFix(modDir, championId, skinId, out sound);
                // Voice lines are a second, separate mechanism: they live in the locale wad,
                // and the mod only records which paths to swap. Idle prefetch skips them -
                // the wad is ~100-200 MB, and a speculative build should not pay for it.
                int voiceCount = 0;
                int voiceFiles = 0;
                string voiceState = "skipped";
                if (!_idlePrefetch) voiceState = ApplyVoiceFix(modDir, championId, skinId, out voiceCount, out voiceFiles);

                string game = FindGameDir();
                if (game == null) { Log("game dir not found (check leaguepath in %LOCALAPPDATA%\\Rose\\config.ini)"); return null; }
                if (!File.Exists(ModTools)) { Log("mkoverlay skipped: missing tool {0}", ModTools); return null; }

                if (WantedKey != null && WantedKey != championId + "/" + skinId) {
                    Log("build cancelled for {0}/{1}: a newer pick is waiting", championId, skinId);
                    return null;
                }
                if (Directory.Exists(cached)) Directory.Delete(cached, true);
                Directory.CreateDirectory(Path.GetDirectoryName(cached));
                List<string> modWads = new List<string>();
                string modWadPath = Path.Combine(modDir, "WAD", ChampionName(championId) + ".wad.client");
                if (File.Exists(modWadPath)) modWads.Add(modWadPath);
                else {
                    // A mod may ship its wad under a different champion name; take whatever
                    // single wad it has rather than failing the build.
                    string[] any = Directory.Exists(Path.Combine(modDir, "WAD"))
                        ? Directory.GetFiles(Path.Combine(modDir, "WAD"), "*.wad.client") : new string[0];
                    if (any.Length == 1) modWads.Add(any[0]);
                    else if (any.Length > 1) modWads.AddRange(any);
                }
                if (soundState == "ok" && Directory.Exists(SoundModDir(skinId))) {
                    string snd = Path.Combine(SoundModDir(skinId), "WAD", ChampionName(championId) + ".wad.client");
                    if (File.Exists(snd)) modWads.Add(snd);
                }
                if (voiceState == "ok" && Directory.Exists(VoiceModDir(skinId))) {
                    string[] voiced = Directory.GetFiles(Path.Combine(VoiceModDir(skinId), "WAD"), "*.wad.client");
                    foreach (string v in voiced) modWads.Add(v);
                }

                string mergeError;
                string merged = BuildChampionOverlay(game, championId, cached, modWads, out mergeError);
                bool mergedOk = merged != null;
                if (mergedOk) {
                    TrimUnneededMapWads(cached, modDir);
                } else {
                    // Self-merge being off is the supported path, not a failure. Logging it as one made
                    // --status tell the player to check leaguepath after a build that worked.
                    if (mergeError != null && mergeError.StartsWith("self-merge disabled", StringComparison.Ordinal))
                        Log("overlay: {0}; merging with mod-tools as usual", mergeError);
                    else
                        Log("overlay merge failed: {0}; falling back to mod-tools", mergeError);
                    // Running out of space used to surface as a truncated champion wad that the
                    // game then refused to mount ("Installation is corrupt"), or as a bare
                    // "not enough space on the disk" with half the maps already written.
                    if (!HasRoomFor(cached, 6L * 1024 * 1024 * 1024)) {
                        long free = 0;
                        try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(cached))).AvailableFreeSpace; } catch { }
                        Log("overlay build skipped for {0}/{1}: the cache drive has {2:N0} MB free and a build can need 6 GB; nothing was written",
                            championId, skinId, free / (1024 * 1024));
                        return null;
                    }
                    string modList = modName;
                    if (soundState == "ok" && Directory.Exists(SoundModDir(skinId))) modList += "/" + SoundModName(skinId);
                    if (voiceState == "ok" && Directory.Exists(VoiceModDir(skinId))) modList += "/" + VoiceModName(skinId);
                    int rc = RunTool(ModTools, string.Format(
                        "mkoverlay mods \"{0}\" --game:\"{1}\" --mods:{2} --noTFT --ignoreConflict",
                        cached, game, modList), Work, 300);
                    if (rc != 0 || !Directory.Exists(Path.Combine(cached, "DATA", "FINAL", "Champions"))) {
                        // The tool occasionally parses its own sub-command as a wad path
                        // ("[INF] Process dictionary" / "src = mkoverlay") and exits 1; the same
                        // arguments succeed on a second try (research R10).
                        Thread.Sleep(500);
                        rc = RunTool(ModTools, string.Format(
                            "mkoverlay mods \"{0}\" --game:\"{1}\" --mods:{2} --noTFT --ignoreConflict",
                            cached, game, modList), Work, 300);
                    }
                    if (rc != 0 || !Directory.Exists(Path.Combine(cached, "DATA", "FINAL", "Champions"))) {
                        LogBuildFailureOnce(skinId, rc, "mkoverlay failed (exit={0}) for mods {1}: the mt! lines above name the tool error; it needs mods {2} and game {3}",
                            rc, modList, Work, game);
                        return null;
                    }
                    TrimUnneededMapWads(cached, modDir);
                    // Speculative work yields to a real one. This build already spent its time
                    // (mkoverlay cannot be interrupted), but the pick behind it should not have
                    // to wait for the mirror and the marker as well. "A real one" means a pick
                    // that is queued and not yet injected: the old test was the warm flag, and
                    // a warm for any champion (including this one) set it, so an idle prefetch
                    // kept cancelling itself (19:54:09 — ready, then abandoned 0.4 s later).
                    if (_idlePrefetch && WantedKey != null && WantedKey != LastInjected) {
                        Log("overlay build for {0}/{1} abandoned: a pick is waiting", championId, skinId);
                        try { Directory.Delete(cached, true); } catch { }
                        return null;
                    }
                }
                WriteOverlayMarker(marker, soundState, sound.Reason, sound.EventsSha, sound.AudioSha, gkey, voiceState == "ok" ? voiceCount : 0);

                // Rose still reads injection\overlay in a few places; point that path at
                // the freshly built overlay instead of copying 100+ MB every build.
                try {
                    MirrorOverlay(cached, Overlay);

                } catch (Exception ex) { Log("overlay mirror failed: {0}", ex.Message); }

                return cached;
            } catch (Exception ex) { Log("build failed: {0}", ex.Message); return null; }
            finally {
                string resumeError;
                RoseCslol.GameSuspend.Release(pause, out resumeError);
            }
        }
    }

    // Build the overlay champion wad ourselves instead of calling mod-tools.
    //
    // mkoverlay rewrites every map wad (3.4 GB, 8-21 s) for some champions - Diana and
    // LeeSin do it with a mod that carries 100 bytes of payload, Aatrox and Akali do not.
    // Content, size, hash correctness, wad-make format and entry existence were all ruled
    // out by measurement (research R19); whatever the trigger is, the cost is fatal when
    // the game is already loading. Reading the game wad, laying the mod's entries on top
    // of the hashes they replace and writing our own wad does the same job in ~1 s and
    // The game rejects a wad whose header signature no longer matches its table, so the
    // self-merge path is off until that signature can be rebuilt. See research R20.
    static readonly bool SelfMergeEnabled = false;

    // How long the game may stay paused while an overlay is built (contracts/suspend.md C2).
    // A frozen game is worse than an unprotected build, so this fires even mid-build.
    const int SuspendDeadlineMs = 15000;

    // never touches a map.
    static string BuildChampionOverlay(string game, int championId, string cached, List<string> modWadPaths, out string error)
    {
        error = null;
        if (!SelfMergeEnabled)
        {
            // A wad assembled here mounts as "WadFile mount failed ... Inconsistent": the
            // header carries a signature over the table that we do not reproduce yet, so the
            // game rejects every table we rewrite (research R20). mod-tools writes overlays
            // the game accepts, so until that signature can be rebuilt exactly we keep the
            // reader and hand the merge back to it.
            error = "self-merge disabled: the game validates a header we cannot rebuild yet";
            return null;
        }
        string champ = ChampionName(championId);
        if (champ == null) { error = "unknown champion " + championId; return null; }
        string gameWad = Path.Combine(game, "DATA", "FINAL", "Champions", champ + ".wad.client");
        if (!File.Exists(gameWad)) { error = "game wad not found: " + gameWad; return null; }

        RoseCslol.WadArchive src = null, mod = null;
        try {
            src = RoseCslol.WadArchive.Open(gameWad);
            if (src == null || !src.IsOpen) { error = "cannot read " + gameWad; return null; }
            RoseCslol.WadBuilder b = RoseCslol.WadBuilder.FromTemplate(src, out error);
            if (b == null) return null;
            foreach (RoseCslol.WadEntry e in src.Entries) b.AddFrom(src, e);
            int overlays = 0;
            foreach (string p in modWadPaths) {
                if (!File.Exists(p)) continue;
                mod = RoseCslol.WadArchive.Open(p);
                if (mod == null || !mod.IsOpen) { Log("overlay merge: {0} is not a wad, skipped", Path.GetFileName(p)); continue; }
                int took = 0;
                foreach (RoseCslol.WadEntry e in mod.Entries) if (b.SetFrom(mod, e)) took++;
                overlays += took;
                Log("overlay merge: {0} contributed {1} entr{2}", Path.GetFileName(p), took, took == 1 ? "y" : "ies");
                mod.Close();
                mod = null;
            }
            string dst = Path.Combine(cached, "DATA", "FINAL", "Champions", champ + ".wad.client");
            long t0 = Environment.TickCount;
            b.Write(dst);
            Log("overlay merge: wrote {0} with {1} entr{2} ({3} from mods) in {4} ms", Path.GetFileName(dst), b.Count,
                b.Count == 1 ? "y" : "ies", overlays, Environment.TickCount - t0);
            return dst;
        } catch (Exception ex) {
            error = ex.Message;
            return null;
        } finally {
            if (mod != null) mod.Close();
            if (src != null) src.Close();
        }
    }

    // mkoverlay re-packs every map wad into the overlay even when the mod never touches a
    // map: one map is 594 MB - 2.4 GB, so a handful of skins cost 9.75 GB of the 16.4 GB
    // this cache used to take (measured). The game's own copy is still in place, so an
    // overlay without a map wad simply falls back to it. A mod that really ships map art
    // has Map*.wad.client next to its champion wad, and then the copy is left alone.
    static void TrimUnneededMapWads(string overlayDir, string modDir)
    {
        try {
            string maps = Path.Combine(overlayDir, "DATA", "FINAL", "Maps");
            if (!Directory.Exists(maps)) return;
            string wadDir = Path.Combine(modDir, "WAD");
            if (Directory.Exists(wadDir) && Directory.GetFiles(wadDir, "Map*.wad.client").Length > 0) return;

            long freed = 0;
            foreach (string f in Directory.GetFiles(maps, "*.wad.client", SearchOption.AllDirectories)) {
                try { freed += new FileInfo(f).Length; File.Delete(f); } catch { }
            }
            try { Directory.Delete(maps, true); } catch { }
            if (freed > 0) {
                Log("overlay: dropped {0:N0} MB of unmodified map wads (this mod does not touch maps)", freed / (1024 * 1024));
            }
        } catch (Exception ex) { Log("overlay: map trim skipped ({0})", ex.Message); }
    }

    // A directory junction is instant, while copying Aatrox's 111 MB overlay took
    // seconds and could be read half-written by a running runoverlay (spec R11).
    static void MirrorOverlay(string from, string to)
    {
        try {
            var di = new DirectoryInfo(to);
            if (di.Exists && (di.Attributes & FileAttributes.ReparsePoint) != 0) di.Delete();
            else if (di.Exists) Directory.Delete(to, true);
        } catch { }
        Directory.CreateDirectory(Path.GetDirectoryName(to));
        try {
            int rc = RunTool(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                             "/c mklink /J \"" + to + "\" \"" + from + "\"", Path.GetDirectoryName(to), 30);
            if (rc == 0) { Log("overlay mirrored (junction) -> {0}", to); return; }
        } catch { }
        CopyDir(from, to);
        Log("overlay mirrored (copy) -> {0}", to);
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) {
            string rel = f.Substring(from.Length).TrimStart('\\');
            if (rel == ".ok") continue;
            string dst = Path.Combine(to, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            File.Copy(f, dst, true);
        }
    }

    static string ExtrasSignature(List<string> extras)
    {
        var sb = new StringBuilder("base");
        foreach (string e in extras) {
            string dir = Path.Combine(Work, "mods", e);
            string stamp = "?";
            try {
                string info = Path.Combine(dir, "META", "info.json");
                if (File.Exists(info)) stamp = File.GetLastWriteTimeUtc(info).Ticks.ToString();
                else if (Directory.Exists(dir)) stamp = Directory.GetLastWriteTimeUtc(dir).Ticks.ToString();
            } catch { }
            sb.Append("|").Append(e).Append("@").Append(stamp);
        }
        return sb.ToString();
    }

    // Rose's loading-name mod ships only RAW/ + META/; cslol rejects a mod without a
    // wad, so its files are folded into the skin's mod folder here.
    static void ApplyLoadingName(string modDir, List<string> extras)
    {
        foreach (string e in extras) {
            string src = Path.Combine(Work, "mods", e);
            if (!Directory.Exists(src)) { Log("pending extra not found: {0}", src); continue; }
            foreach (string f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) {
                string rel = f.Substring(src.Length).TrimStart('\\');
                string dst = Path.Combine(modDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(f, dst, true);
                Log("loading name: folded {0}", rel);
            }
        }
    }

    // A corrupt wad used to hang wad-extract forever and freeze the worker, so every
    // tool run is bounded and the process tree is killed on timeout.
    static int RunTool(string exe, string args, string cwd)
    {
        return RunTool(exe, args, cwd, 180);
    }

    static int RunTool(string exe, string args, string cwd, int timeoutSeconds)
    {
        if (!File.Exists(exe)) { Log("skipped: missing tool {0}", exe); return -1; }
        var psi = new ProcessStartInfo(exe, args);
        psi.WorkingDirectory = cwd;
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        using (var p = Process.Start(psi)) {
            string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(timeoutSeconds * 1000)) {
                try { p.Kill(); } catch { }
                Log("tool timeout: {0} after {1} s", Path.GetFileName(exe), timeoutSeconds);
                return -2;
            }
            if (p.ExitCode != 0) Log("tool {0} exit={1} {2}", Path.GetFileName(exe), p.ExitCode, o.Trim());
            return p.ExitCode;
        }
    }

    // Extracting the champion's 60-100 MB wad for the sound fix was the single slowest
    // step (12-15 s) and it only depends on the champion, not the skin. The bridge
    // reports the champion as soon as it is hovered, so that work is started there and
    // is usually finished before the player picks a skin.
    static void WarmChampion(int championId)
    {
        if (championId <= 0 || _warmedChamp == championId) return;
        _warmedChamp = championId;
        var th = new Thread(delegate () {
            try {
                string champ = ChampionName(championId);
                if (champ == null) { Log("prefetch: no name for champion {0}", championId); return; }
                if (EnsureChampionBanks(champ) != null) Log("prefetch: champion {0} ({1}) ready", championId, champ);
                WarmOverlay(championId);
            } catch (Exception ex) { Log("prefetch failed: {0}", ex.Message); }
        });
        th.IsBackground = true;
        th.Start();
    }

    static int _warmedChamp;
    static int _warmedOverlay;

    // Building the overlay is the other half of the injection bill: mkoverlay rewrites the
    // champion wad (20-25 s on this machine) and the match starts ~13 s after the push, so
    // the build finished after the game was already loading its wads and runoverlay had
    // nothing left to hook. Hovering the champion already names it, and historic.json
    // remembers what the player picked for it last time, so the overlay is built right
    // there - long before the skin is confirmed. BuildBaseOverlay caches and locks, so this
    // is the same work the injection path would do, only earlier.
    static void WarmOverlay(int championId)
    {
        if (championId <= 0 || _warmedOverlay == championId) return;
        _warmedOverlay = championId;
        // A pick is waiting: let the prefetch thread finish what it has but start nothing more,
        // so the hover build gets the build lock instead of queueing behind an idle prefetch.
        // Measured 2026-12-08: a prefetch held the lock for 10 s, the Pyke pick then started 11 s
        // late and needed 11.5 s more - the game had loaded by then, and that match had no skin.
        _yieldToPick = true;
        try {
            int skin = 0;
            var hist = ReadHistoric();
            if (!hist.TryGetValue(championId, out skin) || skin <= 0 || skin % 1000 == 0) {
                Log("prefetch overlay: no remembered skin for champion {0}", championId);
                return;
            }
            string ov = BuildOverlay(championId, skin);
            if (ov != null) Log("prefetch overlay: champion {0} skin {1} ready", championId, skin);
        } catch (Exception ex) { Log("prefetch overlay failed: {0}", ex.Message); }
        finally { _yieldToPick = false; }
    }

    static string ChampionName(int championId)
    {
        try {
            string f = Path.Combine(ToolsDir, "champions.json");
            if (!File.Exists(f)) return null;
            string json = File.ReadAllText(f, Encoding.UTF8);
            // champions.json is {"akali":84, ...} - name first, id second. The game wad is
            // <Name>.wad.client, and Windows paths are case-insensitive, so the lower-case
            // key is enough to find it.
            int idx = 0;
            while (true) {
                int q1 = json.IndexOf('"', idx);
                if (q1 < 0) break;
                int q2 = json.IndexOf('"', q1 + 1);
                if (q2 < 0) break;
                int colon = json.IndexOf(':', q2 + 1);
                if (colon < 0) break;
                int end = colon + 1;
                while (end < json.Length && (json[end] == ' ' || json[end] == '\t')) end++;
                int num = 0, digits = 0;
                while (end < json.Length && json[end] >= '0' && json[end] <= '9') {
                    num = num * 10 + (json[end] - '0'); end++; digits++;
                }
                if (digits > 0 && num == championId) return json.Substring(q1 + 1, q2 - q1 - 1);
                idx = colon + 1;
            }
            return null;
        } catch { return null; }
    }

    // The champion's bank index. Reading the wad's own table of contents is what makes a
    // first build cheap: it names every entry we care about in a few milliseconds, and an
    // entry is decoded only when something needs its bytes. The old path - run wad-extract
    // over the whole wad and keep 3,087 files on disk - stays as the fallback for the day
    // libzstd.dll cannot be loaded.
    static ChampionBankIndex EnsureChampionBanks(string champ)
    {
        string game = FindGameDir();
        string gwad = Path.Combine(game ?? "", "DATA", "FINAL", "Champions", champ + ".wad.client");
        if (!File.Exists(gwad)) { Log("soundfix: no game wad {0}", gwad); return null; }

        lock (BankLock) {
            if (RoseCslol.Zstd.Available) {
                string entryRoot = Path.Combine(Work, "entries", champ.ToLowerInvariant());
                var fromWad = ChampionBankIndex.FromWad(champ, gwad, entryRoot, HintNames);
                if (fromWad != null) {
                    Log("soundfix: {0} entries read from {1} without unpacking it ({2} audio banks)",
                        fromWad.Count, Path.GetFileName(gwad), fromWad.CountBySuffix("_sfx_audio.bnk"));
                    return fromWad;
                }
                Log("soundfix: {0} names nothing we know and its table of contents did not parse; " +
                    "the skin keeps the game's own sound", Path.GetFileName(gwad));
            } else {
                // The old answer here was to unpack the wad with wad-extract. That tool resolves
                // entry names through hashes.game.txt, which no longer ships, so its output is
                // named by hash and builds no usable index. Saying so beats unpacking 3,087 files
                // to reach the same conclusion.
                Log("soundfix: zstd unavailable ({0}); the skin keeps the game's own sound",
                    RoseCslol.Zstd.UnavailableReason);
            }
            return null;
        }
    }

    // Paths from the hash table that the naming rules cannot predict: mythic skins ship
    // "mode_jade_<champ>_skin301_sfx_audio.bnk", which enumerating 1..99 never finds.
    static IEnumerable<string> HintNames(string low)
    {
        var idx = Hashes;
        if (idx == null) return new string[0];
        return idx.FindForChampion(low, "_sfx_audio.bnk", "_sfx_events.bnk");
    }

    static RoseCslol.HashIndex Hashes
    {
        get {
            if (_hashes != null) return _hashes;
            lock (BankLock) {
                if (_hashes == null) {
                    try {
                        // The install ships hashes.sfx.idx (5.9 MB, 62k sound entries) instead of
                        // the 223 MB text table. It is what supplies the skin numbers the naming
                        // rules cannot guess (102, 103, 106, 116, 301). A user who still has the
                        // old text table wins, and the index is rebuilt under work\ because the
                        // shipped one lives in the install directory and may be read-only.
                        string txt = Path.Combine(ToolsDir, "hashes.game.txt");
                        string idx = File.Exists(txt)
                            ? Path.Combine(Work, "hashes.idx")
                            : Path.Combine(ToolsDir, "hashes.sfx.idx");
                        _hashes = RoseCslol.HashIndex.Open(txt, idx);
                    } catch (Exception ex) { Log("soundfix: no hash table ({0})", ex.Message); }
                }
            }
            return _hashes;
        }
    }
    static RoseCslol.HashIndex _hashes;

    // ExtractChampionBanks was removed in 006 T008. It unpacked the whole champion wad with
    // wad-extract and kept a few hundred banks on disk (11,000-13,000 ms per champion). Its
    // only remaining caller was the case where the wad's table of contents would not parse, and
    // wad-extract cannot even name entries without hashes.game.txt, so the fallback could not
    // produce a usable index any more. Reading entries by hash is now the only path.

    static readonly object BankLock = new object();

    // Sound fix, rebuilt around the *pair* rather than around file names.
    //
    // A Wwise events bank refers to its sounds by media id, and only an audio bank that
    // owns those ids can play them. Skin mods ship a rewritten base events bank for
    // exactly that reason, so the fix has three honest outcomes (spec 004, data-model §3):
    //
    //   ok        - the candidate events bank asks only for ids the target audio bank has;
    //               write the audio into the base slot (the mod already provides the events)
    //   same      - the base audio already *is* the target audio; touching it is pointless
    //   untouched - nothing was written, the skin keeps the game's original sound
    //
    // "untouched" is the safe answer, never a half applied one: a mixed pair is what made
    // skills silent in the first place.
    static string ApplySoundFix(string modDir, int championId, int skinId)
    {
        SoundPair pair;
        return ApplySoundFix(modDir, championId, skinId, out pair);
    }

    static string ApplySoundFix(string modDir, int championId, int skinId, out SoundPair pair)
    {
        pair = new SoundPair();
        try {
            string wadDir = Path.Combine(modDir, "WAD");
            if (!Directory.Exists(wadDir)) { pair.Reason = "NoModWad"; return pair.State; }
            string champWad = null;
            foreach (string w in Directory.GetFiles(wadDir, "*.wad.client")) {
                // Loading-name extras put Global.<locale>.wad.client next to the champion
                // wad, and GetFiles order is not alphabetical: picking [0] could treat the
                // text table as the champion (spec R9).
                string name = Path.GetFileName(w);
                if (name.StartsWith("Global.", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.StartsWith("sndfix.", StringComparison.OrdinalIgnoreCase)) continue;
                champWad = w;
                break;
            }
            if (champWad == null) { pair.Reason = "NoModWad"; return pair.State; }

            string champ = Path.GetFileName(champWad);
            champ = champ.Substring(0, champ.Length - ".wad.client".Length);
            string low = champ.ToLowerInvariant();
            int num = skinId % 1000;
            if (num <= 0) { pair.Reason = "BaseSkin"; return pair.State; }

            // Older builds dropped sndfix.wad.client straight into the skin mod, which
            // cslol rejects ("Failed to find base wad for: sndfix"): only wads named after
            // an existing game wad may be merged.
            string legacy = Path.Combine(wadDir, "sndfix.wad.client");
            if (File.Exists(legacy)) { try { File.Delete(legacy); } catch { } }

            string sndDir = Path.Combine(Work, "sndfix-cache", championId.ToString());
            Directory.CreateDirectory(sndDir);
            string cachedWad = Path.Combine(sndDir, skinId + ".wad.client");
            string metaPath = Path.Combine(sndDir, skinId + ".json");
            long modLength = new FileInfo(champWad).Length;

            // A verified pair is reusable: only the mod wad and the marker schema matter,
            // and the game wad is checked by the caller's cache key.
            if (File.Exists(cachedWad) && File.Exists(metaPath)) {
                try {
                    string meta = File.ReadAllText(metaPath, Encoding.UTF8);
                    bool fresh = SoundMarker.CurrentEval(metaPath)
                              && meta.IndexOf("\"schema\":" + SoundMarker.Schema, StringComparison.OrdinalIgnoreCase) >= 0
                              && meta.IndexOf("\"pairState\":\"ok\"", StringComparison.OrdinalIgnoreCase) >= 0
                              && meta.IndexOf("\"modWadLength\":" + modLength, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (fresh) {
                        pair.State = "ok";
                        pair.Reason = "None";
                        pair.Source = SoundMarker.Peek(meta, "source") ?? "";
                        pair.EventsSha = SoundMarker.Peek(meta, "eventsSha") ?? "";
                        pair.AudioSha = SoundMarker.Peek(meta, "audioSha") ?? "";
                        pair.EventsRel = SoundMarker.Peek(meta, "eventsRel");
                        pair.AudioRel = SoundMarker.Peek(meta, "audioRel");
                        WriteSoundMod(champ, skinId, cachedWad);
                        LogSoundOnce(skinId, "soundfix: cached {0}/{1}", championId, skinId);
                        return pair.State;
                    }
                } catch { }
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            var index = EnsureChampionBanks(champ);
            long msBanks = clock.ElapsedMilliseconds;
            if (index == null) { pair.Reason = "NoGameBanks"; LogSoundOnce(skinId, "soundfix: no game banks for {0}", low); return pair.State; }

            EvaluatePair(champ, championId, skinId, champWad, index, pair);
            long msPair = clock.ElapsedMilliseconds;
            string baseAudioRel = pair.AudioRel;
            if (pair.State == "same") {
                DropSoundMod(skinId);
                LogSoundOnce(skinId, "soundfix: base audio is already the skin bank for skin {0}", num);
                return pair.State;
            }
            if (pair.State != "ok") {
                // Half a pair is worse than none: the audio would land next to an events
                // bank that cannot address it, which is exactly how skills went silent.
                DropSoundMod(skinId);
                if (pair.Reason == "MediaMismatch")
                    LogSoundOnce(skinId, "soundfix: left skin {0} untouched: its events bank asks for {1} media id(s) this audio bank does not have ({2}/{3} matched)",
                        num, pair.MediaTotal - pair.RefsHit, pair.RefsHit, pair.MediaTotal);
                else if (pair.Reason == "NoTargetAudio")
                    LogSoundOnce(skinId, "soundfix: skin {0} ships no sfx audio bank, leaving the game's own sound alone", num);
                else
                    LogSoundOnce(skinId, "soundfix: left skin {0} untouched: no events bank to pair with its audio", num);
                return pair.State;
            }

            // Only the files the skin mod does not already provide are written, so no two
            // mods ever claim the same bank (research R3: mkoverlay's conflict order is
            // undocumented, so the fix must not depend on it).
            var rels = new List<string>();
            var srcs = new List<string>();
            rels.Add(baseAudioRel); srcs.Add(pair.AudioSrcAbs);
            string baseEventsUsed = null;
            if (pair.Source == "game-skin") {
                baseEventsUsed = index.FindExactName(low + "_base_sfx_events.bnk");
                if (baseEventsUsed == null) {
                    string dir1 = baseAudioRel.Contains("/") ? baseAudioRel.Substring(0, baseAudioRel.LastIndexOf('/')) : "";
                    baseEventsUsed = ChampionBankIndex.Normalize(
                        (dir1.Length > 0 ? dir1 + "/" : "") + low + "_base_sfx_events.bnk");
                }
                rels.Add(baseEventsUsed); srcs.Add(pair.EventsAbs);
            }

            string stage = Path.Combine(Work, "sndstage_" + skinId);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            for (int i = 0; i < rels.Count; i++) {
                string dst = Path.Combine(stage, rels[i].Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(srcs[i], dst, true);
            }

            // cslol only accepts a mod wad named after an existing game wad, so the pair is
            // packed into <Champion>.wad.client inside its own sndfix_<skin> folder and
            // merged alongside the skin mod.
            string tmpWad = Path.Combine(Work, "sndbuild_" + skinId + ".wad.client");
            if (File.Exists(tmpWad)) File.Delete(tmpWad);
            int mk = RunTool(WadMake, "\"" + stage + "\" \"" + tmpWad + "\"", stage);
            long msPack = clock.ElapsedMilliseconds;
            Directory.Delete(stage, true);
            if (mk != 0 || !File.Exists(tmpWad)) {
                if (File.Exists(tmpWad)) File.Delete(tmpWad);
                DropSoundMod(skinId);
                pair.State = "untouched";
                pair.Reason = "ToolFailed";
                LogSoundFailureOnce(skinId, "soundfix failed: wad-make exited {0} while packing {1}: check that wad-make.exe is present and the stage folder is readable", mk, Path.GetFileName(tmpWad));
                return pair.State;
            }

            // Re-read the product instead of trusting the staging folder: this is the pair
            // the game will actually see, with the events bank the overlay will have.
            string verifyEventsRel = pair.Source == "mod" ? pair.EventsRel : baseEventsUsed;
            string verifyEventsAbs = pair.Source == "mod" ? pair.EventsAbs : null;
            SoundPair check = VerifyPackedPair(tmpWad, baseAudioRel, verifyEventsAbs, verifyEventsRel, pair.Source);
            long msVerify = clock.ElapsedMilliseconds;
            if (check == null || check.State != "ok") {
                if (File.Exists(tmpWad)) File.Delete(tmpWad);
                DropSoundMod(skinId);
                pair.State = "untouched";
                pair.Reason = "VerifyFailed";
                LogSoundFailureOnce(skinId, "soundfix: pair verification failed for skin {0}, dropping the fix", num);
                return pair.State;
            }

            WriteSoundMod(champ, skinId, tmpWad);
            File.Copy(tmpWad, cachedWad, true);
            try { File.Delete(tmpWad); } catch { }

            // Stage timings, so a slow first build names its own bottleneck instead of
            // being guessed at (spec 005 FR-004, contracts C5).
            LogSoundOnce(skinId, "soundfix: built skin {0} in {1} ms (banks {2}, pair {3}, pack {4}, verify {5})",
                num, clock.ElapsedMilliseconds, msBanks, msPair - msBanks,
                msPack - msPair, msVerify - msPack);

            File.WriteAllText(metaPath, "{\"schema\":" + SoundMarker.Schema
                + ",\"eval\":" + SoundMarker.Eval
                + ",\"pairState\":\"ok\",\"reason\":\"None\""
                + ",\"source\":\"" + pair.Source + "\""
                + ",\"eventsRel\":\"" + (pair.EventsRel ?? "") + "\""
                + ",\"audioRel\":\"" + baseAudioRel + "\""
                + ",\"eventsSha\":\"" + (pair.EventsSha ?? "") + "\""
                + ",\"audioSha\":\"" + (pair.AudioSha ?? "") + "\""
                + ",\"champion\":" + championId + ",\"skin\":" + skinId
                + ",\"refsHit\":" + pair.RefsHit + ",\"mediaTotal\":" + pair.MediaTotal
                + ",\"modWadLength\":" + modLength
                + ",\"builtAtUtc\":\"" + DateTime.UtcNow.ToString("s") + "Z\"}",
                new UTF8Encoding(false));

            LogSoundOnce(skinId, "soundfix: paired {0} skin {1} with its own events bank ({2}/{3} media ids, source={4})",
                champ, num, pair.RefsHit, pair.MediaTotal, pair.Source);
            return pair.State;
        } catch (Exception ex) {
            pair.State = "untouched";
            pair.Reason = "ToolFailed";
            LogSoundFailureOnce(skinId, "soundfix failed: {0}", ex.Message);
            return pair.State;
        }
    }

    // Decides what the pair is, without writing anything: the same code answers a real
    // build and the read-only --sound-report, so a report can never disagree with a build.
    static SoundPair EvaluatePair(string champ, int championId, int skinId, string champWad,
                                  ChampionBankIndex index, SoundPair pair)
    {
        string low = champ.ToLowerInvariant();
        int num = skinId % 1000;
        if (num <= 0) { pair.State = "untouched"; pair.Reason = "BaseSkin"; return pair; }

        // Every audio bank this champion ships is a candidate provider, not just the one
        // whose number matches the skin id: a custom skin is often renumbered, and its
        // author rewrites the base events to address the skin it was really made from
        // (Akali 84107 asks for skin103's 126 media ids). Guessing one name made those
        // skins silent while the pair was sitting in the game's own wad.
        var audioOrder = AudioCandidates(index, low, num);
        if (audioOrder.Count == 0) {
            pair.State = "untouched";
            pair.Reason = "NoTargetAudio";
            return pair;
        }
        string baseAudioRel = index.FindExactName(low + "_base_sfx_audio.bnk");
        if (baseAudioRel == null) {
            string dir0 = audioOrder[0].Contains("/") ? audioOrder[0].Substring(0, audioOrder[0].LastIndexOf('/')) : "";
            baseAudioRel = ChampionBankIndex.Normalize((dir0.Length > 0 ? dir0 + "/" : "") + low + "_base_sfx_audio.bnk");
        }
        // The base slot is where the audio has to land, so a skin whose base bank cannot
        // even be produced has nothing to pair with.
        string baseAbs = index.AbsolutePath(baseAudioRel);
        if (baseAbs == null) {
            pair.State = "untouched";
            pair.Reason = "NoTargetAudio";
            return pair;
        }
        string shaBase = WwiseBank.Sha256File(baseAbs);

        // Events candidates, in the order the paired pair is most likely to be found:
        // the skin mod's own rewritten bank first (that is what research R1 measured),
        // then the game's bank for that number (a pure recolour mod ships none).
        var events = new List<string[]>();
        string modEventsRel = champWad == null ? null : FindModEvents(champWad, index);
        if (modEventsRel != null) {
            string abs = MaterialiseModEntry(skinId, champWad, modEventsRel);
            if (abs != null) events.Add(new[] { abs, ChampionBankIndex.Normalize(modEventsRel), "mod" });
        }
        // A mod shipping an events bank whose name no rule predicts used to be caught by
        // unpacking the whole mod wad and matching the suffix. That path is gone with the hash
        // table: wad-extract resolves entry names through hashes.game.txt, so without the table
        // the unpacked files are named by hash and it tells us nothing a candidate list does not.
        // Every mod measured so far (266033, 777065, 84107, 64072, 61040) names its events bank
        // after the champion, which FindModEvents already tries.
        string skinEventsRel = index.FindBySuffix("_skin" + num.ToString("D2") + "_sfx_events.bnk");
        if (skinEventsRel != null) events.Add(new[] { index.AbsolutePath(skinEventsRel), skinEventsRel, "game-skin" });

        SoundPair best = null;
        foreach (string[] ev in events) {
            foreach (string audioRel in audioOrder) {
                string absAudio = index.AbsolutePath(audioRel);
                SoundPair cand = SoundPairing.ClassifyFiles(ev[0], absAudio, ev[2]);
                cand.EventsRel = ev[1];
                cand.EventsAbs = ev[0];
                if (best == null || cand.RefsHit > best.RefsHit) { best = cand; best.AudioRel = audioRel; best.AudioAbs = absAudio; }
                if (cand.State != "ok") continue;
                return Accept(pair, cand, audioRel, baseAudioRel, baseAbs, shaBase);
            }
        }

        // Last resort: a bank that ships both halves under one number (mythic/jade shared
        // banks). Only pairs whose events sibling exists are worth measuring.
        foreach (string audioRel in audioOrder) {
            string sib = SiblingEvents(index, audioRel);
            if (sib == null) continue;
            SoundPair cand = SoundPairing.ClassifyFiles(index.AbsolutePath(sib), index.AbsolutePath(audioRel), "game-skin");
            cand.EventsRel = sib;
            cand.EventsAbs = index.AbsolutePath(sib);
            if (best == null || cand.RefsHit > best.RefsHit) { best = cand; best.AudioRel = audioRel; best.AudioAbs = index.AbsolutePath(audioRel); }
            if (cand.State == "ok") return Accept(pair, cand, audioRel, baseAudioRel, baseAbs, shaBase);
        }

        string skinAudioSame = index.FindExactName(low + "_skin" + num.ToString("D2") + "_sfx_audio.bnk");
        if (skinAudioSame != null && string.Equals(skinAudioSame, baseAudioRel, StringComparison.OrdinalIgnoreCase)) {
            pair.State = "same";
            pair.Reason = "IdenticalBytes";
            return pair;
        }
        if (best == null) {
            pair.State = "untouched";
            pair.Reason = "NoEventsAnywhere";
            return pair;
        }
        // Report the candidate that came closest, so the log names the bank that failed.
        pair.AudioSrcRel = ChampionBankIndex.Normalize(best.AudioRel);
        pair.AudioSrcAbs = best.AudioAbs;
        pair.AudioAbs = baseAbs;
        pair.AudioSha = best.AudioSha;
        pair.AudioRel = baseAudioRel;
        pair.Source = best.Source;
        pair.EventsRel = best.EventsRel;
        pair.EventsAbs = best.EventsAbs;
        pair.EventsSha = best.EventsSha;
        pair.RefsHit = best.RefsHit;
        pair.MediaTotal = best.MediaTotal;
        pair.State = best.State;
        pair.Reason = best.Reason;
        return pair;
    }

    // Every audio bank of the champion, the one matching the skin number first: the
    // provider is decided by measurement, and the order only breaks ties.
    static List<string> AudioCandidates(ChampionBankIndex index, string low, int num)
    {
        var list = new List<string>();
        string pref = low + "_skin" + num.ToString("D2") + "_sfx_audio.bnk";
        string exact = index.FindExactName(pref);
        if (exact != null) list.Add(exact);
        foreach (string rel in index.Paths()) {
            if (!rel.EndsWith("_sfx_audio.bnk", StringComparison.OrdinalIgnoreCase)) continue;
            if (exact != null && string.Equals(rel, exact, StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(rel);
        }
        return list;
    }

    // "<...>_sfx_audio.bnk" and "<...>_sfx_events.bnk" sit in the same folder with the
    // same prefix, so a bank that ships both halves is its own pair.
    static string SiblingEvents(ChampionBankIndex index, string audioRel)
    {
        if (audioRel == null) return null;
        string stem = audioRel.Substring(0, audioRel.Length - "_sfx_audio.bnk".Length);
        string want = stem + "_sfx_events.bnk";
        long size;
        return index.TryGet(want, out size) ? want : null;
    }

    static SoundPair Accept(SoundPair pair, SoundPair cand, string audioRel, string baseAudioRel,
                            string baseAbs, string shaBase)
    {
        pair.AudioRel = baseAudioRel;
        pair.AudioAbs = baseAbs;
        pair.AudioSrcRel = ChampionBankIndex.Normalize(audioRel);
        pair.AudioSrcAbs = cand.AudioAbs;
        pair.AudioSha = cand.AudioSha;
        pair.Source = cand.Source;
        pair.EventsRel = cand.EventsRel;
        pair.EventsAbs = cand.EventsAbs;
        pair.EventsSha = cand.EventsSha;
        pair.RefsHit = cand.RefsHit;
        pair.MediaTotal = cand.MediaTotal;
        // Byte identical to the base slot: the copy would be megabytes of nothing.
        if (pair.AudioSha.Length > 0 && pair.AudioSha == shaBase) {
            pair.State = "same";
            pair.Reason = "IdenticalBytes";
            return pair;
        }
        pair.State = "ok";
        pair.Reason = "None";
        return pair;
    }

    // A marker is only as good as the pair behind it: an overlay built from a half pair is
    // the bug this feature exists for, so the marker is parsed, not string-matched, and it
    // is invalidated when the game's own wad changed.
    static bool CacheMatches(string marker, string cached, int skinId, string gameWadKey)
    {
        if (!File.Exists(marker) || !Directory.Exists(Path.Combine(cached, "DATA"))) return false;
        // A verdict from an older evaluator is not evidence: recompute it.
        if (!SoundMarker.CurrentEval(marker)) return false;
        string state, reason, markerGame;
        if (!SoundMarker.TryRead(marker, out state, out reason, out markerGame)) return false;
        if (!string.IsNullOrEmpty(gameWadKey) && !string.IsNullOrEmpty(markerGame) && markerGame != gameWadKey) {
            Log("overlay cache stale for skin {0}: the game wad changed", skinId);
            return false;
        }
        if (state == "ok") return Directory.Exists(SoundModDir(skinId));
        // "same" and "untouched" are facts about the skin: the overlay carries the game's
        // own banks and stays correct until the game wad or the mod changes.
        return true;
    }

    static string GameWadPath(int championId)
    {
        string champ = ChampionName(championId);
        if (champ == null) return null;
        string game = FindGameDir();
        if (game == null) return null;
        string p = Path.Combine(game, "DATA", "FINAL", "Champions", champ + ".wad.client");
        return File.Exists(p) ? p : null;
    }

    // A sndfix folder that no longer completes the pair must not be merged: mkoverlay would
    // copy its audio over the game's bank and silence a skin that used to work.
    static void DropSoundMod(int skinId)
    {
        try {
            string dir = SoundModDir(skinId);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        } catch (Exception ex) { Log("soundfix: could not drop {0}: {1}", SoundModName(skinId), ex.Message); }
    }

    // Reads the mod's own wad once, read-only, and keeps the tree: the events bank is half
    // Names of the events banks inside a mod wad, without running wad-extract: the wad's
    // table of contents only stores hashes, so every path the champion could possibly use
    // is hashed and looked up. wad-extract costs ~2.3 s per call here because it loads the
    // 233 MB path table before doing anything at all, and a build called it twice.
    static string FindModEvents(string champWad, ChampionBankIndex index)
    {
        var t = System.Diagnostics.Stopwatch.StartNew();
        RoseCslol.WadArchive wad = RoseCslol.WadArchive.Open(champWad);
        if (wad == null) { Log("mod events: {0} is not a readable wad", Path.GetFileName(champWad)); return null; }
        try {
            int tried = 0;
            foreach (string rel in index.Paths()) {
                if (!rel.EndsWith("_sfx_events.bnk", StringComparison.OrdinalIgnoreCase)) continue;
                tried++;
                if (wad.Contains(RoseCslol.PathHash.Of(rel))) {
                    Log("mod events: {0} carries {1} (checked {2} in {3} ms, toc {4} entries)",
                        Path.GetFileName(champWad), rel, tried, t.ElapsedMilliseconds, wad.Count);
                    return rel;
                }
            }
            Log("mod events: none of {0} candidate name(s) is in {1} ({2} ms)",
                tried, Path.GetFileName(champWad), t.ElapsedMilliseconds);
            return null;
        } finally { wad.Close(); }
    }

    static string MaterialiseModEntry(int skinId, string champWad, string rel)
    {
        string root = Path.Combine(Work, "modscan", skinId.ToString());
        string target = Path.Combine(root, rel.Replace('/', '\\'));
        if (File.Exists(target)) return target;
        var t = System.Diagnostics.Stopwatch.StartNew();
        RoseCslol.WadArchive wad = RoseCslol.WadArchive.Open(champWad);
        long tOpen = t.ElapsedMilliseconds;
        if (wad == null) { Log("mod entry: cannot open {0}", champWad); return null; }
        try {
            byte[] plain; string err;
            if (!wad.TryRead(RoseCslol.PathHash.Of(rel), out plain, out err)) {
                Log("mod entry: read {0} failed: {1}", rel, err);
                return null;
            }
            long tRead = t.ElapsedMilliseconds;
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string tmp = target + ".tmp";
            File.WriteAllBytes(tmp, plain);
            if (File.Exists(target)) File.Delete(target);
            File.Move(tmp, target);
            Log("mod entry: open {0} ms, read {1} ms, write {2} ms", tOpen, tRead - tOpen, t.ElapsedMilliseconds - tRead);
            return target;
        } catch (Exception ex) {
            Log("mod entry: {0} threw {1}", rel, ex.GetType().Name + ": " + ex.Message);
            return null;
        }
        finally { wad.Close(); }
    }

    // Verifies the packed pair by reading the wad we just produced, instead of handing it
    // back to wad-extract: the question is "do these two banks still address each other",
    // and both banks decode in a few milliseconds straight out of the wad.
    static SoundPair VerifyPackedPair(string wadPath, string baseAudioRel,
                                      string eventsAbs, string eventsRelInWad, string source)
    {
        RoseCslol.WadArchive wad = RoseCslol.WadArchive.Open(wadPath);
        if (wad == null) return null;
        try {
            byte[] audio; string err;
            if (!wad.TryRead(RoseCslol.PathHash.Of(baseAudioRel), out audio, out err)) return null;
            byte[] events;
            if (eventsAbs != null && File.Exists(eventsAbs)) events = File.ReadAllBytes(eventsAbs);
            else if (!wad.TryRead(RoseCslol.PathHash.Of(eventsRelInWad), out events, out err)) return null;
            return RoseCslol.SoundPairing.Classify(events, audio, source);
        } catch { return null; }
    }

    // EnsureModScan was removed in 006 T007. It unpacked the mod wad with wad-extract to list
    // entry names, which only worked while the 223 MB hash table was installed; without it the
    // files come out named by hash. FindModEvents covers every mod measured so far.
    static string ModWadForReport(int championId, int skinId)
    {
        string champ = ChampionName(championId);
        if (champ == null) return null;
        string built = Path.Combine(Work, "mods", "rose_" + skinId, "WAD", champ + ".wad.client");
        if (File.Exists(built)) return built;
        string fantome = ResolveFantome(championId, skinId);
        if (fantome == null || !File.Exists(fantome)) return null;
        string root = Path.Combine(Work, "modscan-mod", skinId.ToString());
        string marker = Path.Combine(Work, "modscan-mod", skinId + ".done");
        long length, ticks;
        try {
            var fi = new FileInfo(fantome);
            length = fi.Length;
            ticks = fi.LastWriteTimeUtc.Ticks;
        } catch { return null; }
        string want = length.ToString() + ":" + ticks.ToString();
        string wad = FirstWad(root);
        if (wad != null && File.Exists(marker)) {
            try { if (File.ReadAllText(marker).Trim() == want) return wad; } catch { }
        }
        try {
            Directory.CreateDirectory(Path.Combine(Work, "modscan-mod"));
            if (Directory.Exists(root)) Directory.Delete(root, true);
            string stage = root + ".stage";
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(stage);
            ZipFile.ExtractToDirectory(fantome, stage);
            string wadSrc = Path.Combine(stage, "WAD");
            if (Directory.Exists(wadSrc)) {
                foreach (string f in Directory.GetFiles(wadSrc, "*.wad.client"))
                    File.Copy(f, Path.Combine(root, Path.GetFileName(f)), true);
            }
            Directory.Delete(stage, true);
            wad = FirstWad(root);
            if (wad == null) return null;
            File.WriteAllText(marker, want);
            return wad;
        } catch (Exception ex) {
            Log("soundfix: reading {0}.fantome for a report failed: {1}", skinId, ex.Message);
            return null;
        }
    }

    static string FirstWad(string root)
    {
        try {
            if (!Directory.Exists(root)) return null;
            foreach (string f in Directory.GetFiles(root, "*.wad.client")) return f;
        } catch { }
        return null;
    }

    static string FirstSuffix(string root, string suffix)
    {
        try {
            foreach (string f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) {
                if (!f.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                return f.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/');
            }
        } catch { }
        return null;
    }
    static string SoundModName(int skinId) { return "sndfix_" + skinId; }

    static string SoundModDir(int skinId) { return Path.Combine(Work, "mods", SoundModName(skinId)); }

    static string VoiceModName(int skinId) { return "voicefix_" + skinId; }
    static string VoiceModDir(int skinId) { return Path.Combine(Work, "mods", VoiceModName(skinId)); }

    // Voice lines are addressed by path, so a mod that swaps the model to skin 33 keeps
    // playing skin 0's lines until the "to" paths carry the skin's own audio. The mod says
    // which paths in META/rose_sounds.json; this turns that into a wad holding only the
    // replaced entries, which mkoverlay then merges into the game's locale wad.
    static string ApplyVoiceFix(string modDir, int championId, int skinId, out int copies, out int files)
    {
        copies = 0; files = 0;
        try {
            var list = VoiceFix.ReadLocalizedCopies(modDir);
            copies = list.Count;
            if (copies == 0) return "none";
            if (skinId % 1000 <= 0) return "none";
            string champ = ChampionName(championId);
            string game = FindGameDir();
            if (champ == null || game == null) {
                LogSoundFailureOnce(skinId, "voicefix: cannot read voice lines for skin {0}: the game folder is unknown", skinId % 1000);
                return "failed";
            }
            if (!File.Exists(WadMake)) {
                LogSoundFailureOnce(skinId, "voicefix: wad-make.exe is missing, so skin {0} keeps the base voice lines", skinId % 1000);
                return "failed";
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            string stage = Path.Combine(Work, "voicestage_" + skinId);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            string wadName; int written; long bytes; string error;
            if (!VoiceFix.Stage(game, champ, list, stage, out wadName, out written, out bytes, out error)) {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
                DropVoiceMod(skinId);
                LogSoundFailureOnce(skinId, "voicefix: left skin {0} on the base voice lines: {1}", skinId % 1000, error);
                return "failed";
            }

            string tmpWad = Path.Combine(Work, "voicebuild_" + skinId + "_" + wadName);
            if (File.Exists(tmpWad)) File.Delete(tmpWad);
            int mk = RunTool(WadMake, "\"" + stage + "\" \"" + tmpWad + "\"", stage);
            try { Directory.Delete(stage, true); } catch { }
            if (mk != 0 || !File.Exists(tmpWad)) {
                try { if (File.Exists(tmpWad)) File.Delete(tmpWad); } catch { }
                DropVoiceMod(skinId);
                LogSoundFailureOnce(skinId, "voicefix failed: wad-make exited {0} while packing {1}", mk, wadName);
                return "failed";
            }

            // Re-read the product: a wad whose entries do not name the paths the game asks
            // for would mount fine and change nothing.
            using (var built = WadArchive.Open(tmpWad)) {
                if (built == null) {
                    DropVoiceMod(skinId);
                    try { File.Delete(tmpWad); } catch { }
                    LogSoundFailureOnce(skinId, "voicefix: the packed wad for skin {0} is not readable, dropping it", skinId % 1000);
                    return "failed";
                }
                int seen = 0;
                foreach (var copy in list) {
                    if (built.Contains(PathHash.Of(VoiceFix.Normalise(copy.To)))) seen++;
                }
                if (seen != list.Count) {
                    DropVoiceMod(skinId);
                    try { File.Delete(tmpWad); } catch { }
                    LogSoundFailureOnce(skinId, "voicefix: the packed wad for skin {0} holds {1} of {2} voice entries, dropping it",
                        skinId % 1000, seen, list.Count);
                    return "failed";
                }
            }

            string dir = VoiceModDir(skinId);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            string wadDir = Path.Combine(dir, "WAD");
            Directory.CreateDirectory(wadDir);
            File.Move(tmpWad, Path.Combine(wadDir, wadName));
            Directory.CreateDirectory(Path.Combine(dir, "META"));
            File.WriteAllText(Path.Combine(dir, "META", "info.json"),
                "{\"Author\":\"Rose\",\"Description\":\"voice lines\",\"Name\":\"voicefix\",\"Version\":\"1\"}",
                new UTF8Encoding(false));
            files = written;
            LogSoundOnce(skinId, "voicefix: skin {0} takes {1} voice file(s) from {2} ({3:N0} KB, {4} ms)",
                skinId % 1000, written, wadName, bytes / 1024, clock.ElapsedMilliseconds);
            return "ok";
        } catch (Exception ex) {
            LogSoundFailureOnce(skinId, "voicefix failed: {0}", ex.Message);
            return "failed";
        }
    }

    static void DropVoiceMod(int skinId)
    {
        try {
            string dir = VoiceModDir(skinId);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        } catch { }
    }

    static void WriteOverlayMarker(string marker, string state, string reason, string eventsSha, string audioSha, string gameWad, int voice)
    {
        string json = SoundMarker.Serialize(state, reason, eventsSha, audioSha, gameWad);
        if (voice > 0) {
            int end = json.LastIndexOf('}');
            if (end > 0) json = json.Substring(0, end) + ",\"voice\":" + voice + "}";
        }
        File.WriteAllText(marker, json);
    }

    static int ReadOverlayVoice(string marker)
    {
        try {
            if (!File.Exists(marker)) return 0;
            string json = File.ReadAllText(marker, Encoding.UTF8);
            string key = "\"voice\":";
            int at = json.IndexOf(key, StringComparison.Ordinal);
            if (at < 0) return 0;
            at += key.Length;
            int end = at;
            while (end < json.Length && (char.IsDigit(json[end]))) end++;
            int value;
            return int.TryParse(json.Substring(at, end - at), out value) ? value : 0;
        } catch { return 0; }
    }

    // A cslol mod is a folder with META/info.json plus wads whose file names match wads
    // the game already ships; the champion wad is the one that carries the audio banks.
    static void WriteSoundMod(string champ, int skinId, string wadPath)
    {
        string dir = SoundModDir(skinId);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(Path.Combine(dir, "WAD"));
        Directory.CreateDirectory(Path.Combine(dir, "META"));
        File.WriteAllText(Path.Combine(dir, "META", "info.json"),
            "{\"Name\":\"" + champ + " sound " + skinId + "\",\"Author\":\"Rose\","
            + "\"Description\":\"audio banks for skin " + skinId + "\",\"Version\":\"1\"}",
            new UTF8Encoding(false));
        File.Copy(wadPath, Path.Combine(dir, "WAD", champ + ".wad.client"), true);
    }

    // A pick is pushed repeatedly while the client polls; one sound line per skin is
    // enough to answer "what did it do" without flooding the log.
    // Keyed by skin: a success line must never swallow the line that explains a failure.
    static readonly HashSet<string> _loggedSound = new HashSet<string>();
    static void LogSoundOnce(int skinId, string fmt, params object[] args)
    {
        LogSoundOnce("s" + skinId, fmt, args);
    }
    
    // A failing build retries on every push; one line per (skin, exit code) is enough
    // to say what broke without flooding the log (FR-012).
    static readonly HashSet<string> _loggedBuildFailure = new HashSet<string>();
    static void LogBuildFailureOnce(int skinId, int rc, string fmt, params object[] args)
    {
        string key = "b" + skinId + "|" + rc;
        lock (_loggedBuildFailure) {
            if (!_loggedBuildFailure.Add(key)) return;
        }
        Log(fmt, args);
    }

    static void LogSoundFailureOnce(int skinId, string fmt, params object[] args)
    {
        LogSoundOnce("f" + skinId, fmt, args);
    }
    
    static void LogSoundOnce(string key, string fmt, params object[] args)
    {
        lock (_loggedSound) {
            if (!_loggedSound.Add(key)) return;
        }
        Log(fmt, args);
    }

    static int PendingSkinAny()
    {
        try {
            if (!File.Exists(PendingPath)) return 0;
            string json = File.ReadAllText(PendingPath, Encoding.UTF8);
            if (IndexOfInt(json, "\"version\":") != 2) return 0;
            int s = IndexOfInt(json, "\"skin\":");
            return s > 0 ? s : 0;
        } catch { return 0; }
    }

    // A notice the player needs is worth one line per cause, not one per push: the client re-pushes
    // the same pick every couple of seconds.
    static readonly HashSet<string> _loggedReady = new HashSet<string>();
    static void LogReadyOnce(string key, string line)
    {
        lock (LogLock) { if (!_loggedReady.Add(key)) return; }
        Log("{0}", line);
    }

    // One overlay is up to 200 MB and a champion bank cache is the same order, so an
    // unbounded cache fills the disk over a season. Keep what the current picks need plus
    // the newest few per champion, drop the rest, and say how much came back.
    static long DirSize(string dir)
    {        long total = 0;
        try {
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) {
                try { total += new FileInfo(f).Length; } catch { }
            }
        } catch { }
        return total;
    }

    static void DropDir(ref long freed, ref int count, string dir)
    {
        try {
            freed += DirSize(dir);
            Directory.Delete(dir, true);
            count++;
        } catch (Exception ex) { Log("cache prune: could not delete {0} ({1})", dir, ex.Message); }
    }

    // An overlay built for a skin that carries its own voice lines also holds a full copy of
    // the champion's locale wads (ChampName.zh_CN.wad.client and friends), which is 100-200 MB
    // on top of the champion archive. Those cannot share the normal budget: only the newest one
    // stays and the rest are rebuilt when that skin is picked again.
    static bool HasVoice(string dir)
    {
        try {
            string champions = Path.Combine(dir, "DATA", "FINAL", "Champions");
            if (!Directory.Exists(champions)) return false;
            foreach (string file in Directory.GetFiles(champions, "*.wad.client")) {
                if (Path.GetFileName(file).Split('.').Length >= 4) return true;
            }
        } catch { }
        return false;
    }

    static void PruneCaches()
    {
        long freed = 0;
        int count = 0;
        var keepSkins = new HashSet<int>();
        try {
            foreach (KeyValuePair<int, int> kv in ReadHistoric()) {
                if (kv.Value > 0) keepSkins.Add(kv.Value);
            }
        } catch { }
        int pending = PendingSkinAny();
        if (pending > 0) keepSkins.Add(pending);
        var keepChamps = new HashSet<int>();
        foreach (int s in keepSkins) keepChamps.Add(s / 1000);
        var keepChampNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (int c in keepChamps) keepChampNames.Add(ChampionName(c).ToLowerInvariant());

        // overlay-cache/<champ>/<skin>[-name-<sig>]. An overlay is reproducible in 20-40 s
        // and takes 135 MB-3.4 GB, so it is not kept: only the pick in use and the one
        // before it stay on disk, and anything else is rebuilt when it is asked for again.
        try {
            var overlays = new List<string>();
            foreach (string champDir in Directory.GetDirectories(OverlayCache)) {
                overlays.AddRange(Directory.GetDirectories(champDir));
            }
            overlays.Sort(delegate (string a, string b) {
                return Directory.GetLastWriteTimeUtc(b).CompareTo(Directory.GetLastWriteTimeUtc(a));
            });
            // Keep the newest overlays until the budget is spent. Counting directories was the
            // wrong unit: sixteen overlays ran to 3.0 GB because a champion archive ranges from
            // 106 MB (Aatrox) to 204 MB (Ahri), and a cache budget that can be met by a single
            // unlucky champion is not a budget. Bytes first, KeepOverlays only as a hard ceiling.
            long spent = 0;
            bool voiceKept = false;
            const long VoiceOverlayBytes = 260L * 1024 * 1024;
            foreach (string dir in overlays) {
                long size = DirSize(dir);
                if (HasVoice(dir)) {
                    if (voiceKept) { DropDir(ref freed, ref count, dir); continue; }
                    voiceKept = true;
                    if (size <= VoiceOverlayBytes) { spent += size; continue; }
                }
                if (spent + size <= OverlayBudgetBytes) { spent += size; continue; }
                DropDir(ref freed, ref count, dir);
            }
        } catch (Exception ex) { Log("cache prune: overlay-cache scan failed ({0})", ex.Message); }

        // work/mods/{rose,sndfix,namemod}_<skin>
        try {
            string mods = Path.Combine(Work, "mods");
            if (Directory.Exists(mods)) {
                var dirs = Directory.GetDirectories(mods);
                Array.Sort(dirs, delegate (string a, string b) {
                    return Directory.GetLastWriteTimeUtc(b).CompareTo(Directory.GetLastWriteTimeUtc(a));
                });
                int kept = 0;
                foreach (string d in dirs) {
                    string name = Path.GetFileName(d);
                    int us = name.LastIndexOf('_');
                    int skin = 0;
                    bool known = us > 0 && int.TryParse(name.Substring(us + 1), out skin) && skin > 0;
                    if (known && keepSkins.Contains(skin)) continue;
                    // A mod folder is a few megabytes, so deleting it buys no space and
                    // costs a full re-extract on the next pick (over a second, measured).
                    // Only folders nobody touched for two days age out.
                    if (Directory.GetLastWriteTimeUtc(d) > DateTime.UtcNow.AddDays(-2)) continue;
                    if (kept++ < 12) continue;
                    DropDir(ref freed, ref count, d);
                }
            }
        } catch (Exception ex) { Log("cache prune: mods scan failed ({0})", ex.Message); }

        // work/game/<champ> and work/sndfix-cache/<champ>
        string[] roots = new string[] { Path.Combine(Work, "game"), Path.Combine(Work, "sndfix-cache") };
        foreach (string root in roots) {
            try {
                if (!Directory.Exists(root)) continue;
                foreach (string champDir in Directory.GetDirectories(root)) {
                    int champ;
                    if (!int.TryParse(Path.GetFileName(champDir), out champ)) continue;
                    if (keepChamps.Contains(champ)) continue;
                    // A champion's unpacked wad is 400-650 MB and only useful while that
                    // champion is being played, so it ages out after a couple of days
                    // instead of piling up until the disk complains.
                    if (Directory.GetLastWriteTimeUtc(champDir) > DateTime.UtcNow.AddDays(-2)) continue;
                    DropDir(ref freed, ref count, champDir);
                }
            } catch (Exception ex) { Log("cache prune: {0} scan failed ({1})", root, ex.Message); }
        }

        // work/entries/<champ>: banks read straight out of the game wad, one file per entry.
        // Cheap to rebuild (a few MB, 1-2 ms each) but nothing bounded them before, so a suite
        // run grew the working set past the budget. Oldest champion first, never the ones the
        // user actually plays.
        try {
            string entries = Path.Combine(Work, "entries");
            if (Directory.Exists(entries)) {
                var dirs = Directory.GetDirectories(entries);
                Array.Sort(dirs, delegate (string a, string b) {
                    return Directory.GetLastWriteTimeUtc(a).CompareTo(Directory.GetLastWriteTimeUtc(b));
                });
                var sized = new List<KeyValuePair<string, long>>();
                long spent = 0;
                foreach (string d in dirs) {
                    long s = DirSize(d);
                    sized.Add(new KeyValuePair<string, long>(d, s));
                    spent += s;
                }
                foreach (KeyValuePair<string, long> kv in sized) {
                    if (spent <= EntryBudgetBytes) break;
                    if (keepChampNames.Contains(Path.GetFileName(kv.Key))) continue;
                    DropDir(ref freed, ref count, kv.Key);
                    spent -= kv.Value;
                }
            }
        } catch (Exception ex) { Log("cache prune: entries scan failed ({0})", ex.Message); }

        // live/ mirrors the overlay that is about to be injected. Every build swaps it, but a
        // build that failed or was cancelled leaves the previous champion's wads behind for
        // good: 248 MB of stale skins, counted against the same budget as the cache.
        try {
            if (Directory.Exists(Live) && Directory.Exists(Overlay)) {
                var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string f in Directory.GetFiles(Overlay, "*.wad.client", SearchOption.AllDirectories)) {
                    keep.Add(f.Substring(Overlay.Length).TrimStart('\\'));
                }
                if (keep.Count > 0) {
                    foreach (string f in Directory.GetFiles(Live, "*.wad.client", SearchOption.AllDirectories)) {
                        if (keep.Contains(f.Substring(Live.Length).TrimStart('\\'))) continue;
                        try {
                            long s = new FileInfo(f).Length;
                            File.Delete(f);
                            freed += s;
                            count++;
                        } catch { }
                    }
                }
            }
        } catch (Exception ex) { Log("cache prune: live scan failed ({0})", ex.Message); }

        // Temporary folders left by an interrupted build (a crash mid-extract) never get
        // cleaned by their own path, so they are swept here once they are clearly stale.
        try {
            if (Directory.Exists(Work)) {
                foreach (string d in Directory.GetDirectories(Work)) {
                    string name = Path.GetFileName(d);
                    bool temp = name.StartsWith("stage_", StringComparison.OrdinalIgnoreCase)
                             || name.StartsWith("sndstage_", StringComparison.OrdinalIgnoreCase)
                             || name.StartsWith("sndbuild_", StringComparison.OrdinalIgnoreCase)
                             || name.StartsWith("strip_", StringComparison.OrdinalIgnoreCase)
                             || name.StartsWith("modscan-mod", StringComparison.OrdinalIgnoreCase)
                             || name.StartsWith("verify_", StringComparison.OrdinalIgnoreCase);
                    if (!temp) continue;
                    if (Directory.GetLastWriteTimeUtc(d) > DateTime.UtcNow.AddHours(-6)) continue;
                    DropDir(ref freed, ref count, d);
                }
            }
        } catch (Exception ex) { Log("cache prune: temp scan failed ({0})", ex.Message); }

        if (count > 0) Log("cache prune: freed {0:N0} MB in {1} folders", freed / (1024 * 1024), count);
        else Log("cache prune: nothing to free");
    }
    // Deliberately removed: deriving the target path from the events folder alone. The
    // folder was only half of the answer - a bank only plays when the events bank next to
    // it asks for the media ids it owns, which ApplySoundFix now measures (spec 004 R1).

    // Skin audio first (its own slot), base audio as the audible fallback. The chosen
    // bank is reported with the real path it was found at, so the caller can keep it
    // there as well.
    static string ResolveAudioSource(ChampionBankIndex index, string low, int num, out string source)
    {
        string slot = "_skin" + num.ToString("D2") + "_sfx_audio.bnk";
        string hit = index.FindBySuffix(slot);
        if (hit != null) {
            source = "skin";
            return hit;
        }
        string baseName = low + "_base_sfx_audio.bnk";
        string baseHit = index.FindExactName(baseName);
        if (baseHit != null) {
            source = "base";
            return baseHit;
        }
        source = "none";
        return null;
    }

    // ---- injection ----------------------------------------------------------

    // True while runoverlay reports a live game. Killing that process (which is what
    // starting another overlay does) removes the CreateFile hook from the running
    // game, so a pick made after the loading screen has no skin at all.
    static bool _gameLive;

    // The last skin the player picked in the carousel for this champion; the client
    // keeps reporting "base skin" afterwards, so this must outrank the library scan.
    static int _userChamp;
    static int _userSkin;

    static void NoteGameState(string line)
    {
        if (line.IndexOf("Found League", StringComparison.Ordinal) >= 0) _gameLive = true;
        else if (line.IndexOf("Exit in process", StringComparison.Ordinal) >= 0) _gameLive = false;
    }

    static void KillStrays()
    {
        foreach (var p in Process.GetProcessesByName("mod-tools")) {
            try { p.Kill(); Log("killed stray mod-tools pid={0}", p.Id); } catch { }
        }
        // A previous runoverlay keeps its CreateFile hook installed: leaving it alive
        // is the second reason a new pick still rendered the old skin (spec R10).
        foreach (var p in Process.GetProcessesByName("runoverlay")) {
            try { p.Kill(); Log("killed stray runoverlay pid={0}", p.Id); } catch { }
        }
    }

    // Point the live overlay at one cached overlay. Files are hard-linked so a swap is
    // instant even for a 200 MB champion wad, and each file is replaced individually:
    // deleting the whole tree would make the running game's next open fail.
    static bool PopulateLive(string src)
    {
        try {
            Directory.CreateDirectory(Live);
            var files = Directory.GetFiles(src, "*", SearchOption.AllDirectories);
            // The live folder is only ever added to, so after a patch the previous patch's
            // wads keep shadowing the game: wrong textures, wrong (or missing) sound, and
            // nothing in the log says why. The fingerprint is taken over the *game's* own
            // champion wads (names, sizes, timestamps - no file contents), so it changes
            // when the game is patched and not when the player switches champion.
            string game = FindGameDir();
            var gameWads = new List<string>();
            if (game != null) {
                try {
                    string chDir = Path.Combine(game, "DATA", "FINAL", "Champions");
                    if (Directory.Exists(chDir)) gameWads.AddRange(Directory.GetFiles(chDir, "*.wad.client"));
                } catch { }
            }
            string fpPath = Path.Combine(Live, ".fingerprint");
            string fp = gameWads.Count > 0 ? LiveFingerprint.Compute(gameWads) : "";
            if (fp.Length > 0) {
                string prev = LiveFingerprint.Read(fpPath);
                if (prev != null && prev.Length > 0 && prev != fp) {
                    Log("live reset: game data changed (fingerprint mismatch)");
                    try {
                        // The live tree mirrors DATA\FINAL\... so this has to recurse: a
                        // top-level scan finds nothing and the stale wads keep winning.
                        foreach (string old in Directory.GetFiles(Live, "*.wad.client", SearchOption.AllDirectories)) {
                            try { File.Delete(old); } catch (Exception ex) { Log("live reset: {0} busy ({1})", Path.GetFileName(old), ex.Message); }
                        }
                    } catch { }
                }
            }
            // Only the overlay being injected belongs here. Anything left over from an
            // earlier pick keeps shadowing the game - one 100-200 MB champion wad per
            // skin that was ever played - so stale files are removed before the swap.
            try {
                var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string f in files) keep.Add(Path.Combine(Live, f.Substring(src.Length).TrimStart('\\')));
                foreach (string old in Directory.GetFiles(Live, "*", SearchOption.AllDirectories)) {
                    string leaf = Path.GetFileName(old);
                    if (leaf == ".ok" || leaf == ".fingerprint") continue;
                    if (keep.Contains(old)) continue;
                    try { File.Delete(old); } catch (Exception ex) { Log("live swap: {0} busy ({1})", leaf, ex.Message); }
                }
            } catch (Exception ex) { Log("live swap: stale scan failed ({0})", ex.Message); }

            foreach (string f in files) {
                string rel = f.Substring(src.Length).TrimStart('\\');
                string dst = Path.Combine(Live, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst)) {
                    try { File.Delete(dst); } catch (Exception ex) { Log("live swap: {0} busy ({1})", rel, ex.Message); continue; }
                }
                string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                if (RunTool(cmd, "/c mklink /H \"" + dst + "\" \"" + f + "\"", Live, 30) != 0) {
                    try { File.Copy(f, dst, true); } catch (Exception ex2) { Log("live swap failed: {0} ({1})", rel, ex2.Message); return false; }
                }
            }
            if (fp.Length > 0) LiveFingerprint.Write(fpPath, fp);
            return true;
        } catch (Exception ex) { Log("live populate failed: {0}", ex.Message); return false; }
    }

    static long StartInjector(string overlay)
    {
        string game = FindGameDir();
        if (game == null) { Log("game dir not found"); return 0; }        string cfg = Path.Combine(ToolsDir, "overlay.config");
        if (!File.Exists(cfg)) File.WriteAllText(cfg, "{}");
        if (_gameLive) {
            // Killing the running runoverlay would drop the hook the game is reading through,
            // so an in-match pick is served by swapping the live overlay instead.
            Log("injector not restarted: the game is already hooked");
            return 0;
        }
        KillStrays();
        // runoverlay only hooks a game that is not running yet: started after the match,
        // it prints "Waiting for league match to start" and exits 0 at once, which used to
        // be logged as a successful injection. Remember that miss and refuse to spin on it -
        // but only while the game really is up, otherwise there is nothing to wait for and
        // the next attempt should simply run.
        double sinceMiss = (DateTime.UtcNow - _earlyExitAt).TotalSeconds;
        if (sinceMiss < 30 && IsGameRunning()) {
            Log("injector: not restarting, runoverlay exited early {0:N0}s ago (the game had already started)", sinceMiss);
            return 0;
        }
        var psi = new ProcessStartInfo(ModTools, string.Format("runoverlay \"{0}\" \"{1}\" --game:\"{2}\" --opts:configless", overlay, cfg, game));
        psi.WorkingDirectory = ToolsDir;
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;   // runoverlay exits on stdin EOF: keep it open
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        var p = new Process();
        p.StartInfo = psi;
        p.OutputDataReceived += delegate (object s, DataReceivedEventArgs e) {
            if (e.Data == null) return;
            Log("mt| " + e.Data);
            NoteGameState(e.Data);
        };
        p.ErrorDataReceived += delegate (object s, DataReceivedEventArgs e) { if (e.Data != null) Log("mt! " + e.Data); };
        p.Start();
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        Log("injector pid={0} overlay={1}", p.Id, overlay);
        var watch = new Thread(delegate () {
            try {
                if (p.WaitForExit(4000) && !_gameLive) {
                    _earlyExitAt = DateTime.UtcNow;
                    Log("injector exited early (code {0}): the game was already running, nothing was hooked", p.ExitCode);
                }
            } catch { }
        });
        watch.IsBackground = true; watch.Start();
        return p.Id;
    }

    static DateTime _earlyExitAt = DateTime.MinValue;

    static bool IsGameRunning()
    {
        try { return Process.GetProcessesByName("League of Legends").Length > 0; } catch { return false; }
    }

    static int NewestLocalSkin(int championId)
    {
        try {
            string dir = Path.Combine(RoseDir, "skins", championId.ToString());
            if (!Directory.Exists(dir)) return 0;
            var dirs = Directory.GetDirectories(dir);
            Array.Sort(dirs, delegate (string a, string b) { return Directory.GetLastWriteTimeUtc(b).CompareTo(Directory.GetLastWriteTimeUtc(a)); });
            foreach (string d in dirs) {
                int n; if (!int.TryParse(Path.GetFileName(d), out n)) continue;
                if (File.Exists(Path.Combine(d, n + ".fantome"))) return n;
            }
        } catch { }
        return 0;
    }

    // ---- wad CLI helpers ----------------------------------------------------

    /// <summary>
    /// --wad-info / --wad-read 的参数解析：既接受绝对 wad 路径，也接受
    /// "Aatrox" 这种英雄名（拼到游戏 DATA/FINAL/Champions 下），
    /// 还接受 "Aatrox.zh_CN" 这种语言 wad 简写。
    /// </summary>
    static string ResolveWadArg(string arg)
    {
        if (string.IsNullOrEmpty(arg)) return null;
        if (File.Exists(arg)) return Path.GetFullPath(arg);

        string game = FindGameDir();
        if (string.IsNullOrEmpty(game)) return null;

        string name = arg.Trim();
        if (!name.EndsWith(".wad.client", StringComparison.OrdinalIgnoreCase)) name += ".wad.client";
        string cand = Path.Combine(game, "DATA", "FINAL", "Champions", name);
        if (File.Exists(cand)) return cand;
        // Localised archives live beside the champion ones, not under them: the skin name work
        // needs Global.zh_CN.wad.client, and it is DATA/FINAL/Localized/Global.zh_CN.wad.client.
        string loc = Path.Combine(game, "DATA", "FINAL", "Localized", name);
        if (File.Exists(loc)) return loc;
        return cand;
    }

    // Reads one entry by relative path. The hash is computed rather than looked up, so this
    // works without the hash table the install no longer carries.
    static bool ReadEntry(RoseCslol.WadArchive w, string rel, out byte[] plain, out string error)
    {
        plain = null;
        error = null;
        ulong h = RoseCslol.PathHash.Of(rel);
        RoseCslol.WadEntry e;
        if (!w.TryGetEntry(h, out e)) { error = "entry not found"; return false; }
        return w.TryRead(e, out plain, out error);
    }

        // FR-019: a failure the player can see has to name the subsystem and an action. The log line
        // already names the subsystem; this turns it into the sentence a person can act on. Keyed by
        // the prefixes the build actually writes, so a new failure shows up as null instead of a lie.
        static string NextStepFor(string failure)
        {
            if (failure == null) return null;
            if (failure.IndexOf("overlay merge failed", StringComparison.OrdinalIgnoreCase) >= 0)
                return "check that config.ini leaguepath points at the League install, then try the skin again";
            if (failure.IndexOf("mkoverlay failed", StringComparison.OrdinalIgnoreCase) >= 0)
                return "check that the game is not mid-patch and that the cache drive has room, then try again";
            if (failure.IndexOf("soundfix:", StringComparison.OrdinalIgnoreCase) >= 0)
                return "check that the skin package is complete (META/rose_sounds.json next to WAD), then try again";
            if (failure.IndexOf("suspend:", StringComparison.OrdinalIgnoreCase) >= 0)
                return "run Rose as administrator so it can pause the game, then try again";
            if (failure.IndexOf("not enough space", StringComparison.OrdinalIgnoreCase) >= 0)
                return "free space on the cache drive, then try again";
            return "run RoseCslol.exe --status again after the next build, and report the line above if it repeats";
        }

    static string JsonEsc(string s)
    {
        if (s == null) return "";
        var sb = new StringBuilder(s.Length + 8);
        foreach (char ch in s)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4"));
                    else sb.Append(ch);
                    break;
            }
        }
        return sb.ToString();
    }

    // ---- entry --------------------------------------------------------------

    static int Main(string[] args)
    {
        bool test = args.Length > 0 && args[0] == "--test";
        bool warm = args.Length > 0 && args[0] == "--warm";
        Log("start tools={0} args={1}", ToolsDir, string.Join(" ", args));
        RoseCslol.GameSuspend.AttachLogger(delegate(string line) { Log("{0}", line); });
        try {
            var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            var pr = new System.Security.Principal.WindowsPrincipal(id);
            bool adm = pr.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            Log("elevated={0} user={1}", adm, id.Name);
            if (!adm) Log("WARNING: not elevated - runoverlay cannot inject into the elevated game; Rose must launch this");
        } catch (Exception ex) { Log("elevation check failed: {0}", ex.Message); }

        bool readOnly = args.Length > 0 && (args[0] == "--wad-info" || args[0] == "--wad-dump" || args[0] == "--wad-read" || args[0] == "--pair-check" || args[0] == "--pair-check-wad" || args[0] == "--sound-report" || args[0] == "--game-dir" || args[0] == "--status" || args[0] == "--footprint" || args[0] == "--probe");
        if (!readOnly) EnsureCacheOnRoomiestDrive();

        if (args.Length > 0 && args[0] == "--sleep-worker") {
            // A stand-in "game" for probe-suspend.ps1: it writes a heartbeat file, so the probe
            // can prove the process really stopped and really came back (contracts/suspend.md C6).
            int lifeMs = args.Length > 1 ? int.Parse(args[1]) : 60000;
            string beatPath = args.Length > 2 ? args[2] : Path.Combine(Path.GetTempPath(), "rose-beat-" + Process.GetCurrentProcess().Id + ".txt");
            int until = Environment.TickCount + lifeMs;
            while (Environment.TickCount < until) {
                try { File.AppendAllText(beatPath, DateTime.UtcNow.Ticks + "\n"); } catch { }
                Thread.Sleep(100);
            }
            return 0;
        }

        if (args.Length > 0 && args[0] == "--suspend-selftest") {
            // The pause path run against a stand-in process rather than the game. hold > 0 means
            // release after that many ms; hold <= 0 means leave it to the deadline timer.
            int pid = args.Length > 1 ? int.Parse(args[1]) : 0;
            int deadline = args.Length > 2 ? int.Parse(args[2]) : 15000;
            int hold = args.Length > 3 ? int.Parse(args[3]) : 400;
            string why;
            RoseCslol.SuspendWindow w = RoseCslol.GameSuspend.AcquirePid(pid, deadline, out why);
            Console.Out.WriteLine(w == null ? "paused=0 reason=" + why : "paused=1 pid=" + w.Pid);
            Console.Out.Flush();
            if (w != null) {
                if (hold > 0) Thread.Sleep(hold);
                string err;
                RoseCslol.GameSuspend.Release(w, out err);
            }
            return w == null ? 3 : 0;
        }

        if (args.Length > 0 && args[0] == "--elevated") {
            bool adm = false;
            try {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                var pr = new System.Security.Principal.WindowsPrincipal(id);
                adm = pr.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            } catch { }
            Console.Out.WriteLine(adm ? "elevated=1" : "elevated=0");
            Console.Out.Flush();
            return 0;
        }

        if (args.Length > 0 && args[0] == "--prune") {
            Directory.CreateDirectory(Work);
            Directory.CreateDirectory(OverlayCache);
            PruneCaches();
            return 0;
        }
        
        if (args.Length > 0 && args[0] == "--wad-info") {
            // --wad-info <wad 路径 或 英雄名>
            if (args.Length < 2) { Console.Out.WriteLine("usage: --wad-info <wad|champion>"); return 3; }
            string p = ResolveWadArg(args[1]);
            if (p == null || !File.Exists(p)) { Console.Out.WriteLine("{\"error\":\"wad not found\"}"); return 3; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var w = RoseCslol.WadArchive.Open(p);
            sw.Stop();
            if (w == null) { Console.Out.WriteLine("{\"error\":\"cannot parse wad\"}"); return 3; }
            Console.Out.WriteLine("{\"file\":\"" + JsonEsc(Path.GetFileName(p)) + "\""
                + ",\"size\":" + w.FileSize
                + ",\"entries\":" + w.Count
                + ",\"tocStart\":" + w.TocStart
                + ",\"tocEnd\":" + w.TocEnd
                + ",\"openMs\":" + sw.Elapsed.TotalMilliseconds.ToString("F2")
                + ",\"zstd\":\"" + (RoseCslol.Zstd.Available ? "ok" : RoseCslol.Zstd.UnavailableReason) + "\"}");
            w.Close();
            return 0;
        }

        if (args.Length > 0 && args[0] == "--wad-read") {
            // --wad-read <wad 路径 或 英雄名> <相对路径>
            if (args.Length < 3) { Console.Out.WriteLine("usage: --wad-read <wad|champion> <relative path>"); return 3; }
            string p = ResolveWadArg(args[1]);
            if (p == null || !File.Exists(p)) { Console.Out.WriteLine("{\"error\":\"wad not found\"}"); return 3; }
            string rel = args[2].Replace('\\', '/').TrimStart('/');
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var w = RoseCslol.WadArchive.Open(p);
            if (w == null) { Console.Out.WriteLine("{\"error\":\"cannot parse wad\"}"); return 3; }

            // 先自己算 hash：XXH64 对已知路径立刻给出结果，不需要那份 233 MB 的
            // 路径表，也能拿到表里没有的条目（所有加载画面 _le 边框贴图就不在表里）。
            // 算出来的 hash 不在 TOC 里时才回退查表——Wwise 音频资源的真实路径大小写
            // 与全小写不一致，那种情况只有表能给出正确 hash。
            ulong h = RoseCslol.PathHash.Of(rel);
            string how = "computed";
            RoseCslol.WadEntry ent;
            bool have = w.TryGetEntry(h, out ent);
            if (!have)
            {
                how = "table";
                var idx = Hashes;
                if (idx != null) {
                    have = idx.TryGet(rel, out h);
                    if (!have) have = idx.TryScanAll(rel, out h);
                    if (have) have = w.TryGetEntry(h, out ent);
                }
            }
            if (!have) {
                Console.Out.WriteLine("{\"error\":\"entry not found\",\"path\":\"" + JsonEsc(rel)
                    + "\",\"hash\":\"" + h.ToString("x16") + "\"}");
                w.Close();
                return 3;
            }

            byte[] plain; string err;
            bool ok = w.TryRead(ent, out plain, out err);
            sw.Stop();
            string sha = "";
            if (ok) {
                using (var sha256 = System.Security.Cryptography.SHA256.Create())
                    sha = BitConverter.ToString(sha256.ComputeHash(plain)).Replace("-", "").ToLowerInvariant();
            }
            Console.Out.WriteLine("{\"path\":\"" + JsonEsc(rel) + "\""
                + ",\"ok\":" + (ok ? "true" : "false")
                + ",\"via\":\"" + how + "\""
                + ",\"bytes\":" + (ok ? plain.Length : 0)
                + ",\"stored\":" + ent.StoredSize
                + ",\"raw\":" + ent.RawSize
                + ",\"decodeMs\":" + sw.Elapsed.TotalMilliseconds.ToString("F2")
                + ",\"sha256\":\"" + sha + "\""
                + (ok ? "" : ",\"error\":\"" + JsonEsc(err) + "\"")
                + (ok && plain.Length >= 4 ? ",\"head\":\"" + BitConverter.ToString(plain, 0, 4).Replace("-", "").ToLowerInvariant() + "\"" : "")
                + "}");
            w.Close();
            return ok ? 0 : 4;
        }

        if (args.Length > 0 && args[0] == "--probe") {
            var prof = Profile();
            // UTF-8 regardless of the console code page: the game path is Chinese on
            // the Tencent client, and the caller parses these lines as UTF-8.
            var utf8 = new UTF8Encoding(false);
            using (var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8)) {
                stdout.AutoFlush = true;
                foreach (string line in prof.Lines()) stdout.WriteLine(line);
            }
            LogProfile();
            return prof.Complete ? 0 : 3;
        }

        if (args.Length > 0 && args[0] == "--test-sound") {
            // Sound-only probe: no overlay, no injection, so a broken audio path can be
            // diagnosed without waiting for a game.
            int c = 0, s = 0;
            if (args.Length >= 3) { int.TryParse(args[1], out c); int.TryParse(args[2], out s); }
            Log("test-sound champ={0} skin={1}", c, s);
            if (c <= 0 || s <= 0) { Console.Out.WriteLine("{\"error\":\"usage: --test-sound <champ> <skin>\"}"); return 3; }
            string champ = ChampionName(c);
            if (champ == null) { Console.Out.WriteLine("{\"error\":\"unknown champion\"}"); return 3; }
            var index = EnsureChampionBanks(champ);
            if (index == null) { Console.Out.WriteLine("{\"error\":\"no champion banks\"}"); return 3; }
            int num = s % 1000;
            string source;
            string rel = ResolveAudioSource(index, champ.ToLowerInvariant(), num, out source);
            // What the built overlay carries wins over what the game offers: when the pair
            // was cancelled the skin plays the game's own sound, and promising audio here
            // is what made a silent skin look fine to every probe.
            string pairState = "unknown", pairReason = "", markerGame = "";
            try {
                string mk = Path.Combine(CacheDir(c, s, ""), ".ok");
                if (File.Exists(mk) && SoundMarker.TryRead(mk, out pairState, out pairReason, out markerGame)) {
                    if (pairState == "untouched") { source = "none"; rel = null; }
                    else if (pairState == "same") { source = "base"; }
                } else { pairState = "unknown"; pairReason = ""; }
            } catch { }
            var utf8 = new UTF8Encoding(false);
            using (var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8)) {
                stdout.AutoFlush = true;
                stdout.WriteLine("{\"champion\":" + c + ",\"champ\":\"" + champ + "\",\"skin\":" + s
                    + ",\"audioSource\":\"" + source + "\""
                    + ",\"pairState\":\"" + pairState + "\",\"pairReason\":\"" + pairReason + "\""
                    + ",\"audioSrcRelPath\":\"" + (rel ?? "") + "\""
                    + ",\"target\":\"" + (source == "none" ? "" :
                        (Path.GetDirectoryName(rel) ?? "").Replace('\\', '/') + "/" + champ.ToLowerInvariant() + "_base_sfx_audio.bnk") + "\"}");
            }
            return source == "none" ? 2 : 0;
        }

        if (args.Length > 0 && args[0] == "--sound-report") {
            // Read-only answer to "would this skin make a sound, and why not?": the same
            // decision a real build makes, without touching the overlay, the mods, the live
            // folder or any marker (contract C1).
            int c = 0, s = 0;
            if (args.Length >= 3) { int.TryParse(args[1], out c); int.TryParse(args[2], out s); }
            Log("sound-report champ={0} skin={1}", c, s);
            var utf8 = new UTF8Encoding(false);
            if (c <= 0 || s <= 0) {
                using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8)) {
                    bad.WriteLine("{\"error\":\"usage: --sound-report <champ> <skin>\"}");
                }
                return 2;
            }
            string champR = ChampionName(c);
            var indexR = champR == null ? null : EnsureChampionBanks(champR);
            if (champR == null || indexR == null) {
                using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8)) {
                    bad.WriteLine("{\"error\":\"no game banks\",\"champion\":" + c + "}");
                }
                return 2;
            }
            string modWad = ModWadForReport(c, s);
            var rp = new SoundPair();
            EvaluatePair(champR, c, s, modWad, indexR, rp);
            string mstate = "unknown", mreason = "", mgame = "";
            try {
                string mk = Path.Combine(CacheDir(c, s, ""), ".ok");
                if (!(File.Exists(mk) && SoundMarker.TryRead(mk, out mstate, out mreason, out mgame))) {
                    mstate = "unknown"; mreason = ""; mgame = "";
                }
            } catch { }
            using (var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8)) {
                stdout.AutoFlush = true;
                stdout.WriteLine("{\"champion\":" + c + ",\"champ\":\"" + champR + "\",\"skin\":" + s
                    + ",\"state\":\"" + rp.State + "\",\"reason\":\"" + rp.Reason + "\""
                    + ",\"source\":\"" + (rp.Source ?? "") + "\""
                    + ",\"eventsRel\":\"" + (rp.EventsRel ?? "") + "\""
                    + ",\"audioRel\":\"" + (rp.AudioRel ?? "") + "\""
                    + ",\"audioSrcRel\":\"" + (rp.AudioSrcRel ?? "") + "\""
                    + ",\"audioSha\":\"" + (rp.AudioSha ?? "") + "\""
                    + ",\"eventsSha\":\"" + (rp.EventsSha ?? "") + "\""
                    + ",\"refsHit\":" + rp.RefsHit + ",\"mediaTotal\":" + rp.MediaTotal
                    + ",\"modPresent\":" + (modWad != null ? "true" : "false")
                    + ",\"gameWad\":\"" + SoundMarker.GameWadKey(GameWadPath(c)) + "\""
                    + ",\"markerState\":\"" + mstate + "\",\"markerReason\":\"" + mreason + "\""
                    + ",\"markerGame\":\"" + (mgame ?? "") + "\"}");
            }
            // 0 = this skin will play the audio it should, 4 = nothing was written and the
            // game's own sound stays, 2 = the question could not be answered.
            return rp.State == "ok" || rp.State == "same" ? 0 : 4;
        }

        if (args.Length > 0 && args[0] == "--pair-check") {
            // Answers one question about two files already on disk: can the events bank
            // address the audio bank? Probes use it to judge a built overlay instead of
            // trusting that a copy happened; nothing is written.
            var utf8 = new UTF8Encoding(false);
            if (args.Length < 3) {
                using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8))
                    bad.WriteLine("{\"error\":\"usage: --pair-check <events.bnk> <audio.bnk>\"}");
                return 2;
            }
            Log("pair-check events={0} audio={1}", args[1], args[2]);
            var pc = SoundPairing.ClassifyFiles(args[1], args[2], "manual");
            using (var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8)) {
                stdout.AutoFlush = true;
                stdout.WriteLine("{\"state\":\"" + pc.State + "\",\"reason\":\"" + pc.Reason + "\""
                    + ",\"refsHit\":" + pc.RefsHit + ",\"mediaTotal\":" + pc.MediaTotal
                    + ",\"eventsSha\":\"" + (pc.EventsSha ?? "") + "\""
                    + ",\"audioSha\":\"" + (pc.AudioSha ?? "") + "\"}");
            }
            return pc.State == "ok" ? 0 : 4;
        }

        if (args.Length > 0 && args[0] == "--wad-dump") {
            // --wad-dump <wad|champion> <relative path> <out file>
            // The reading side had no way to hand a whole entry to something else; the stringtable
            // work needs the raw bytes of a 15 MB entry, not a hex preview.
            var utf8d = new UTF8Encoding(false);
            if (args.Length < 4) {
                using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8d))
                    bad.WriteLine("{\"error\":\"usage: --wad-dump <wad|champion> <relative path> <out file>\"}");
                return 2;
            }
            string dwPath = ResolveWadArg(args[1]);
            string dRel = args[2].Replace('\\', '/').TrimStart('/');
            if (dwPath == null || !File.Exists(dwPath)) {
                using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8d))
                    bad.WriteLine("{\"error\":\"wad not found\"}");
                return 2;
            }
            var dw = RoseCslol.WadArchive.Open(dwPath);
            if (dw == null) {
                using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8d))
                    bad.WriteLine("{\"error\":\"cannot parse wad\"}");
                return 2;
            }
            try {
                byte[] db; string de;
                if (!ReadEntry(dw, dRel, out db, out de)) {
                    using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8d))
                        bad.WriteLine("{\"error\":\"" + JsonEsc(de ?? "missing entry") + "\"}");
                    return 3;
                }
                File.WriteAllBytes(args[3], db);
                using (var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8d)) {
                    stdout.AutoFlush = true;
                    stdout.WriteLine("{\"ok\":true,\"path\":\"" + JsonEsc(dRel) + "\",\"bytes\":" + db.Length
                        + ",\"out\":\"" + JsonEsc(args[3]) + "\",\"sha256\":\"" + RoseCslol.WwiseBank.Sha256(db) + "\"}");
                }
                return 0;
            } finally { dw.Close(); }
        }

        if (args.Length > 0 && args[0] == "--status") {
            // FR-018 asks for "the state of the pieces and the last failure". The window is a
            // transparent overlay that shows a skin, not a console, so the answer lives here and in
            // the log; a panel that repeats it would be a second place to be wrong.
            var utf8s = new UTF8Encoding(false);
            string lastInject = null, lastFailure = null, lastReady = null, lastSound = null, lastSuspend = null;
            string readError = null;
            try {
                if (File.Exists(LogPath)) {
                    // The running injector holds this file open, and ReadAllLines asks for read-only
                    // sharing, so it throws "in use" exactly when there is something worth reading.
                    var all = new List<string>();
                    using (var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs, Encoding.UTF8)) {
                        string ln;
                        while ((ln = sr.ReadLine()) != null) all.Add(ln);
                    }
                    int from = Math.Max(0, all.Count - 4000);
                    for (int i = from; i < all.Count; i++) {
                        string line = all[i] ?? "";
                        int bar = line.IndexOf(" | ");
                        string body = bar > 0 ? line.Substring(bar + 3) : line;
                        // A failure that has since been built past is history, not state. Without this
                        // the panel kept telling the player to check leaguepath days after a build worked.
                        if (body.StartsWith("overlay ok:")) lastFailure = null;
                        if (body.StartsWith("injected ")) { lastInject = body; lastFailure = null; }
                        else if (body.StartsWith("build failed") || body.StartsWith("overlay merge failed") || body.StartsWith("mkoverlay failed") || body.StartsWith("overlay not produced") || body.StartsWith("overlay build skipped")) lastFailure = body;
                        else if (body.StartsWith("ready:")) lastReady = body;
                        else if (body.StartsWith("suspend: not pausing")) lastSuspend = body;
                        else if (body.StartsWith("soundfix: paired") || body.StartsWith("soundfix: left skin") || body.StartsWith("soundfix: base audio")) lastSound = body;
                    }
                }
            } catch (Exception ex) { readError = ex.GetType().Name + ": " + ex.Message; }
            bool alive = false;
            try { alive = Process.GetProcessesByName("RoseCslol").Length > 0; } catch { }
            string nextStep = NextStepFor(lastFailure);
            string gameDir = FindGameDir();
            using (var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8s)) {
                stdout.AutoFlush = true;
                stdout.WriteLine("{\"injector\":" + (alive ? "\"alive\"" : "\"not running\"")
                    + ",\"game\":\"" + JsonEsc(gameDir ?? "") + "\""
                    + ",\"suspend\":" + (RoseCslol.GameSuspend.Available ? "\"available\"" : "\"unavailable\"")
                    + ",\"suspendReason\":\"" + JsonEsc(RoseCslol.GameSuspend.UnavailableReason ?? "") + "\""
                    + ",\"lastInjection\":" + (lastInject == null ? "null" : "\"" + JsonEsc(lastInject) + "\"")
                    + ",\"lastBuildFailure\":" + (lastFailure == null ? "null" : "\"" + JsonEsc(lastFailure) + "\"")
                    + ",\"nextStep\":" + (nextStep == null ? "null" : "\"" + JsonEsc(nextStep) + "\"")
                    + ",\"lastSound\":" + (lastSound == null ? "null" : "\"" + JsonEsc(lastSound) + "\"")
                    + ",\"lastReady\":" + (lastReady == null ? "null" : "\"" + JsonEsc(lastReady) + "\"")
                    + ",\"lastSuspend\":" + (lastSuspend == null ? "null" : "\"" + JsonEsc(lastSuspend) + "\"") + ",\"logPath\":\"" + JsonEsc(LogPath) + "\",\"readError\":" + (readError == null ? "null" : "\"" + JsonEsc(readError) + "\"")
                    + "}");
            }
            return 0;
        }

        if (args.Length > 0 && args[0] == "--game-dir") {
            // Probes used to guess the game root by reading config.ini themselves, and PowerShell's
            // default decoder turns the league path into mojibake, so every path test failed for a
            // reason that had nothing to do with the code under test. The C# side already reads that
            // file correctly; let it answer.
            var utf8g = new UTF8Encoding(false);
            string gdir = FindGameDir();
            using (var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8g)) {
                stdout.AutoFlush = true;
                stdout.WriteLine("{\"game\":\"" + JsonEsc(gdir ?? "") + "\",\"exists\":" + ((gdir != null && Directory.Exists(gdir)) ? "true" : "false") + "}");
            }
            return (gdir != null && Directory.Exists(gdir)) ? 0 : 3;
        }

        if (args.Length > 0 && args[0] == "--footprint") {
            // The probes re-derived all of this in PowerShell, and one of them reported 0 MB because
            // Get-ChildItem skips the junction that now holds overlay-cache. Counting here uses the
            // same DirSize the pruner uses, so the number the probe checks is the number that governs.
            var utf8f = new UTF8Encoding(false);
            string installRoot = null;
            try { installRoot = Path.GetDirectoryName(Path.GetDirectoryName(ToolsDir)); } catch { }
            long installBytes = string.IsNullOrEmpty(installRoot) ? 0 : DirSize(installRoot);
            string sfxIdx = Path.Combine(ToolsDir, "hashes.sfx.idx");
            string oldTbl = Path.Combine(ToolsDir, "hashes.game.txt");
            long indexBytes = 0;
            string indexName = "";
            try {
                if (File.Exists(sfxIdx)) { indexBytes = new FileInfo(sfxIdx).Length; indexName = "hashes.sfx.idx"; }
                else if (File.Exists(oldTbl)) { indexBytes = new FileInfo(oldTbl).Length; indexName = "hashes.game.txt"; }
            } catch { }
            long workBytes = DirSize(Work);
            long liveBytes = DirSize(Live);
            long cacheBytes = DirSize(OverlayCache);
            long rebuildable = workBytes + liveBytes + cacheBytes;
            long skinBytes = DirSize(Path.Combine(RoseDir, "skins"));
            long classicBytes = DirSize(Path.Combine(RoseDir, "classic"));
            using (var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8f)) {
                stdout.AutoFlush = true;
                stdout.WriteLine("{\"install\":" + installBytes
                    + ",\"installPath\":\"" + JsonEsc(installRoot ?? "") + "\""
                    + ",\"index\":" + indexBytes
                    + ",\"indexFile\":\"" + JsonEsc(indexName) + "\""
                    + ",\"work\":" + workBytes
                    + ",\"live\":" + liveBytes
                    + ",\"overlayCache\":" + cacheBytes
                    + ",\"rebuildable\":" + rebuildable
                    + ",\"skins\":" + skinBytes
                    + ",\"classic\":" + classicBytes
                    + ",\"budget\":{\"rebuildable\":" + RebuildableBudgetBytes
                    + ",\"overlay\":" + OverlayBudgetBytes
                    + ",\"install\":" + InstallBudgetBytes + "}}");
            }
            return 0;
        }

        if (args.Length > 0 && args[0] == "--pair-check-wad") {
            // The same question as --pair-check, asked about two entries inside one produced
            // archive. Probes need this because wad-extract names entries by hash when the
            // hash table is absent, and the table no longer ships.
            var utf8w = new UTF8Encoding(false);
            if (args.Length < 4) {
                using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8w))
                    bad.WriteLine("{\"error\":\"usage: --pair-check-wad <wad> <events rel> <audio rel>\"}");
                return 2;
            }
            string pwPath = ResolveWadArg(args[1]);
            if (pwPath == null || !File.Exists(pwPath)) {
                using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8w))
                    bad.WriteLine("{\"error\":\"wad not found\"}");
                return 2;
            }
            var pw = RoseCslol.WadArchive.Open(pwPath);
            if (pw == null) {
                using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8w))
                    bad.WriteLine("{\"error\":\"cannot parse wad\"}");
                return 2;
            }
            try {
                byte[] evb, aub; string ee, ae;
                string evRel = args[2].Replace('\\', '/').TrimStart('/');
                string auRel = args[3].Replace('\\', '/').TrimStart('/');
                bool evOk = ReadEntry(pw, evRel, out evb, out ee);
                bool auOk = ReadEntry(pw, auRel, out aub, out ae);
                if (!evOk || !auOk) {
                    using (var bad = new StreamWriter(Console.OpenStandardOutput(), utf8w)) {
                        bad.AutoFlush = true;
                        bad.WriteLine("{\"error\":\"missing entry\",\"events\":\"" + JsonEsc(evOk ? "" : (ee ?? "missing")) + "\""
                            + ",\"audio\":\"" + JsonEsc(auOk ? "" : (ae ?? "missing")) + "\"}");
                    }
                    return 3;
                }
                var pw2 = SoundPairing.Classify(evb, aub, "manual");
                using (var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8w)) {
                    stdout.AutoFlush = true;
                    stdout.WriteLine("{\"state\":\"" + pw2.State + "\",\"reason\":\"" + pw2.Reason + "\""
                        + ",\"refsHit\":" + pw2.RefsHit + ",\"mediaTotal\":" + pw2.MediaTotal
                        + ",\"eventsBytes\":" + evb.Length + ",\"audioBytes\":" + aub.Length
                        + ",\"eventsSha\":\"" + (pw2.EventsSha ?? "") + "\""
                        + ",\"audioSha\":\"" + (pw2.AudioSha ?? "") + "\"}");
                }
                return pw2.State == "ok" ? 0 : 4;
            } finally { pw.Close(); }
        }

        if (warm && args.Length >= 3) {
            int c, s;
            int.TryParse(args[1], out c); int.TryParse(args[2], out s);
            string ov = BuildOverlay(c, s);
            Log(ov == null ? "warm failed" : "warm ok: " + ov);
            return ov == null ? 2 : 0;
        }

        if (test) {
            int champArg = 0, skinArg = 0;
            if (args.Length >= 3) { int.TryParse(args[1], out champArg); int.TryParse(args[2], out skinArg); }
            var hist = ReadHistoric();
            if (champArg == 0 || skinArg == 0) {
                foreach (var kv in hist) { champArg = kv.Key; skinArg = kv.Value; break; }
            }
            Log("test mode champ={0} skin={1}", champArg, skinArg);
            if (champArg == 0) { Log("no champion to test"); return 1; }
            string ov = BuildOverlay(champArg, skinArg);
            if (ov == null) return 2;
            Log("overlay ok: {0}", ov);
            if (PopulateLive(ov)) Log("live ok: {0}", Live);
            return 0;
        }

        string game = FindGameDir();
        LogProfile();
        Directory.CreateDirectory(Work);
        Directory.CreateDirectory(OverlayCache);

        try {
            foreach (string legacy in Directory.GetDirectories(Work, "modscan_*")) Directory.Delete(legacy, true);
        } catch { }
            try { PruneCaches(); } catch (Exception ex) { Log("cache prune failed: {0}", ex.Message); }
        StartPushServer();
        StartWorker();
        StartPrefetcher();

        // Idle loop: poll LCU when credentials happen to be readable, and re-check
        // whether Rose has since delivered a loading-name request for the skin we
        // already injected (R7: the name usually arrives after the pick).
        string injectedFor = null;
        int beat = 0;
        while (!_stop) {
            Thread.Sleep(1500);
            MaybeUpgradePending();
            string lockfile = FindLockfile();
            int champ = 0;
            if (lockfile != null) champ = ChampionInSelect(lockfile);
            if (++beat % 40 == 0) Log("idle heartbeat: lockfile={0} champ={1}", lockfile ?? "none", champ);
            if (champ <= 0) { injectedFor = null; continue; }
            // Rose writes the pick it is about to inject into pending.json before the
            // overlay is built, while historic.json only catches up when the match ends.
            // Read pending first: on 2026-12-09 the player picked 80001 and the bridge
            // spent the whole match on the previous 80038, because the only skin it ever
            // saw was the client echoing the skin Rose had forced last time.
            int skin = ReadPendingSkin(champ);
            if (skin <= 0 || skin % 1000 == 0) {
                var hist = ReadHistoric();
                if (!hist.TryGetValue(champ, out skin) || skin <= 0) continue;
            }
            string key = champ + "/" + skin;
            if (key == injectedFor) continue;
            Enqueue(champ, skin);       // same dedupe path as the push server (R14)
            injectedFor = key;
        }
        return 0;
    }

    // Rose builds the loading-name mod a few hundred ms after the push. When it lands
    // for the skin currently injected, rebuild (new cache key, thanks to the extras
    // signature) and re-inject so the loading screen shows the skin name.
    static string _lastPendingSig;
    static string _injectedSig;

    // The key carries the extras signature after '@' (see MaybeUpgradePending).
    static string SigOf(string key)
    {
        int i = key.LastIndexOf('@');
        return i >= 0 ? key.Substring(i + 1) : "none";
    }

    static void MaybeUpgradePending()
    {
        string key = LastPushed;
        if (string.IsNullOrEmpty(key)) return;
        string[] parts = key.Split('/');
        int champ, skin;
        if (parts.Length != 2 || !int.TryParse(parts[0], out champ) || !int.TryParse(parts[1], out skin)) return;
        var extras = ReadPendingExtras(champ, skin);
        string sig = ExtrasSig8(extras);
        if (sig.Length == 0 || sig == _lastPendingSig) return;
        // Already injected with this exact signature: rebuilding would kill the
        // runoverlay that is already hooked into the game for no gain.
        if (sig == _injectedSig) { _lastPendingSig = sig; return; }
        Thread.Sleep(300);                      // debounce: let Rose finish writing
        _lastPendingSig = sig;
        Log("loading name arrived: champ={0} skin={1} sig={2} - rebuilding", champ, skin, sig);
        lock (QueueLock) {
            Queue.Clear();
            Queue.Add(new KeyValuePair<string, int[]>(key + "@" + sig, new[] { champ, skin }));
        }
    }
}
