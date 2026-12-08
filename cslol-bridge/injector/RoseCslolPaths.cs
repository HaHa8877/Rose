using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// Every path the injector needs, resolved once, with no hardcoded install dirs.
//
// The rules are deliberately narrow (see specs/002 research R1-R4):
//   * the config file is the Rose one in %LOCALAPPDATA%\Rose\config.ini, with two
//     relative fallbacks for portable copies;
//   * the game / client / lockfile all derive from that config's leaguepath;
//   * when a value cannot be derived it is reported as missing instead of being
//     replaced by a guessed install directory - that guess is what broke on every machine
//     whose install lives somewhere else.
//
// `--probe` prints this profile as seven key=value lines and exits 3 when the game
// or the lockfile is missing, so Python and the probes read one contract instead of
// re-implementing the rules.

static class RosePaths
{
    public const string Missing = "missing";

    public sealed class Profile
    {
        public string Config;
        public string Game;
        public string Client;
        public string Lockfile;
        public string Tools;
        public string Pending;
        public string Overlay;
        public string Source = Missing;   // config | relative | missing

        public bool Complete { get { return Game != null && Lockfile != null; } }

        public string[] Lines()
        {
            return new[]
            {
                "config=" + (Config ?? Missing),
                "game=" + (Game ?? Missing),
                "client=" + (Client ?? Missing),
                "lockfile=" + (Lockfile ?? Missing),
                "tools=" + (Tools ?? Missing),
                "pending=" + (Pending ?? Missing),
                "overlay=" + (Overlay ?? Missing)
            };
        }
    }

    public static string LocalAppData
    {
        get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); }
    }

    public static string RoseDir { get { return Path.Combine(LocalAppData, "Rose"); } }

    public static string BridgeDir { get { return Path.Combine(RoseDir, "cslol-bridge"); } }

    public static IEnumerable<string> ConfigCandidates(string toolsDir)
    {
        yield return Path.Combine(RoseDir, "config.ini");
        if (!string.IsNullOrEmpty(toolsDir)) {
            yield return Path.GetFullPath(Path.Combine(toolsDir, "..", "..", "config.ini"));
            yield return Path.GetFullPath(Path.Combine(toolsDir, "..", "config.ini"));
        }
    }

    public static string FindConfig(string toolsDir)
    {
        // ROSE_CONFIG points at a throwaway copy. The probes use it so a test run can never
        // rewrite the config the running app depends on: on 2026-12-08 a probe left a fake
        // leaguepath behind and the next match built its overlay against %TEMP%.
        try {
            string forced = Environment.GetEnvironmentVariable("ROSE_CONFIG");
            if (!string.IsNullOrEmpty(forced) && File.Exists(forced)) return forced;
        } catch { }
        foreach (string c in ConfigCandidates(toolsDir)) {
            try { if (File.Exists(c)) return c; } catch { }
        }
        return null;
    }

    // Rose writes its ini with the ANSI code page (config.py uses mbcs), so read it
    // the same way: reading as UTF-8 mangles the Chinese install path.
    public static Dictionary<string, string> ReadIni(string configPath)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(configPath) || !File.Exists(configPath)) return d;
        try {
            foreach (string raw in File.ReadAllLines(configPath, Encoding.Default)) {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '[' || line[0] == ';' || line[0] == '#') continue;
                int i = line.IndexOf('=');
                if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
        } catch { }
        return d;
    }

    static string Existing(params string[] candidates)
    {
        foreach (string c in candidates) {
            if (string.IsNullOrEmpty(c)) continue;
            try { if (Directory.Exists(c)) return c; } catch { }
        }
        return null;
    }

    static string RootOf(string leaguePath)
    {
        if (string.IsNullOrEmpty(leaguePath)) return null;
        string game = Path.Combine(leaguePath, "Game");
        if (Directory.Exists(game)) return leaguePath;
        try {
            DirectoryInfo parent = Directory.GetParent(leaguePath);
            if (parent != null) return parent.FullName;
        } catch { }
        return leaguePath;
    }

    public static Profile Resolve(string toolsDir)
    {
        var p = new Profile { Tools = string.IsNullOrEmpty(toolsDir) ? null : toolsDir.TrimEnd('\\') };
        p.Pending = Path.Combine(BridgeDir, "pending.json");
        p.Overlay = Path.Combine(BridgeDir, "overlay-cache");

        p.Config = FindConfig(p.Tools);
        p.Source = p.Config == null ? Missing : "config";

        var ini = ReadIni(p.Config);
        string league, client;
        ini.TryGetValue("leaguepath", out league);
        ini.TryGetValue("clientpath", out client);

        string root = RootOf(league);
        if (root != null && Directory.Exists(root)) {
            p.Game = Existing(Path.Combine(root, "Game"), root);
            p.Client = Existing(client, Path.Combine(root, "LeagueClient"), root);
        } else if (!string.IsNullOrEmpty(league) && Directory.Exists(league)) {
            p.Game = league;
            p.Client = Existing(client, Path.Combine(league, "LeagueClient"), league);
        }

        if (p.Client != null) {
            string lockfile = Path.Combine(p.Client, "lockfile");
            if (File.Exists(lockfile)) p.Lockfile = lockfile;
        }
        if (p.Lockfile == null && p.Game != null) {
            try {
                DirectoryInfo parent = Directory.GetParent(p.Game);
                if (parent != null) {
                    string alt = Path.Combine(parent.FullName, "LeagueClient", "lockfile");
                    if (File.Exists(alt)) {
                        p.Lockfile = alt;
                        p.Client = Path.GetDirectoryName(alt);
                    }
                }
            } catch { }
        }
        return p;
    }
}
