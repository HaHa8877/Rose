using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RoseCslol
{
    /// <summary>
    /// One `copies` row of META/rose_sounds.json that lives in a locale wad.
    /// The mod does not ship the file: it names a path inside the game that already
    /// holds the skin's own audio ("from") and the path the game actually plays ("to").
    /// </summary>
    public sealed class VoiceCopy
    {
        public string From;
        public string To;
        public bool Localized;
    }

    /// <summary>
    /// Reads the voice-line instructions a skin mod carries and turns them into a wad
    /// that only holds the replaced entries.
    ///
    /// Why this exists: a mod can make Aatrox's model look like skin 33 while the game
    /// keeps playing skin 0's voice lines, because the lines are addressed by path and
    /// the path still says base. The mod author already wrote down which paths to swap
    /// (rose_sounds.json), but nothing in this bridge ever read them - skills were fixed,
    /// voice never was.
    /// </summary>
    public static class VoiceFix
    {
        public const string MetaRel = "META/rose_sounds.json";

        /// <summary>
        /// Parses the copies that carry `"localized": true`. A hand-rolled reader is
        /// enough here: the file is written by the mod author's tool, it is small, and
        /// the only fields that matter are three strings and one boolean.
        /// </summary>
        public static List<VoiceCopy> ReadLocalizedCopies(string modDir)
        {
            var list = new List<VoiceCopy>();
            try {
                string path = Path.Combine(modDir, "META", "rose_sounds.json");
                if (!File.Exists(path)) return list;
                string json = File.ReadAllText(path, Encoding.UTF8);
                int i = 0;
                while (true) {
                    int open = json.IndexOf('{', i);
                    if (open < 0) break;
                    int close = json.IndexOf('}', open);
                    if (close < 0) break;
                    string block = json.Substring(open, close - open + 1);
                    i = close + 1;
                    var copy = new VoiceCopy();
                    copy.From = Field(block, "from");
                    copy.To = Field(block, "to");
                    copy.Localized = block.IndexOf("\"localized\": true", StringComparison.OrdinalIgnoreCase) >= 0
                                  || block.IndexOf("\"localized\":true", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (copy.From != null && copy.To != null && copy.Localized) list.Add(copy);
                }
            } catch { }
            return list;
        }

        static string Field(string block, string name)
        {
            string key = "\"" + name + "\"";
            int at = block.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            int colon = block.IndexOf(':', at + key.Length);
            if (colon < 0) return null;
            int q1 = block.IndexOf('"', colon + 1);
            if (q1 < 0) return null;
            int q2 = block.IndexOf('"', q1 + 1);
            if (q2 < 0) return null;
            return block.Substring(q1 + 1, q2 - q1 - 1);
        }

        /// <summary>
        /// Finds the locale wad that actually contains the named path, and returns both
        /// the payload and the wad's file name. Returns null when no locale wad has it.
        /// </summary>
        public static byte[] ReadFromLocale(string gameDir, string champion, string path, out string wadName)
        {
            wadName = null;
            string dir = Path.Combine(gameDir, "DATA", "FINAL", "Champions");
            if (!Directory.Exists(dir)) return null;
            ulong hash = PathHash.Of(Normalise(path));
            string[] candidates;
            try {
                candidates = Directory.GetFiles(dir, champion + ".*.wad.client");
            } catch { return null; }
            foreach (string wad in candidates) {
                try {
                    using (var archive = WadArchive.Open(wad)) {
                        if (archive == null || !archive.Contains(hash)) continue;
                        byte[] plain;
                        string error;
                        if (!archive.TryRead(hash, out plain, out error) || plain == null) continue;
                        wadName = Path.GetFileName(wad);
                        return plain;
                    }
                } catch { }
            }
            return null;
        }

        /// <summary>
        /// The wad stores lower-case, forward-slash paths; the metadata is free to write
        /// them any way it likes.
        /// </summary>
        public static string Normalise(string path)
        {
            string p = (path ?? "").Replace('\\', '/').TrimStart('/');
            return p.ToLowerInvariant();
        }

        /// <summary>
        /// Stages the replaced entries under their `to` paths so wad-make can pack a wad
        /// that holds nothing else. Entry names inside the wad come from the file system
        /// layout, which is why the stage mirrors the full path.
        /// </summary>
        public static bool Stage(string gameDir, string champion, List<VoiceCopy> copies, string stageDir,
                                 out string wadName, out int written, out long bytes, out string error)
        {
            wadName = null; written = 0; bytes = 0; error = null;
            foreach (var copy in copies) {
                string foundWad;
                byte[] payload = ReadFromLocale(gameDir, champion, copy.From, out foundWad);
                if (payload == null) {
                    error = "no locale wad holds " + copy.From;
                    return false;
                }
                if (wadName == null) wadName = foundWad;
                else if (!string.Equals(wadName, foundWad, StringComparison.OrdinalIgnoreCase)) {
                    // Two copies from two locale wads would need two wads; the first one is
                    // kept and the rest reported, rather than silently packing a half fix.
                    error = "copies come from " + wadName + " and " + foundWad;
                    return false;
                }
                string rel = Normalise(copy.To);
                string dst = Path.Combine(stageDir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.WriteAllBytes(dst, payload);
                written++;
                bytes += payload.Length;
            }
            return written > 0;
        }

        public static string Describe(List<VoiceCopy> copies)
        {
            var sb = new StringBuilder();
            foreach (var copy in copies) {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(Path.GetFileName(Normalise(copy.To)));
            }
            return sb.ToString();
        }
    }
}
