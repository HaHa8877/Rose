# Implementation Plan: Local Skin Swapper

**Branch**: `006-local-skin-swapper` | **Date**: 2026-12-07 | **Spec**: [spec.md](./spec.md)

**Input**: User description: "做一款和aatrox一样的软件，但是换肤在本地运行。你可以查看aatrox的代码和方式去构建" — plus, at planning time: "你可以选择在当前仓库改代码，重写需要改的程序，因为我不希望做的软件太臃肿。记住使用 aatrox 的思想（它的皮肤在加载是有名称的）"

## Summary

Turn the existing project into a lean local skin launcher with the third-party launcher's
behaviour: freeze the game while preparing a skin, write the skin's name into the loading
screen, keep everything on disk and offline. The work is mostly **deletion and re-plumbing**,
not new machinery:

- Delete the 223 MB hash table. Measured: `mkoverlay` succeeds without it (exit 0, 2,866 ms,
  one champion wad written) because it derives paths from the game archives themselves. Our
  own reader already computes path hashes directly (research R4), so nothing on our side needs
  the table either.
- Delete `wad-extract.exe` and `wad-make.exe`. Their jobs are covered by `RoseCslolWad.cs`
  (read) and `mod-tools mkoverlay` (write).
- Add game suspension around the build — the actual reason the third-party launcher feels
  instant (spec §Problem Evidence).
- Add the loading-screen name, written the same way the third-party launcher writes it: as a
  mod that `mkoverlay` merges into `Global.<locale>.wad.client`, never by writing a game
  archive ourselves (research R21 forbids that).

Net code change: two new C# files (~330 lines), one new Python module (~170 lines), edits to
the injector's build path. Net data change: −223 MB installed, −1.7 MB of binaries.

## Technical Context

**Language/Version**: C# 5 (in-box .NET Framework compiler) for the injector; Python 3.12 for
the application shell; PowerShell 5.1 for probes.

**Primary Dependencies**: `mod-tools.exe` 1.05 MB and `cslol-dll.dll` 0.59 MB (both required —
`mod-tools` fails with `STATUS_DLL_NOT_FOUND` without the DLL). `libzstd.dll` 0.62 MB and
`vcruntime140.dll` 0.17 MB for archive decoding. Nothing else.

**Storage**: install directory (currently 499.5 MB of `_internal`, of which 223.08 MB is the
hash table); per-user data under `%LOCALAPPDATA%\Rose` (currently 849 MB working set,
640 MB legacy skin library, 4,045 MB current skin library).

**Testing**: `tests/bugs/run-all.ps1` — 13 probes, the only accepted definition of green.

**Target Platform**: Windows 10/11 x64, game installed on any volume, launcher running elevated
(it must pause the game, which runs elevated).

**Project Type**: desktop application plus a native helper; single repository, two runtimes.

**Performance Goals**: skin ready within 3 s of selection, or the game is paused for that long
and no longer; warm skin 0 ms; install ≤ 290 MB; working set ≤ 800 MB.

**Constraints**: no network of the launcher's own; no write into the game directory; the game
validates its own archives so we never author one; C# 5 syntax ceiling; the game must never be
left paused.

**Scale/Scope**: one player, one game instance, skin library of tens to low hundreds of
packages, one prepared skin at a time.

## Constitution Check

Against `.specify/memory/constitution.md` v1.0.0:

| Principle | How this plan complies |
|---|---|
| **I. Observable Failure** | Every new failure path names its subsystem: suspension reports `suspend: paused the game for {0} ms` and `suspend: could not pause the game ({0}), building without it`; the name mod reports `name: wrote {0} for {1}` or `name: skipped, the string table has no entry for {0}`. No `catch { return null; }` in new code. |
| **II. Verify Artifacts** | Deleting the hash table is only accepted after an actual `mkoverlay` run with the table absent (done: exit 0, artifact 188.8 MB, one wad). The name mod is verified by reading the produced `Global.*.wad.client` back and confirming the string table entry before the match. |
| **III. Versioned State** | The name-mod cache key includes the game `Global.*` size+mtime, the requested text, and the package identity; a changed input produces a different key rather than a stale hit. Suspension state is never persisted. |
| **IV. Bounded Dependencies** | Dependency set shrinks: three binaries to two, one 223 MB data file to zero. Nothing new is introduced. Suspension is a documented elevated-only capability with an explicit off switch. |
| **V. Reversible by Default** | `NameModEnabled` and `SuspendEnabled` constants default on but can be flipped to reproduce the old behaviour in one rebuild. Every removed file is listed with the commit that removed it. |

No violations. Complexity added (two files) is smaller than the complexity removed (one
external binary pair, one 223 MB artifact, one race condition).

## Project Structure

### Documentation (this feature)

```text
specs/006-local-skin-swapper/
  spec.md              # what and why
  plan.md              # this file
  research.md          # measurements and decisions R1–R12
  data-model.md        # entities and their lifecycles
  contracts/
    suspend.md         # pausing the game: preconditions, guarantees, log lines
    name-mod.md        # building the loading-screen name mod
    footprint.md       # what may ship, what must not
  quickstart.md        # build, deploy, verify, roll back
  checklists/requirements.md
```

### Source (repository root, existing files marked •)

```text
cslol-bridge/injector/
  RoseCslolWad.cs          • add StringTable read/write
  RoseCslolSuspend.cs        NEW  game pause/resume
  RoseCslolInjector.cs     • suspend around build, name-mod hook, --name-report
  RoseCslolSound.cs        • unchanged
  RoseCslolBanks.cs        • unchanged
  RoseCslolHashIndex.cs    • reduced to a name-hint helper, no longer a hard requirement
  runtime/libzstd.dll      • stays
  runtime/vcruntime140.dll • stays
  (hashes.game.txt)          DELETED
  (wad-extract.exe)          DELETED
  (wad-make.exe)             DELETED

injection/overlay/
  name_mod.py                NEW  string-table patch + mod directory

tests/bugs/
  probe-footprint.ps1        NEW  install size, no hash table, no removed tools
  probe-suspend.ps1          NEW  pause is bounded and always released
  probe-name-mod.ps1         NEW  name appears in the produced Global archive
  run-all.ps1              • 13 → 16 probes
```

## Design Decisions

### D1 — Replace the 223 MB hash table with a 5.99 MB sound index

`mkoverlay` was run from a directory containing only the tool binaries and one mod, with
`hashes.game.txt` absent: `exit=0`, 2,866 ms, `[INF] Writing wad: DATA/FINAL/Champions/Kayle.wad.client`,
artifact 188.8 MB. The earlier `exit=-1073741515` (`STATUS_DLL_NOT_FOUND`) was a missing
`cslol-dll.dll`, not a missing table — an easy and expensive misreading.

Our reader has not needed the table since research R4: path hashes are XXH64 of the lowercased
relative path, verified against the table's own values for known entries and against the TOC for
entries the table gets wrong.

**But the table is not free to drop.** T002 removed it from a live install and re-asked the skins
the matrix covers. `84/84107` came back `same` with `audioSrc=akali_base_sfx_audio.bnk` instead of
`ok` with `akali_skin103_sfx_audio.bnk`: a mod whose events bank points at skin 103 went silent
again, exactly the 004 bug. The cause is `SoundBankNames`, which enumerates `n = 1..99`, while real
skin numbers reach **301** (`102, 103, 106, 116, 301` all exceed 99). Without the table nothing
supplies `akali_skin103_sfx_audio.bnk` as a candidate; the only candidate left is the base bank,
and an identical base bank reads as "already correct".

So the table is replaced, not deleted:

- `SoundBankNames` / `LoadscreenNames` enumerate `n = 1..399`.
- The 2,343,515-line text table (233,920,134 B) becomes a **62,228-entry sound index**
  (`hashes.sfx.idx`, **5,987,262 B**) covering `_sfx_audio.bnk`, `_sfx_events.bnk`, `_vo_audio.bnk`,
  `_vo_audio.wpk`, `_vo_events.bnk`. Same binary format `HashIndex` already reads (magic "RHIX",
  version 1).
- `HashIndex` can load such an index with no source text beside it (`TryLoadStandalone`: validates
  magic and version only; the source length/mtime pair cannot be checked, which is acceptable —
  refusing to load would throw away the only copy of those paths).
- `Hashes` prefers `work\hashes.idx` when the text table exists, and falls back to the shipped
  `hashes.sfx.idx` when it does not.

Net: 227.9 MB → 5.99 MB on disk, and the Akali regression stays fixed.

### D2 — Delete `wad-extract.exe` and `wad-make.exe`

`RoseCslolWad.cs` reads entries directly (`--wad-read` is 1–2 ms per entry). Writing is done by
`mod-tools mkoverlay` because the game validates a header signature we cannot rebuild
(research R21). Neither binary is invoked by the new path; both leave the installer.

### D3 — Pause the game instead of racing it

The third-party launcher imports `NtSuspendProcess` / `NtResumeProcess` and logs
`[monitor] game suspension monitor started` … `Game resumed`. That, not a faster build, is why
its 2-second build never loses. Implementing the same pause costs ~120 lines and removes the
entire class of "skin exists but arrived late" failures.

Guarantees (contracts/suspend.md): the pause is bounded by a deadline; it is released on build
failure, on exception, on launcher shutdown, and on game exit; if the pause cannot be taken the
build proceeds without it and says so; the pause is never taken when no build is needed.

### D4 — Loading-screen name as a mod, not as an authored archive

The third-party launcher logs `加载页名称: 霸天战士 雷恩加尔 (Global.zh_CN.wad.client)` and its
`mkoverlay` output includes both `Global.en_US` and `Global.zh_CN`. It builds a mod that
overrides the string table and lets `mkoverlay` merge it.

We do the same: a `namemod_<skin>` directory containing `data/menu/en_us/lol.stringtable` with
the skin's display entry rewritten, plus a `META/info.json`. `mkoverlay` merges it into the
locale archives alongside the champion wad. We never write a `Global.*.wad.client` ourselves —
that is exactly the archive-authoring path that produced `Inconsistent` (research R20/R21).

The entry to rewrite is the champion's skin display key in `lol.stringtable`. Measured facts:
`Global.zh_CN.wad.client` is 4,175,519 B and contains exactly two files
(`data/menu/en_us/lol.stringtable`, `tft.stringtable`); the table holds `腥红之月 亚托克斯` at
offset 15,795,441 and champion names such as `亚托克斯` at 1,117,637.

### D5 — Shrink what ships, not what works

Removals are data and duplicate binaries, never capability:

| Removed | Size | Why it can go |
|---|---|---|
| `hashes.game.txt` ×2 | 223.08 MB | D1 |
| `wad-extract.exe` | 0.79 MB | D2 |
| `wad-make.exe` | 0.89 MB | D2 |
| `classic` skin library | 640.4 MB user data | duplicate of `skins`; merged, not deleted silently — see contracts/footprint.md |

Install: 499.5 MB `_internal` → ~275 MB, and after the Python shell's own trim, under 290 MB
total. Working set: the existing LRU (16 overlays, map wads dropped) plus a byte budget.

### D6 — No new top-level product

Everything lands in this repository, in the existing injector and the existing shell. The
"new software" is the existing program after the fat is removed, not a second application
sitting next to it.

## Implementation Phases

**P1 — Remove the fat (no behaviour change).** Delete the table and the two binaries from the
installer and the build; make `RoseCslolHashIndex` optional; add `probe-footprint.ps1`; confirm
13 existing probes still pass and a real build still succeeds. Exit criterion: install under
290 MB, every probe green.

**P2 — Pause the game.** Add `RoseCslolSuspend.cs`, wire it around `BuildBaseOverlay`, add
`probe-suspend.ps1` (bounded pause, released on failure, skipped when nothing to build).
Exit criterion: a build that previously lost the race now completes with the game paused and
resumed, and the log shows both.

**P3 — Loading-screen name.** Add `StringTable` to `RoseCslolWad.cs`, `name_mod.py`, the
`namemod_<skin>` merge path, `--name-report`, `probe-name-mod.ps1`. Exit criterion: a match
shows the requested text; a skin with no name override shows the game's own.

**P4 — Footprint and shell trim.** Merge the duplicate skin libraries, add the cache byte
budget, trim the Python shell to what the UI actually imports. Exit criterion: install ≤ 290 MB,
working set ≤ 800 MB after 50 skins.

**P5 — Release.** Rebuild installer, silent install → run → uninstall, publish.

## Complexity Tracking

| Decision | Why it is worth it | Alternative rejected |
|---|---|---|
| Pausing the game | Only mechanism that closes the timing gap; measured in the reference launcher | Bigger cache, faster builds — both still race |
| Name mod via `mkoverlay` | Reuses the only writer that produces game-accepted archives | Authoring `Global.*.wad` ourselves — proven to corrupt (R21) |
| Keeping `mod-tools` | It is the only way to write an acceptable archive | Self-merge — blocked by header signature (R21) |
| Two new files | 330 lines buys the pause and the name | Zero-line alternative does not exist |
