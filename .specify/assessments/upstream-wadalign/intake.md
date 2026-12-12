# Idea Intake: adopt the original author's WadAlign injector

- **Slug**: upstream-wadalign
- **Created**: 2026-12-10
- **Source**: https://github.com/Alban1911/Rose (allowlisted host, fetched with `git fetch`, no redirects followed)
- **Type**: improvement (replaces a whole subsystem)

## Idea (as captured)

> 原作者已更新，看看他的改动，是否可以直接用，或者对本项目有什么帮助

Upstream `Alban1911/Rose` advanced from our merge base `3b86d84` (2026-11-27, "warn that Rose no longer works since the Vanguard update") to `uptmp/main` — 27 commits, 212 files, +22,008 / −31,430. The headline: LTK Manager is gone and a new in-house injector, **WadAlign**, applies skins by writing into the game's own `DATA/FINAL/*.wad.client` files in place, then restoring them after the game.

## Restated

The original author solved the exact problem our fork worked around: instead of building separate overlay WADs and hooking the game's file reads, WadAlign rewrites slots *inside* the game's archives so that each slot keeps its original compressed size, uncompressed size and XXH3_64 checksum — the header and table of contents stay byte-for-byte the game's, so the game accepts the files and nothing runs inside the process.

## Origin & Context

- **Raised by**: the user (YG), who owns this fork and ships it as 「Rose 换肤版」.
- **Trigger**: our fork spent four specs (004–007) fighting the overlay approach: `mod-tools mkoverlay` rewrites whole map WADs (3,391 MB per build), each skin's overlay is 86–111 MB, the 800 MB cache budget cannot hold them, injection races the game's 13-second window, and the 2026-12-10 22:46/22:47 matches failed exactly on scheduling (`build cancelled for 412/412006: a newer pick is waiting`). Upstream hit the same wall earlier and replaced the mechanism instead of tuning it.

## Why it matters to this project (recorded, not yet judged)

Upstream's own numbers, from `CONTRIBUTING.md` on `uptmp/main`:

- injection threshold default 0.5 s before the end of champion select (0.35–2 s configurable);
- a kept placement is reused in "about a tenth of a second"; writing the patch at the threshold "about a tenth of a second"; nothing is written once the game runs;
- placements stored in `%LOCALAPPDATA%\Rose\wadalign\plans`, capped at 2 GiB, oldest first;
- nothing runs inside the game, nothing else needs installing.

## First-Glance Unknowns

- [NEEDS CLARIFICATION: does our shipped `ACE`/WeGame client tolerate the game files being written before each match, and does the launcher's integrity check (if any) run before or after the threshold?]
- [NEEDS CLARIFICATION: how much of `injection/wadalign/` depends on the rest of upstream's tree (`utils/core/logging`, `utils/core/paths`, `mods.py`, `plans.py`, `textures.py`) that we do not have?]
- [NEEDS CLARIFICATION: what is the disk cost per game on our machine (originals.pack + plans) versus the 800 MB budget we just enforced?]
- [NEEDS CLARIFICATION: our five real bugs of 2026-12-10 (pick starvation, push-before-pick, English VO, whole-library stale, no probes) — how many simply cease to exist under WadAlign, and how many survive in a new form?]
