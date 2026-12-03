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

    // champ/skin -> the names the client showed, so a missing .fantome can be
    // fetched from the public skin mirror instead of substituting another skin.
    static readonly Dictionary<string, string[]> Names = new Dictionary<string, string[]>();
    static readonly HashSet<string> DownloadTried = new HashSet<string>();
    const string SkinMirror = "https://raw.githubusercontent.com/darkseal-org/lol-skins/main/skins/";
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
                    string champName = QueryStr(ctx.Request.Url.Query, "champalias");
                    if (champName.Length == 0) champName = QueryStr(ctx.Request.Url.Query, "champname");
                    string skinName = QueryStr(ctx.Request.Url.Query, "skinname");
                    if (champ > 0 && skin > 0 && (champName.Length > 0 || skinName.Length > 0))
                        RememberNames(champ, skin, champName, skinName);
                    // Reply first, build later: mkoverlay took 10-25 s and the client's
                    // fetch gave up long before that, so the second pick was lost.
                    string body = "ok";
                    if (champ > 0) body = Enqueue(champ, skin);
                    byte[] buf = Encoding.UTF8.GetBytes(body);
                    ctx.Response.ContentType = "text/plain; charset=utf-8";
                    ctx.Response.OutputStream.Write(buf, 0, buf.Length);
                    ctx.Response.Close();
                } catch (Exception ex) { if (!_stop) Log("push error: {0}", ex.Message); }
            }
        });
        th.IsBackground = true; th.Start();
    }

    static string Enqueue(int champ, int skin)
    {
        bool auto = false;
        if (skin <= 0) {
            var hist = ReadHistoric();
            if (!hist.TryGetValue(champ, out skin)) skin = 0;
            if (skin <= 0) { skin = NewestLocalSkin(champ); auto = true; }
        }
        if (skin <= 0) return "no-skin";
        string key = champ + "/" + skin;
        if (key != LastPushed) {
            if (auto) Log("no Rose selection for champ {0} - auto skin={1}", champ, skin);
            Log("push: champ={0} skin={1}", champ, skin);
            LastPushed = key;
        }
        if (key == LastInjected) return "already";
        lock (QueueLock) {
            Queue.Add(new KeyValuePair<string, int[]>(key, new[] { champ, skin }));
        }
        return "queued";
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
                    long pid = StartInjector(ov);
                    if (pid > 0) {
                        LastInjected = key;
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
    static string QueryStr(string query, string key)
    {
        if (query == null) return "";
        foreach (string kv in query.TrimStart('?').Split('&')) {
            int eq = kv.IndexOf('=');
            if (eq <= 0) continue;
            if (kv.Substring(0, eq) != key) continue;
            return Uri.UnescapeDataString(kv.Substring(eq + 1).Replace("+", " "));
        }
        return "";
    }

    static void RememberNames(int champ, int skin, string champName, string skinName)
    {
        string key = champ + "/" + skin;
        string[] old;
        if (Names.TryGetValue(key, out old) && old[0] == champName && old[1] == skinName) return;
        Names[key] = new[] { champName, skinName };
        if (old == null) Log("names: champ={0} skin={1} champname={2} skinname={3}", champ, skin, champName, skinName);
        else Log("names changed: champ={0} skin={1} -> {2}", champ, skin, skinName);
        DownloadTried.Remove(key);
    }

    // The mirror is named in English, while the client pushes localized names
    // ("盲僧" / "防弹武僧 李青"). Data Dragon is the only offline-sized source that
    // maps a skin id to its English name, so resolve the pair there first.
    static readonly Dictionary<string, string[]> EnglishNames = new Dictionary<string, string[]>();
    static string DdragonVersion = null;

    static string DdragonVersionOrNull()
    {
        if (DdragonVersion != null) return DdragonVersion;
        try {
            string json = RawGetText("https://ddragon.leagueoflegends.com/api/versions.json");
            int q = json.IndexOf('"');
            int q2 = q < 0 ? -1 : json.IndexOf('"', q + 1);
            if (q >= 0 && q2 > q) DdragonVersion = json.Substring(q + 1, q2 - q - 1);
        } catch (Exception ex) { Log("ddragon version failed: {0}", ex.Message); }
        if (DdragonVersion == null) DdragonVersion = "";
        return DdragonVersion.Length == 0 ? null : DdragonVersion;
    }

    static string[] ResolveEnglish(string alias, int championId, int skinId)
    {
        string key = alias + "/" + skinId;
        string[] hit;
        if (EnglishNames.TryGetValue(key, out hit)) return hit;
        string version = DdragonVersionOrNull();
        if (alias.Length == 0 || version == null) return null;
        try {
            string json = RawGetText("https://ddragon.leagueoflegends.com/cdn/" + version + "/data/en_US/champion/" + alias + ".json");
            int sp = json.IndexOf("\"skins\"");
            if (sp < 0) return null;
            string champName = JsonString(json, "\"name\"");
            int i = sp;
            while (true) {
                i = json.IndexOf("\"id\":\"", i + 1);
                if (i < 0) break;
                int e = json.IndexOf('"', i + 6);
                if (e < 0) break;
                string idText = json.Substring(i + 6, e - i - 6);
                int id;
                if (!int.TryParse(idText, out id) || id != skinId) continue;
                int back = json.LastIndexOf('{', i);
                int end = json.IndexOf('}', i);
                string block = back >= 0 && end > back ? json.Substring(back, end - back + 1) : "";
                string nm = JsonString(block, "\"name\"");
                if (nm.Length == 0) continue;
                hit = new[] { champName, nm };
                EnglishNames[key] = hit;
                Log("english names: alias={0} skin={1} -> {2} / {3}", alias, skinId, champName, nm);
                return hit;
            }
        } catch (Exception ex) { Log("ddragon name failed for {0}: {1}", alias, ex.Message); }
        return null;
    }

    static string JsonString(string json, string key)
    {
        int i = json.IndexOf(key);
        if (i < 0) return "";
        i = json.IndexOf('"', i + key.Length + 1);
        if (i < 0) return "";
        int e = json.IndexOf('"', i + 1);
        if (e < 0) return "";
        return json.Substring(i + 1, e - i - 1);
    }

    static string RawGetText(string url)
    {
        for (int attempt = 0; attempt < 2; attempt++) {
            try {
                try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11; } catch { }
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = "Rose-cslol";
                req.Timeout = 20000;
                if (attempt == 1) req.Proxy = SystemProxyOrNull(url);
                using (var resp = req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return r.ReadToEnd();
            } catch (Exception ex) {
                if (attempt == 1) throw new Exception(ex.Message);
            }
        }
        return "";
    }

    static IWebProxy SystemProxyOrNull(string url)
    {
        string proxy = Environment.GetEnvironmentVariable("HTTPS_PROXY");
        if (string.IsNullOrEmpty(proxy)) proxy = Environment.GetEnvironmentVariable("https_proxy");
        if (!string.IsNullOrEmpty(proxy)) return new WebProxy(proxy);
        try {
            var sys = WebRequest.GetSystemWebProxy();
            var probe = sys.GetProxy(new Uri(url));
            if (probe != null && probe.ToString() != url) return new WebProxy(probe.ToString());
        } catch { }
        return null;
    }

    static void RawGet(string url, string dest, string proxyUrl)
    {
        try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11; } catch { }
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "Rose-cslol";
        req.Timeout = 60000;
        req.ReadWriteTimeout = 60000;
        if (proxyUrl != null) req.Proxy = new WebProxy(proxyUrl);
        using (var resp = req.GetResponse())
        using (var src = resp.GetResponseStream())
        using (var dst = File.Create(dest)) src.CopyTo(dst);
    }

    static bool TryDownloadSkin(int championId, int skinId)
    {
        string key = championId + "/" + skinId;
        string[] names;
        if (!Names.TryGetValue(key, out names)) return false;
        string champFolder = names[0] ?? "";
        string skinName = names[1] ?? "";
        if (champFolder.Length == 0) return false;
        string[] english = ResolveEnglish(champFolder, championId, skinId);
        if (english != null) {
            if (english[0].Length > 0) champFolder = english[0];
            if (english[1].Length > 0) skinName = english[1];
        }
        // skinId % 1000 == 0 is the champion's base skin: the mirror keeps it as
        // "<Champion>.zip" inside the same folder.
        if (skinId % 1000 == 0) skinName = champFolder;
        if (skinName.Length == 0) return false;
        // The public mirror is named in English. A localized client name (CJK, Cyrillic,
        // ...) can never match a file there, so do not waste a request on it: Rose's own
        // library is the source of truth in that case.
        foreach (char ch in skinName) {
            if (ch > 0x2000) {
                Log("skin name is localized (\"{0}\") - the mirror is English, so only Rose's library is used", skinName);
                Log("皮肤名是本地化的（\"{0}\"），公共镜像是英文名，跳过自动下载，只用 Rose 本地皮肤库", skinName);
                return false;
            }
        }
        if (!DownloadTried.Add(key)) return false;
        string folder = champFolder.Replace(" ", "").Replace("'", "").Replace(".", "");
        string url = SkinMirror + Uri.EscapeDataString(folder) + "/" + Uri.EscapeDataString(skinName) + ".zip";
        string destDir = Path.Combine(RoseDir, "skins", championId.ToString(), skinId.ToString());
        string dest = Path.Combine(destDir, skinId + ".fantome");
        string tmp = dest + ".part";
        try {
            Directory.CreateDirectory(destDir);
            try {
                RawGet(url, tmp, null);
            } catch (Exception first) {
                // Many players can only reach raw.githubusercontent.com through the
                // system proxy, so retry through it (and through HTTPS_PROXY when set).
                string proxy = Environment.GetEnvironmentVariable("HTTPS_PROXY");
                if (string.IsNullOrEmpty(proxy)) proxy = Environment.GetEnvironmentVariable("https_proxy");
                if (string.IsNullOrEmpty(proxy)) {
                    var sys = WebRequest.GetSystemWebProxy();
                    var probe = sys.GetProxy(new Uri(url));
                    if (probe != null && probe != new Uri(url)) proxy = probe.ToString();
                }
                if (string.IsNullOrEmpty(proxy)) throw new Exception(first.Message + " (no proxy to retry)");
                Log("skin download retrying through proxy {0}", proxy);
                RawGet(url, tmp, proxy);
            }
            long size = new FileInfo(tmp).Length;
            if (size < 512) throw new Exception("file too small: " + size + " B");
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(tmp, dest);
            Log("skin downloaded: {0} ({1} B) -> {2}", url, size, dest);
            Log("皮肤已下载 skin={0}（英雄 {1}）：{2}", skinId, championId, skinName);
            return true;
        } catch (Exception ex) {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            Log("skin download failed: {0} ({1})", url, ex.Message);
            Log("皮肤下载失败 skin={0}：{1}", skinId, ex.Message);
            return false;
        }
    }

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

    static string BuildOverlay(int championId, int skinId)
    {
        string fantome = Path.Combine(RoseDir, "skins", championId.ToString(), skinId.ToString(), skinId + ".fantome");
        if (!File.Exists(fantome) && TryDownloadSkin(championId, skinId))
            fantome = Path.Combine(RoseDir, "skins", championId.ToString(), skinId.ToString(), skinId + ".fantome");
        if (!File.Exists(fantome)) {
            // The pick is not in Rose's library: fetch it from the public mirror when the
            // client told us which skin it is, otherwise fall back to the newest skin Rose
            // does have for this champion (the original Rose behaviour). The zoom is
            // logged as a substitution, so a wrong-looking skin is never silent.
            int fallback = NewestLocalSkin(championId);
            if (fallback > 0 && fallback != skinId) {
                string missingKey = championId + "/" + skinId;
                if (missingKey != LastMissingSkin) {
                    LastMissingSkin = missingKey;
                    Log("skin {0} not in Rose's library - using local skin {1} for champion {2}", skinId, fallback, championId);
                    Log("皮肤 {0} 不在 Rose 皮肤库里，改用本机已有的皮肤 {1}（英雄 {2}）", skinId, fallback, championId);
                }
                return BuildOverlay(championId, fallback);
            }
            string missingKey2 = championId + "/" + skinId;
            if (missingKey2 != LastMissingSkin) {
                LastMissingSkin = missingKey2;
                Log("skin not downloaded: {0} (champion {1}) - import it in Rose first", fantome, championId);
                Log("皮肤未下载 skin={0}（英雄 {1}），请在 Rose 里导入后再选", skinId, championId);
            }
            return null;
        }

        var extras = ReadPendingExtras(championId, skinId);
        string sig = ExtrasSig8(extras);
        string cached = CacheDir(championId, skinId, sig);
        string marker = Path.Combine(cached, ".ok");
        if (File.Exists(marker) && Directory.Exists(Path.Combine(cached, "DATA"))) {
            Log("overlay cache hit champ={0} skin={1} sig={2}", championId, skinId, sig.Length == 0 ? "none" : sig);
            return cached;
        }

        lock (BuildLock) {
            if (File.Exists(marker) && Directory.Exists(Path.Combine(cached, "DATA"))) return cached;
            try {
                string modName = "rose_" + skinId;
                string modDir = Path.Combine(Work, "mods", modName);
                string modMarker = Path.Combine(modDir, ".ok");
                // cslol only accepts a mod that carries a wad, so Rose's extras are
                // folded into the skin's mod instead of being merged as their own.
                string signature = ExtrasSignature(extras);
                string stamped = File.Exists(modMarker) ? File.ReadAllText(modMarker) : "";
                if (stamped != signature) {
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
                    ApplyLoadingName(modDir, extras);
                    ApplySoundFix(modDir, skinId);
                    File.WriteAllText(modMarker, signature);
                }

                if (extras.Count > 0) Log("extras from Rose: {0}", string.Join(",", extras.ToArray()));
                var wanted = new List<string> { modName };
                if (extras.Count > 0) Log("mod folder now carries {0}", signature);

                string game = FindGameDir();
                if (game == null) { Log("game dir not found (check leaguepath in %LOCALAPPDATA%\\Rose\\config.ini)"); return null; }
                if (!File.Exists(ModTools)) { Log("mkoverlay skipped: missing tool {0}", ModTools); return null; }

                if (Directory.Exists(cached)) Directory.Delete(cached, true);
                Directory.CreateDirectory(Path.GetDirectoryName(cached));
                int rc = RunTool(ModTools, string.Format(
                    "mkoverlay mods \"{0}\" --game:\"{1}\" --mods:{2} --noTFT --ignoreConflict",
                    cached, game, string.Join(",", wanted.ToArray())), Work, 300);
                Log("mkoverlay exit={0} sig={1}", rc, sig.Length == 0 ? "none" : sig);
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

            string bankCache = Path.Combine(Work, "game", champ);
            string marker = Path.Combine(bankCache, ".done");
            if (!File.Exists(marker)) {
                if (Directory.Exists(bankCache)) Directory.Delete(bankCache, true);
                string tmp = Path.Combine(Work, "game-tmp", champ);
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                string game = FindGameDir();
                string gwad = Path.Combine(game ?? "", "DATA", "FINAL", "Champions", champ + ".wad.client");
                if (!File.Exists(gwad)) { Log("soundfix: no game wad {0}", gwad); return; }
                if (!File.Exists(WadExtract)) { Log("soundfix skipped: missing tool {0}", WadExtract); return; }
                Log("soundfix: extracting {0}", Path.GetFileName(gwad));
                if (RunTool(WadExtract, "\"" + gwad + "\" \"" + tmp + "\"", ToolsDir) != 0) return;
                Directory.CreateDirectory(bankCache);
                int kept = 0;
                foreach (string f in Directory.GetFiles(tmp, "*_sfx_*.bnk", SearchOption.AllDirectories)) {
                    File.Copy(f, Path.Combine(bankCache, Path.GetFileName(f)), true);
                    kept++;
                }
                Directory.Delete(tmp, true);
                Log("soundfix: kept {0} sound banks for {1}", kept, champ);
                if (kept == 0) return;
                File.WriteAllText(marker, "1");
            }

            string want = low + "_skin" + num.ToString("D2") + "_sfx_audio.bnk";
            string hit = null;
            foreach (string f in Directory.GetFiles(bankCache, "*_sfx_audio.bnk", SearchOption.AllDirectories))
                if (Path.GetFileName(f).Equals(want, StringComparison.OrdinalIgnoreCase)) { hit = f; break; }
            if (hit == null) { Log("soundfix: {0} not in game wad", want); return; }

            string stage = Path.Combine(Work, "sndfix_" + skinId);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            string dstDir = Path.Combine(stage, "assets", "sounds", "wwise2016", "sfx", "characters", low, "skins", "base");
            Directory.CreateDirectory(dstDir);
            File.Copy(hit, Path.Combine(dstDir, low + "_base_sfx_audio.bnk"), true);
            string outWad = Path.Combine(sndCache, skinId + ".wad.client");
            if (File.Exists(outWad)) File.Delete(outWad);
            if (RunTool(WadMake, "\"" + stage + "\" \"" + outWad + "\"", stage) != 0) return;
            Directory.Delete(stage, true);
            Log("soundfix: {0} {1:N0} B -> cached", Path.GetFileName(hit), new FileInfo(outWad).Length);
            File.Copy(outWad, Path.Combine(wadDir, "sndfix.wad.client"), true);
        } catch (Exception ex) { Log("soundfix failed: {0}", ex.Message); }
    }

    // ---- injection ----------------------------------------------------------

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

    static long StartInjector(string overlay)
    {
        string game = FindGameDir();
        if (game == null) { Log("game dir not found"); return 0; }
        string cfg = Path.Combine(ToolsDir, "overlay.config");
        if (!File.Exists(cfg)) File.WriteAllText(cfg, "{}");
        KillStrays();
        var psi = new ProcessStartInfo(ModTools, string.Format("runoverlay \"{0}\" \"{1}\" --game:\"{2}\" --opts:configless", overlay, cfg, game));
        psi.WorkingDirectory = ToolsDir;
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;   // runoverlay exits on stdin EOF: keep it open
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        var p = new Process();
        p.StartInfo = psi;
        p.OutputDataReceived += delegate (object s, DataReceivedEventArgs e) { if (e.Data != null) Log("mt| " + e.Data); };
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
        Thread.Sleep(300);                      // debounce: let Rose finish writing
        _lastPendingSig = sig;
        Log("loading name arrived: champ={0} skin={1} sig={2} - rebuilding", champ, skin, sig);
        lock (QueueLock) {
            Queue.Clear();
            Queue.Add(new KeyValuePair<string, int[]>(key + "@" + sig, new[] { champ, skin }));
        }
    }
}
