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

    ChampionBankIndex(string champion, string root)
    {
        Champion = champion;
        Root = root;
    }

    public int Count { get { return _files.Count; } }
    public string IndexPath { get { return Path.Combine(Root, "index.json"); } }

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
        return Path.Combine(Root, Normalize(relPath).Replace('/', '\\'));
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
