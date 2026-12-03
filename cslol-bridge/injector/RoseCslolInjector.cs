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
    static volatile bool _stop;
    static bool _loggedConfig;

    static void Log(string fmt, params object[] a)
    {
        try {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | " + string.Format(fmt, a);
            lock (LogLock) {
                Directory.CreateDirectory(BridgeDir);
                File.AppendAllText(LogPath, line + Environment.NewLine, Encoding.UTF8);
            }
        } catch { }
    }

    // Rose keeps config.ini in its own user data folder, so the injector has to
    // look there first: a hardcoded install path only works on the machine it was
    // built on, and an empty ini means "no game dir" -> no lockfile, no wads.
    static IEnumerable<string> ConfigCandidates()
    {
        yield return Path.Combine(RoseDir, "config.ini");
        yield return Path.Combine(ToolsDir, "..", "..", "config.ini");
        yield return Path.Combine(ToolsDir, "..", "config.ini");
        yield return Path.Combine(RoseDir, "..", "Rose", "config.ini");
    }

    static Dictionary<string, string> ReadIni()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try {
            foreach (string c in ConfigCandidates()) {
                string full;
                try { full = Path.GetFullPath(c); } catch { continue; }
                if (!File.Exists(full)) continue;
                lock (LogLock) { if (!_loggedConfig) { _loggedConfig = true; Log("config: {0}", full); } }
                foreach (string raw in File.ReadAllLines(full, Encoding.Default)) {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '[' || line[0] == ';' || line[0] == '#') continue;
                    int i = line.IndexOf('=');
                    if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
                break;
            }
        } catch (Exception ex) { Log("config read failed: {0}", ex.Message); }
        return d;
    }

    static string FindGameDir()
    {
        return ResolveGameDir();
    }

    // The league root is whatever the config says: some installs put the game in
    // <root>\Game, others (Tencent's) somewhere else entirely.
    static string LeagueRootFromConfig()
    {
        try {
            var ini = ReadIni();
            string p;
            if (ini.TryGetValue("leaguepath", out p) && Directory.Exists(p)) {
                string g = Path.Combine(p, "Game");
                return Directory.Exists(g) ? p : Directory.GetParent(p).FullName;
            }
        } catch { }
        return null;
    }

    static string ResolveGameDir()
    {
        try {
            var ini = ReadIni();
            string p;
            if (ini.TryGetValue("leaguepath", out p) && Directory.Exists(p)) {
                string g = Path.Combine(p, "Game");
                return Directory.Exists(g) ? g : p;
            }
        } catch { }
        foreach (string g in new[] { @"D:\wegameapps\英雄联盟\Game", @"C:\Riot Games\League of Legends\Game" })
            if (Directory.Exists(g)) return g;
        return null;
    }

    // The lockfile does not live next to the game: the Riot client writes it in
    // LeagueClient\ (Tencent) or in the install root (Riot). config.ini already
    // records clientpath, so trust it first and keep the rest as fallbacks.
    static IEnumerable<string> LockfileCandidates()
    {
        var dirs = new List<string>();
        try {
            var ini = ReadIni();
            string cp;
            if (ini.TryGetValue("clientpath", out cp) && Directory.Exists(cp)) dirs.Add(cp);
        } catch { }
        string root = LeagueRootFromConfig();
        if (root != null) {
            dirs.Add(Path.Combine(root, "LeagueClient"));
            dirs.Add(root);
        }
        string game = ResolveGameDir();
        if (game != null) {
            string parent = Directory.GetParent(game).FullName;
            dirs.Add(Path.Combine(parent, "LeagueClient"));
            dirs.Add(parent);
        }
        dirs.Add(@"D:\wegameapps\英雄联盟\LeagueClient");
        dirs.Add(@"D:\wegameapps\英雄联盟");
        dirs.Add(@"C:\Riot Games\League of Legends");
        return dirs;
    }

    static string FindLockfile()
    {
        try {
            foreach (string d in LockfileCandidates()) {
                string f = Path.Combine(d, "lockfile");
                if (File.Exists(f)) return f;
            }
        } catch { }
        return null;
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

    static List<string> ReadPendingExtras(int champ, int skin)
    {
        var list = new List<string>();
        try {
            if (!File.Exists(PendingPath)) return list;
            string json = File.ReadAllText(PendingPath, Encoding.UTF8);
            int c = IndexOfInt(json, "\"champ\":");
            int s = IndexOfInt(json, "\"skin\":");
            if (c != champ || s != skin) return list;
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

    static string CacheDir(int champ, int skin, bool extras)
    {
        string dir = Path.Combine(OverlayCache, champ.ToString(), skin.ToString());
        return extras ? dir + "-named" : dir;
    }

    static string BuildOverlay(int championId, int skinId)
    {
        string fantome = Path.Combine(RoseDir, "skins", championId.ToString(), skinId.ToString(), skinId + ".fantome");
        if (!File.Exists(fantome)) {
            // Never substitute another skin: the pick that reaches here is the one
            // Rose recorded, and swapping it for "the newest local one" is why a
            // second pick used to show the first skin.
            Log("skin not downloaded: {0} (champion {1}) - import it in Rose first", fantome, championId);
            return null;
        }

        string cached = CacheDir(championId, skinId, false);
        var extras = ReadPendingExtras(championId, skinId);
        if (extras.Count > 0) cached = CacheDir(championId, skinId, true);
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
                var psi = new ProcessStartInfo(ModTools, string.Format(
                    "mkoverlay mods \"{0}\" --game:\"{1}\" --mods:{2} --noTFT --ignoreConflict",
                    cached, game, string.Join(",", wanted.ToArray())));
                psi.WorkingDirectory = Work;
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                using (var p = Process.Start(psi)) {
                    string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    Log("mkoverlay exit={0} {1}", p.ExitCode, o.Replace("\r", " ").Replace("\n", " ").Trim());
                }
                if (!Directory.Exists(Path.Combine(cached, "DATA", "FINAL", "Champions"))) {
                    Log("overlay not produced");
                    return null;
                }
                File.WriteAllText(marker, DateTime.Now.ToString("s"));

                // Rose still reads injection\overlay in a few places; keep the old
                // path pointing at the freshly built overlay for compatibility.
                try {
                    if (Directory.Exists(Overlay)) Directory.Delete(Overlay, true);
                    CopyDir(cached, Overlay);
                } catch (Exception ex) { Log("overlay mirror failed: {0}", ex.Message); }

                return cached;
            } catch (Exception ex) { Log("build failed: {0}", ex.Message); return null; }
        }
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

    static int RunTool(string exe, string args, string cwd)
    {
        var psi = new ProcessStartInfo(exe, args);
        psi.WorkingDirectory = cwd;
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        using (var p = Process.Start(psi)) {
            string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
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
            if (wads.Length == 0) return;
            string champ = Path.GetFileName(wads[0]);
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
        Log("game={0}", game);
        Log("league root={0} lockfile={1}", LeagueRootFromConfig() ?? "?", FindLockfile() ?? "none");
        Log("tools dir={0}", ToolsDir);
        Directory.CreateDirectory(Work);
        Directory.CreateDirectory(OverlayCache);

        StartPushServer();
        StartWorker();

        // Idle loop: poll LCU when credentials happen to be readable.
        string injectedFor = null;
        int beat = 0;
        while (!_stop) {
            Thread.Sleep(1500);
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
            lock (QueueLock) { Queue.Add(new KeyValuePair<string, int[]>(key, new[] { champ, skin })); }
            injectedFor = key;
        }
        return 0;
    }
}
