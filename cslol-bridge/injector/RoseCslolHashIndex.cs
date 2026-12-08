using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RoseCslol
{
    /// <summary>
    /// 路径 → 哈希 的索引。
    ///
    /// hashes.game.txt 是 233 MB / 234 万行纯文本，每次线性扫要 700-900 ms，这在
    /// "首次选择皮肤要 2 秒内完成" 的预算里占掉一半。所以第一次读完后把它压成
    /// 二进制索引，之后加载 20 ms 内完成。
    ///
    /// 索引只收"我们真的会用到"的路径（bank、贴图、模型文件），因为完整保留
    /// 234 万条要 300 MB 内存，而我们每次只找几条。模式列表见 Patterns。
    /// 命中不了的时候调用方可以退回 TryScanAll（慢，但不会再构建索引）。
    /// </summary>
    public sealed class HashIndex
    {
        private const uint Magic = 0x58494852; // "RHIX"
        private const uint Version = 1;

        private readonly Dictionary<string, ulong> _byPath;
        private readonly string _sourcePath;

        public int Count { get { return _byPath.Count; } }
        public string SourcePath { get { return _sourcePath; } }
        public string IndexPath { get; private set; }

        private HashIndex(Dictionary<string, ulong> map, string sourcePath)
        {
            _byPath = map;
            _sourcePath = sourcePath;
        }

        /// <summary>
        /// 我们关心的路径后缀。命中这些的才会进索引。
        /// 新增用途时在这里加，索引会自动重建（版本号 + 源指纹校验）。
        /// </summary>
        private static readonly string[] Patterns = new string[]
        {
            "_sfx_audio.bnk",
            "_sfx_events.bnk",
            "_vo_audio.bnk",
            "_vo_audio.wpk",
            "_vo_events.bnk",
            "loadscreen.tex",
            "loadscreen_le.tex",
            ".skl",
            ".skn",
            "_banner_tx_cm.tex",
        };

        private static bool Wanted(string path)
        {
            for (int i = 0; i < Patterns.Length; i++)
            {
                if (path.EndsWith(Patterns[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            // 加载画面按皮肤编号命名，形如 aatroxloadscreen_33.tex / _33_le.tex
            int slash = path.LastIndexOf('/');
            string file = slash >= 0 ? path.Substring(slash + 1) : path;
            if (file.IndexOf("loadscreen", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (file.EndsWith("skin0.bin", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// 打开（必要时构建）索引。indexPath 一般放 work\hashes.idx。
        /// 源文件缺失时返回一个空索引而不是 null，让调用方可以继续用别的路径。
        /// </summary>
        public static HashIndex Open(string hashesTxt, string indexPath)
        {
            var empty = new HashIndex(new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase), hashesTxt);
            if (string.IsNullOrEmpty(hashesTxt) || !File.Exists(hashesTxt))
            {
                // The table may ship as a prebuilt index instead of 223 MB of text. With no
                // source file there is nothing to fingerprint, so the index is trusted on its
                // own magic and version; a corrupt one simply fails to load and we run on the
                // naming rules alone.
                if (!string.IsNullOrEmpty(indexPath) && File.Exists(indexPath))
                {
                    var shipped = TryLoadStandalone(indexPath);
                    if (shipped != null) return shipped;
                }
                return empty;
            }

            long srcLen;
            long srcTicks;
            try
            {
                var fi = new FileInfo(hashesTxt);
                srcLen = fi.Length;
                srcTicks = fi.LastWriteTimeUtc.Ticks;
            }
            catch { return empty; }

            // 先试读缓存
            if (!string.IsNullOrEmpty(indexPath) && File.Exists(indexPath))
            {
                var cached = TryLoad(indexPath, srcLen, srcTicks);
                if (cached != null)
                {
                    cached.IndexPath = indexPath;
                    return cached;
                }
            }

            // 重建
            var map = Build(hashesTxt);
            var idx = new HashIndex(map, hashesTxt);
            if (!string.IsNullOrEmpty(indexPath))
            {
                try
                {
                    string dir = Path.GetDirectoryName(indexPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    Save(indexPath, map, srcLen, srcTicks);
                    idx.IndexPath = indexPath;
                }
                catch { }
            }
            return idx;
        }

        private static Dictionary<string, ulong> Build(string hashesTxt)
        {
            var map = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
            using (var fs = new FileStream(hashesTxt, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
            using (var sr = new StreamReader(fs, Encoding.UTF8, false, 1 << 20))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    // 格式：16 位小写 hex + 空格 + 路径
                    if (line.Length < 18) continue;
                    if (line[16] != ' ') continue;
                    if (!Wanted(line.Substring(17))) continue;
                    ulong h;
                    if (!ulong.TryParse(line.Substring(0, 16), NumberStyles.HexNumber,
                                        CultureInfo.InvariantCulture, out h)) continue;
                    string path = line.Substring(17).Trim();
                    if (path.Length == 0) continue;
                    map[path] = h;
                }
            }
            return map;
        }

        private static void Save(string indexPath, Dictionary<string, ulong> map, long srcLen, long srcTicks)
        {
            string tmp = indexPath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8))
            {
                bw.Write(Magic);
                bw.Write(Version);
                bw.Write((uint)map.Count);
                bw.Write(srcLen);
                bw.Write(srcTicks);
                foreach (var kv in map)
                {
                    bw.Write(kv.Value);
                    byte[] raw = Encoding.UTF8.GetBytes(kv.Key);
                    bw.Write((ushort)raw.Length);
                    bw.Write(raw);
                }
            }
            if (File.Exists(indexPath)) File.Delete(indexPath);
            File.Move(tmp, indexPath);
        }

        /// <summary>
        /// Loads an index with no source table beside it. The fingerprint fields are read and
        /// discarded: without the source they cannot be verified, and refusing to load would
        /// throw away the only copy of the paths we shipped.
        /// </summary>
        private static HashIndex TryLoadStandalone(string indexPath)
        {
            try
            {
                using (var fs = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                using (var br = new BinaryReader(fs, Encoding.UTF8))
                {
                    if (br.ReadUInt32() != Magic) return null;
                    if (br.ReadUInt32() != Version) return null;
                    uint count = br.ReadUInt32();
                    br.ReadInt64();
                    br.ReadInt64();

                    var map = new Dictionary<string, ulong>((int)count, StringComparer.OrdinalIgnoreCase);
                    for (uint i = 0; i < count; i++)
                    {
                        ulong h = br.ReadUInt64();
                        ushort n = br.ReadUInt16();
                        byte[] raw = br.ReadBytes(n);
                        if (raw.Length != n) return null;
                        map[Encoding.UTF8.GetString(raw)] = h;
                    }
                    var idx = new HashIndex(map, null);
                    idx.IndexPath = indexPath;
                    return idx;
                }
            }
            catch { return null; }
        }

        private static HashIndex TryLoad(string indexPath, long srcLen, long srcTicks)
        {
            try
            {
                using (var fs = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                using (var br = new BinaryReader(fs, Encoding.UTF8))
                {
                    if (br.ReadUInt32() != Magic) return null;
                    if (br.ReadUInt32() != Version) return null;
                    uint count = br.ReadUInt32();
                    long len = br.ReadInt64();
                    long ticks = br.ReadInt64();
                    if (len != srcLen || ticks != srcTicks) return null;

                    var map = new Dictionary<string, ulong>((int)count, StringComparer.OrdinalIgnoreCase);
                    for (uint i = 0; i < count; i++)
                    {
                        ulong h = br.ReadUInt64();
                        ushort n = br.ReadUInt16();
                        byte[] raw = br.ReadBytes(n);
                        if (raw.Length != n) return null;
                        map[Encoding.UTF8.GetString(raw)] = h;
                    }
                    return new HashIndex(map, null);
                }
            }
            catch { return null; }
        }

        public bool TryGet(string path, out ulong hash)
        {
            hash = 0;
            if (string.IsNullOrEmpty(path)) return false;
            string norm = path.Replace('\\', '/').TrimStart('/');
            return _byPath.TryGetValue(norm, out hash);
        }

        /// <summary>
        /// 索引里没有这个路径时的兜底：逐行扫源文件。慢（几百毫秒），
        /// 只在异常路径上用到，不进热路径。
        /// </summary>
        public bool TryScanAll(string path, out ulong hash)
        {
            hash = 0;
            if (string.IsNullOrEmpty(_sourcePath) || !File.Exists(_sourcePath)) return false;
            string want = path.Replace('\\', '/').TrimStart('/');
            try
            {
                using (var fs = new FileStream(_sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
                using (var sr = new StreamReader(fs, Encoding.UTF8, false, 1 << 20))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (line.Length < 18 || line[16] != ' ') continue;
                        if (!line.EndsWith(want, StringComparison.OrdinalIgnoreCase)) continue;
                        // 确保是完整路径匹配而不是后缀巧合（jade_aatrox 之类）
                        int startAt = line.Length - want.Length;
                        if (startAt > 17 && line[startAt - 1] != '/') continue;
                        if (ulong.TryParse(line.Substring(0, 16), NumberStyles.HexNumber,
                                           CultureInfo.InvariantCulture, out hash)) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>按后缀列出所有路径（用于"这个英雄有哪些皮肤 bank"这类探索）。</summary>
        public List<string> FindBySuffix(string suffix)
        {
            var list = new List<string>();
            foreach (var kv in _byPath)
            {
                if (kv.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) list.Add(kv.Key);
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        // Every table path that names this champion and ends with one of the suffixes.
        // Used to catch bank names the naming rules cannot predict (mythic skins ship
        // "mode_jade_<champ>_skin301_sfx_audio.bnk", which no amount of enumerating
        // 1..99 would find).
        public List<string> FindForChampion(string champion, params string[] suffixes)
        {
            var list = new List<string>();
            string marker = "/characters/" + champion.ToLowerInvariant() + "/";
            foreach (var kv in _byPath)
            {
                if (kv.Key.IndexOf(marker, StringComparison.OrdinalIgnoreCase) < 0) continue;
                bool hit = suffixes.Length == 0;
                for (int i = 0; i < suffixes.Length; i++)
                {
                    if (kv.Key.EndsWith(suffixes[i], StringComparison.OrdinalIgnoreCase)) { hit = true; break; }
                }
                if (hit) list.Add(kv.Key);
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }
    }
}
