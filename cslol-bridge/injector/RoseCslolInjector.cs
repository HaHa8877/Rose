using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Threading;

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
    static readonly string WadExtract = Path.Combine(ToolsDir, "wad-extract.exe");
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

    // A custom skin often ships its own sfx events bank that points at an audio bank the
    // mod does not contain - the match then runs with every skill silent. The game's own
    // events bank already knows how to play this champion, so the mod is shipped without
    // one and the original keeps working.
    static void StripModEvents(int skinId, string wadPath)
    {
        try {
            string stage = Path.Combine(Work, "strip_" + skinId);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            if (RunTool(WadExtract, string.Format("\"{0}\" \"{1}\"", wadPath, stage), Work, 180) != 0) {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
                return;
            }
            string[] events = Directory.GetFiles(stage, "*_sfx_events.bnk", SearchOption.AllDirectories);
            if (events.Length == 0) {
                Directory.Delete(stage, true);
                return;
            }
            // Remember where the events bank lived before dropping it: the audio bank has to
            // land in that exact folder, and the mod wad no longer carries the evidence.
            try {
                string first = events[0];
                string rel = first.Substring(stage.Length).TrimStart('\\', '/');
                rel = ChampionBankIndex.Normalize(rel);
                int cut = rel.LastIndexOf('/');
                if (cut > 0) File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(wadPath)), "rose-events.txt"), rel.Substring(0, cut));
            } catch { }
            foreach (string f in events) File.Delete(f);
            string tmp = wadPath + ".tmp";
            int rc = RunTool(WadMake, string.Format("\"{0}\" \"{1}\"", stage, tmp), Work, 180);
            Directory.Delete(stage, true);
            if (rc != 0 || !File.Exists(tmp)) {
                if (File.Exists(tmp)) File.Delete(tmp);
                LogSoundOnce(skinId, "soundfix: could not drop the mod's events bank for skin {0}: the match may stay silent", skinId);
                return;
            }
            File.Copy(tmp, wadPath, true);
            File.Delete(tmp);
            LogSoundOnce(skinId, "soundfix: dropped the mod's own sfx events bank for skin {0} ({1} file(s)) so the game's own events play", skinId, events.Length);
        } catch (Exception ex) {
            Log("soundfix: strip events failed for skin {0}: {1}", skinId, ex.Message);
        }
    }

    // Older builds stripped the mod's events bank without remembering where it lived, which
    // leaves the audio bank without a destination and the match silent. The fantome still
    // knows the folder, so it is re-read once and cached beside the mod.
    static void RecoverEventsDir(int skinId, string fantome)
    {
        try {
            string note = Path.Combine(Work, "mods", "rose_" + skinId, "rose-events.txt");
            if (File.Exists(note)) return;
            using (var zip = ZipFile.OpenRead(fantome)) {
                foreach (var e in zip.Entries) {
                    string rel = e.FullName.Replace('\\', '/');
                    int cut = rel.LastIndexOf('/');
                    if (cut <= 0) continue;
                    if (!rel.EndsWith("_sfx_events.bnk", StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(note));
                    File.WriteAllText(note, rel.Substring(0, cut));
                    LogSoundOnce(skinId, "soundfix: recovered the events folder for skin {0} from the fantome ({1})", skinId, rel.Substring(0, cut));
                    return;
                }
            }
        } catch (Exception ex) {
            Log("soundfix: recover events folder failed for skin {0}: {1}", skinId, ex.Message);
        }
    }

    static string BuildBaseOverlay(int championId, int skinId, string fantome)
    {
        string cached = CacheDir(championId, skinId, "");
        string marker = Path.Combine(cached, ".ok");
        // A cache entry built before the sound mod existed would keep the game silent,
        // so the marker records whether audio was part of that build.
        if (CacheMatches(marker, cached, skinId)) {
            // Say why a skin has no audio fix, and pick the fix up if the answer changed.
            try {
                string state = File.ReadAllText(marker).Trim();
                if (state != "snd") {
                    string modDirCached = Path.Combine(Work, "mods", "rose_" + skinId);
                    if (Directory.Exists(modDirCached)) {
                        string got = ApplySoundFix(modDirCached, championId, skinId);
                        if (got == "snd") {
                            // The overlay on disk was built without the audio wad, so it has to
                            // go: dropping the marker is what actually forces the rebuild.
                            File.Delete(marker);
                            Log("overlay cache stale champ={0} skin={1}: audio appeared, rebuilding", championId, skinId);
                        } else {
                            // Record why there is no audio so the next run does not redo this work.
                            File.WriteAllText(marker, string.IsNullOrEmpty(got) ? "nosnd" : got);
                            Log("overlay cache hit champ={0} skin={1}", championId, skinId);
                            return cached;
                        }
                    } else {
                        File.Delete(marker);
                        Log("overlay cache stale champ={0} skin={1}: the skin mod was pruned, rebuilding", championId, skinId);
                    }
                } else { Log("overlay cache hit champ={0} skin={1}", championId, skinId); return cached; }
            } catch { Log("overlay cache hit champ={0} skin={1}", championId, skinId); return cached; }
        }
        lock (BuildLock) {
            if (CacheMatches(marker, cached, skinId)) return cached;
            try {
                string modName = "rose_" + skinId;
                string modDir = Path.Combine(Work, "mods", modName);
                string modMarker = Path.Combine(modDir, ".ok");
                if (!File.Exists(modMarker) || !Directory.Exists(Path.Combine(modDir, "WAD"))) {
                    if (Directory.Exists(modDir)) Directory.Delete(modDir, true);
                    Directory.CreateDirectory(modDir);
                    string stage = Path.Combine(Work, "stage_" + skinId);
                    if (Directory.Exists(stage)) Directory.Delete(stage, true);
                    Log("extracting {0}.fantome", skinId);
                    ZipFile.ExtractToDirectory(fantome, stage);
                    Directory.CreateDirectory(Path.Combine(modDir, "WAD"));
                    foreach (string f in Directory.GetFiles(Path.Combine(stage, "WAD"), "*.wad.client")) {
                        string dst = Path.Combine(modDir, "WAD", Path.GetFileName(f));
                        File.Copy(f, dst, true);
                        StripModEvents(skinId, dst);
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
                RecoverEventsDir(skinId, fantome);
                string soundState = ApplySoundFix(modDir, championId, skinId);

                string game = FindGameDir();
                if (game == null) { Log("game dir not found (check leaguepath in %LOCALAPPDATA%\\Rose\\config.ini)"); return null; }
                if (!File.Exists(ModTools)) { Log("mkoverlay skipped: missing tool {0}", ModTools); return null; }

                if (WantedKey != null && WantedKey != championId + "/" + skinId) {
                    Log("build cancelled for {0}/{1}: a newer pick is waiting", championId, skinId);
                    return null;
                }
                if (Directory.Exists(cached)) Directory.Delete(cached, true);
                Directory.CreateDirectory(Path.GetDirectoryName(cached));
                // The audio banks live in a second mod folder named after the champion
                // wad, because cslol rejects wads whose name is not an existing game wad.
                string modList = modName;
                if (Directory.Exists(SoundModDir(skinId))) modList += "/" + SoundModName(skinId);
                int rc = RunTool(ModTools, string.Format(
                    "mkoverlay mods \"{0}\" --game:\"{1}\" --mods:{2} --noTFT --ignoreConflict",
                    cached, game, modList), Work, 300);
                if (rc != 0 || !Directory.Exists(Path.Combine(cached, "DATA", "FINAL", "Champions"))) {
                    LogBuildFailureOnce(skinId, rc, "mkoverlay failed (exit={0}) for mods {1}: the mt! lines above name the tool error; it needs mods {2} and game {3}",
                        rc, modList, Work, game);
                    return null;
                }
                File.WriteAllText(marker, string.IsNullOrEmpty(soundState) ? "nosnd" : soundState);

                // Rose still reads injection\overlay in a few places; point that path at
                // the freshly built overlay instead of copying 100+ MB every build.
                try {
                    MirrorOverlay(cached, Overlay);

                } catch (Exception ex) { Log("overlay mirror failed: {0}", ex.Message); }

                return cached;
            } catch (Exception ex) { Log("build failed: {0}", ex.Message); return null; }
        }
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
            } catch (Exception ex) { Log("prefetch failed: {0}", ex.Message); }
        });
        th.IsBackground = true;
        th.Start();
    }

    static int _warmedChamp;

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

    // Extracts the champion's game wad once and keeps the *tree* it produces: the game
    // looks a bank up by hashing its lower-case relative path, so flattening the result
    // (dropping assets/sounds/.../skins/skinNN/) makes the bank unreachable no matter
    // what we do with it afterwards. Returns an index of real relative paths.
    static ChampionBankIndex EnsureChampionBanks(string champ)
    {
        string bankCache = Path.Combine(Work, "game", champ.ToLowerInvariant());
        string marker = Path.Combine(bankCache, ".done");
        if (File.Exists(marker)) {
            var cached = ChampionBankIndex.Load(champ, bankCache);
            if (cached != null) return cached;
        }
        lock (BankLock) {
            if (File.Exists(marker)) {
                var cached = ChampionBankIndex.Load(champ, bankCache);
                if (cached != null) return cached;
            }
            if (Directory.Exists(bankCache)) Directory.Delete(bankCache, true);
            string tmp = Path.Combine(Work, "game-tmp", champ);
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);
            string game = FindGameDir();
            string gwad = Path.Combine(game ?? "", "DATA", "FINAL", "Champions", champ + ".wad.client");
            if (!File.Exists(gwad)) { Log("soundfix: no game wad {0}", gwad); return null; }
            if (!File.Exists(WadExtract)) { Log("soundfix skipped: missing tool {0}", WadExtract); return null; }
            Log("soundfix: extracting {0}", Path.GetFileName(gwad));
            if (RunTool(WadExtract, "\"" + gwad + "\" \"" + tmp + "\"", ToolsDir) != 0) return null;

            // Move the extraction as-is: same relative layout the game uses.
            Directory.CreateDirectory(Path.GetDirectoryName(bankCache));
            Directory.Move(tmp, bankCache);
            var index = ChampionBankIndex.Scan(champ, bankCache);
            int banks = index.CountBySuffix("_sfx_audio.bnk");
            Log("soundfix: kept {0} sound banks for {1} ({2} files, paths preserved)", banks, champ, index.Count);
            index.Save();
            File.WriteAllText(marker, "1");
            return banks > 0 ? index : null;
        }
    }

    static readonly object BankLock = new object();

    // Sound fix, rebuilt around real paths.
    //
    // What went wrong before: the champion wad was flattened to a bag of files and the
    // audio was written under a literal assets/sounds/.../skins/base/ path. The game
    // asks for a skin's audio by hashing "<...>/skins/skinNN/<champ>_skinNN_sfx_audio.bnk",
    // so a bank placed under skins/base/ under a different name is unreachable: the skin
    // shows up silent.
    //
    // Correct behaviour: keep the bank at the path the game already knows (its own
    // skins/skinNN/ slot), and additionally pair it with the events bank the mod
    // actually ships (usually skins/base/<champ>_base_sfx_events.bnk) so whichever slot
    // the mod registered finds audio next to it.
    static string ApplySoundFix(string modDir, int championId, int skinId)
    {
        try {
            string wadDir = Path.Combine(modDir, "WAD");
            if (!Directory.Exists(wadDir)) return "";
            string champWad = null;
            foreach (string w in Directory.GetFiles(wadDir, "*.wad.client")) {
                // Loading-name extras put Global.<locale>.wad.client next to the champion
                // wad, and GetFiles order is not alphabetical: picking [0] could treat the
                // text table as the champion (spec R9).
                if (Path.GetFileName(w).StartsWith("Global.", StringComparison.OrdinalIgnoreCase)) continue;
                if (Path.GetFileName(w).StartsWith("sndfix.", StringComparison.OrdinalIgnoreCase)) continue;
                champWad = w;
                break;
            }
            if (champWad == null) return "";

            string champ = Path.GetFileName(champWad);
            champ = champ.Substring(0, champ.Length - ".wad.client".Length);
            string low = champ.ToLowerInvariant();
            int num = skinId % 1000;
            if (num <= 0) return "";

            string sndDir = Path.Combine(Work, "sndfix-cache", championId.ToString());
            Directory.CreateDirectory(sndDir);
            string cachedWad = Path.Combine(sndDir, skinId + ".wad.client");
            string metaPath = Path.Combine(sndDir, skinId + ".json");
            long modLength = new FileInfo(champWad).Length;
            // Older builds dropped sndfix.wad.client straight into the skin mod, which
            // cslol rejects ("Failed to find base wad for: sndfix"): only wads named after
            // an existing game wad may be merged.
            string legacy = Path.Combine(wadDir, "sndfix.wad.client");
            if (File.Exists(legacy)) { try { File.Delete(legacy); } catch { } }

            if (File.Exists(cachedWad) && File.Exists(metaPath)) {
                string meta = File.ReadAllText(metaPath, Encoding.UTF8);
                bool fresh = meta.IndexOf("\"schema\":2", StringComparison.OrdinalIgnoreCase) >= 0
                          && meta.IndexOf("\"modWadLength\":" + modLength, StringComparison.OrdinalIgnoreCase) >= 0;
                if (fresh) {
                    WriteSoundMod(champ, skinId, cachedWad);
                    LogSoundOnce(skinId, "soundfix: cached {0}/{1}", championId, skinId);
                    return "snd";
                }
            }

            var plan = ResolveSoundPlan(championId, skinId, champWad);
            if (plan == null) {
                LogSoundOnce(skinId, "soundfix skipped: no events bank in {0}", Path.GetFileName(champWad));
                return "noevents";
            }

            var index = EnsureChampionBanks(champ);
            if (index == null) { LogSoundOnce(skinId, "soundfix: no audio bank for {0}", low); return "noaudio"; }

            string source;
            string sourceRel = ResolveAudioSource(index, low, num, out source);
            if (sourceRel == null) {
                LogSoundOnce(skinId, "soundfix: no audio bank for {0} skin {1}", low, num);
                return "noaudio";
            }
            plan.AudioSource = source;
            plan.AudioSrcRelPath = sourceRel;

            string stage = Path.Combine(Work, "sndstage_" + skinId);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            string srcAbs = index.AbsolutePath(sourceRel);
            // Keep the bank at the slot the game already knows (skins/skinNN/...) and also
            // next to the events bank the mod registers, under the base name.
            var targets = new List<string>();
            if (plan.AudioSource == "skin") targets.Add(ChampionBankIndex.Normalize(sourceRel));
            foreach (string rel in plan.TargetRelPaths)
                if (!targets.Contains(rel)) targets.Add(rel);
            plan.TargetRelPaths.Clear();
            plan.TargetRelPaths.AddRange(targets);
            foreach (string rel in plan.TargetRelPaths) {
                string dst = Path.Combine(stage, rel.Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(srcAbs, dst, true);
            }

            // cslol only accepts a mod wad named after an existing game wad, so the audio
            // is packed into <Champion>.wad.client inside its own sndfix_<skin> folder and
            // merged alongside the skin mod.
            string tmpWad = Path.Combine(Work, "sndbuild_" + skinId + ".wad.client");
            if (File.Exists(tmpWad)) File.Delete(tmpWad);
            int mk = RunTool(WadMake, "\"" + stage + "\" \"" + tmpWad + "\"", stage);
            if (mk != 0) {
                LogSoundFailureOnce(skinId, "soundfix failed: wad-make exited {0} while packing {1}: check that wad-make.exe is present and the stage folder is readable", mk, Path.GetFileName(tmpWad));
                return "";
            }
            WriteSoundMod(champ, skinId, tmpWad);
            try { File.Delete(tmpWad); } catch { }
            Directory.Delete(stage, true);

            File.WriteAllText(metaPath, "{\"schema\":2,\"champion\":" + championId
                + ",\"skin\":" + skinId
                + ",\"eventsRelPath\":\"" + plan.EventsRelPath + "\""
                + ",\"targetRelPaths\":[\"" + string.Join("\",\"", plan.TargetRelPaths.ToArray()) + "\"]"
                + ",\"audioSource\":\"" + plan.AudioSource + "\""
                + ",\"audioSrcRelPath\":\"" + sourceRel + "\""
                + ",\"audioBytes\":" + new FileInfo(Path.Combine(SoundModDir(skinId), "WAD", champ + ".wad.client")).Length
                + ",\"modWadLength\":" + modLength
                + ",\"builtAtUtc\":\"" + DateTime.UtcNow.ToString("s") + "Z\"}",
                new UTF8Encoding(false));

            File.Copy(Path.Combine(SoundModDir(skinId), "WAD", champ + ".wad.client"), cachedWad, true);
            if (plan.AudioSource == "base")
                LogSoundOnce(skinId, "soundfix: skin {0} ships no audio, borrowing the base bank ({1})", num, Path.GetFileName(sourceRel));
            else
                LogSoundOnce(skinId, "soundfix: using {0} at {1}", Path.GetFileName(sourceRel), plan.TargetRelPaths[0]);
            return "snd";
        } catch (Exception ex) { LogSoundFailureOnce(skinId, "soundfix failed: {0}", ex.Message); return ""; }
    }

    // Audio is merged by a separate mod that can arrive after the first build, so a
    // cached overlay is only trusted while its recorded sound state still holds.
    static bool CacheMatches(string marker, string cached, int skinId)
    {
        if (!File.Exists(marker) || !Directory.Exists(Path.Combine(cached, "DATA"))) return false;
        string state = "";
        try { state = File.ReadAllText(marker).Trim(); } catch { return false; }
        bool wantSnd = Directory.Exists(SoundModDir(skinId));
        if (state == "snd") return wantSnd;
        // A fantome without events banks, or a champion with no bank for this number, is a
        // fact about the skin: pruning the mod folders does not invalidate it.
        if (state == "noevents" || state == "noaudio") return true;
        return wantSnd;
    }
    static string SoundModName(int skinId) { return "sndfix_" + skinId; }

    static string SoundModDir(int skinId) { return Path.Combine(Work, "mods", SoundModName(skinId)); }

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

    // One overlay is up to 200 MB and a champion bank cache is the same order, so an
    // unbounded cache fills the disk over a season. Keep what the current picks need plus
    // the newest few per champion, drop the rest, and say how much came back.
    static long DirSize(string dir)
    {
        long total = 0;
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

        // overlay-cache/<champ>/<skin>[-name-<sig>]
        try {
            foreach (string champDir in Directory.GetDirectories(OverlayCache)) {
                int champ;
                if (!int.TryParse(Path.GetFileName(champDir), out champ)) continue;
                int keep = keepChamps.Contains(champ) ? 5 : 3;
                var dirs = Directory.GetDirectories(champDir);
                Array.Sort(dirs, delegate (string a, string b) {
                    return Directory.GetLastWriteTimeUtc(b).CompareTo(Directory.GetLastWriteTimeUtc(a));
                });
                for (int i = keep; i < dirs.Length; i++) DropDir(ref freed, ref count, dirs[i]);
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
                    if (kept++ < 6) continue;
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

        // Temporary folders left by an interrupted build (a crash mid-extract) never get
        // cleaned by their own path, so they are swept here once they are clearly stale.
        try {
            if (Directory.Exists(Work)) {
                foreach (string d in Directory.GetDirectories(Work)) {
                    string name = Path.GetFileName(d);
                    bool temp = name.StartsWith("stage_", StringComparison.OrdinalIgnoreCase)
                             || name.StartsWith("sndstage_", StringComparison.OrdinalIgnoreCase)
                             || name.StartsWith("sndbuild_", StringComparison.OrdinalIgnoreCase)
                             || name.StartsWith("strip_", StringComparison.OrdinalIgnoreCase);
                    if (!temp) continue;
                    if (Directory.GetLastWriteTimeUtc(d) > DateTime.UtcNow.AddHours(-6)) continue;
                    DropDir(ref freed, ref count, d);
                }
            }
        } catch (Exception ex) { Log("cache prune: temp scan failed ({0})", ex.Message); }

        if (count > 0) Log("cache prune: freed {0:N0} MB in {1} folders", freed / (1024 * 1024), count);
        else Log("cache prune: nothing to free");
    }
    sealed class SoundBankPlan
    {
        public string Champion { get; set; }
        public int ChampionId { get; set; }
        public int SkinId { get; set; }
        public string EventsRelPath { get; set; }
        public List<string> TargetRelPaths { get; private set; }
        public string AudioSource { get; set; }
        public string AudioSrcRelPath { get; set; }

        public SoundBankPlan()
        {
            TargetRelPaths = new List<string>();
        }
    }

    // Where the audio has to go, derived from the events bank the mod itself ships:
    // that directory is the slot the mod registered, so the audio belongs there under
    // the base name. No path literal is involved.
    static SoundBankPlan ResolveSoundPlan(int championId, int skinId, string champWad)
    {
        string scanRoot = Path.Combine(Work, "modscan", skinId.ToString());
        string scanMarker = Path.Combine(Work, "modscan", skinId + ".done");
        Directory.CreateDirectory(Path.Combine(Work, "modscan"));
        long length = new FileInfo(champWad).Length;
        string markerBody = length.ToString();
        string eventsNote = Path.Combine(Work, "mods", "rose_" + skinId, "rose-events.txt");
        if (File.Exists(scanMarker) && File.ReadAllText(scanMarker) == markerBody + "|noevents") {
            // This fantome carries no audio events bank at all, so the game keeps its own
            // audio; remembering that keeps the next run from unpacking 200 MB again.
            // Unless the folder was recovered: then the bank still has a home.
            if (!File.Exists(eventsNote)) return null;
        }
        if (!(File.Exists(scanMarker) && File.ReadAllText(scanMarker) == markerBody)) {
            if (Directory.Exists(scanRoot)) Directory.Delete(scanRoot, true);
            Directory.CreateDirectory(scanRoot);
            if (!File.Exists(WadExtract)) { Log("soundfix skipped: missing tool {0}", WadExtract); return null; }
            if (RunTool(WadExtract, "\"" + champWad + "\" \"" + scanRoot + "\"", ToolsDir) != 0) return null;
            File.WriteAllText(scanMarker, markerBody);
        }

        string eventsRel = null;
        foreach (string f in Directory.GetFiles(scanRoot, "*_sfx_events.bnk", SearchOption.AllDirectories)) {
            eventsRel = f.Substring(scanRoot.Length).TrimStart('\\', '/');
            break;
        }
        if (eventsRel == null) {
            // The mod's own events bank was dropped on purpose (it pointed at audio the mod
            // does not ship); the folder it used is cached beside the mod instead.
            try {
                string note = eventsNote;
                if (File.Exists(note)) {
                    string dir = File.ReadAllText(note).Trim().TrimEnd('/');
                    if (dir.Length > 0) {
                        string champ0 = Path.GetFileName(champWad);
                        champ0 = champ0.Substring(0, champ0.Length - ".wad.client".Length);
                        string low0 = champ0.ToLowerInvariant();
                        string synthetic = dir + "/" + low0 + "_base_sfx_events.bnk";
                        File.WriteAllText(scanMarker, markerBody);
                        var p0 = new SoundBankPlan {
                            Champion = champ0,
                            ChampionId = championId,
                            SkinId = skinId,
                            EventsRelPath = ChampionBankIndex.Normalize(synthetic)
                        };
                        p0.TargetRelPaths.Add(ChampionBankIndex.Normalize(dir + "/" + low0 + "_base_sfx_audio.bnk"));
                        return p0;
                    }
                }
            } catch { }
            File.WriteAllText(scanMarker, markerBody + "|noevents");
            return null;
        }

        string champ = Path.GetFileName(champWad);
        champ = champ.Substring(0, champ.Length - ".wad.client".Length);
        string low = champ.ToLowerInvariant();
        string eventsDir = eventsRel.Contains("/") ? eventsRel.Substring(0, eventsRel.LastIndexOf('/')) : "";

        var plan = new SoundBankPlan {
            Champion = champ,
            ChampionId = championId,
            SkinId = skinId,
            EventsRelPath = ChampionBankIndex.Normalize(eventsRel)
        };
        plan.TargetRelPaths.Add(ChampionBankIndex.Normalize(
            (eventsDir.Length > 0 ? eventsDir + "/" : "") + low + "_base_sfx_audio.bnk"));
        return plan;
    }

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
            foreach (string f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) {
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
        return p.Id;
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

    // ---- entry --------------------------------------------------------------

    static int Main(string[] args)
    {
        bool test = args.Length > 0 && args[0] == "--test";
        bool warm = args.Length > 0 && args[0] == "--warm";
        Log("start tools={0} args={1}", ToolsDir, string.Join(" ", args));
        try {
            var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            var pr = new System.Security.Principal.WindowsPrincipal(id);
            bool adm = pr.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            Log("elevated={0} user={1}", adm, id.Name);
            if (!adm) Log("WARNING: not elevated - runoverlay cannot inject into the elevated game; Rose must launch this");
        } catch (Exception ex) { Log("elevation check failed: {0}", ex.Message); }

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
            // A skin whose fantome carries no events bank never gets a sound mod, and that
            // verdict is recorded on its overlay marker: report it instead of promising audio.
            try {
                string mk = Path.Combine(CacheDir(c, s, ""), ".ok");
                if (File.Exists(mk) && File.ReadAllText(mk).Trim() == "noevents") { source = "none"; rel = null; }
            } catch { }
            var plan = new SoundBankPlan { Champion = champ, ChampionId = c, SkinId = s, AudioSource = source, AudioSrcRelPath = rel };
            var utf8 = new UTF8Encoding(false);
            using (var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8)) {
                stdout.AutoFlush = true;
                stdout.WriteLine("{\"champion\":" + c + ",\"champ\":\"" + champ + "\",\"skin\":" + s
                    + ",\"audioSource\":\"" + source + "\""
                    + ",\"audioSrcRelPath\":\"" + (rel ?? "") + "\""
                    + ",\"target\":\"" + (source == "none" ? "" :
                        (Path.GetDirectoryName(rel) ?? "").Replace('\\', '/') + "/" + champ.ToLowerInvariant() + "_base_sfx_audio.bnk") + "\"}");
            }
            return source == "none" ? 2 : 0;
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
            var hist = ReadHistoric();
            int skin;
            if (!hist.TryGetValue(champ, out skin) || skin <= 0) continue;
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
