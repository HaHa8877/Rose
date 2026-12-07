using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace RoseCslol
{
    /// <summary>
    /// One entry of a wad TOC. Field meanings were established by probing real game
    /// files (see specs/005-fast-skin-swap/research.md R1).
    ///
    /// The 32-byte record layout is:
    ///   +0  u64 path hash (same hash space as hashes.game.txt)
    ///   +8  u32 data offset from file start
    ///   +12 u32 stored size (bytes on disk)
    ///   +16 u32 raw size (bytes after decoding)
    ///
    /// We deliberately ignore the trailing bytes. Probing showed the type field is
    /// not stable across entries (some carry unrelated values), so the decoder is
    /// chosen by inspecting the payload instead: a zstd frame starts with
    /// 28 B5 2F FD, everything else is stored verbatim.
    /// </summary>
    public struct WadEntry
    {
        public ulong Hash;
        public uint Offset;
        public uint StoredSize;
        public uint RawSize;
        /// <summary>0 = stored verbatim, 3 = zstd. Anything else means the field
        /// was garbage and the value here was derived from the sizes.</summary>
        public uint Type;
        /// <summary>The type field exactly as the source wad spells it. The game
        /// rejects a wad whose header no longer matches what it wrote, so anything
        /// that copies entries has to carry this value through untouched, garbage
        /// and all.</summary>
        public uint RawType;
        /// <summary>Per entry checksum the writer copies through untouched; we
        /// never recompute it.</summary>
        public ulong Check;

        public bool IsEmpty { get { return Hash == 0 && StoredSize == 0 && RawSize == 0; } }
    }

    /// <summary>
    /// Read-only view of a League wad. Opens the file shared so the game can keep
    /// reading it, locates the TOC once, and decodes single entries on demand.
    ///
    /// This replaces the old "run wad-extract and dump every file" path, which cost
    /// 11-13 s per champion because it writes 3,000+ files we almost never use.
    /// </summary>
    public sealed class WadArchive : IDisposable
    {
        private FileStream _stream;
        private byte[] _head;            // TOC区 + 少量数据窗口，用于免重复 seek
        private Dictionary<ulong, WadEntry> _byHash;
        private WadEntry[] _entries;

        public string Path { get; private set; }
        public long FileSize { get; private set; }
        public int TocStart { get; private set; }
        public int Count { get { return _entries == null ? 0 : _entries.Length; } }

        /// <summary>Every entry in table order, including the ones whose path name could
        /// not be recovered. Duplicate hashes appear once (the first occurrence).</summary>
        public IEnumerable<WadEntry> Entries
        {
            get
            {
                if (_byHash == null) yield break;
                foreach (WadEntry e in _entries) {
                    WadEntry first;
                    if (_byHash.TryGetValue(e.Hash, out first) && first.Offset == e.Offset) yield return e;
                }
            }
        }
        public bool IsOpen { get { return _stream != null; } }

        /// <summary>TOC 结束位置；数据区从这里往后。</summary>
        public int TocEnd { get { return TocStart + Count * 32; } }

        private WadArchive() { }

        public static WadArchive Open(string path)
        {
            var w = new WadArchive();
            try
            {
                w.Path = path;
                w._stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                                           FileShare.ReadWrite | FileShare.Delete);
                w.FileSize = w._stream.Length;
                if (w.FileSize < 64)
                {
                    w.Close();
                    return null;
                }

                // 头部 + TOC 上限。TOC 最大见过 99 KB（3,087 条），留 512 KB 余量。
                int headLen = (int)Math.Min(w.FileSize, 512 * 1024);
                w._head = new byte[headLen];
                int got = 0;
                while (got < headLen)
                {
                    int n = w._stream.Read(w._head, got, headLen - got);
                    if (n <= 0) break;
                    got += n;
                }
                if (got < headLen) Array.Resize(ref w._head, got);

                w.LocateToc();
                if (w.Count <= 0)
                {
                    w.Close();
                    return null;
                }
                return w;
            }
            catch
            {
                w.Close();
                return null;
            }
        }

        public static bool LooksLikeWad(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                                               FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length < 4) return false;
                    return fs.ReadByte() == 'R' && fs.ReadByte() == 'W';
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// TOC 起点因文件而异（Aatrox 主 wad 是 272，语言 wad 也是 272，但别的文件
        /// 见过 304/560），不能写死。做法：从 0 到 1024 每 16 字节试一次，按
        /// "能连续解析出多少条合法记录"打分，取最多者。
        ///
        /// 合法判据只用 offset/size 的自洽性，不看 type 字段：
        ///   - 数据必须落在 TOC 之后
        ///   - offset + stored &lt;= 文件大小
        ///   - 非零大小
        /// 解析在第一条不合法的记录处停下，所以错位的起点会立刻得到 0-1 条。
        /// </summary>
        private void LocateToc()
        {
            int bestStart = -1;
            List<WadEntry> best = null;
            for (int start = 0; start <= 1024; start += 16)
            {
                List<WadEntry> list = TryParseToc(start);
                if (best == null || list.Count > best.Count)
                {
                    best = list;
                    bestStart = start;
                }
            }
            if (best == null || best.Count == 0)
            {
                _entries = new WadEntry[0];
                _byHash = new Dictionary<ulong, WadEntry>();
                TocStart = 0;
                return;
            }

            TocStart = bestStart;
            _entries = best.ToArray();
            _byHash = new Dictionary<ulong, WadEntry>(_entries.Length);
            for (int i = 0; i < _entries.Length; i++)
            {
                // 同一 hash 出现多次时以第一条为准（后面的是子块/别名，我们只取首块）
                if (!_byHash.ContainsKey(_entries[i].Hash)) _byHash[_entries[i].Hash] = _entries[i];
            }
        }

        private List<WadEntry> TryParseToc(int start)
        {
            var list = new List<WadEntry>();
            int p = start;
            while (p + 32 <= _head.Length)
            {
                ulong h = ReadU64(_head, p);
                uint off = ReadU32(_head, p + 8);
                uint stored = ReadU32(_head, p + 12);
                uint raw = ReadU32(_head, p + 16);

                if (h == 0 || stored == 0 || raw == 0) break;
                if ((long)off + (long)stored > FileSize) break;
                // 数据必须在 TOC 之后：用"当前条数已知的 TOC 尾部"作下限
                long minOff = (long)start + (long)list.Count * 32 + 32;
                if ((long)off < minOff) break;
                if (stored > 512u * 1024u * 1024u) break;
                if (raw > 512u * 1024u * 1024u) break;

                WadEntry e;
                e.Hash = h;
                e.Offset = off;
                e.StoredSize = stored;
                e.RawSize = raw;
                // type 字段在游戏 bank 里可能是垃圾值，只在明显合法时采用；
                // 真正判断压缩与否由 DecodeStored 看 zstd 帧头决定。
                uint t = ReadU32(_head, p + 20);
                e.RawType = t;
                e.Type = t <= 3 ? t : (stored == raw ? 0u : 3u);
                e.Check = ReadU64(_head, p + 24);
                list.Add(e);
                p += 32;
            }
            return list;
        }

        public bool Contains(ulong hash) { return _byHash != null && _byHash.ContainsKey(hash); }

        public bool TryGetEntry(ulong hash, out WadEntry entry)
        {
            entry = default(WadEntry);
            if (_byHash == null) return false;
            return _byHash.TryGetValue(hash, out entry);
        }

        /// <summary>
        /// 读出条目的磁盘字节，**不做解码**。用于"把这份数据原样搬到另一个 wad"
        /// 的场景（音效 bank、台词 .wpk）：内容是同一个 zstd 帧，搬过去游戏照样能读，
        /// 不需要我们解压再压回去。
        /// </summary>
        public bool TryReadStored(ulong hash, out byte[] stored)
        {
            stored = null;
            WadEntry e;
            if (!TryGetEntry(hash, out e)) return false;
            return TryReadStored(e, out stored);
        }

        public bool TryReadStored(WadEntry e, out byte[] stored)
        {
            stored = null;
            if (_stream == null) return false;
            try
            {
                _stream.Seek(e.Offset, SeekOrigin.Begin);
                byte[] buf = new byte[e.StoredSize];
                int got = 0;
                while (got < buf.Length)
                {
                    int n = _stream.Read(buf, got, buf.Length - got);
                    if (n <= 0) return false;
                    got += n;
                }
                stored = buf;
                return true;
            }
            catch { return false; }
        }

        /// <summary>读出并解码成明文。zstd 帧自动识别，其余按原样返回。</summary>
        public bool TryRead(ulong hash, out byte[] plain, out string error)
        {
            error = null;
            plain = null;
            WadEntry e;
            if (!TryGetEntry(hash, out e))
            {
                error = "entry-not-found";
                return false;
            }
            return TryRead(e, out plain, out error);
        }

        public bool TryRead(WadEntry e, out byte[] plain, out string error)
        {
            error = null;
            plain = null;
            byte[] stored;
            if (!TryReadStored(e, out stored))
            {
                error = "read-failed";
                return false;
            }
            return DecodeStored(stored, e.RawSize, out plain, out error);
        }

        /// <summary>
        /// 把磁盘字节还原成明文。csz == usz 的条目是裸存（.wpk 走这条路径），
        /// 直接返回；其余看 magic 决定是否走 zstd。
        /// </summary>
        public static bool DecodeStored(byte[] stored, uint rawSize, out byte[] plain, out string error)
        {
            error = null;
            plain = null;
            if (stored == null) { error = "null"; return false; }
            if (stored.Length == rawSize)
            {
                plain = stored;
                return true;
            }
            if (!Zstd.LooksLikeFrame(stored))
            {
                error = "not-a-zstd-frame (stored " + stored.Length + ", raw " + rawSize + ")";
                return false;
            }
            if (!Zstd.Available)
            {
                error = "zstd-unavailable";
                return false;
            }
            byte[] outBuf;
            string zerr;
            if (!Zstd.TryDecompress(stored, (int)rawSize, out outBuf, out zerr))
            {
                error = "zstd: " + zerr;
                return false;
            }
            if (outBuf.Length != rawSize)
            {
                error = "size-mismatch (got " + outBuf.Length + ", want " + rawSize + ")";
                return false;
            }
            plain = outBuf;
            return true;
        }

        internal static uint ReadU32(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        internal static ulong ReadU64(byte[] b, int o)
        {
            return (ulong)ReadU32(b, o) | ((ulong)ReadU32(b, o + 4) << 32);
        }

        public void Close()
        {
            if (_stream != null)
            {
                try { _stream.Dispose(); } catch { }
                _stream = null;
            }
            _entries = null;
            _byHash = null;
            _head = null;
        }

        public void Dispose() { Close(); }
    }

    /// <summary>
    /// 路径哈希 = XXH64(seed 0)，这是实测确认的（用 aatroxloadscreen.tex 在
    /// hashes.game.txt 里的值反推验证）。有了它，给定路径就能直接算 hash 查 TOC，
    /// 不必依赖那份 233 MB 的路径表——表里还经常缺条目（所有 _le 边框贴图就不在表里）。
    ///
    /// 注意大小写敏感：路径必须与打包时一致。全小写对大部分资源有效，
    /// Wwise 音频资源可能是别的规范（表能命中的就走表）。
    /// </summary>
    /// <summary>
    /// Writes a wad by copying entries out of existing wads verbatim.
    ///
    /// Nothing is re-encoded: hash, stored bytes, raw size, type and the per entry
    /// checksum all come from the source. That keeps entries whose name cannot be
    /// recovered (the packer writes a few of those) and keeps every checksum the
    /// original one. wad-make cannot do this - it derives the hash from the file
    /// name, so an entry unpacked as "e1cdb84dcb89036d.bnk" comes back hashed as
    /// that string and the game can never find it again.
    /// </summary>
    public sealed class WadBuilder
    {
        private struct Item
        {
            public ulong Hash;
            public byte[] Stored;
            public uint Raw;
            public uint Type;
            public ulong Check;
            /// <summary>Where this payload came from: source wad plus its offset and
            /// stored size. Twice in a row the same value means one block of bytes is
            /// shared by several hashes, and the writer must store it once. The game
            /// ships 973 such shares in LeeSin.wad.client; expanding them inflates the
            /// file by 58 MB and makes the wad "Inconsistent" on mount.</summary>
            public string SrcKey;
        }

        private readonly List<Item> _items = new List<Item>();
        private readonly HashSet<ulong> _seen = new HashSet<ulong>();
        private readonly Dictionary<ulong, int> _pos = new Dictionary<ulong, int>();
        private byte[] _header;

        public int Count { get { return _items.Count; } }

        public static WadBuilder FromTemplate(WadArchive template, out string error)
        {
            error = null;
            if (template == null) { error = "template is not open"; return null; }
            // The writer always emits a 272 byte header: mod-tools reads the table at that
            // fixed offset, and a wad whose header is longer (the game's own ones can be
            // 304) makes it see the header tail as an extra entry and then read a payload
            // from the wrong place ("loc.offset = 0x1").
            const int HeaderLen = 272;
            if (template.TocStart < HeaderLen) { error = "template header is shorter than " + HeaderLen; return null; }
            byte[] header = new byte[HeaderLen];
            try
            {
                using (var fs = new FileStream(template.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    int got = 0;
                    while (got < header.Length)
                    {
                        int n = fs.Read(header, got, header.Length - got);
                        if (n <= 0) break;
                        got += n;
                    }
                    if (got != header.Length) { error = "template header is short"; return null; }
                }
            }
            catch (Exception ex) { error = ex.Message; return null; }
            WadBuilder b = new WadBuilder();
            b._header = header;
            return b;
        }

        /// <summary>Copy one entry verbatim. False when it is already present or
        /// its payload cannot be read.</summary>
        public bool AddFrom(WadArchive src, WadEntry e)
        {
            if (_seen.Contains(e.Hash)) return false;
            byte[] stored;
            if (!src.TryReadStored(e, out stored)) return false;
            if (stored == null || stored.Length == 0) return false;
            _seen.Add(e.Hash);
            Item it;
            it.Hash = e.Hash;
            it.Stored = stored;
            it.Raw = e.RawSize;
            it.Type = e.RawType;
            it.Check = e.Check;
            it.SrcKey = SrcKeyOf(src, e);
            _pos[e.Hash] = _items.Count;
            _items.Add(it);
            return true;
        }

        /// <summary>Write one entry, replacing the one with the same hash. This is how a
        /// mod overrides a game resource: the game writes are the base, the mod's copies
        /// land on top of the exact hashes they replace.</summary>
        public bool SetFrom(WadArchive src, WadEntry e)
        {
            byte[] stored;
            if (!src.TryReadStored(e, out stored)) return false;
            if (stored == null || stored.Length == 0) return false;
            Item it;
            it.Hash = e.Hash;
            it.Stored = stored;
            it.Raw = e.RawSize;
            it.Type = e.RawType;
            it.Check = e.Check;
            it.SrcKey = SrcKeyOf(src, e);
            int idx;
            if (_pos.TryGetValue(e.Hash, out idx))
            {
                _items[idx] = it;
                return true;
            }
            _seen.Add(e.Hash);
            _pos[e.Hash] = _items.Count;
            _items.Add(it);
            return true;
        }

        public bool Contains(ulong hash) { return _seen.Contains(hash); }

        /// <summary>Add an entry whose bytes do not come from an existing wad. Used to
        /// plant the anchor path mod-tools needs to recognise which champion a mod
        /// belongs to; the payload never changes, so it is stored verbatim.</summary>
        public bool AddBytes(ulong hash, byte[] payload, uint rawSize, uint type, ulong check)
        {
            if (hash == 0 || payload == null || payload.Length == 0) return false;
            Item it;
            it.Hash = hash;
            it.Stored = payload;
            it.Raw = rawSize == 0 ? (uint)payload.Length : rawSize;
            it.Type = type;
            it.Check = check;
            it.SrcKey = "literal|" + hash.ToString("x16");
            int idx;
            if (_pos.TryGetValue(hash, out idx)) { _items[idx] = it; return true; }
            _seen.Add(hash);
            _pos[hash] = _items.Count;
            _items.Add(it);
            return true;
        }

        public void Write(string dstPath)
        {
            int tocLen = _items.Count * 32;
            uint dataStart = (uint)(_header.Length + tocLen);
            // Offset 268 holds the entry count. mod-tools trusts it; leaving a stale or zero
            // value makes it read past the table and land on a payload byte that happens to
            // look like an entry ("loc.offset = 0x1", "loc.size = 0x41440027").
            WriteU32(_header, 268, (uint)_items.Count);

            // Assign payload offsets first: one block of source bytes may back several
            // hashes, and those hashes have to keep pointing at the same offset. Writing
            // a copy per hash is what makes a wad larger than the one the game ships and
            // what the game calls "Inconsistent".
            uint[] offs = new uint[_items.Count];
            var placed = new Dictionary<string, uint>(StringComparer.Ordinal);
            var writeOrder = new List<int>();
            uint off = dataStart;
            for (int i = 0; i < _items.Count; i++)
            {
                Item it = _items[i];
                uint at;
                if (it.SrcKey != null && placed.TryGetValue(it.SrcKey, out at))
                {
                    offs[i] = at;
                    continue;
                }
                offs[i] = off;
                if (it.SrcKey != null) placed[it.SrcKey] = off;
                writeOrder.Add(i);
                off += (uint)it.Stored.Length;
            }
            string dir = System.IO.Path.GetDirectoryName(dstPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            using (var fs = new FileStream(dstPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(_header, 0, _header.Length);
                byte[] toc = new byte[tocLen];
                for (int i = 0; i < _items.Count; i++)
                {
                    Item it = _items[i];
                    int p = i * 32;
                    WriteU64(toc, p, it.Hash);
                    WriteU32(toc, p + 8, offs[i]);
                    WriteU32(toc, p + 12, (uint)it.Stored.Length);
                    WriteU32(toc, p + 16, it.Raw);
                    WriteU32(toc, p + 20, it.Type);
                    WriteU64(toc, p + 24, it.Check);
                }
                fs.Write(toc, 0, toc.Length);
                for (int k = 0; k < writeOrder.Count; k++)
                {
                    Item it = _items[writeOrder[k]];
                    fs.Write(it.Stored, 0, it.Stored.Length);
                }
            }
        }

        /// <summary>Identifies the exact block of source bytes an entry came from, so
        /// hashes that share a payload are written once.</summary>
        private static string SrcKeyOf(WadArchive src, WadEntry e)
        {
            string id = src == null ? null : src.Path;
            if (string.IsNullOrEmpty(id)) id = "#" + (src == null ? 0 : src.GetHashCode());
            return id + "|" + e.Offset.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "|" + e.StoredSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static void WriteU32(byte[] b, int o, uint v)
        {
            b[o] = (byte)v;
            b[o + 1] = (byte)(v >> 8);
            b[o + 2] = (byte)(v >> 16);
            b[o + 3] = (byte)(v >> 24);
        }

        private static void WriteU64(byte[] b, int o, ulong v)
        {
            WriteU32(b, o, (uint)v);
            WriteU32(b, o + 4, (uint)(v >> 32));
        }
    }

    public static class PathHash
    {
        private const ulong P1 = 11400714785074694791UL;
        private const ulong P2 = 14029467366897019727UL;
        private const ulong P3 = 1609587929392839161UL;
        private const ulong P4 = 9650029242287828579UL;
        private const ulong P5 = 2870177450012600261UL;

        private static ulong Rotl(ulong x, int r) { return (x << r) | (x >> (64 - r)); }

        private static ulong Round(ulong acc, ulong input)
        {
            acc += input * P2;
            acc = Rotl(acc, 31);
            return acc * P1;
        }

        private static ulong MergeRound(ulong acc, ulong val)
        {
            val = Round(0, val);
            acc ^= val;
            return acc * P1 + P4;
        }

        public static ulong Of(string path)
        {
            if (path == null) return 0;
            byte[] data = System.Text.Encoding.UTF8.GetBytes(path.Replace('\\', '/').TrimStart('/'));
            return Of(data);
        }

        public static ulong Of(byte[] data)
        {
            int n = data.Length;
            int i = 0;
            ulong h;

            if (n >= 32)
            {
                ulong v1 = unchecked(P1 + P2);
                ulong v2 = P2;
                ulong v3 = 0;
                ulong v4 = unchecked(0UL - P1);
                while (i + 32 <= n)
                {
                    v1 = Round(v1, BitConverter.ToUInt64(data, i)); i += 8;
                    v2 = Round(v2, BitConverter.ToUInt64(data, i)); i += 8;
                    v3 = Round(v3, BitConverter.ToUInt64(data, i)); i += 8;
                    v4 = Round(v4, BitConverter.ToUInt64(data, i)); i += 8;
                }
                h = Rotl(v1, 1) + Rotl(v2, 7) + Rotl(v3, 12) + Rotl(v4, 18);
                h = MergeRound(h, v1);
                h = MergeRound(h, v2);
                h = MergeRound(h, v3);
                h = MergeRound(h, v4);
            }
            else
            {
                h = P5;
            }

            h += (ulong)n;

            while (i + 8 <= n)
            {
                ulong k = Round(0, BitConverter.ToUInt64(data, i));
                h ^= k;
                h = Rotl(h, 27) * P1 + P4;
                i += 8;
            }
            if (i + 4 <= n)
            {
                h ^= (ulong)BitConverter.ToUInt32(data, i) * P1;
                h = Rotl(h, 23) * P2 + P3;
                i += 4;
            }
            while (i < n)
            {
                h ^= (ulong)data[i] * P5;
                h = Rotl(h, 11) * P1;
                i++;
            }

            h ^= h >> 33;
            h *= P2;
            h ^= h >> 29;
            h *= P3;
            h ^= h >> 32;
            return h;
        }
    }

    /// <summary>
    /// zstd 解码。DLL 随包分发在 exe 同目录（runtime\libzstd.dll 优先，
    /// 其次 exe 目录），找不到就整体降级到 wad-extract 慢路径，功能不丢。
    ///
    /// 用 LoadLibrary 显式加载绝对路径，避免系统上别的程序放的 libzstd 抢先被
    /// DllImport 解析（版本不一致会出现难查的解压失败）。
    /// </summary>
    public static class Zstd
    {
        private static readonly object Gate = new object();
        private static bool _tried;
        private static bool _ok;
        private static string _why;
        private static string _dllPath;

        private static DecompressFn _decompress;
        private static FrameSizeFn _frameSize;
        private static IsErrorFn _isError;
        private static ErrorNameFn _errorName;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate UIntPtr DecompressFn(byte[] dst, UIntPtr dstCapacity, byte[] src, UIntPtr srcSize);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate ulong FrameSizeFn(byte[] src, UIntPtr srcSize);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate uint IsErrorFn(UIntPtr code);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr ErrorNameFn(UIntPtr code);

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        public static bool Available { get { Ensure(); return _ok; } }
        public static string UnavailableReason { get { Ensure(); return _why; } }
        public static string DllPath { get { Ensure(); return _dllPath; } }

        /// <summary>供日志用：进程内只探测一次。</summary>
        public static void Ensure()
        {
            if (_tried) return;
            lock (Gate)
            {
                if (_tried) return;
                _tried = true;
                foreach (string cand in CandidatePaths())
                {
                    if (string.IsNullOrEmpty(cand) || !File.Exists(cand)) continue;
                    try
                    {
                        IntPtr mod = LoadLibraryW(cand);
                        if (mod == IntPtr.Zero) continue;
                        IntPtr pDec = GetProcAddress(mod, "ZSTD_decompress");
                        IntPtr pSize = GetProcAddress(mod, "ZSTD_getFrameContentSize");
                        IntPtr pErr = GetProcAddress(mod, "ZSTD_isError");
                        IntPtr pName = GetProcAddress(mod, "ZSTD_getErrorName");
                        if (pDec == IntPtr.Zero || pSize == IntPtr.Zero || pErr == IntPtr.Zero)
                        {
                            continue;
                        }
                        _decompress = (DecompressFn)Marshal.GetDelegateForFunctionPointer(pDec, typeof(DecompressFn));
                        _frameSize = (FrameSizeFn)Marshal.GetDelegateForFunctionPointer(pSize, typeof(FrameSizeFn));
                        _isError = (IsErrorFn)Marshal.GetDelegateForFunctionPointer(pErr, typeof(IsErrorFn));
                        _errorName = pName == IntPtr.Zero
                            ? null
                            : (ErrorNameFn)Marshal.GetDelegateForFunctionPointer(pName, typeof(ErrorNameFn));
                        _dllPath = cand;
                        _ok = true;
                        _why = null;
                        return;
                    }
                    catch (Exception ex)
                    {
                        _why = ex.GetType().Name + ": " + ex.Message;
                    }
                }
                if (_why == null) _why = "libzstd.dll not found next to the tools";
            }
        }

        private static IEnumerable<string> CandidatePaths()
        {
            string baseDir = null;
            try { baseDir = Path.GetDirectoryName(typeof(Zstd).Assembly.Location); } catch { }
            if (string.IsNullOrEmpty(baseDir)) baseDir = Environment.CurrentDirectory;
            yield return Path.Combine(baseDir, "runtime", "libzstd.dll");
            yield return Path.Combine(baseDir, "libzstd.dll");
        }

        public static bool LooksLikeFrame(byte[] b)
        {
            return b != null && b.Length >= 4
                && b[0] == 0x28 && b[1] == 0xB5 && b[2] == 0x2F && b[3] == 0xFD;
        }

        public static bool TryDecompress(byte[] frame, int expectedSize, out byte[] plain, out string error)
        {
            plain = null;
            error = null;
            Ensure();
            if (!_ok) { error = "unavailable:" + _why; return false; }
            try
            {
                ulong declared = _frameSize(frame, (UIntPtr)(uint)frame.Length);
                if (declared == 0xFFFFFFFFFFFFFFFEUL) { error = "bad-frame"; return false; }
                // The wad TOC always carries the unpacked size, and it is the authority.
                // ZSTD_getFrameContentSize returns unknown (ulong.MaxValue) for frames written
                // without a content size in the header, which game banks often are, so a
                // missing header size must not be treated as a decode failure.
                bool unknown = declared == ulong.MaxValue || declared == 0;
                int cap = expectedSize > 0 ? expectedSize : (unknown ? 0 : (int)declared);
                if (cap <= 0) { error = unknown ? "unknown-content-size" : "no-target-size"; return false; }

                byte[] dst = new byte[cap];
                UIntPtr got = _decompress(dst, (UIntPtr)(uint)dst.Length, frame, (UIntPtr)(uint)frame.Length);
                if (_isError(got) != 0)
                {
                    error = _errorName != null ? Marshal.PtrToStringAnsi(_errorName(got)) : "decode-error";
                    return false;
                }
                int n = (int)got;
                if (n != dst.Length) Array.Resize(ref dst, n);
                plain = dst;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }
    }
}
