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
        } else if (skin > 0 && skin % 1000 != 0 && (champ != _userChamp || _userSkin == 0)) {
            _userChamp = champ; _userSkin = skin;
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
                try {
                    var sw = Stopwatch.StartNew();
                    string ov = BuildOverlay(champ, skin);
                    if (ov == null) continue;
                    sw.Stop();
                    if (key == LastInjected) continue;
                    if (_gameLive) {
                        // The game is already reading wads through the hook, and killing
                        // that runoverlay would drop the skin it loaded. Swapping the
                        // files under the live overlay instead lets the remaining wad
                        // opens (loading screen assets) pick up the new skin, while
                        // assets already loaded simply keep the previous one.
                        if (PopulateLive(ov)) {
                            LastInjected = key;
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
            Log("loading name: mkoverlay exit={0}", rc);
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

    static string BuildBaseOverlay(int championId, int skinId, string fantome)
    {
        string cached = CacheDir(championId, skinId, "");
        string marker = Path.Combine(cached, ".ok");
        if (File.Exists(marker) && Directory.Exists(Path.Combine(cached, "DATA"))) {
            Log("overlay cache hit champ={0} skin={1}", championId, skinId);
            return cached;
        }

        lock (BuildLock) {
            if (File.Exists(marker) && Directory.Exists(Path.Combine(cached, "DATA"))) return cached;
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
                    foreach (string f in Directory.GetFiles(Path.Combine(stage, "WAD"), "*.wad.client"))
                        File.Copy(f, Path.Combine(modDir, "WAD", Path.GetFileName(f)), true);
                    string metaSrc = Path.Combine(stage, "META");
                    if (Directory.Exists(metaSrc)) {
                        Directory.CreateDirectory(Path.Combine(modDir, "META"));
                        foreach (string f in Directory.GetFiles(metaSrc))
                            File.Copy(f, Path.Combine(modDir, "META", Path.GetFileName(f)), true);
                    }
                    Directory.Delete(stage, true);
                    ApplySoundFix(modDir, skinId);
                    File.WriteAllText(modMarker, "base");
                }

                string game = FindGameDir();
                if (game == null) { Log("game dir not found (check leaguepath in %LOCALAPPDATA%\\Rose\\config.ini)"); return null; }
                if (!File.Exists(ModTools)) { Log("mkoverlay skipped: missing tool {0}", ModTools); return null; }

                if (Directory.Exists(cached)) Directory.Delete(cached, true);
                Directory.CreateDirectory(Path.GetDirectoryName(cached));
                int rc = RunTool(ModTools, string.Format(
                    "mkoverlay mods \"{0}\" --game:\"{1}\" --mods:{2} --noTFT --ignoreConflict",
                    cached, game, modName), Work, 300);
                Log("mkoverlay exit={0}", rc);
                if (!Directory.Exists(Path.Combine(cached, "DATA", "FINAL", "Champions"))) {
                    Log("overlay not produced");
                    return null;
                }
                File.WriteAllText(marker, DateTime.Now.ToString("s"));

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

    // Returns the folder holding the champion's sound banks, extracting the game wad
    // once per champion. null means the banks are unavailable (no wad / no tool).
    static string EnsureChampionBanks(string champ)
    {
        string bankCache = Path.Combine(Work, "game", champ);
        string marker = Path.Combine(bankCache, ".done");
        if (File.Exists(marker)) return bankCache;
        lock (BankLock) {
            if (File.Exists(marker)) return bankCache;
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
            Directory.CreateDirectory(bankCache);
            int kept = 0;
            foreach (string f in Directory.GetFiles(tmp, "*_sfx_*.bnk", SearchOption.AllDirectories)) {
                File.Copy(f, Path.Combine(bankCache, Path.GetFileName(f)), true);
                kept++;
            }
            Directory.Delete(tmp, true);
            Log("soundfix: kept {0} sound banks for {1}", kept, champ);
            if (kept == 0) return null;
            File.WriteAllText(marker, "1");
            return bankCache;
        }
    }

    static readonly object BankLock = new object();

    // Sound fix, now with a per-skin result cache: building sndfix.wad.client used
    // to re-extract the champion's whole wad on every pick (10-20 s).
    static void ApplySoundFix(string modDir, int skinId)
    {
        try {
            string wadDir = Path.Combine(modDir, "WAD");
            if (!Directory.Exists(wadDir)) return;
            string[] wads = Directory.GetFiles(wadDir, "*.wad.client");
            string champWad = null;
            foreach (string w in wads) {
                // Loading-name extras put Global.zh_cn.wad.client next to the champion
                // wad, and GetFiles order is not alphabetical: picking [0] could treat
                // the text table as the champion (spec R9).
                if (Path.GetFileName(w).StartsWith("Global.", StringComparison.OrdinalIgnoreCase)) continue;
                if (Path.GetFileName(w).StartsWith("sndfix.", StringComparison.OrdinalIgnoreCase)) continue;
                champWad = w; break;
            }
            if (champWad == null) return;
            string champ = Path.GetFileName(champWad);
            champ = champ.Substring(0, champ.Length - ".wad.client".Length);
            int num = skinId % 1000;
            if (num <= 0) return;
            string low = champ.ToLowerInvariant();

            string sndCache = Path.Combine(Work, "sndfix-cache");
            Directory.CreateDirectory(sndCache);
            string cachedWad = Path.Combine(sndCache, skinId + ".wad.client");
            if (File.Exists(cachedWad)) {
                File.Copy(cachedWad, Path.Combine(wadDir, "sndfix.wad.client"), true);
                Log("soundfix: cached {0}", Path.GetFileName(cachedWad));
                return;
            }

            // Usually finished already: the bridge reports the hovered champion and
            // WarmChampion extracts these banks while the player is still choosing.
            string bankCache = EnsureChampionBanks(champ);
            if (bankCache == null) return;

            // The skin slot bank is what the game asks for when a mod ships its own
            // <champ>_skinNN_sfx_events.bnk. Some skins (mythics, "jade" modes) prefix
            // the bank with something else, so the match is on the suffix, not the
            // whole name. Skins that never shipped audio fall back to the base bank so
            // the slot is never silent.
            string slot = "_skin" + num.ToString("D2") + "_sfx_audio.bnk";
            string hit = null, baseAudio = null;
            foreach (string f in Directory.GetFiles(bankCache, "*_sfx_audio.bnk", SearchOption.AllDirectories)) {
                string name = Path.GetFileName(f);
                if (name.EndsWith(slot, StringComparison.OrdinalIgnoreCase)) { hit = f; break; }
                if (name.Equals(low + "_base_sfx_audio.bnk", StringComparison.OrdinalIgnoreCase)) baseAudio = f;
            }
            bool borrowed = false;
            if (hit == null) {
                if (baseAudio == null) { Log("soundfix: no audio bank for {0} skin {1}", low, num); return; }
                hit = baseAudio;
                borrowed = true;
                Log("soundfix: skin {0} ships no audio, borrowing the base bank", num);
            }

            string stage = Path.Combine(Work, "sndfix_" + skinId);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            string dstDir = Path.Combine(stage, "assets", "sounds", "wwise2016", "sfx", "characters", low, "skins", "base");
            Directory.CreateDirectory(dstDir);
            // Both names: the mod's events bank may be registered on the base slot or on
            // the skin slot, and whichever the game loads must find its audio.
            File.Copy(hit, Path.Combine(dstDir, low + "_base_sfx_audio.bnk"), true);
            File.Copy(hit, Path.Combine(dstDir, low + slot), true);
            string outWad = Path.Combine(sndCache, skinId + ".wad.client");
            if (File.Exists(outWad)) File.Delete(outWad);
            if (RunTool(WadMake, "\"" + stage + "\" \"" + outWad + "\"", stage) != 0) return;
            Directory.Delete(stage, true);
            Log("soundfix: {0} {1:N0} B -> cached{2}", Path.GetFileName(hit), new FileInfo(outWad).Length, borrowed ? " (base)" : "");
            File.Copy(outWad, Path.Combine(wadDir, "sndfix.wad.client"), true);
        } catch (Exception ex) { Log("soundfix failed: {0}", ex.Message); }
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
