# Research: Local Skin Swapper

**Feature**: 006-local-skin-swapper | **Date**: 2026-12-07

Measurements taken on the live machine, game 16.23, Windows 11 x64. Every number below was
observed, not estimated; the command or log line that produced it is quoted.

---

## R1 — Why the reference launcher is fast: it freezes the game

Evidence from `%LOCALAPPDATA%\Aatrox\skin-server.log`, one successful run (2026-11-30):

```
21:36:08 [apply] backend begin skinId=107008
21:36:09 [monitor] game suspension monitor started
21:36:10 extracted to: ...\injection\mods\skin_107008
21:36:10 [overlay] mkoverlay begin mods=skin_107008/SkinManager-LoadingName
21:36:12 [overlay] mkoverlay finished successfully
21:36:12 [overlay] WAD files=3, restored headers=0
21:36:12 runoverlay pid=18744
21:36:12 Game resumed
```

`aatrox-launcher.exe` imports `NtSuspendProcess`, `NtResumeProcess`, `SuspendThread`,
`ResumeThread`. The 2-second window between `begin` and `finished` overlaps the game's own
startup; without the pause the game would have read its archives first.

Decision: implement the pause (D3). This is the only mechanism that closes the gap; a faster
build still races.

## R2 — The 223 MB hash table is not needed by `mkoverlay` — but it *is* needed to find skin banks

Setup: `E:\mttest` containing only the tool binaries and one mod directory
(`rose_10001`, with `META/info.json`), `hashes.game.txt` absent.

```
[INF] Indexing game
[INF] Reading mods
[INF] Merging mods
[INF] Writing wads
[INF] Writing wad: DATA/FINAL/Champions/Kayle.wad.client
[INF] Cleaning up stray wads
[INF] Done!
exit=0  2866 ms
→ out\DATA\FINAL\Champions\Kayle.wad.client  188.8 MB
```

Control: the same directory with only `mod-tools.exe` copied in failed with
`exit=-1073741515` (`0xC0000135`, `STATUS_DLL_NOT_FOUND`) in 477 ms, producing nothing. The
missing dependency was `cslol-dll.dll` (0.59 MB), **not** the hash table. Reading that failure
as "mkoverlay needs the table" would have cost 223 MB of installer for nothing.

### T002 addendum — the table is replaced, not deleted

Call sites of `RoseCslolHashIndex`, enumerated over `cslol-bridge\injector\*.cs`:

| site | file | verdict |
|---|---|---|
| `HintNames(string low)` → `idx.FindForChampion(low, "_sfx_audio.bnk", "_sfx_events.bnk")` | `RoseCslolInjector.cs:1473` | **required** |
| `static HashIndex Hashes` lazy loader (`Work\hashes.idx`) | `RoseCslolInjector.cs:1480` | plumbing |
| `--wad-read` table fallback | `RoseCslolInjector.cs:2631` | degenerate |

`HashIndex.Open` already returned an empty index rather than null when the source was missing,
so nothing crashes. The semantic problem only shows up at runtime. Renaming the 233,920,134 B
table away and clearing `work\entries\<champ>`, `work\game\<champ>` and `work\modscan*`:

```
with table:    84/84107  state=ok    source=mod  126/126  audioSrc=akali_skin103_sfx_audio.bnk
without table: 84/84107  state=same  source=game-skin 130/130  audioSrc=akali_base_sfx_audio.bnk
```

That is the 004 bug returning: a mod whose events bank addresses skin 103 reads as "the base
bank already is the skin bank", and the skin goes silent. The five other skins
(`266/266033 99/99`, `777/777065 67/67`, `222/222060 182/182`, `141/141032 101/101`,
`35/35067 71/71`) are unaffected because their skin numbers are ≤ 99.

Root cause is `RoseCslolBanks.cs:175` — `SoundBankNames` enumerates `for (int n = 1; n <= 99; n++)`
while the table's own `_sfx` rows contain **98 distinct skin numbers, 5 of them above 99**
(`102, 103, 106, 116, 301`). Without the table, `AudioCandidates` never proposes
`akali_skin103_sfx_audio.bnk`, so the base bank is the only candidate, and an identical base bank
reads as `same`.

Sizes measured over the 2,343,515-line table:

| subset | lines | bytes |
|---|---|---|
| every pattern the code can ask for | 133,729 | 13.1 MB |
| sound only (`_sfx_*`, `_vo_*`) | **62,228** | **6.2 MB** |
| that subset compiled to a `HashIndex` binary | — | **5,987,262 B** |

So the plan is: enumerate `n = 1..399`, ship `hashes.sfx.idx` (5.99 MB), and let
`HashIndex.TryLoadStandalone` read it without any source text (`TryLoadStandalone` validates the
magic and version and reads past the source length/mtime pair, because there is no source file to
compare against — refusing to load would throw away the only copy of those paths).
Net on disk: 227.9 MB → 5.99 MB, with `84/84107` back to `ok / 126 of 126`.

## R3 — `wad-extract` has no remaining job; `wad-make` still has one

T003 enumerated every mention over `cslol-bridge\injector\*.cs`:

| site | line | verdict |
|---|---|---|
| `static readonly string WadExtract` | `RoseCslolInjector.cs:28` | to delete |
| `static readonly string WadMake` | `RoseCslolInjector.cs:29` | **keep** |
| `NormaliseModWadUnused` | `RoseCslolInjector.cs:905` | dead code, removed in T004 |
| `ExtractChampionBanks` (call / def) | `RoseCslolInjector.cs:1467` / `:1505` | fallback only |
| `wad-make exited {0} while packing {1}` | `RoseCslolInjector.cs:1708` | **live path** |
| `EnsureModScan` (call / def) | `RoseCslolInjector.cs:1810` / `:2042` | fallback only |

`--wad-read` decodes a single entry in 1–2 ms by computing the XXH64 path hash and reading the TOC
(`005-fast-skin-swap/research.md` R4), so `wad-extract` is down to two fallback paths:
`EnsureModScan` (enumerating a mod wad's entry names) and `ExtractChampionBanks` (unpacking the
whole champion wad when zstd is unavailable). Both are removed or demoted in T007/T008.

**`wad-make` is not in the same position.** Line 1708 is the live path that packs
`sndfix_<skin>\WAD\<Champ>.wad.client` from the staged banks. That archive is never mounted by the
game — it is an *input* to `mkoverlay`, which re-writes it into the archive the game does load.
So the 005 R21 finding ("wad-make output is rejected with `Inconsistent`") does not apply here: it
is only required to be readable by `mod-tools`, and it is. Removing it would mean authoring the
sndfix archive with `WadBuilder`, which is the exact code 005 proved the game refuses; there is no
reason to take that risk for 0.89 MB.

Net: 0.79 MB (`wad-extract.exe`) leaves the installer; `wad-make.exe` (0.89 MB) stays.

## R4 — The loading-screen name is a string-table entry, and it is global

Measured on `D:\wegameapps\英雄联盟\Game\DATA\FINAL\Localized`:

- `Global.zh_CN.wad.client` — 4,175,519 B, contains exactly two files:
  `data\menu\en_us\lol.stringtable` and `data\menu\en_us\tft.stringtable`.
- The table holds champion and skin display names: `腥红之月 亚托克斯` (offset 15,795,441),
  `亚托克斯` (1,117,637), `阿卡丽` (1,119,108), `卡蜜尔` (5,865,043).
- `Aatrox.wad.client` (115,026,307 B) has no display name anywhere: it carries
  `data\characters\aatrox\skins\skin0.bin` (20,278 B) with combination tables and SFX event
  names, not text.

So the name cannot be changed by touching the champion archive; it lives in the locale archive,
which is exactly why the reference launcher's `mkoverlay` output includes both
`Global.en_US.wad.client` and `Global.zh_CN.wad.client` (R1 log).

## R5 — Writing a locale archive ourselves is the path that already broke the game

`005` research R20/R21: our own merged champion archive was structurally valid (5,067 entries,
970 shared payloads, self-consistent TOC) and the game still refused it:

```
ALE-18967994 FATAL ERROR - Installation is corrupt. WadFile mount failed.
  WadFile: DATA/FINAL/Champions/LeeSin.wad.client - Problem: Inconsistent
```

The discriminator is a 256-byte opaque field in the header that no documentation covers and
`mod-tools` does not expose. Therefore the name mod is delivered **through `mkoverlay`**, the
same writer whose output the game accepts, and we never author a `Global.*` archive.

## R6 — Map rewriting depends on mod content, not on the tool's mood

`rose_10001` through `mkoverlay` wrote exactly one champion archive (188.8 MB) and no maps, in
2,866 ms — with the same binary that rewrote `Map11` (2,071 MB) and `Map12` (1,320 MB) for
`rose_64072` (LeeSin) and `rose_131001` (Diana). Content, not configuration.

Working hypothesis carried from R19: entries whose first path segment names a character that
has no matching game archive (`oriannaball`, `oriannanoball`) make `mod-tools` fall back to
rewriting the whole tree. The anchor experiment (adding a plausible `<champ>.skl`) reduced the
rate but did not eliminate it, and that experiment was contaminated by a full disk (R22). This
plan does not depend on solving it: the pause (R1) makes the cost invisible, and
`TrimUnneededMapWads` keeps the artifacts from being stored.

## R7 — The install is 223 MB of table plus 275 MB of program

Measured `D:\cslol\Rose`:

| Item | Size |
|---|---|
| `_internal\rose-cslol` | 227.9 MB (of which `hashes.game.txt` 223.08 MB) |
| `_internal\injection\tools` | 223.5 MB (the same file, hard-linked) |
| `_internal\Pengu Loader` | 6.5 MB |
| `_internal\assets` | 6.4 MB |
| `Rose.exe` + `unins000.exe` | 9.3 MB |
| Python pieces (PIL 4.7, tcl 3.2, tk 0.8, zstandard 1.1, …) | ~11 MB |
| **Total** | **508 MB** |

Removing the table takes the install to roughly 285 MB before any shell trim. The duplicate
count is a hard link (Inno installs it with `mklink /H`), so the disk cost is 223 MB once — but
the installer still carries 223 MB of payload.

## R8 — The player's skin library is duplicated

`%LOCALAPPDATA%\Rose`: `skins` 4,045.5 MB, `classic` 640.4 MB, `cslol-bridge` 849.2 MB,
`Pengu Loader` 8.1 MB, `resources` 9.1 MB, `logs` 0.5 MB.

`classic` holds the same `.fantome` packages in a legacy layout (`classic\60055\55029\55036\55036.fantome`).
Two libraries means two scan paths, two caches and double disk. Merge, keeping the current
layout and migrating by package identity, not by directory name.

## R9 — Working set is bounded by prepared overlays and map artifacts

`cslol-bridge` 849 MB with LRU 16 overlays after the map trim; a single champion overlay is
154–182 MB, so 16 of them is already ~2.5 GB if every one is a distinct champion. The LRU
should be a **byte budget** (800 MB), not a count, because a LeeSin overlay and a Yuumi overlay
differ by an order of magnitude.

## R10 — The shell carries what the UI does not use

`_internal` contains `PIL` (4.7 MB), `tcl` (3.2 MB), `tk` (0.8 MB) alongside `assets` (6.4 MB
of front-end assets) and `Pengu Loader` (6.5 MB). Trimming is a matter of reading the shell's
imports and dropping what the shipped UI never touches; it must be done with the installer
gate (silent install → run → uninstall), not by hand-deleting directories.

## R11 — The launcher must never write into the game directory

Measured hazard, `005` research: a junction-based staging root was resolved by
`GetFinalPathNameByHandle` into the real install path, and `mkoverlay` then chose to write
`../../wegameapps/英雄联盟/Game/DATA/FINAL/Champions/LeeSin.wad.client`. Nothing was written
because the output directory was empty, but the mechanism is real. Every path used for a
write is resolved with `Path.GetFullPath` plus a reparse-point check before use.

## R12 — Open questions carried forward

- Does the game accept a `mkoverlay`-produced `Global.zh_CN.wad.client` that only changes one
  string-table row, or does a size change in that archive break the client's own integrity
  check? Test in P3 with a disposable profile before promising the feature.
- Which string-table key carries the skin name: one key per skin id, or a champion key plus a
  skin-index suffix? Resolve by diffing the table before and after selecting a known skin in
  the client.
- Whether the pause needs to cover the mirror-to-live step as well as the merge. Start with
  merge only; widen if a test shows the game reading during mirroring.

---

## Rejected approaches

| Approach | Why rejected |
|---|---|
| Author `Global.*.wad.client` ourselves | Proven to make the game refuse the install (R5) |
| Keep the hash table "just in case" | 223 MB for a file nothing needs (R2) |
| Keep `wad-extract`/`wad-make` "just in case" | Both have live replacements; each has a documented failure mode (R3) |
| Ship a second application beside Rose | User's constraint: not bloated; one product, less fat (D6) |
| Solve map rewriting before shipping | Pause makes the cost invisible; map trimming already prevents storage cost (R6) |

## R23 — The cache budget has to be counted in bytes, and `classic\` is not a duplicate

Two numbers were being read off the wrong thing while measuring the 800 MB target.

**Counting directories instead of bytes.** The overlay cache kept the newest 16 overlays. Sixteen
sounds like a policy; measured, it was 2,602.6 MB across 32 wad files, because a champion archive
ranges from 106.7 MB (Aatrox) to 204.1 MB (Ahri) and a browsing session that touches four Akali
skins costs 776 MB on its own. `PruneCaches` now walks the overlays newest-first and keeps
whichever fit in `OverlayBudgetBytes` (400 MB), with `KeepOverlays` left as a hard ceiling. First
run after the change: `cache prune: freed 2,042 MB in 22 folders`, leaving 4 overlays / 564 MB;
after tightening to 400 MB, 684.2 MB of rebuildable cache in total.

**`classic\` is not a copy of `skins\`.** A name comparison suggested 1,691 of the 1,807 fantomes
in `classic\` also existed under `skins\`, which looked like 626 MB of pure waste. Matching on name
*and* size found **3** files in common (0.8 MB): the same skin name appears at different versions
in the two trees, and `paths.py:296` still resolves `classic\` for classic-mode injection. Deleting
on the strength of the names would have destroyed 1804 files / 639.5 MB of the user's library.

The probe was lying in the same direction: it summed `cslol-bridge` with
`Get-ChildItem -Recurse`, which silently skipped the `overlay-cache` and `live` junctions that
`EnsureCacheOnRoomiestDrive` had moved to `E:`, and reported 176 MB while 2.6 GB sat on the other
drive. `Measure-Mb` now follows each link to its target. Same lesson as R22: an external cost that
is not measured is not absent, it is just unmeasured.

`probe-footprint.ps1` therefore judges `cslol-bridge\` only, and reports `skins\` + `classic\` as
the library it is (4,685.9 MB) instead of hiding assets inside a cache budget.

---

## R24 — The string table: one `u64` per entry, `hash:38 | offset:26`, keyed by XXH3-64

Corrected. The version below was measured against the module that already writes this table,
`injection/loadingname/loading_name.py`, so it is the definition the code follows rather than a guess.

`DATA/FINAL/Localized/Global.zh_CN.wad.client` → `data/menu/en_us/lol.stringtable`,
**22,146,480 B**, sha256 `1D6D82D94F54277CFC53C6C815F9BBB6A1F4B4A23A24A26524E3B2746F497E4D`,
taken with `--wad-dump`.

```
0 .. 2        "RST"
3             u8   version = 5
4             u32  entry count        139,767
8 .. 8+count*8     entries, 8 bytes each, sorted by the low 38 bits
8+count*8 .. EOF   text pool, UTF-8, NUL separated
```

`text_start = 8 + count * 8 = 1,118,144` (`_entries` returns exactly that), leaving 21,028,336 B of
text. 124,556 of the 139,767 hashes are distinct, so the table carries collisions or aliases - a
lookup must not assume one row per key, and `_with_text` breaks on the first match.

Each entry is **one little-endian `u64`**, not two `u32`s:

```
bits 0..37    key hash, masked with RST_MASK = (1 << 38) - 1
bits 38..63   offset into the text pool       (entry >> 38)
```

So a string lives at `text_start + (entry >> 38)` and runs to the next NUL. The 26-bit field caps the
pool at 67,108,863 B; the current pool is 21.0 MB, so there is room but not unlimited room - a
rewrite that appends text must keep the total under that, which `loading_name.build` does by only
appending one record per skin.

The key hash is **XXH3-64, seed 0, default secret, lower-cased, then masked**:

```python
def _key_hash(key): return _xxh3_64(key.lower().encode("utf-8")) & RST_MASK
```

`loading_name.py` carries its own XXH3-64 for inputs of 17 to 128 bytes, because every key it hashes
is a short identifier like `game_character_displayname_Aatrox`. The wad path hash is a different
function entirely (`xxh64`, unmasked: `mod_facts.TABLE_HASH = xxhash.xxh64_intdigest(
b"data/menu/en_us/lol.stringtable")`).

Writing follows from the same formula. `_with_text` computes `entry = key_hash | ((len(table) -
text_start) << 38)`, replaces the matching entry in place if the key exists, otherwise appends and
re-sorts by `e & RST_MASK`, then emits `table[:4] + pack("<I", len(entries)) + entries + table[
text_start:] + text + b"\0"`. Offsets are relative to the text pool start and the pool is copied
whole, so appending one string leaves every other offset where it was.

Two earlier claims in this section were wrong and are withdrawn: that an entry was `u32 hash + u32
offset` (the 780-byte "gap" I measured was an artefact of reading two halves of one `u64`), and that
the key hash was unpinned (it was pinned in the module already, I simply had not read it). FNV-1a32
and xxh32 were the wrong candidates; the reason both failed was not that PowerShell cannot do
unchecked 32-bit multiply.

Consequence for the plan: **the loading name is not greenfield work.** `loading_name.build`
(24,722 B) reads the locale from `LeagueClientSettings.yaml`, rewrites the champion record, and is
already reachable from `stages`/`stage_plan.LoadingNameStep`. T021-T030 were planned against
"nothing exists", so they are re-scoped to verification in phase 7 rather than reimplemented in C#.

## R25 — Loading-screen art needs no code: `mkoverlay` already applies a mod's textures

FR-014 looked like the one feature with nothing behind it. It is actually already wired, and the
measurement is cheap enough that writing an applier would have been dead code.

Experiment: take `assets/characters/aatrox/skins/base/aatroxloadscreen.tex` out of the game wad with
`--wad-dump` (86,252 B, sha `1dbf7c62cb78…`), plant it at
`assets/characters/aatrox/skins/skin33/aatroxloadscreen_33.tex` and
`.../aatroxloadscreen_33_le.tex` inside a throwaway mod, pack it with `wad-make`, then
`mkoverlay --mods:zz_art`. In the merged `Aatrox.wad.client` (114,268,459 B) both paths answer
86,252 B with exactly the donor's sha.

So the texture path is ordinary: cslol mods replace any entry by shipping it at the game's path, and
`mod-tools` copies it in. The `_le` border variant is not special either — same rule, same result.
What was missing was never code, it was the knowledge that this works and a test that says so;
`probe-loading-art.ps1` is that test (8 assertions, donates and verifies both paths).

Two consequences worth keeping:

- Do not build a second applier. Any future "write the splash ourselves" idea runs into the same wall
  as the self-merge work (R21): the archive header carries a signature we cannot rebuild.
- The name and the art are different problems with the same answer shape: the name needs a string
  table rewrite (already in `loading_name.py`), the art needs nothing but the mod shipping the file.

Side effect worth recording: the probe had to stop reading `config.ini` itself. PowerShell's default
decoder turns the league path into mojibake (`D:\wegameapps\Ӣ������\Game`), so every `Test-Path`
failed for a reason unrelated to the code under test. `--game-dir` was added to the injector so the
C# side, which reads that file correctly, answers instead.

## R26 - The bridge injected the previous skin (2026-12-09)

The player picked Pantheon 80001 and the match ran with 80038. The log pair is unambiguous:

```
injector.log  19:50:54 | push: champ=80 skin=80038
              19:50:56 | injected champ=80 skin=80038 in 107 ms
rose_*.log    19:51:03 | [INJECT] cslol: pending skin 80001 (champion 80)
              19:54:08 | [HISTORIC] Stored last injected ID 80001 for champion 80
```

The bridge had a cached overlay for 80038 from an earlier pick, the client echoed that skin
(it still reports the skin Rose forced last time), and that echo arrived nine seconds before
Rose's own pick did. Two defects made the echo win for the whole match:

1. **Nothing re-read `pending.json`.** The idle loop decided what to enqueue from
   `historic.json`, and that file is only written when the match ends. `ReadPendingSkin` was
   used in exactly one place - the base-skin branch of `Enqueue` - so a non-base echo skipped
   it. Rose's `pending.json` is the pick the pipeline is about to inject; it is the earliest
   and most authoritative signal the bridge has. The loop now reads it first (T064).
2. **Speculative work cancelled itself.** `BuildBaseOverlay` dropped an idle prefetch when
   `_yieldToPick` was set, and every `WarmOverlay` (including a warm for the same champion)
   sets it. At 19:54:09 the log reads `ready: pantheon skin 80001 ...` followed 0.4 s later by
   `build cancelled for 80/80001: a newer pick is waiting`, with no pick waiting. The test is
   now "is a pick queued and not yet injected" (`WantedKey != null && WantedKey != LastInjected`).

Lesson: a tie-break flag is only as good as the thing it stands for. `_yieldToPick` meant
"somebody warmed something", not "somebody is waiting", and the difference cost a whole match.
