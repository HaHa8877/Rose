# Validation — 007 remote skin library

Measured on this machine, Windows, live patch 16.23, `HaHa8877/LeagueSkinsNew` at
`pushed_at 2026-11-23`.

## Before / after

| What | Before (local mirror) | After (remote, on demand) |
|---|---|---|
| Skin folder | `skins` 9,200 files / **4,046.1 MB** + `classic` 1,807 / **640.4 MB** | one package per skin actually used, ~0.3–2 MB each, pruned at 1,500 MB |
| Startup | walked the whole tree to know what was "available" | 0 scans; the catalogue snapshot is 344 KB and read in **32 ms** |
| Catalogue | n/a (the folder was the catalogue) | 352,305 B index, **173 champions / 1,967 skins / 0 skipped**, parsed in **19.4 ms** |
| Package fetch | n/a | 262,685 B in **1,264 ms**; a 344,954 B chroma in **1,940 ms** |
| Overlay build (`62/62002`) | 8–16 s, champion wad + **3,391 MB of maps** (written then deleted) | **3,561 ms** including process start, **one 63.6 MB wad, zero maps** |
| Loading name | never produced (`LOADING_NAME_ENABLED` defaulted off) | built (`ROSE-LoadingName`), default on, waits up to 4 s for a download |

## Requirement coverage

| Requirement | Where it is proven |
|---|---|
| FR-001 catalogue answers | `probe-catalog.ps1` — 173 champions, patch non-empty, `skipped=0` |
| FR-002 mapping complete | `probe-catalog.ps1` — `monkeyking=62`, `nunu=20`, 173/173 resolved |
| FR-003 snapshot, offline read | `probe-catalog.ps1` — warm read from `cache/catalog/catalog-skins.json` |
| FR-004 both package shapes | `probe-catalog.ps1` — parent file vs nested variant URL |
| FR-005 download on demand | `probe-download.ps1` — `downloaded`, 262,685 B, correct path |
| FR-006 correct layout | `probe-download.ps1` — `skins\<champ>\<skin>\<skin>.fantome` |
| FR-007 not a package → refused | `probe-download.ps1` — junk file → exit 4, `kind=checksum` |
| FR-008 unknown id | `probe-download.ps1` — exit 3, `state=missing`, nothing written |
| FR-009 second request free | `probe-download.ps1` — `cached`, mtime unchanged |
| FR-010 budget | `probe-cache-budget.ps1` — 8 MB library pruned to ≤5 MB |
| FR-011 imported survives | `probe-cache-budget.ps1` — `.imported` package and kept package both survive |
| FR-012 over-budget is reported | `probe-cache-budget.ps1` — 1 MB budget, protected packages kept, still over |
| FR-013/014 no local scan | `skin_sync.scan()` returns nothing (`LOCAL_SCAN_ENABLED = False`); `app_status` no longer walks |
| FR-015 injected skin is the picked one | Phase 11 (`46e6f13`), unchanged by 007 |
| FR-016 no writes to the game | `probe-no-touch.ps1` — 524 wads, fingerprint identical before/after |
| FR-017 no egress beyond the source | `probe-no-egress.ps1` — no established remote socket outside the library fetch |

## Suite

`run-all.ps1` → **`probes: 23 passed, 0 failed`** (three new: `probe-catalog`, `probe-download`,
`probe-cache-budget`). Run it alone: two concurrent runs fight over `tests\bugs\out\*.txt`.

## Rollback

* `ROSE_REMOTE_SKINS=0` — the injector stops downloading; skins already on disk keep working.
* `ROSE_LOADING_NAME=0` — turn the loading-screen name back off.
* `skin_sync.LOCAL_SCAN_ENABLED = True` — bring the old folder walk back.
* The old downloaders are still on disk and unreferenced; re-pointing the launcher sequence at
  `SkinSyncSequence` restores the mirror.

## Not measured

* First start on a machine that has never run Rose (I cannot be the first user twice).
* Concurrency under a bad network: the 3-at-a-time limit and the merge are unit-tested, not
  observed during a real patch-day burst.
* Whether the client's own skin list and this catalogue agree on every id; they agree on all 173
  champion keys, which is the part the code depends on.

## Honest gaps in this phase

* T019–T024 (a browser in Rose's own UI) are **not built**. Picking still happens in the League
  client, and `ensure` downloads whatever the client reports. That is the same shape as the
  launcher that inspired this, minus its own window — a UI is a separate piece of work and the
  user asked for "not bloated", so it needs a decision rather than a guess.
* T030 (offer to delete `classic`) and T031 (fake 1,000 packages) are deferred: the first needs a
  UI, the second needs a cold machine to be meaningful.

### 2026-12-09 23:34 — the catalogue is visible

| 项目 | 结果 |
|---|---|
| 目录 → 行 | 1,967 皮肤 / 173 英雄，同一份快照，无磁盘扫描 |
| 搜索 | `wukong` → 9 条，`General Wukong` 标记 `downloaded: true` |
| 窗口 | `ui\catalog_window.py` 可导入、可打开（托盘 `Skin Library`） |
| 探针 | `probe-catalog-ui.ps1` 14/14；`run-all.ps1` **24 passed, 0 failed** |
| 仍未做 | 变体可选下载、LCU 中文副标题、patch 比对提示、冷机验证 |
## 2026-12-09 23:59 — the catalogue is selectable, and the suite knows it

| What | Number |
|---|---|
| Catalogue rows | 1,967 skins across 173 champions; 7,112 chromas + 722 forms are now their own selectable rows |
| Rows already on disk | 1,965 / 1,967 (the window asked for short ids before; the library stores full ids) |
| Row build | 31.8 ms for 1,967 rows |
| Chroma download | `131/131066` 344,954 B / 1,322 ms, lands at `skins\131\131066\131066.fantome` |
| That chroma injected | `--test 131 131066` exit 0 / 1,187 ms → `Diana.wad.client` 135.2 MB, **0 map wads** |
| Startup with 1,000 packages on disk | `SkinSync.scan()` → `found=0`, 0.0 ms; dashboard answers instant; catalogue read from one file |
| Probes | **25 / 25 green** (`probe-no-scan.ps1` is new) |
| Installer | 25,228,162 B, sha256 `846269b5e7943745fa3fb2f997d6992c9a4ef3beb0b78fa0ba19e1eaae91446e` |
| Installed footprint | `Rose.exe` 5,372,039 B; `rose-cslol` 8 files (5.99 MB index instead of the 223 MB table) |

Still not proven, by choice: T022 (client-localised names), T024 (a machine with no library at all), T042 (a
real match). T023 was open at that point and is closed in the section below. See Phase 14 in `tasks.md`.
## 2026-12-10 00:15 — previews stop costing a request, the header learns the client's patch

| What | Number |
|---|---|
| Preview source | Every path tried answered 404: `darkseal-org/lol-skins`, `HaHa8877/LeagueSkins{,New}`, Alban1911, and `skins/<champ>/<skin>/<skin>.png` in the library itself. A package holds only `WAD/<Champ>.wad.client` + `META/info.json`, so there is no picture to fall back to either |
| What the download does now | `_fetch_preview` uses a picture already on disk, otherwise returns without touching the network and says so once per champion |
| Guard | `probe-download.ps1` swaps `http_get` for a recorder: `calls=0 ok=False lines=1` |
| Client patch | `LeagueClient.exe` 16.23.844.8884 → `16.23`, read with `GetFileVersionInfo` from the file, no LCU call, client may be closed |
| Header | `目录版本 16.23 · 客户端 16.23`; a difference `99.99` turns it red and appends 版本不同，皮肤可能对不上; an unreadable install says 客户端版本未知 |
| Probes | 25 / 25 green, with 3 new assertions in `probe-download.ps1` and 4 in `probe-catalog-ui.ps1` |
| Installer | 25,238,281 B, sha256 `b64ea0953495861482a9c1718dc7818b328c1ee48940c72d9a33ca20042970e9` |
| Installed footprint | `Rose.exe` 5,375,801 B |

T023 is closed by this pass. Still open by choice: T022 (client-localised names), T024 (a machine with no
library at all), T042 (a real match).
## 2026-12-10 00:22 — a cold machine, without deleting the player's library

| What | Number |
|---|---|
| Cold catalogue | empty folder + empty cache → HTTP 200, 1,967 skins across 173 champions, `downloaded=0`, 0 files on disk |
| Cold download | `probe-download.ps1` starts from an empty `skins-root`: 262,685 B lands at `skins\62\62002\62002.fantome`, zip magic, verify exit 0 |
| Probes | 25 / 25 green (four new cold assertions inside `probe-catalog-ui.ps1`) |

T024 is closed by this pass. T022 (client-localised names) and T042 (a real match) still wait for the things
only a live client and a live player can provide.
## 2026-12-10 00:40 — the client's own skin names, without depending on the client

The window now speaks the player's language when it can, and keeps opening when it cannot.

| What was asked | What now happens |
|---|---|
| rows show the client's localised skin name | `skinlib.names` reads `/lol-game-data/assets/v1/skins.json` and caches `{skinId: name}` as `cache/names/names-<patch>.json` |
| the window must not wait for the client | the cache is read synchronously at open; the client is asked once, in a worker |
| the window must not change language when the client closes | cached names are used whether or not the client is running; a new patch makes the cache stale and rows fall back to English |
| a skin the client does not know | keeps the catalogue's name; no row is added, removed or blanked (1,967 in, 1,967 out) |

Verified by `probe-catalog-ui.ps1` (9 new assertions): empty cache → empty map; save/load round trip → 2 entries;
`16.24` sees nothing of `16.23`; `266033 → LOCALISED_AATROX` lands on Aatrox skin 33; `1001 → LOCALISED_ANNIE`
does not leak to another champion; Aatrox 31 keeps `Mecha Aatrox`; row count unchanged; `python -m skinlib names`
reports `state=cached` with the map, and `--fetch` against a closed client reports `state=unavailable` instead of raising.

The online half needs the client running; it is the same socket the plugin has used since before this feature, and a
failure there costs the cache, never a row.

Suite: **25 passed, 0 failed** (no new probe file; nine assertions were added to `probe-catalog-ui.ps1`).
## 2026-12-10 00:52 — convergence after T022/T023/T024

Read the spec against the code that shipped, not against the plan that started it.

| Claim in the spec | What the code does now | Verdict |
|---|---|---|
| FR-011: name from `index.json`, English fallback, never an id | `skinlib.names` cache → client → catalogue English; a row is only skipped when no game id can be mapped | rewritten in `spec.md` to say so |
| FR-008: patch mismatch warns, never blocks | `patch.describe` from the install's own exe version; red text, selectable rows | holds |
| Out of scope: previews reuse the old logic with a new source | there is no source: every candidate 404, packages carry no image | out-of-scope note rewritten; research R11 records the evidence |
| research R6: localised name as a *subtitle* under the catalogue name | shipped as the primary name (one label per row) | research R6 rewritten to the shipped design |
| T042 | untouched: only the player can sit in a match | open, and it is the only open task |

No code changed in this pass; the four probe groups that touch these claims were green before it and are green after
(`probe-catalog`, `probe-catalog-ui`, `probe-download`, `probe-no-scan`). The frozen bundle carries `lcu.core.client`,
`skinlib.names`, `skinlib.patch` and `skinlib.rows` (`build\Rose\PYZ-00.toc`), and the deployed exe already constructs
the LCU client at startup (`[WS] LCU lockfile is not ready; waiting for the client`), so the dynamic import inside
`names.fetch` resolves in the frozen build rather than only in the source tree.
## 2026-12-10 01:20 — the whole chain on a package nobody had downloaded yet

The one thing no probe covered was a *brand new* remote package going all the way to `live`, using the
deployed binaries rather than the source tree. Two skins on this machine had never been fetched
(`141 Kayn 26`, `236 Lucian 9`), so `236/236009` was the test.

| Step | Command | Result |
|---|---|---|
| which skins are missing | `rows.build_rows` over the real `%LOCALAPPDATA%\Rose\skins` | 1,965 of 1,967 on disk; the two above are the only gaps |
| fetch through the product path | `python -X utf8 -m skinlib ensure --champions … --champion 236 --skin 236009` | exit 0, **850 ms**, `state=downloaded`, 254,197 B → `skins\236\236009\236009.fantome` |
| build the overlay | `RoseCslol.exe --test 236 236009` | exit 0, **1,194 ms** |
| what it wrote | `overlay-cache\236\236009` | 2 files / 86 MB: `Lucian.wad.client` 86.0 MB + `.ok`; **0 map wads** |
| sound pairing | injector log | `40 entries read from Lucian.wad.client without unpacking it (13 audio banks)`, `built skin 9 in 189 ms (banks 71, pair 41, pack 70, verify 3)` |
| marker | `.ok` | `{"schema":3,"eval":2,"pairState":"ok","eventsSha":"69A60AB5…","audioSha":"7DEA65AC…","gameWad":"93382711:639306831492705439"}` |

Also in this pass: a short id in `skinlib ensure` (what the window shows, e.g. `9`) used to answer
`not in the catalogue`, which is true of the key but misleading to the player — the skin is right there under
`236009`. It now answers `not in the catalogue; the id is the full one, try 236009`, and `probe-download` asserts
the sentence. The first version of that hint crashed on `--champion 999 --skin 999999`, because it indexed
`catalogue.lookup(...)` without checking for `None`; the probe caught it before the build did.

T042 stays open: everything up to and including `live ok` is now evidenced on a fresh package, and the only
remaining step is the game's own file hook, which needs a real match.
## 2026-12-10 01:25 — a probe broke the machine it was testing

`probe-failure-logs` swaps `mod-tools.exe` for `wad-make.exe` to force a build failure, then restores it from
`mod-tools.exe.probe-bak`. It deleted that backup at startup, so a second run (or a second copy of the suite,
which is what happened) backed up **the stub** and restored the stub. Two consequences, both real:

| Symptom | Cause |
|---|---|
| every `mkoverlay` call printed `Packing: mkoverlay` / `src = mkoverlay` and exited 1 | `mod-tools.exe` had become `wad-make.exe` (933,888 B, no verb dispatch) |
| `--status` said `overlay merge failed: self-merge disabled…` after builds that worked | the supported path was logged with the word "failed" |

Fixes: the probe now keeps an existing backup, refuses to back up a file whose hash equals `wad-make.exe`, and
no longer deletes the backup; the injector logs `overlay: self-merge disabled: … merging with mod-tools as usual`
and `--status` clears a failure once a build succeeds past it (a stale failure had been telling players to check
`leaguepath` for a day). The tool was restored (1,097,728 B) and verified by rebuilding `266/266033` to
`Aatrox.wad.client` 106.7 MB with zero maps. Suite 25/25.

Lesson, again: a probe that mutates the thing it measures has to be able to prove it put it back. Size and hash,
not "the copy command returned".
## 2026-12-10 21:50 — T042: a real match

| Claim | Evidence | Verdict |
|---|---|---|
| 皮肤在真实对局里换上了 | 用户实测："可以了"（21:47），此前一局因 106038 不在库而失败 | pass |
| 未下载的库内皮肤会按需下载 | 注入器新增 `_library_package`，本地无文件时先问 `skinlib.ensure` | pass（离线路径 71 ms，联网路径待代理恢复复测） |
| 库里没有的皮肤不再谎称"你电脑上没有" | 报错文案改为 `this skin is not in the skin library (not in the catalogue)` | pass |

发现并修掉的两个真问题：
- `prepare_skin_mods` 从不询问皮肤库，库里有的皮肤也会报 `skin file not found on your PC`。
- `windows_account.py` 使用 `COMPAT_LAYERS_KEY` 却从未定义，`lcu_connection._check_client_elevation` 每次抛 NameError 被吞掉 —— "客户端是否以管理员启动"这项检查一直空转。

发布：安装包 25,251,306 B / sha256 `aba57f3c…6880fa41`，asset 860528265（digest 与本地一致）。提交 `a43ab23` 仅本地（github.com 直连超时）。

## 2026-12-10 22:40 — the skin keeps its own voice

| claim | how it was checked | verdict |
|---|---|---|
| the bridge reads the package's voice copies | `META/rose_sounds.json` of `266033` lists 3 localized copies (skin33 → base names); `RoseCslolVoice.ReadLocalizedCopies` returns 3 | pass |
| the voice files come out of the locale wad | `Aatrox.zh_CN.wad.client` holds 21 entries; base `vo_events.bnk` is 27,807 B, skin33's is 21,943 B, so the wad must be rewritten | pass |
| a rebuilt overlay carries them | `--test 266 266033` → marker `"voice":3`; the overlay holds `Aatrox.zh_CN.wad.client` 114,272,137 B whose base `vo_events.bnk` is now **21,943 B** (skin33's) | pass |
| a stale overlay is not served as complete | an older marker without `voice` is rebuilt (`overlay cache stale … the skin carries 3 voice line(s) this overlay does not have`) | pass |
| the cost is bounded | voice is built only on a real pick (idle prefetch skips it) and only the newest voice overlay is kept, so the cache is 289 MB rebuildable instead of 1,198 MB | pass |
| the suite is honest | 25 passed, 0 failed; the three network probes skip with a reason when `raw.githubusercontent.com` is unreachable | pass |

Installer `25,253,928 B`, sha256 `be1688e75408aaa169a08807a7e2944fc73179c75b5a65a3ca5674fa95471eab`, asset 860799590.
A package that does not declare localized copies (most of the library) still gets the base voice — that is the package's statement, not a missing feature.