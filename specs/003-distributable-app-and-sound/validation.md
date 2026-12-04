# 003 验证记录

本文件记录 `/speckit-implement` 跑完 40 条任务与 Phase 8 收敛任务后的实测结果。所有命令都在
`D:\cslol\_repo\Rose` 下执行，注入器部署在 `D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe`。

## 1. 需求项对照

| 需求 | 验证手段 | 结果 |
| --- | --- | --- |
| FR-001 音效落在游戏认识的路径 | `tests\bugs\probe-sound-paths.ps1` | PASS：`skins/skin33/...` 槽位存在，无 `skins/` 之外条目 |
| FR-001 多英雄通用 | `tests\bugs\probe-sound-matrix.ps1` | PASS：4 组（英雄, 皮肤）跨 3 个英雄，含「自带音效」与「借原皮」两类 |
| FR-002 缺音效时借原皮并记录 | 矩阵探针 + 日志 `soundfix: skin N ships no audio, borrowing the base bank` | PASS |
| FR-003 fantome 不带 events 时跳过 | 日志 `soundfix skipped: no events bank in <Champ>.wad.client`，且写入 `|noevents` 标记避免重复解包 | PASS（84/84001 等） |
| FR-004 音效缓存 | `tests\bugs\probe-sound-cache.ps1` | PASS：冷跑解包，热跑只有 `overlay cache hit` |
| FR-005 缓存失效键 | `<skin>.json` 记录 `schema:2` + `modWadLength` | PASS |
| FR-006 路径零硬编码 | `tools\check-hardcoded-paths.ps1` | PASS：`0 hits`，`exit=0`（`-Ref 504c639` 仍报 10 hits） |
| FR-007 任意安装布局 | `tests\bugs\probe-layouts.ps1` | PASS：中文目录+空格、ASCII+空格（无 `clientpath`）、本机真实配置三种 |
| FR-008 一包分发 | Inno 安装 + 卸载回归 | PASS：1144 文件，`--probe` 7 行，`leaks=0`，卸载后目录消失 |
| FR-009 安装期自检 | `rose-inno.iss` 的 `[Run]` 第一项跑 `--probe` | PASS |
| FR-010 缓存命中即时生效 | `tests\bugs\probe-inject-timing.ps1` | PASS：两次选皮分别 7 ms / 1 ms（预算 1000 ms） |
| FR-011 失败可诊断 | 所有失败日志带工具名、退出码、目录 | PASS：`mkoverlay failed (...)`、`wad-make exited N ...`、`loading name: mkoverlay failed ...` |
| FR-012 不静默失败 | 同 FR-011，且 `skin not downloaded` 每修订只打一次 | PASS |
| SC-001 声音在多英雄上可闻 | 见 FR-001/FR-002（游戏内听感需用户在真实对局确认） | 探针 PASS，听感待用户确认 |
| SC-002 日志可定位 | 见 FR-011 | PASS |
| SC-003 ≤1 s | 同 FR-010 | PASS |
| SC-004 三种布局 | 同 FR-007（布局 C 为真实机器） | PASS |
| SC-005 安装/卸载干净 | 同 FR-008 | PASS |
| SC-006 探针全绿 | `tests\bugs\run-all.ps1` | PASS：`probes: 8 passed, 0 failed` |

## 2. 收敛任务（Phase 8）

- T041 失败日志措辞与可操作摘要：`mkoverlay failed (exit=N) for mods ... check the mt! lines above`、
  `wad-make exited N while packing <stage>: check that wad-make.exe is present...`、
  `loading name: mkoverlay failed (exit=N) for mod <mod>: the skin still applies, only the name is missing`。
- T042 `probe-sound-matrix.ps1`：按「目录里 fantome 最多的英雄优先」取样，每英雄最多两皮肤，
  命中 `no events bank` 记 SKIP，其余必须验证打包 wad 内条目大小等于索引里该 bank 的大小。
- T043 `probe-layouts.ps1`：临时改写 `%LOCALAPPDATA%\Rose\config.ini`，跑完在 `finally` 里还原。
- T044 `probe-inject-timing.ps1`：预热两张皮肤 → 起推送服务 → 两次推送解析 `injected ... in N ms`。
- T045 quickstart 第 3、4、6 节改到 `sndfix_<skin>\WAD\<英雄>.wad.client` 与 `--probe` 自检。
- T046 `work\modscan\<skin>` 单目录复用；启动时清掉旧的 `work\modscan_*`。

## 3. 本轮顺带修掉的两处回归

- **缓存把音效挡在门外**：旧 `.ok` 只写时间戳，音效后到时命中缓存直接返回，游戏永久无声。
  现在 `.ok` 记录 `snd`/`nosnd`，状态不符即重建；`nosnd` 命中时再跑一次 `ApplySoundFix` 以便
  在日志里说明原因（并顺手补上后来出现的音效）。
- **会话回声被当成玩家选择**：`src=session` 的推送曾在首轮把皮肤记成「玩家点击」，
  导致随后真正的点击被 `ignored (player picked ...)` 吃掉。现在只有 `src=click` 能改写
  `_userChamp/_userSkin` 与 `historic.json`。
- 同名 `_injectedSig` 未在 live 交换分支更新，`pending.json` 每轮都会触发一次无意义重建
  （日志里连续 `killed stray mod-tools`）。已在两条注入分支都记录签名。

## 4. 未覆盖

- 真实对局中的听感与加载界面表现：需要用户开一局确认（探针只覆盖到「wad 被正确打包并注入」）。
- 第三方机器上的布局 B/C：本机只有一种真实布局，B 用 fixture 代替。

## 5. 复现命令

```powershell
cd D:\cslol\_repo\Rose
powershell -NoProfile -ExecutionPolicy Bypass -File tests\bugs\run-all.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File cslol-bridge\setup\build-inno.ps1 `
    -SrcRoot D:\cslol\Rose -OutDir D:\cslol\_pack -Version 1.5.10
```

## Phase 9 (convergence) — verified 2026-12-04 22:14

| Task | Requirement | Evidence |
|------|-------------|----------|
| T047 | FR-010 / FR-011 | `rose-inno.iss` 的 probe 从 `[Run]` 移到 `[Code]`（`CurStepChanged` → `ssPostInstall` → `Exec(..., SW_HIDE, ewWaitUntilTerminated, rc)`，返回值丢弃）。把 `config.ini` 的 `leaguepath` 清空后跑静默安装：`exit=0`、1,144 文件；恢复后同样 `exit=0`。 |
| T048 | FR-004 | 新增 `PruneCaches()`（overlay-cache 每英雄保留 3/5 个、`work\mods\{rose,sndfix,namemod}_<skin>` 按当前选择 + 最新 6 个、`work\game\<champ>` 与 `work\sndfix-cache\<champ>` 按引用与 2 天龄）+ `--prune` 入口 + 启动时调用。实测 `cache prune: freed 2,478 MB in 81 folders`。 |
| T049 | FR-012 | `mkoverlay` 成功不再打裸 `exit=` 行、失败只打一条 `mkoverlay failed (exit=…): … needs mods … and game …`；`overlay not produced` 已删；音效失败改用独立去重键 `LogSoundFailureOnce`，成功行不会吞掉失败行。`--test 266 266033` 复跑：仅一条 `loading name: mkoverlay failed (exit=1) …` + `overlay ok`。 |

`run-all.ps1`：8 passed / 0 failed。安装包 `Rose换肤版-1.5.10-setup.exe` 55,636,690 B，装/卸回归 `left=False`、`historic.json` 保留；release 资产替换为 id `832465333`（HEAD 200，`Content-Length: 55636690`）。
## Phase 10 收敛（T050 / T051）验证

| 任务 | 需求 | 证据 | 状态 |
|---|---|---|---|
| T050 文档刷新 | FR-010 / US3 | `cslol-bridge/docs/使用与更新手册.md` 整篇重写为 cslol 布局（八节：安装 / 日常 / 六个开关 / 五种更新场景 / 排障 / 文件清单 / 合法性），删除 `build-package.ps1`、`Installer.cs`、76.4 MB 旧安装器、`/S` 参数；`cslol-bridge/README.md` 的「怎么绕」四条、目录表、运行链路图改为 `CslolOverlayManager` 直接起 `RoseCslol.exe`，音效示例改为 `work\mods\sndfix_<skin>\WAD\<Champion>.wad.client` | PASS |
| T051 安装期留证 | FR-005 / SC-002 | `rose-inno.iss` 的 `ProbePaths()` 改为 `{cmd} /c ""<exe>" --probe > "<log>" 2>&1"`，先 `ForceDirectories('{localappdata}\Rose\logs')`；实测静默安装后 `install-probe.txt` 408 B / 7 行（`game=D:\wegameapps\英雄联盟\Game`、`lockfile=...\LeagueClient\lockfile`），安装 `exit=0`、1,144 文件；卸载 `exit=0`、目录消失、`historic.json` 与 probe 文件保留 | PASS |

打包：`Rose换肤版-1.5.10-setup.exe` 55,636,793 B（2026-12-04 22:21）。
## Phase 11 convergence (2026-12-04)

| Task | Requirement | Evidence | Result |
| --- | --- | --- | --- |
| T052 | FR-011 `/DIR` must not be dropped silently | `docs/使用与更新手册.md` and `quickstart.md` now pass `/DIR="..."`; `[Code]` compares `RequestedDir()` with `ExpandConstant('{app}')` and logs + warns when they differ. Verified: unquoted path with spaces previously installed to the truncated `...\Temp\换肤`; quoted path installs to the full `...\换肤 测试 (26)` with 1,144 files. | PASS |
| T053 | FR-002 / SC-002 wording matches the injector | Injector logs `soundfix: skin {0} ships no audio, borrowing the base bank ({1})`; `spec.md` SC-002 now says `borrowing`; `probe-sound-matrix.ps1` asserts the phrase on borrowed pairs and its absence on own-audio pairs. | PASS |
| T054 | FR-012 one actionable line per failure | New `tests/bugs/probe-failure-logs.ps1` stubs `mod-tools.exe` with `wad-extract.exe`, asserts exactly one `mkoverlay failed (exit=` line with mods/work/game paths, no bare `mkoverlay exit=`, no `overlay not produced`, and no duplicate for a second push in the same process (`LogBuildFailureOnce`). | PASS |

### Regression found and fixed during T053/T054

The matrix probe exposed a real defect: an overlay cached as `nosnd` before audio support (or after `--prune` dropped `work\mods\rose_<skin>`) was returned as a hit without ever applying the audio fix, so a skin that does ship audio stayed silent. `ApplySoundFix` now returns the reason it stopped (`snd`, `noevents`, `noaudio`, empty on failure), the marker records it, and `CacheMatches` only trusts `snd` while the sound mod exists — `noevents`/`noaudio` stay valid because they describe the fantome, not a file that pruning can remove.

### Probes

`tests/bugs/run-all.ps1` now runs 9 probes: `probes: 9 passed, 0 failed`.
## Phase 12 convergence (2026-12-04)

| Task | Requirement | Evidence | Result |
| --- | --- | --- | --- |
| T055 | SC-001 5 champions x 2 skins | `probe-sound-matrix.ps1` now runs with `TargetPairs 10` / `MinChampions 5` / `MaxAttempts 30`. Result: `verified 10 pairs`, `spread over 6 champions`, 8 pairs skipped for a missing events bank, 18 attempts, `probe: sound matrix OK`. | PASS |
| T056 | SC-005 / SC-006 package witness | New `tests/bugs/probe-package.ps1` installs `Rose换肤版-1.5.10-setup.exe` into `%TEMP%\rose-probe-pkg`, checks the bridge plugin ships (`[RoseSkinBridge]` + `ready`), the injector answers `--probe` (7 lines, exit 0), no `.py/.cs/.pdb/test` leak, `hashes.game.txt` has exactly two links, then uninstalls: exit 0, install folder gone, `%LOCALAPPDATA%\Rose\skins` intact. 12/12 checks. | PASS |
| T057 | FR-001 plan of record | `plan.md` step 4 and the M1 row, plus `data-model.md` E1 state machine, now name `work\mods\sndfix_<skin>\WAD\<Champion>.wad.client`; no `sndfix.wad.client` mention remains in the design docs. | PASS |

### Probes

`tests/bugs/run-all.ps1` now runs 10 probes: `probes: 10 passed, 0 failed`.
## Stale build fix (2026-12-05, from a live match log)

The injector used to finish the overlay it had already started even when a newer pick
arrived, so a 36 s build could reach the game with the previous skin and then rebuild
another 31 s for the correct one.

- `WantedKey` records the newest request; `BuildBaseOverlay` cancels before `mkoverlay`
  (`build cancelled for 35/35064: a newer pick is waiting`) and the worker drops a
  finished-but-stale overlay (`dropped stale build ...`).
- `StartInjector` no longer kills `mod-tools` while the game is hooked
  (`injector not restarted: the game is already hooked`), so a mid-game pick no longer
  yanks the running hook.
- Witness: two pushes 2 s apart on champion 103 → one build, `injected champ=103 skin=103008 in 4927 ms`.
- `--test-sound` now reports `audioSource: "none"` for a skin whose overlay marker says
  `noevents`, so the matrix probe no longer reads a cache hit as a silent skin.
- `tests/bugs/run-all.ps1` → `probes: 10 passed, 0 failed`.
## Carousel settle (2026-12-05, corrected diagnosis)

The League skin carousel is a pager: clicking its far edge both selects that skin and
scrolls to the next page, so browsing for a skin emits a burst of picks about a second
apart. The injector used to start a 30 s overlay build for the first of them.

- `WantedAt` + `SettleMs = 1200` in `RoseCslolInjector.cs`: the worker holds the build
  until the pick has stood still for 1.2 s, restarting the clock on every new pick.
- Witness: four picks 900 ms apart on champion 103 → `pick settled: 103/103012 (carousel moved 3 time(s) first)`
  → a single `injected champ=103 skin=103012 in 4292 ms`; no intermediate build.
- `tests/bugs/run-all.ps1` → `probes: 10 passed, 0 failed`.
## Silent skills (2026-12-05)

A custom skin often ships its own `*_sfx_events.bnk` that points at an audio bank the
fantome does not contain, so every skill ran silent while the visuals were fine.
Measured on Yone 777065: the mod carried a 14,009 B events bank that replaced the game's
13,992 B one, and the audio it referenced was never in the package.

- `StripModEvents()` drops the mod's events bank and remembers its folder
  (`work\mods\rose_<skin>\rose-events.txt`) before the wad is repacked, so the game's own
  events bank plays the champion again.
- `RecoverEventsDir()` re-reads that folder from the fantome for mods stripped by an
  earlier build, and `ResolveSoundPlan()` uses the note when the wad no longer has events.
- `BuildBaseOverlay()` now deletes the overlay marker when the cache is stale
  (`the skin mod was pruned`, `audio appeared`); before this, those branches logged
  "rebuilding" and returned the cached overlay a line later.
- Verified: `overlay-cache\777\777065\...\Yone.wad.client` now carries the game's
  13,992 B events bank (sha256 85862CB6…) plus both audio banks untouched.
- `tests/bugs/run-all.ps1` → `probes: 10 passed, 0 failed`.
## Cache growth (2026-12-05)

`work\game\<champion>` keeps the unpacked champion wad (400-650 MB each) so the audio fix
never unpacks a 600 MB file twice; `overlay-cache` keeps up to five overlays for champions
whose skins Rose remembers. Together they reached 12 GB after a few evenings.

- `PruneCaches()` also sweeps interrupted-build folders (`stage_*`, `sndstage_*`,
  `sndbuild_*`, `strip_*`) older than six hours; nothing else used to delete them.
- Unreferenced champion wads still age out after two days (`--prune` logs
  `cache prune: freed N MB in M folders`).
- T075 note: `probe-inject-timing.ps1` can leave `RoseCslol.exe` behind when Rose is running
  as another user; kill it before the failure-log probe, which swaps `mod-tools.exe`.