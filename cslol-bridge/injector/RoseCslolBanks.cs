using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// The champion wad is a directory tree, and the tree *is* the game's lookup key: a
// sound bank is found by hashing its lower-case relative path. Flattening the
// extraction (what the first sound fix did, via Path.GetFileName) throws that key
// away, which is why a skin's own audio bank was never loaded by the game.
//
// ChampionBankIndex keeps every extracted path exactly as wad-extract wrote it, plus
// its byte size, and persists the list next to the extraction so a later run can
// resolve a bank without walking the disk again.
sealed class ChampionBankIndex
{
    const int Schema = 1;

    public string Champion { get; private set; }
    public string Root { get; private set; }

    readonly Dictionary<string, long> _files =
        new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

    // When the index comes straight from the game's wad, nothing is extracted up front:
    // _files holds every entry we can name, and a single entry is materialised to
    // _entryRoot only when something actually needs its bytes. This is what takes the
    // first build from 11-13 s (unpack 3,087 files) to a few tens of milliseconds.
    [NonSerialized] RoseCslol.WadArchive _wad;
    string _entryRoot;
    readonly object _materialiseLock = new object();

    ChampionBankIndex(string champion, string root)
    {
        Champion = champion;
        Root = root;
    }

    public int Count { get { return _files.Count; } }
    public string IndexPath { get { return Path.Combine(Root, "index.json"); } }
    public bool IsFromWad { get { return _wad != null; } }

    public static string Normalize(string relPath)
    {
        return relPath.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
    }

    // Builds the index from an already extracted tree (the tmp dir wad-extract wrote).
    public static ChampionBankIndex Scan(string champion, string extractedRoot)
    {
        var index = new ChampionBankIndex(champion, extractedRoot);
        if (!Directory.Exists(extractedRoot)) return index;
        foreach (string f in Directory.GetFiles(extractedRoot, "*", SearchOption.AllDirectories)) {
            string rel = f.Substring(extractedRoot.Length).TrimStart('\\', '/');
            if (rel.Equals("index.json.tmp", StringComparison.OrdinalIgnoreCase)) continue;
            if (rel.Equals("index.json", StringComparison.OrdinalIgnoreCase)) continue;
            index._files[Normalize(rel)] = new FileInfo(f).Length;
        }
        return index;
    }

    public bool TryGet(string relPath, out long size)
    {
        return _files.TryGetValue(Normalize(relPath), out size);
    }

    // Suffix match, because bank names are not consistent: most skins use
    // "<champ>_skinNN_sfx_audio.bnk" but mythic/jade mods prefix it
    // ("mode_jade_akali_skin301_sfx_audio.bnk").
    public string FindBySuffix(string suffix)
    {
        foreach (var kv in _files)
            if (kv.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return kv.Key;
        return null;
    }

    public string FindExactName(string fileName)
    {
        foreach (var kv in _files) {
            int slash = kv.Key.LastIndexOf('/');
            string name = slash < 0 ? kv.Key : kv.Key.Substring(slash + 1);
            if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase)) return kv.Key;
        }
        return null;
    }

    // Every indexed path, so a pairing pass can try all plausible providers instead of
    // betting on one guessed name (a mod may ask for a skin number it does not own).
    public List<string> Paths()
    {
        var list = new List<string>(_files.Keys);
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    public int CountBySuffix(string suffix)
    {
        int n = 0;
        foreach (var kv in _files)
            if (kv.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    public string AbsolutePath(string relPath)
    {
        string rel = Normalize(relPath);
        if (_wad != null) return Materialise(rel);
        return Path.Combine(Root, rel.Replace('/', '\\'));
    }

    // Pulls one entry out of the wad the first time it is asked for, and remembers it.
    // Bytes are returned through a file on disk because that is the shape the rest of
    // the pipeline already speaks (wad-make takes paths, Sha256File takes paths).
    string Materialise(string rel)
    {
        string target = Path.Combine(_entryRoot, rel.Replace('/', '\\'));
        if (File.Exists(target)) return target;
        lock (_materialiseLock) {
            if (File.Exists(target)) return target;
            ulong h = RoseCslol.PathHash.Of(rel);
            RoseCslol.WadEntry ent;
            if (!_wad.TryGetEntry(h, out ent)) return null;
            byte[] plain;
            string err;
            if (!_wad.TryRead(ent, out plain, out err)) {
                if (err != null) throw new InvalidOperationException("wad entry " + rel + ": " + err);
                return null;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string tmp = target + ".tmp";
            File.WriteAllBytes(tmp, plain);
            if (File.Exists(target)) File.Delete(target);
            File.Move(tmp, target);
            return target;
        }
    }

    // Builds the index from the wad's own table of contents. Path names come from two
    // places: the naming rules every champion follows (base + skin01..skin99 for sound
    // banks, per-skin loadscreens), and the hash table for anything with an irregular
    // name (mythic "mode_jade_*" banks). Existence is always confirmed against the TOC,
    // so a guessed name that the wad does not carry costs nothing.
    public static ChampionBankIndex FromWad(string champion, string wadPath, string entryRoot,
                                            Func<string, IEnumerable<string>> nameHints)
    {
        RoseCslol.WadArchive wad = RoseCslol.WadArchive.Open(wadPath);
        if (wad == null) return null;
        var index = new ChampionBankIndex(champion, entryRoot);
        index._wad = wad;
        index._entryRoot = entryRoot;

        string low = champion.ToLowerInvariant();
        foreach (string rel in SoundBankNames(low)) index.Offer(rel);
        foreach (string rel in LoadscreenNames(low)) index.Offer(rel);
        index.Offer("assets/characters/" + low + "/skins/base/" + low + ".skl");
        index.Offer("assets/characters/" + low + "/skins/base/" + low + ".skn");
        if (nameHints != null) {
            try { foreach (string rel in nameHints(low)) index.Offer(rel); } catch { }
        }
        return index.Count > 0 ? index : null;
    }

    // Adds rel only when the wad really carries it, so the index never claims a path
    // that would later fail to materialise.
    void Offer(string rel)
    {
        if (string.IsNullOrEmpty(rel)) return;
        string norm = Normalize(rel);
        if (_files.ContainsKey(norm)) return;
        ulong h = RoseCslol.PathHash.Of(norm);
        RoseCslol.WadEntry ent;
        if (!_wad.TryGetEntry(h, out ent)) return;
        _files[norm] = ent.RawSize;
    }

    static IEnumerable<string> SoundBankNames(string low)
    {
        const string sfx = "assets/sounds/wwise2016/sfx/characters/";
        yield return sfx + low + "/skins/base/" + low + "_base_sfx_audio.bnk";
        yield return sfx + low + "/skins/base/" + low + "_base_sfx_events.bnk";
        // Skin numbers run past 99 in the live data: 102, 103, 106, 116 and the mythic 301
        // all exist, and a mod's events bank can point at any of them. Stopping at 99 made
        // Akali 84107 fall back to "same as base" and go silent once the hash table was gone.
        for (int n = 1; n <= 399; n++) {
            string nn = n.ToString("D2");
            string dir = sfx + low + "/skins/skin" + nn + "/";
            yield return dir + low + "_skin" + nn + "_sfx_audio.bnk";
            yield return dir + low + "_skin" + nn + "_sfx_events.bnk";
        }
    }

    static IEnumerable<string> LoadscreenNames(string low)
    {
        const string root = "assets/characters/";
        yield return root + low + "/skins/base/" + low + "loadscreen.tex";
        yield return root + low + "/skins/base/" + low + "loadscreen_le.tex";
        for (int n = 1; n <= 399; n++) {
            string nn = n.ToString("D2");
            string dir = root + low + "/skins/skin" + nn + "/";
            yield return dir + low + "loadscreen_" + nn + ".tex";
            yield return dir + low + "loadscreen_" + nn + "_le.tex";
        }
    }

    public void Close()
    {
        if (_wad != null) { _wad.Close(); _wad = null; }
    }

    // index.json lives inside the tree but is filtered by Scan/Load, so a rebuild is
    // idempotent.
    public void Save()
    {
        var sb = new StringBuilder();
        sb.Append("{\"schema\":").Append(Schema)
          .Append(",\"champion\":\"").Append(Champion).Append("\",\"files\":{");
        bool first = true;
        foreach (var kv in _files) {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"').Append(kv.Key).Append("\":").Append(kv.Value);
        }
        sb.Append("}}");
        string tmp = IndexPath + ".tmp";
        File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
        if (File.Exists(IndexPath)) File.Delete(IndexPath);
        File.Move(tmp, IndexPath);
    }

    public static ChampionBankIndex Load(string champion, string extractedRoot)
    {
        var probe = new ChampionBankIndex(champion, extractedRoot);
        if (!File.Exists(probe.IndexPath)) return null;
        try {
            string json = File.ReadAllText(probe.IndexPath, Encoding.UTF8);
            if (json.IndexOf("\"schema\":" + Schema, StringComparison.OrdinalIgnoreCase) < 0) return null;
            int files = json.IndexOf("\"files\":", StringComparison.OrdinalIgnoreCase);
            if (files < 0) return null;
            int idx = json.IndexOf('{', files);
            if (idx < 0) return null;
            idx++;
            var index = new ChampionBankIndex(champion, extractedRoot);
            while (true) {
                int q1 = json.IndexOf('"', idx);
                if (q1 < 0) break;
                int q2 = json.IndexOf('"', q1 + 1);
                if (q2 < 0) break;
                int colon = json.IndexOf(':', q2 + 1);
                if (colon < 0) break;
                int end = colon + 1;
                while (end < json.Length && json[end] == ' ') end++;
                long size = 0;
                while (end < json.Length && json[end] >= '0' && json[end] <= '9') {
                    size = size * 10 + (json[end] - '0');
                    end++;
                }
                index._files[Normalize(json.Substring(q1 + 1, q2 - q1 - 1))] = size;
                idx = colon + 1;
            }
            return index.Count > 0 ? index : null;
        } catch { return null; }
    }
}
