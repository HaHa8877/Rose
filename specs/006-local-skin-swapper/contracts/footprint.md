# Contract: Footprint

**Owner**: `cslol-bridge/injection tools layout`, `InstallFootprint` in the installer script
**Consumers**: packaging, `probe-footprint.ps1`

The user's constraint is explicit: "我不希望做的软件太臃肿". Footprint is therefore a contract
with numbers, not a wish.

---

## C1 — What may ship

| Item | Bytes (measured) | Necessary because |
|---|---|---|
| `mod-tools.exe` | 1,097,728 | The only writer whose archives the game accepts |
| `cslol-dll.dll` | 615,288 | `mod-tools` fails with `STATUS_DLL_NOT_FOUND` without it |
| `libzstd.dll` | 635,904 | Decoding game archives |
| `vcruntime140.dll` | 176,488 | `libzstd`'s only non-system dependency |
| `RoseCslol.exe` | ~100,000 | The injector |
| `champions.json`, `overlay.config` | < 10,000 | Champion names, overlay defaults |

## C2 — What must not ship

| Item | Bytes | Why it went |
|---|---|---|
| `hashes.game.txt` (×2 hard-linked) | 223,080,000 | `mkoverlay` works without it (measured: exit 0, 2,866 ms, one archive written). Our reader computes path hashes itself |
| `wad-extract.exe` | 831,488 | Reading is `RoseCslolWad` |
| `wad-make.exe` | 933,888 | Writing is `mod-tools`; the repack path is gone |
| `hashes.game.txt` copies under `_internal\injection\tools` | (same file) | Same reason; the hard link is removed too |

Removing the table also removes the update machinery that existed only to refresh it — one
network path, one elevated write, one failure mode.

## C3 — Budgets

| Scope | Budget | Enforcement |
|---|---|---|
| Install directory | ≤ 290 MB | `probe-footprint.ps1` fails above it |
| Working set (`overlay-cache` + `live` + `work`) | ≤ 800 MB | Byte-budget eviction after each build |
| Prepared overlays kept | 16, subject to the byte budget | Whichever binds first |
| Per-overlay | ≤ 200 MB | A larger one is flagged in the log with its size |

The byte budget replaces the old count-based LRU because overlay sizes differ by ~9× between
champions.

## C4 — Skin library

`%LOCALAPPDATA%\Rose\skins` (4,045.5 MB) and `%LOCALAPPDATA%\Rose\classic` (640.4 MB) hold the
same packages in two layouts. Merge by package identity (`sha256` of the `.fantome`), keep the
current layout, and remove a legacy copy only after the current one is verified readable.

Rules:

1. Never delete a package the user imported without a verified replacement at the current path.
2. Never delete on startup; merge is an explicit operation with a log line per package.
3. The library is user data: it does not count against the working-set budget, but its size is
   reported.

## C5 — Installer obligations

1. Silent install must succeed into a fresh directory and produce exactly the C1 set.
2. The installer must not create a hard link to a file that no longer ships.
3. Uninstall must leave `%LOCALAPPDATA%\Rose\skins` in place (user data) and remove everything
   else it created.
4. After uninstall, the game directory must be byte-identical to before install (contract
   `footprint` §C6).

## C6 — Game directory is read-only for us

Verified hazard: a junction staging root was resolved to the real install path by
`GetFinalPathNameByHandle`, after which `mod-tools` chose to write into
`.../Game/DATA/FINAL/Champions/LeeSin.wad.client`. Every write path is therefore resolved with
`Path.GetFullPath` and checked for reparse points before use, and no code path writes under the
configured game root.

`probe-footprint.ps1` snapshots the game's `DATA/FINAL/Champions` `name:size:mtime` before and
after a full build cycle and fails on any difference.

## C7 — Probe assertions (`probe-footprint.ps1`)

1. `hashes.game.txt` is absent from the install directory (both locations).
2. `wad-extract.exe` and `wad-make.exe` are absent.
3. Install directory total ≤ 290 MB.
4. A real build succeeds with the table absent (this is the regression that matters).
5. Working set ≤ 800 MB after a build cycle, and eviction logged when it runs.
6. Game `DATA/FINAL/Champions` stats unchanged across the cycle.
7. Uninstall removes the install directory and leaves `skins` intact.
