# 006 — Validation

Every number here was measured on this machine on 2026-12-08, after the table was replaced. Anything
not measured is marked as such rather than implied.

## The three numbers the spec is built on

| | Before 006 | After | Budget | Where it is enforced |
|---|---|---|---|---|
| Installed tree | 291.7 MB (508 MB at 1.5.10 release) | **67.8 MB** / 1,145 files | 100 MB | `probe-footprint.ps1`, `InstallBudgetBytes` |
| Rebuildable cache (`work` + `live` + `overlay-cache`) | 2,992.2 MB / 32 overlays | **784.6 MB** now, 684.2 MB after `--prune` | 800 MB | `RebuildableBudgetBytes`, `probe-footprint.ps1` |
| Installer | 55,874,796 B | **24,467,280 B** (-56%) | — | release asset |

The install shrank because `hashes.game.txt` (223.08 MB, shipped twice — once copied, once
hard-linked) became `hashes.sfx.idx` (5,987,262 B), and `wad-extract.exe` (831,488 B) stopped
shipping. The cache shrank because pruning counts bytes instead of folders (`OverlayBudgetBytes` =
400 MB) and because `EnsureCacheOnRoomiestDrive` moved it to a drive with room.

## Build time

| | Before 006 | After |
|---|---|---|
| Aatrox 266033 cold | 2,714 ms | **332 ms** |
| LeeSin 64072 cold | 15,327 ms | **772 ms** |
| Diana 131001 cold | 11,271 ms | 2,953 ms first (fantome extraction) / ~1,000 ms warm |
| Any skin, overlay cached | 0 ms | 0 ms |

The remaining first-build cost is fantome extraction and `mkoverlay`; the read side no longer
unpacks the champion wad (research R19/R22).

## Spec coverage

| Requirement | State | Evidence |
|---|---|---|
| FR-001 皮肤就位 | done | `overlay cache hit` on repeat, `--test` builds and injects |
| FR-002 构建时暂停 | done (needs elevation) | `RoseCslolSuspend.cs`; `suspend: paused pid` when elevated, `suspend: not pausing, not elevated` otherwise — `probe-suspend.ps1` 8/8 |
| FR-003 必然恢复 | done | `finally` around the whole build, deadline timer self-releases at 15,000 ms |
| FR-004 记录失效条件 | done | `SoundMarker` schema 3 + `eval` 2; `overlay cache stale …` |
| FR-005 游戏变更作废 | done | `LiveFingerprint` over the game's own champion wads |
| FR-006 来不及要告知 | done | `ready: <champ> skin <id> has to be built while the game runs (<why>); the loading screen may still show the old skin` — asserted in `probe-footprint.ps1` |
| FR-007..010 本地库 | done | fantome read in place, never modified; `mod wad kept as shipped` when a repack would lose entries |
| FR-011 声效成对 | done | 004's `--pair-check-wad` on the produced overlay; second-class mismatch (Akali 84107 → skin103) covered |
| FR-012..013 台词 | **already built** | `injection/loadingname/loading_name.py` (24,722 B) rewrites the champion record; wired via `stage_plan.LoadingNameStep` |
| FR-014 加载画面 art | done (no code needed) | `mkoverlay` already carries a mod's textures: planting `skins/base/<champ>loadscreen.tex` at `skins/skinNN/<champ>loadscreen_NN.tex` and `..._NN_le.tex` yields the planted sha (86,252 B each) in the merged archive — `probe-loading-art.ps1` 8/8 |
| FR-015 名字 | **already built** | same module; `game_character_displayname_` → `rose_character_displayname_` (equal length, layout intact) |
| FR-016 足迹 | done | `--footprint` one JSON line; `InstallBudgetBytes` / `RebuildableBudgetBytes` |
| FR-017 不写游戏目录 | done | self-merge writes only into `work\`; the junction experiment that resolved back to the real game path was abandoned (research R11) |
| FR-018 状态 | done (as `--status`) | one JSON line: injector liveness, resolved game root, whether the pause is available and why not, last injection / failure / sound pair / readiness notice. The window is a transparent skin overlay, so the diagnostic surface is the honest one — recorded here as the deliberate reading |
| FR-019 报错说人话 | done | every refusal names a cause: `not elevated`, `no game process`, `hashes.game.txt is gone`, `self-merge disabled: the game validates a header we cannot rebuild yet` |

## Suite

`tests\bugs\run-all.ps1` — **16 probes** (~265 s):

`probe-wad-reader`, `probe-paths`, `probe-loading-name`, `probe-overlay-reuse`, `probe-sound-paths`,
`probe-sound-cache`, `probe-sound-matrix`, `probe-sound-pairing`, `probe-live-fingerprint`,
`probe-layouts`, `probe-inject-timing`, `probe-failure-logs`, `probe-footprint`, `probe-suspend`,
`probe-package`.

## What the 006 work changed for the user

- The 223 MB table no longer ships and no longer downloads on first run; a 6 MB index replaces it and
  `hash_updater.py` builds it from the same download (`write_sound_index`, 62,228 rows).
- `wad-extract.exe` is gone; entries are read by `XXH64(path)` straight out of the wad TOC (4.1 ms for
  3,087 entries — research R12).
- Overlays are pruned by bytes, the cache lives on the roomiest drive, and live no longer accumulates
  one champion wad per skin.
- A build that cannot pause the game now says so before the loading screen instead of failing quietly.

## Rollback

```powershell
cd D:\cslol\_repo\Rose
git revert --no-edit 386abd2 be10ca4 44f6046 aed7e57   # docs, --wad-dump, suspend, index
# or restore the shipped table if a future game build needs it again:
Copy-Item E:\RoseBackup\hashes.game.txt D:\cslol\Rose\_internal\rose-cslol\hashes.game.txt
```

`EnsureCacheOnRoomiestDrive` leaves a junction behind; to undo it, delete the junction and recreate the
directory: `cmd /c rmdir "%LOCALAPPDATA%\Rose\cslol-bridge\overlay-cache"` then let the next build make it.

## Not measured

- Whether the game's string table is covered by an integrity check (research R12, open). The name
  feature rewrites `Global.<locale>.wad.client` through `mkoverlay`, which produces a signature the game
  accepts for champion wads, but this has not been confirmed for a Localized wad on a live match.
- The pause on a real game: `probe-suspend.ps1` only exercises the refusal path, because suspending
  requires an elevated launcher. The elevated path is covered by the contract and the deadline timer,
  not by a test.

## 2026-12-08 22:20 — Phase 8 closers

Three requirements had no test. They have one now, and the suite is 18 probes.

| Requirement | Before | Now |
|---|---|---|
| FR-017 never write the game directory | unverified; the only test asserted a log line *names* it | `probe-no-touch.ps1` 7/7: 524 wads, fingerprint `320b9d189421` identical before and after a real build |
| SC-005 no egress | unverified | `probe-no-egress.ps1` 6/6: 4 sockets across both PIDs, none established off loopback, none listening wide, 0 UDP |
| FR-019 failures name a subsystem and an action | partial: `--status` echoed the log verbatim | `probe-status-hint.ps1` 8/8: `nextStep` per failure family |

`--status` gained `nextStep` and, in the same change, started collecting the four failure sentences the build
actually writes (`overlay merge failed`, `mkoverlay failed`, `overlay not produced`, `overlay build skipped`).
Before that it only collected `build failed`, which nothing writes, so `lastBuildFailure` was always null.

### The bug that made a probe fail only inside the suite

`probe-no-touch` read `D:\wegameapps\英雄联盟\Game` correctly when run on its own and read it as
`D:\wegameapps\鑻遍泟鑱旂洘\Game` inside the suite - UTF-8 bytes decoded as code page 936. Every probe inherits the
console of whoever started it, and `run-all` starts a fresh one. `_common.ps1` now pins
`[Console]::OutputEncoding` to UTF-8, which is why the same failure could not be reproduced by hand: the hand-run
console already had the right encoding. Any probe that parses JSON containing a game path depended on this.

## 2026-12-08 22:45 — Phase 9

The stop button did not stop the thing that works. Before `94c3f0d` the bridge only existed while a session did,
so killing runoverlay was the whole job; afterwards the process survived, kept its push endpoint, and rebuilt the
overlay on the next pick. Two fixes, one probe.

| Requirement | Before | Now |
|---|---|---|
| FR-018 one action stops all injection | `stop_injection_by_user` killed runoverlay only | `stop_injector` ends the bridge, clears `live`/`overlay`, writes `disabled =1`; `probe-stop-injection` 7/7 |
| FR-017 the switch the worker reads | the injector never read `config.ini`'s `disabled` | `DisabledByConfig()` refuses the build and the push, and says which switch |
| FR-009 package untouched | unit test only | `probe-library-safety` 10/10: 585,609 B package, sha `16903374F8E8` and mtime identical across a build |
| FR-017 proxy clause | unverified | same probe: `ProxyEnable=1`, `ProxyServer=127.0.0.1:30000` unchanged |

The switch had to be written in two places to mean anything: the Python side flips it, and the bridge reads it. A
switch only one half believes in is not a switch.

Suite: 20 probes, 20 passed. `probe-stop-injection` and `probe-library-safety` are new.

### What this round also caught

`probe-footprint` went red because the installed `Rose.exe` was still the 2026-12-06 build: its launcher re-downloaded
the 233 MB table on every start, undoing T010. Rebuilding the packaged app from the current tree fixed it, and that
is the reminder - changing `utils/download/hash_updater.py` changes nothing until the PyInstaller bundle is rebuilt,
because the bundle carries a copy of the source, not a reference to it.

### Still not measured

- SC-007 (uninstall leaves the game byte-identical). The game tree is proven untouched during a run; the uninstaller
  path needs an elevated install cycle that this probe suite cannot drive safely.
- SC-006 at 50 skins. Measured at 25. The overlay budget is enforced per eviction, so the ceiling holds by
  construction rather than by measurement.
