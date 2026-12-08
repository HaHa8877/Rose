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

## R24 — The string table is readable, its key hash is not yet pinned

Measured on this install, `DATA/FINAL/Localized/Global.zh_CN.wad.client` →
`data/menu/en_us/lol.stringtable`, **22,146,480 B**, sha256
`1D6D82D94F54277CFC53C6C815F9BBB6A1F4B4A23A24A26524E3B2746F497E4D`, taken with the new
`--wad-dump` command (one call, read plus decode).

Layout, confirmed byte by byte:

```
0 .. 3        "RST"
3             u8   version = 5
4             u32  entry count            139,767
8             u32  unknown                311,392
12 .. 1,118,148    entries, 8 bytes each   12 + 139767*8 = 1,118,148
1,118,148 .. EOF   string pool, UTF-8, NUL separated (22,146,480 - 1,118,148 = 21 MB of text)
```

Per entry `u32 hash`, `u32 offset`. 124,556 of the 139,767 hashes are distinct, so the table
carries collisions or aliases - a lookup must not assume one row per key.

The offsets do not point at the string itself: entry 17402 carries 6,932,431 while the text
`兔子跳</itemName>` really starts at 6,933,211 (a 780-byte gap), and entry 1 carries 6,936,264 for
text at 6,933,211. So an offset marks the start of a *block* that several entries share, and the
exact string inside it needs whatever the gap encodes. Not resolved.

The key hash is not pinned either. Both candidates were tried and neither matched: FNV-1a 32 over
`game_character_displayname_Aatrox` and xxh32 seed 0 over the same key. PowerShell 5 cannot do
unchecked 32-bit multiply (it promotes to double and throws on overflow), so these two tests were
inconclusive rather than negative; the real comparison has to run in C# where `unchecked` exists.
That is the next step, and it is cheap: `--stringtable-dump` prints the computed hash next to each
candidate key, so one run settles it.

Why this matters for the feature: the loading screen name is a string in this table, and the only
way to address it is by key hash. Until the hash function is known, T024 (`StringTable.Write`)
cannot start - writing a table with a wrong hash produces a name that never appears, which is
worse than no name because it looks like the feature ran.
