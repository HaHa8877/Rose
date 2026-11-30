// Rose Cslol Injector - the Aatrox-style injection leg, but built on Rose's own library.
// Rose's stock injection goes Rose -> ltk_launcher.exe -> LTK Manager -> ltk_patcher_dll,
// and that patcher cannot install its integrity hook on the Tencent/ACE client
// ("ossl: .rdata section not found", every PE section renamed to .ace).
// This injector instead does what Aatrox does: mod-tools mkoverlay + runoverlay (cslol-dll
// hooks CreateFileA to redirect wad reads), which never touches game code integrity.
//
// Selection source: Rose's own UI writes %LOCALAPPDATA%\Rose\historic.json (championId -> skinId).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Threading;

static class RoseCslolInjector
{
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string RoseDir = Path.Combine(Local, "Rose");
    static readonly string ToolsDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    static readonly string ModTools = Path.Combine(ToolsDir, "mod-tools.exe");
    static readonly string WadExtract = Path.Combine(ToolsDir, "wad-extract.exe");
    static readonly string WadMake = Path.Combine(ToolsDir, "wad-make.exe");
    static readonly string Overlay = Path.Combine(RoseDir, "cslol-bridge", "overlay");
    static readonly string Work = Path.Combine(RoseDir, "cslol-bridge", "work");
    static readonly string LogPath = Path.Combine(RoseDir, "cslol-bridge", "injector.log");

    static void Log(string fmt, params object[] a)
    {
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | " + string.Format(fmt, a);
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
            File.AppendAllText(LogPath, line + Environment.NewLine, new UTF8Encoding(false));
        } catch { }
        Console.WriteLine("[rose-cslol] " + string.Format(fmt, a));
    }

    static Dictionary<string, string> ReadIni()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string p = Path.Combine(RoseDir, "config.ini");
        if (!File.Exists(p)) return d;
        string text;
        byte[] bytes = File.ReadAllBytes(p);
        string utf8 = Encoding.UTF8.GetString(bytes);
        text = utf8.IndexOf('\uFFFD') >= 0 ? Encoding.GetEncoding(936).GetString(bytes) : utf8;
        foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')) {
            string s = raw.Trim();
            if (s.Length == 0 || s[0] == '[' || s[0] == ';' || s[0] == '#') continue;
            int i = s.IndexOf('=');
            if (i > 0) d[s.Substring(0, i).Trim()] = s.Substring(i + 1).Trim();
        }
        return d;
    }

    static string FindGameDir()
    {
        var cfg = ReadIni();
        var cands = new List<string>();
        foreach (string k in new[] { "leaguepath", "gamepath", "clientpath" }) {
            string v;
            if (!cfg.TryGetValue(k, out v) || v.Length == 0) continue;
            cands.Add(v);
            cands.Add(Path.Combine(v, "Game"));
            cands.Add(Path.Combine(v, "..", "Game"));
        }
        foreach (string c in cands) {
            try {
                string full = Path.GetFullPath(c);
                if (File.Exists(Path.Combine(full, "League of Legends.exe"))) return full;
            } catch { }
        }
        return null;
    }

    static string FindLockfile()
    {
        var cfg = ReadIni();
        var cands = new List<string>();
        string lp;
        if (cfg.TryGetValue("leaguepath", out lp) && lp.Length > 0) {
            cands.Add(Path.Combine(lp, "lockfile"));
            cands.Add(Path.Combine(lp, "..", "lockfile"));
            cands.Add(Path.Combine(lp, "..", "LeagueClient", "lockfile"));
        }
        cands.Add(@"D:\wegameapps\英雄联盟\LeagueClient\lockfile");
        foreach (string c in cands) {
            try { if (File.Exists(c) && new FileInfo(c).Length > 10) return c; } catch { }
        }
        return null;
    }

    static int[] ReadLcuAuth(string lockfile)
    {
        try {
            string[] p = File.ReadAllText(lockfile).Trim().Split(':');
            if (p.Length < 4) return null;
            return new int[] { int.Parse(p[2]) };
        } catch { return null; }
    }

    static string LcuGet(string lockfile, string path)
    {
        try {
            string[] p = File.ReadAllText(lockfile).Trim().Split(':');
            int port = int.Parse(p[2]);
            string pass = p[3];
            ServicePointManager.ServerCertificateValidationCallback = (a, b, c, d) => true;
            var req = (HttpWebRequest)WebRequest.Create("https://127.0.0.1:" + port + path);
            req.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("riot:" + pass));
            req.Timeout = 2500;
            req.ServerCertificateValidationCallback = (a, b, c, d) => true;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream()))
                return sr.ReadToEnd();
        } catch { return null; }
    }

    // Rose reads the LCU credentials from the client process command line ("Source: client process").
    // Fall back to that when the lockfile is empty (WeGame builds often leave it at 0 bytes).
    static string[] ProcessCreds()
    {
        try {
            var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT CommandLine FROM Win32_Process WHERE Name = 'LeagueClientUx.exe'");
            foreach (System.Management.ManagementObject mo in searcher.Get()) {
                string cl = mo["CommandLine"] as string;
                if (cl == null) continue;
                string port = null, token = null;
                foreach (string tok in cl.Split(' ')) {
                    if (tok.StartsWith("--app-port=")) port = tok.Substring(11).Trim('"');
                    else if (tok.StartsWith("--remoting-auth-token=")) token = tok.Substring(22).Trim('"');
                }
                if (port != null && token != null) return new string[] { port, token };
            }
        } catch { }
        return null;
    }

    static int ChampionFromProcessCreds()
    {
        string[] c = ProcessCreds();
        if (c == null) return 0;
        try {
            ServicePointManager.ServerCertificateValidationCallback = (a, b, d, e) => true;
            var req = (HttpWebRequest)WebRequest.Create("https://127.0.0.1:" + c[0] + "/lol-champ-select/v1/session");
            req.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("riot:" + c[1]));
            req.Timeout = 2500;
            req.ServerCertificateValidationCallback = (a, b, d, e) => true;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream())) {
                string json = sr.ReadToEnd();
                int i = json.IndexOf("\"championId\":");
                while (i >= 0) {
                    int j = i + 13, end = j;
                    while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '-')) end++;
                    int v;
                    if (end > j && int.TryParse(json.Substring(j, end - j), out v) && v > 0) return v;
                    i = json.IndexOf("\"championId\":", i + 1);
                }
            }
        } catch { }
        return 0;
    }

    static int ChampionInSelect(string lockfile)
    {
        string json = LcuGet(lockfile, "/lol-champ-select/v1/session");
        if (json == null) return 0;
        int i = json.IndexOf("\"championId\":");
        while (i >= 0) {
            int j = i + 13;
            int end = j;
            while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '-')) end++;
            int v;
            if (end > j && int.TryParse(json.Substring(j, end - j), out v) && v > 0) return v;
            i = json.IndexOf("\"championId\":", i + 1);
        }
        return 0;
    }

    static Dictionary<int, int> ReadHistoric()
    {
        var d = new Dictionary<int, int>();
        string p = Path.Combine(RoseDir, "historic.json");
        if (!File.Exists(p)) return d;
        try {
            string json = File.ReadAllText(p, Encoding.UTF8);
            int i = 0;
            while (i < json.Length) {
                int q1 = json.IndexOf('"', i); if (q1 < 0) break;
                int q2 = json.IndexOf('"', q1 + 1); if (q2 < 0) break;
                int colon = json.IndexOf(':', q2); if (colon < 0) break;
                int end = colon + 1;
                while (end < json.Length && (char.IsDigit(json[end]) || json[end] == ' ' || json[end] == '-' || json[end] == '\n' || json[end] == '\r')) end++;
                int champ, skin;
                if (int.TryParse(json.Substring(q1 + 1, q2 - q1 - 1), out champ)
                    && int.TryParse(json.Substring(colon + 1, end - colon - 1).Trim(), out skin)) d[champ] = skin;
                i = end;
            }
        } catch { }
        return d;
    }

    // Push channel: the in-client Rose plugin knows the champion from LCU; it POSTs here.
    // This avoids needing LCU credentials (the WeGame client leaves LeagueClient\lockfile at 0 bytes).
    static void StartPushServer()
    {
        var th = new Thread(() => {
            var listener = new System.Net.HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:47312/");
            try { listener.Start(); Log("push server listening on 127.0.0.1:47312"); }
            catch (Exception ex) { Log("push server failed: {0}", ex.Message); return; }
            while (true) {
                try {
                    var ctx = listener.GetContext();
                    // The in-client plugin runs on the League client origin; allow it to read the reply.
                    ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
                    ctx.Response.Headers["Access-Control-Allow-Headers"] = "*";
                    if (ctx.Request.HttpMethod == "OPTIONS") { ctx.Response.StatusCode = 204; ctx.Response.Close(); continue; }
                    string q = ctx.Request.Url.Query;
                    int champ = QueryInt(q, "champ"), skin = QueryInt(q, "skin");
                    string body = "ok";
                    if (champ > 0) {
                        bool auto = false;
                        if (skin <= 0) {
                            var hist = ReadHistoric();
                            int s2; if (!hist.TryGetValue(champ, out s2)) s2 = 0;
                            skin = s2;
                            if (skin <= 0) {
                                // Rose has no selection for this champion (the champion was never
                                // opened in Rose skin list). Pick the newest downloaded skin so the
                                // user still sees a change instead of nothing.
                                skin = NewestLocalSkin(champ);
                                auto = true;
                            }
                        }
                        string key = champ + "/" + skin;
                        if (key != LastPushed) {
                            if (auto) Log("no Rose selection for champ {0} - auto skin={1}", champ, skin);
                            Log("push: champ={0} skin={1}", champ, skin);
                            LastPushed = key;
                        }
                        if (skin > 0) {
                            if (key != LastInjected) {
                                string ov = BuildOverlay(champ, skin);
                                if (ov != null) { StartInjector(ov); LastInjected = key; body = "injected"; }
                                else body = "overlay-failed";
                            } else body = "already";
                        } else body = "no-skin";
                    }
                    byte[] buf = Encoding.UTF8.GetBytes(body);
                    ctx.Response.ContentType = "text/plain; charset=utf-8";
                    ctx.Response.OutputStream.Write(buf, 0, buf.Length);
                    ctx.Response.Close();
                } catch (Exception ex) { Log("push error: {0}", ex.Message); }
            }
        });
        th.IsBackground = true; th.Start();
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

    static string BuildOverlay(int championId, int skinId)
    {
        string fantome = Path.Combine(RoseDir, "skins", championId.ToString(), skinId.ToString(), skinId + ".fantome");
        if (!File.Exists(fantome)) {
            // Rose remembers a skin the user picked but never downloaded; fall back to any local one.
            Log("fantome not found: {0} - looking for another local skin", fantome);
            string dir = Path.Combine(RoseDir, "skins", championId.ToString());
            if (Directory.Exists(dir)) {
                int best = 0;
                foreach (string d in Directory.GetDirectories(dir)) {
                    int n; if (!int.TryParse(Path.GetFileName(d), out n)) continue;
                    if (File.Exists(Path.Combine(d, n + ".fantome")) && n > best) best = n;
                }
                if (best > 0) { skinId = best; fantome = Path.Combine(dir, best.ToString(), best + ".fantome"); Log("fallback skin={0}", best); }
            }
            if (!File.Exists(fantome)) { Log("no local skin for champion {0}", championId); return null; }
        }
        try {
            string modsRoot = Path.Combine(Work, "mods");
            string modName = "rose_" + skinId;
            string modDir = Path.Combine(modsRoot, modName);
            if (Directory.Exists(modDir)) Directory.Delete(modDir, true);
            Directory.CreateDirectory(modDir);
            string stage = Path.Combine(Work, "stage_" + skinId);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            ZipFile.ExtractToDirectory(fantome, stage);
            foreach (string f in Directory.GetFiles(Path.Combine(stage, "WAD"), "*.wad.client")) {
                Directory.CreateDirectory(Path.Combine(modDir, "WAD"));
                File.Copy(f, Path.Combine(modDir, "WAD", Path.GetFileName(f)), true);
            }
            string metaSrc = Path.Combine(stage, "META");
            if (Directory.Exists(metaSrc)) {
                Directory.CreateDirectory(Path.Combine(modDir, "META"));
                foreach (string f in Directory.GetFiles(metaSrc)) File.Copy(f, Path.Combine(modDir, "META", Path.GetFileName(f)), true);
            }
            string game = FindGameDir();
            if (game == null) { Log("game dir not found"); return null; }
            TrySoundFix(game, modDir, skinId);
            if (Directory.Exists(Overlay)) Directory.Delete(Overlay, true);
            var psi = new ProcessStartInfo(ModTools, string.Format("mkoverlay mods \"{0}\" --game:\"{1}\" --mods:{2} --noTFT --ignoreConflict", Overlay, game, modName));
            psi.WorkingDirectory = Work;
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            using (var p = Process.Start(psi)) {
                string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                Log("mkoverlay exit={0} {1}", p.ExitCode, o.Replace("\r", " ").Replace("\n", " ").Trim());
            }
            string wad = Path.Combine(Overlay, "DATA", "FINAL", "Champions");
            if (!Directory.Exists(wad)) { Log("overlay not produced"); return null; }
            return Overlay;
        } catch (Exception ex) { Log("build failed: {0}", ex.Message); return null; }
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
            if (p.ExitCode != 0) Log("tool exit={0} {1} {2}", p.ExitCode, Path.GetFileName(exe), o.Replace("\r", " ").Replace("\n", " ").Trim());
            return p.ExitCode;
        }
    }

    // The fantome only ships the skin's sfx *events* bank renamed to the base
    // name, while the base wad keeps the base *audio* bank, so every sound
    // event points at media ids that do not exist -> silence. Copy the skin's
    // own audio bank in under the base name.
    static void TrySoundFix(string game, string modDir, int skinId)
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
            string cache = Path.Combine(Work, "game", champ);
            string marker = Path.Combine(cache, ".done");
            if (!File.Exists(marker)) {
                if (Directory.Exists(cache)) Directory.Delete(cache, true);
                string tmp = Path.Combine(Work, "game-tmp", champ);
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                string gwad = Path.Combine(game, "DATA", "FINAL", "Champions", champ + ".wad.client");
                if (!File.Exists(gwad)) { Log("soundfix: no game wad for {0}", champ); return; }
                Log("soundfix: extracting {0}", Path.GetFileName(gwad));
                if (RunTool(WadExtract, "\"" + gwad + "\" \"" + tmp + "\"", ToolsDir) != 0) return;
                // keep only the sound banks, the full extraction is hundreds of MB
                Directory.CreateDirectory(cache);
                int kept = 0;
                foreach (string f in Directory.GetFiles(tmp, "*_sfx_*.bnk", SearchOption.AllDirectories)) {
                    File.Copy(f, Path.Combine(cache, Path.GetFileName(f)), true);
                    kept++;
                }
                Directory.Delete(tmp, true);
                Log("soundfix: kept {0} sound banks for {1}", kept, champ);
                if (kept == 0) return;
                File.WriteAllText(marker, "1");
            }
            string want = low + "_skin" + num.ToString("D2") + "_sfx_audio.bnk";
            string hit = null;
            foreach (string f in Directory.GetFiles(cache, "*_sfx_audio.bnk", SearchOption.AllDirectories))
                if (Path.GetFileName(f).Equals(want, StringComparison.OrdinalIgnoreCase)) { hit = f; break; }
            if (hit == null) { Log("soundfix: {0} not in game wad", want); return; }
            string stage = Path.Combine(Work, "sndfix_" + skinId);
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            string dstDir = Path.Combine(stage, "assets", "sounds", "wwise2016", "sfx", "characters", low, "skins", "base");
            Directory.CreateDirectory(dstDir);
            File.Copy(hit, Path.Combine(dstDir, low + "_base_sfx_audio.bnk"), true);
            string outWad = Path.Combine(wadDir, "sndfix.wad.client");
            if (File.Exists(outWad)) File.Delete(outWad);
            if (RunTool(WadMake, "\"" + stage + "\" \"" + outWad + "\"", stage) != 0) return;
            Log("soundfix: {0} {1:N0} B -> sndfix.wad.client", Path.GetFileName(hit), new FileInfo(outWad).Length);
        } catch (Exception ex) { Log("soundfix failed: {0}", ex.Message); }
    }

    static long InjectorPid()
    {
        try {
            foreach (var p in Process.GetProcessesByName("mod-tools")) return p.Id;
        } catch { }
        return 0;
    }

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
        psi.RedirectStandardInput = true;   // runoverlay exits on stdin EOF/newline: keep it open
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        var p = new Process();
        p.StartInfo = psi;
        p.OutputDataReceived += (s, e) => { if (e.Data != null) Log("mt| " + e.Data); };
        p.ErrorDataReceived += (s, e) => { if (e.Data != null) Log("mt! " + e.Data); };
        p.Start();
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        Log("injector pid={0} overlay={1}", p.Id, overlay);
        return p.Id;
    }

    static string LastInjected = null;
    static string LastPushed = null;

    static int NewestLocalSkin(int championId)
    {
        try {
            string dir = Path.Combine(RoseDir, "skins", championId.ToString());
            if (!Directory.Exists(dir)) return 0;
            var dirs = Directory.GetDirectories(dir);
            Array.Sort(dirs, (a, b) => Directory.GetLastWriteTimeUtc(b).CompareTo(Directory.GetLastWriteTimeUtc(a)));
            foreach (string d in dirs) {
                int n; if (!int.TryParse(Path.GetFileName(d), out n)) continue;
                if (File.Exists(Path.Combine(d, n + ".fantome"))) return n;
            }
        } catch { }
        return 0;
    }

    static int Main(string[] args)
    {
        bool test = args.Length > 0 && args[0] == "--test";
        Log("start tools={0} args={1}", ToolsDir, string.Join(" ", args));
        try {
            var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            var pr = new System.Security.Principal.WindowsPrincipal(id);
            bool adm = pr.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            Log("elevated={0} user={1}", adm, id.Name);
            if (!adm) Log("WARNING: not elevated - runoverlay cannot inject into the elevated game; Rose must launch this");
        } catch (Exception ex) { Log("elevation check failed: {0}", ex.Message); }

        int champArg = 0, skinArg = 0;
        if (test && args.Length >= 3) { int.TryParse(args[1], out champArg); int.TryParse(args[2], out skinArg); }
        if (test) {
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

        StartPushServer();

        // Idle loop: also poll LCU when credentials happen to be readable.
        string injectedFor = null;
        int beat = 0;
        while (true) {
            Thread.Sleep(1500);
            string lockfile = FindLockfile();
            int champ = 0;
            if (lockfile != null) champ = ChampionInSelect(lockfile);
            if (champ <= 0) champ = ChampionFromProcessCreds();
            if (++beat % 40 == 0) Log("idle heartbeat: lockfile={0} champ={1}", lockfile ?? "none", champ);
            if (champ <= 0) { injectedFor = null; continue; }
            if (champ <= 0) { continue; }
            var hist = ReadHistoric();
            int skin;
            if (!hist.TryGetValue(champ, out skin) || skin <= 0) { Log("no Rose skin chosen for champion {0}", champ); }
            string key = champ + "/" + skin;
            if (key == injectedFor) continue;
            if (skin <= 0) continue;
            Log("champion {0} -> Rose skin {1}", champ, skin);
            string ov = BuildOverlay(champ, skin);
            if (ov != null) {
                StartInjector(ov);
                injectedFor = key;
            }
            Thread.Sleep(2000);
        }
    }
}
