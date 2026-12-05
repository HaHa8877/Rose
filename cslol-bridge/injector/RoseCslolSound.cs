using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

// Why this file exists (spec 004, research R1):
//
// A Wwise sound bank is not self-describing. The *events* bank (only BKHD+HIRC) refers
// to the sounds it should play by 32-bit media id, and the *audio* bank (BKHD+DIDX+DATA)
// owns those ids in its DIDX table. Two banks only form a working pair when every id the
// events bank asks for exists in the audio bank next to it.
//
// The skin mods people publish rely on that: they ship a rewritten
// "<champ>_base_sfx_events.bnk" whose ids point into the target skin's audio bank, and
// declare the audio as a copy into the base slot. Dropping the events bank (what an
// earlier build did, "the game already knows how to play this champion") leaves the
// game's original events demanding the *base* ids while the base audio file now holds
// the *skin* ids - measured on Yone 16.23: 78 ids wanted, 0 present, every skill silent.
//
// So "is this pair going to make a sound?" is decided here, by counting ids, never by
// looking at file names.
namespace RoseCslol
{
    static class WwiseBank
    {
        // DIDX: [ "DIDX", size:u32, then entries of id:u32, offset:u32, size:u32 ]
        // The bank may hold several chunks; ids are collected from every DIDX found.
        public static uint[] MediaIds(byte[] bank)
        {
            if (bank == null || bank.Length < 12) return new uint[0];
            var ids = new List<uint>();
            int at = 0;
            while (at + 12 <= bank.Length) {
                int tag = Find(bank, at);
                if (tag < 0) break;
                uint size = ReadU32(bank, tag + 4);
                long body = (long)tag + 8;
                if (size > bank.Length - body) break;             // malformed: stop
                if (IsTag(bank, tag, 'D', 'I', 'D', 'X')) {
                    long end = body + size;
                    for (long p = body; p + 12 <= end; p += 12) ids.Add(ReadU32(bank, (int)p));
                }
                at = (int)(body + size);
            }
            return ids.ToArray();
        }

        public static bool LooksLikeBank(byte[] head)
        {
            return head != null && head.Length >= 4
                && head[0] == 'B' && head[1] == 'K' && head[2] == 'H' && head[3] == 'D';
        }

        // Every 32-bit window in the events bank that matches a media id, counted once per
        // id. The bank is tiny (10-30 KB), the media set is 60-100 ids out of 2^32, so an
        // accidental hit is far below the "all ids must match" bar this is used for.
        public static int CountHits(byte[] events, HashSet<uint> media)
        {
            if (events == null || media == null || media.Count == 0) return 0;
            var hit = new HashSet<uint>();
            for (int i = 0; i + 4 <= events.Length; i++) {
                uint v = (uint)(events[i] | (events[i + 1] << 8) | (events[i + 2] << 16) | (events[i + 3] << 24));
                if (media.Contains(v)) {
                    hit.Add(v);
                    if (hit.Count == media.Count) return hit.Count;
                }
            }
            return hit.Count;
        }

        public static string Sha256(byte[] data)
        {
            if (data == null) return "";
            using (var sha = SHA256.Create()) {
                byte[] h = sha.ComputeHash(data);
                var sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("X2"));
                return sb.ToString();
            }
        }

        public static string Sha256File(string path)
        {
            try { return Sha256(File.ReadAllBytes(path)); } catch { return ""; }
        }

        static int Find(byte[] b, int from)
        {
            for (int i = from; i + 4 <= b.Length; i++) {
                if (b[i] != 'B' && b[i] != 'D' && b[i] != 'H' && b[i] != 'L') continue;
                if (IsTag(b, i, 'B', 'K', 'H', 'D') || IsTag(b, i, 'D', 'I', 'D', 'X')
                    || IsTag(b, i, 'H', 'I', 'R', 'C') || IsTag(b, i, 'L', 'P', 'N', 'K')) return i;
            }
            return -1;
        }

        static bool IsTag(byte[] b, int at, char a, char c, char d, char e)
        {
            return at + 3 < b.Length && b[at] == a && b[at + 1] == c && b[at + 2] == d && b[at + 3] == e;
        }

        static uint ReadU32(byte[] b, int at)
        {
            if (at < 0 || at + 4 > b.Length) return 0;
            return (uint)(b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24));
        }
    }

    // The verdict for one (events bank, audio bank) candidate.
    sealed class SoundPair
    {
        public string State = "untouched";     // ok | same | untouched
        public string Reason = "None";         // None | NoTargetAudio | NoEventsAnywhere | MediaMismatch | IdenticalBytes
        public string Source = "";             // mod | game-skin
        public string EventsRel; public string EventsAbs;
        public string AudioRel;  public string AudioAbs;
        // The bank that is actually going to be written into the audio slot, kept apart
        // from AudioAbs because the source may live in the skin's own slot.
        public string AudioSrcAbs;
        public string AudioSrcRel;
        public string EventsSha = ""; public string AudioSha = "";
        public int RefsHit; public int MediaTotal;
        public bool Ok { get { return State == "ok" || State == "same"; } }
    }

    static class SoundPairing
    {
        // Invariant: the pair is sound only when every media id the events bank asks for
        // exists in the audio bank. Anything short of that stays "untouched" - a half
        // applied fix is worse than none, because it silences a skin that used to play.
        public static SoundPair Classify(byte[] eventsBank, byte[] audioBank, string source)
        {
            var pair = new SoundPair { Source = source };
            var ids = WwiseBank.MediaIds(audioBank);
            pair.MediaTotal = ids.Length;
            if (eventsBank != null) pair.EventsSha = WwiseBank.Sha256(eventsBank);
            pair.AudioSha = WwiseBank.Sha256(audioBank);
            if (pair.MediaTotal == 0) { pair.Reason = "NoTargetAudio"; return pair; }
            if (eventsBank == null || eventsBank.Length == 0) { pair.Reason = "NoEventsAnywhere"; return pair; }
            var set = new HashSet<uint>(ids);
            pair.RefsHit = WwiseBank.CountHits(eventsBank, set);
            if (pair.RefsHit == pair.MediaTotal) { pair.State = "ok"; pair.Reason = "None"; }
            else pair.Reason = "MediaMismatch";
            return pair;
        }

        public static SoundPair ClassifyFiles(string eventsAbs, string audioAbs, string source)
        {
            byte[] ev = null;
            try { if (eventsAbs != null && File.Exists(eventsAbs)) ev = File.ReadAllBytes(eventsAbs); } catch { }
            byte[] au = null;
            try { if (audioAbs != null && File.Exists(audioAbs)) au = File.ReadAllBytes(audioAbs); } catch { }
            return Classify(ev, au, source);
        }
    }

    // Cache marker, schema 3. The old markers were the bare words "snd"/"nosnd"/"noevents",
    // which cannot say *whether the pair was actually complete* - and that is exactly the
    // question that kept a silent overlay in the cache.
    static class SoundMarker
    {
        public const int Schema = 3;
        // Bumped whenever the pairing *rules* change. A verdict is only worth caching if
        // it was reached by the rules in force now: the first ship could not pair a
        // renumbered custom skin with the game bank its author targeted, and those
        // "untouched"/"same" markers were indistinguishable from correct ones.
        public const int Eval = 2;

        public static string Serialize(string pairState, string reason, string eventsSha, string audioSha, string gameWad)
        {
            var sb = new StringBuilder();
            sb.Append("{\"schema\":").Append(Schema)
              .Append(",\"eval\":").Append(Eval)
              .Append(",\"pairState\":\"").Append(pairState)
              .Append("\",\"reason\":\"").Append(reason)
              .Append("\",\"eventsSha\":\"").Append(eventsSha ?? "")
              .Append("\",\"audioSha\":\"").Append(audioSha ?? "")
              .Append("\",\"gameWad\":\"").Append(gameWad ?? "")
              .Append("\",\"builtAtUtc\":\"").Append(DateTime.UtcNow.ToString("s")).Append("Z\"}");
            return sb.ToString();
        }

        // Legacy markers (and anything unreadable) count as stale: the overlay is cheap to
        // rebuild once, and trusting a marker written by the broken build is what keeps the
        // bug alive across runs.
        public static bool TryRead(string path, out string pairState, out string reason, out string gameWad)
        {
            pairState = null; reason = null; gameWad = null;
            string json;
            try { if (!File.Exists(path)) return false; json = File.ReadAllText(path).Trim(); } catch { return false; }
            if (json.Length == 0 || json[0] != '{') return false;
            if (json.IndexOf("\"schema\":" + Schema, StringComparison.Ordinal) < 0) return false;
            pairState = Field(json, "pairState");
            reason = Field(json, "reason") ?? "None";
            gameWad = Field(json, "gameWad");
            return !string.IsNullOrEmpty(pairState);
        }

        // True only for a document written by the current pairing rules; a marker or a
        // sndfix metadata file from an older evaluator has to be recomputed, even when its
        // schema looks readable.
        public static bool CurrentEval(string path)
        {
            try {
                if (!File.Exists(path)) return false;
                string json = File.ReadAllText(path);
                return json.IndexOf("\"eval\":" + Eval, StringComparison.Ordinal) >= 0;
            } catch { return false; }
        }

        // "<size>:<lastWriteTicks>" of the game's own champion wad: a patch changes it, and
        // every cached overlay built from the previous patch has to go.
        public static string GameWadKey(string champWadPath)
        {
            try {
                if (champWadPath == null || !File.Exists(champWadPath)) return "";
                var fi = new FileInfo(champWadPath);
                return fi.Length.ToString() + ":" + fi.LastWriteTimeUtc.Ticks.ToString();
            } catch { return ""; }
        }

        // The per-skin sndfix metadata reuses this shape, so its reader needs the same
        // string extractor without going through the marker schema check.
        public static string Peek(string json, string name)
        {
            return json == null ? null : Field(json, name);
        }

        static string Field(string json, string name)
        {
            string key = "\"" + name + "\":\"";
            int at = json.IndexOf(key, StringComparison.Ordinal);
            if (at < 0) return null;
            int from = at + key.Length;
            int to = json.IndexOf('"', from);
            return to < 0 ? null : json.Substring(from, to - from);
        }
    }

    // The live folder is what runoverlay reads, and it is only ever added to. After a patch
    // those leftover wads shadow the new game data (wrong textures, silent sounds), and
    // nothing in the log says so. One fingerprint per build fixes that.
    static class LiveFingerprint
    {
        public static string Compute(IEnumerable<string> champWadPaths)
        {
            var list = new List<string>();
            foreach (string p in champWadPaths) {
                try {
                    var fi = new FileInfo(p);
                    if (!fi.Exists) continue;
                    list.Add(fi.Name + ":" + fi.Length.ToString() + ":" + fi.LastWriteTimeUtc.Ticks.ToString());
                } catch { }
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return WwiseBank.Sha256(Encoding.UTF8.GetBytes(string.Join("\n", list.ToArray())));
        }

        public static string Read(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; } catch { return null; }
        }

        public static void Write(string path, string fingerprint)
        {
            try {
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, fingerprint, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            } catch { }
        }
    }
}
