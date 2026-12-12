# Research: what upstream changed, and what it is worth to this fork

- **Slug**: upstream-wadalign
- **Date**: 2026-12-10
- **Method**: `git fetch https://github.com/Alban1911/Rose.git` into `refs/remotes/uptmp/*`, then `git diff 3b86d84..uptmp/main`, `git show` of the new modules, and reading `CONTRIBUTING.md` on `uptmp/main`. Fetch was done with `-c http.proxy= -c https.proxy=` because this machine's git config still points at a dead `127.0.0.1:7897`; direct HTTPS works.

## R1 — Scope of the change

- Merge base with us: `3b86d84` "docs(readme): warn that Rose no longer works since the Vanguard update" (2026-11-27).
- `uptmp/main` is **27 commits** ahead: `212 files changed, 22008 insertions(+), 31430 deletions(-)`.
- Three releases: `1.6.0` (WadAlign lands), `1.6.1`, `1.6.2`.
- **MIT licensed** ("Copyright (c) 2026 Alban and Florent") — the code can be vendored into our fork with attribution.

## R2 — The one change that matters: WadAlign replaces the injector

`46f313b refactor(inject): remove the LTK Manager backend ahead of WadAlign`
`5dd38e0 feat(inject): apply skins by aligning them into the game's WADs`

New package `injection/wadalign/` — 3,212 lines of pure Python:

| file | lines | role |
|---|---|---|
| `wad.py` | 172 | WAD v3 helpers: header 272 B, entry 32 B (`u64 path hash, u32 off, u32 csz, u32 usz, u8 type, u8 dup, u16 pad, u64 ck`), `path_hash = xxh64(lower(path))`, `cached_toc`, zstd frame walking |
| `xxh3_align.py` | 503 | closed-form solver that picks 32 bytes so that `xxh3_64(prefix+suffix) == target`, in O(1) |
| `build.py` | 1067 | turns `.fantome`/`.modpkg` into a patch: which slot gets which bytes |
| `patch.py` | 348 | writes the patch in place, durably records originals, restores |
| `propbin.py` | 1107 | edits game-data BINs (create/clone/remove objects, retarget strings) |

Dependencies of `build.py`: `xxhash`, `zstandard`, and `utils.core.logging.get_logger` — nothing else from upstream's tree. (`1727ce5` adds numpy/PyYAML to the installer for the *other* modules, not for wadalign.)

### How it dodges the wall we hit

Our 005 attempt built a whole new WAD and the game answered
`ALE-18967994 … WadFile mount failed … Problem: Inconsistent`.
WadAlign never writes a table of contents. Every changed slot is padded/compressed so that its **compressed size, uncompressed size and XXH3_64 checksum stay exactly the game's**, with the 32 solved bytes hidden inside a zstd **skippable frame** (`0x184D2A50–0x184D2A5F`) that follows the real frame; `holds_patch()` distinguishes such a chunk from the game's own. So the header and TOC are byte-identical and the game has nothing to object to.

Placement rules (from `build.py`'s docstring): `skin0.bin` is too big for its own slot once rewritten, so it is **split** into unused TFT/Loot slots of `Global.wad.client` (`GLOBAL_BORROW_SLOTS`) and the champion's slot gets a small linking BIN; an events bank goes to its own slot, another `_events.bnk` slot the skin does not use, or a map's `MAP_EVENTS_DONORS`; a shared bank goes to `Common.wad.client`'s own slot or a map donor; a mesh is trimmed (`trim_skn_to_fit`); a texture too big is re-encoded at a lower resolution. Play actions are retargeted inside the bank (`retarget_play_actions`).

### Writing and restoring (`patch.py`)

- `originals.pack` (filled while building ahead) or `applied.bin` (written with the record) hold the original slot bytes, flushed to disk **before the first byte of a game file changes**; `applied.json` marks the patch as applied.
- Nothing is written unless every WAD opens for writing, matches the size/header/TOC the patch was built for, and every slot still holds the game's bytes.
- Order: hosts (Global, maps) first, champions last; restore in reverse, stopping at the first WAD that cannot be restored, so the game never sees a `skin0.bin` pointing at missing files.
- A WAD whose TOC changed (game update / repair) is skipped — nothing of ours is left in it.
- A killed Rose restores at its next start (`recover_at_startup`).

### Scheduling (`backend.py`, `threads/utilities/loadout_ticker.py`, `threads/handlers/injection_trigger.py`)

- From champion select, the patch for the current selection is **built ahead** in the background; nothing is written.
- `plans.py` keeps each package's placement in `%LOCALAPPDATA%\Rose\wadalign\plans` (**≤ 2 GiB, oldest first**); reuse costs "about a tenth of a second".
- At the **Injection Threshold** (default 0.5 s before the end, 0.35–2 s in Settings) the ticker forces the base skin through the LCU and the patch is written — "about a tenth of a second". Late changes are ignored; nothing is written once the game runs.
- `5da8265` (#615) stops a game that never exited from blocking every later game: `leftover_games()` + `_restore_past_leftovers()`.

## R3 — What else came with it (side findings)

- `9ac073a` custom mods of any kind (fonts, maps, announcers, interface, effects) go through the same patch — `mods.py` holds their rules.
- `42aa8dc` game-data object edits (`create`, `clone`, `remove`) via `propbin.py`; `52c7326` borrowable slots last; `1ad98fa` writes data several files share when a mod replaces them alike.
- `398afa5`/`c419edc`/`953fcf3` warn when an added mod has parts that cannot be applied.
- `a9b755c` builds friends' party skins ahead with the selection (Party Mode).
- `e965338` (#617) stops re-creating the chroma button in a loop.
- `cbe2a73`/`c3fbac3` the 100 ms threshold and on-demand refresh.
- Deletions on their side we must **not** inherit blindly: `injection/loadingname/` (replaced by BIN edits), `utils/download/hash_updater.py` + `hashes_downloader.py` (we depend on `write_sound_index` for `hashes.sfx.idx`), `utils/system/windows_account.py` (we just fixed `COMPAT_LAYERS_KEY` there), the whole LTK Manager backend (`5dd38e0`/`9adad79`).

## R4 — What it means for our five open bugs of 2026-12-10

| Ours | Under WadAlign |
|---|---|
| T050 pick starved behind prefetch (`build cancelled for 412/412006`) | **disappears**: there is no overlay build competing with the pick; the patch is built ahead and written in ~0.1 s |
| T051 push before the pick settles (266033 vs 266002) | becomes "which selection the patch was built for"; the threshold takes the selection at one instant, so the race shrinks to the selection itself |
| T052 VO taken from `Aatrox.en_US` | **disappears structurally**: the patch targets the locale WAD the client reads; the skin's own VO slots live in that same WAD |
| T053 every overlay marked stale | **disappears**: no overlay cache; per-package placements instead |
| T054 no probes for the above | **replaced by new obligations**: checksum invariance, apply/restore idempotence, crash recovery, TOC-change skip |

## R5 — Verdict input (evidence, not decision)

- Directly reusable: **yes**, as a vendored package (`injection/wadalign/` + its three test files), MIT, ~3.2 k lines, two third-party imports we already ship (`xxhash`, `zstandard`).
- Not directly reusable: upstream's *application* layer (`backend.py`'s wiring into `threads/`, the LCU threshold ticker, the party relay). We would keep our own scheduling but copy the threshold idea.
- Cost of adopting: our C# bridge (`RoseCslol.exe`, 120 KB + `cslol-dll.dll` 615 KB, mod-tools 1.1 MB, overlay cache, 25 probes) becomes dead weight; the game's own files get written each match (originals a few tens of MB per game), which needs admin and a restore we can trust.
- Cost of **not** adopting: every spec from 005 on is tuning a mechanism whose per-skin cost (86–111 MB, 3,391 MB of maps, 8–16 s) is structural.

## R6 — Spike: a real patch from a real package (read-only, 2026-12-10)

Vendored `injection/wadalign/` (13 files, 470 KB with `host_slots.json` 240 KB) plus upstream `utils/core/modpkg.py` into `%TEMP%\waspike`, shimmed `utils.core.logging.get_logger`, installed numpy from the `numpy-2.5.5-cp312-cp312-win_amd64.whl` wheel (12 MB — `xxh3_align.py` imports numpy; this is why `1727ce5` ships it), and called

```python
build_patch([Path(".../skins/266/266033/266033.fantome")], Path(r"D:\wegameapps\英雄联盟\Game\DATA\FINAL"), 11)
```

| | |
|---|---|
| first build (no chunk cache) | **1,269 ms** |
| second build | **408 ms** |
| patch payload | **866,775 B** (vs our overlay: 111.9 MB model + 86.7 MB en_US + 114.3 MB zh_CN) |
| WADs touched | `Global.wad.client` 2 slots, `Bootstrap.windows.wad.client` 1, `UI.wad.client` 1, `Aatrox.en_US.wad.client` 1, `Aatrox.wad.client` 2 |

Nothing was written to the game; `build_patch` only produced the plan.

**Defect found in the spike (matters for us):** `build.py:1236` picks the game's locale as "the champion's one locale WAD" — `locale = locales[0] if len(locales) == 1 else None`. Our WeGame install has **both** `Aatrox.en_US.wad.client` and `Aatrox.zh_CN.wad.client`, so `locale` becomes `None`, the localized VO paths stay `en_US`, and the patch lands in `Aatrox.en_US.wad.client` — English lines on a `zh_CN` client, i.e. our F3 returns for a different reason. Adopting the package means replacing that heuristic with the client's own locale (LCU `locale`, or `config.ini`), not the file count.

