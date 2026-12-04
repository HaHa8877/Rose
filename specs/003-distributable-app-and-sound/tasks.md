---
description: "Task list for 003-distributable-app-and-sound"
---

# Tasks: 可分发换肤应用 + 声音加载修复

**Input**: `/specs/003-distributable-app-and-sound/`（spec.md · plan.md · research.md · data-model.md · quickstart.md）

**Tests**: 本特性强制测试先行（plan 的 gate G5、spec 的 US1 验收）→ 用 PowerShell 探针，不引入 pytest/vstest。

**Organization**: 按用户故事分阶段。US1（声音）与 US2（路径）都是 P1，可并行；US3（分发）、US4（日志）随后。

## Format: `[ID] [P?] [Story] Description`

- **[P]**: 可并行（不同文件、无依赖）
- **[Story]**: US1 声音 / US2 路径 / US3 分发 / US4 日志
- 每条含精确文件路径与对应 FR/实体

---

## Phase 1: Setup (Shared Infrastructure)

- [x] T001 [P] 在 `tests/bugs/_common.ps1` 增加 `Invoke-Injector -Args ...` 辅助函数（统一跑 `RoseCslol.exe` 并返回 stdout/exit code），供后续所有探针复用
- [x] T002 [P] 在 `tests/bugs/_common.ps1` 增加 `Get-InjectorLogTail -Lines N` 与 `Wait-LogLine -Pattern <regex>`（带超时），避免探针各自 sleep
- [x] T003 [P] 在 `tools/build-injector.ps1` 增加工具链校验输出：`wad-extract.exe` / `wad-make.exe` / `mod-tools.exe` / `cslol-dll.dll` 的尺寸与缺失警告（缺失即 `throw`）
- [x] T004 创建 `tests/bugs/out/.gitkeep` 并在 `.gitignore` 加 `tests/bugs/out/*.log`、`tests/bugs/out/*.txt`（保留目录）

---

## Phase 2: Foundational (Blocking Prerequisites)

**⚠️ CRITICAL**: T005–T010 完成前不动音效逻辑（否则探针红绿无意义）。

- [x] T005 新增 `cslol-bridge/injector/RoseCslolBanks.cs`：`ChampionBankIndex`（实体 E3）——以解包真实相对路径（小写、`/`）为键、字节数为值；`Load/Save/TryGet`；`Save` 写 `schema:1` 与 `champion`
- [x] T006 修改 `cslol-bridge/injector/RoseCslolInjector.cs` 的 `EnsureChampionBanks()`：解包到 `Work\game\<champ>\` **保留完整相对树**，索引写 `index.json`，全部完成才写 `.done`（FR-003）
- [x] T007 删除 `EnsureChampionBanks()` 内的 `Path.GetFileName` 扁平化复制逻辑与随之无用的临时目录（同文件，FR-003 / 隐藏 bug H2）
- [x] T008 修改 `ApplySoundFix`：新增 `static readonly HashSet<string> _loggedSound`，每 `(champ,skin)` 只打一次音效日志（FR-012 / H3）
- [x] T009 新增 `SndfixCacheEntry` 读写（实体 E2）：`Work\sndfix-cache\<champ>\<skin>.json` + `.wad.client`，字段 `schema/champion/skin/eventsRelPath/targetRelPath/audioSource/audioBytes/modWadLength/builtAtUtc`，失效条件见 data-model（FR-004 / H4）
- [x] T010 重构 `BuildOverlay`/`Enqueue` 的调用顺序，保证 `WarmChampion`（英雄 wad 预取）与音效解析都不阻塞 push 响应（沿用现有 worker 线程模型，不改协议）

**Checkpoint**: 索引/缓存/日志结构就绪，US1 与 US2 可并行开工。

---

## Phase 3: User Story 1 - 换肤后声音与皮肤匹配 (Priority: P1) 🎯 MVP

**Goal**: 自带音效用自带的、没有就借默认、禁止静音；落位目录由 mod 自己的 events 包真实目录决定。

**Independent Test**: `--test 84 84106`（无专属音效）与 `--test 266 266033`（有专属音效）检查 `sndfix.wad.client` 条目路径，再进一局听声。

### Tests for User Story 1（先写、必须先红）

- [x] T011 [P] [US1] 新建 `tests/bugs/probe-sound-paths.ps1`：解 mod wad 取 `*_sfx_events.bnk` 目录，与 `sndfix.wad.client` 内音频条目目录比对必须相等；对当前代码 FAIL 并落盘 `tests/bugs/out/red-us1-sound-paths.txt`
- [x] T012 [P] [US1] 新建 `tests/bugs/probe-sound-cache.ps1`：连续两次 `--test 84 84106`，第二次注入器日志不得含 `extracting`，且第二次耗时 ≤ 1 s；对当前代码 FAIL 落盘 `tests/bugs/out/red-us1-sound-cache.txt`

### Implementation for User Story 1

- [x] T013 [US1] 实现 `SoundBankPlan ResolveSoundPlan(int champ, int skin, string modWadPath)`（实体 E1）：解 mod wad → 收集 `*_sfx_events.bnk` 相对目录 → `targetRelPath = 同目录 + "/<champ>_base_sfx_audio.bnk"`；无 events 包返回 null（FR-001）
- [x] T014 [US1] 实现 `ResolveAudioSource(plan, bankIndex)`：优先后缀匹配 `_skin<NN>_sfx_audio.bnk`（`NN = skin % 1000` 两位补零，允许任意前缀如 `mode_jade_akali_skin301_...`），否则 `skins/base/` 的 base 包；返回 `(audioSource, relPath, bytes)`（FR-002 / R4）
- [x] T015 [US1] 重写 `ApplySoundFix` 主体：用 T013/T014 结果 + `wad-make.exe` 生成 `sndfix.wad.client`，条目路径严格等于 `plan.targetRelPath`；**删除**全部 `assets/sounds/.../skins/base/` 字面量拼接与"重命名成 base 名"的逻辑（FR-001 / H1）
- [x] T016 [US1] fail-soft 分支：`soundfix skipped: no events bank in <mod>`、`soundfix: no audio bank for <champ>_skin<NN>`；任何缺失都不得生成空 wad、不得阻断皮肤注入（FR-002 / G4）
- [x] T017 [US1] 接入 T009 缓存：命中直接 `File.Copy` wad 并打 `soundfix: cached <champ>/<skin>`；`modWadLength`/`targetRelPath`/文件缺失任一变化则重建（FR-004）
- [x] T018 [US1] 新增入口 `--test-sound <champ> <skin>`：仅跑 T013–T016 并打印 `SoundBankPlan` JSON + exit code（0 成功 / 2 无音效可做 / 3 缺工具），便于无对局验证（H5）
- [x] T019 [US1] 跑 T011/T012，转绿并落盘 `tests/bugs/out/green-us1-sound-paths.txt`、`green-us1-sound-cache.txt`

**Checkpoint**: US1 独立可用（声音正确 + 二次注入 ≤1 s）。

---

## Phase 4: User Story 2 - 路径不写死、不猜 (Priority: P1)

**Goal**: 任意布局/语言/英雄都能定位；落位只信真实数据。

**Independent Test**: 三种布局 `--probe` 全 exit 0；静态检查 0 命中。

- [x] T020 [P] [US2] 扩充 `tests/bugs/probe-paths.ps1`：新增 `--probe` 七键齐全断言、`overlay=` 必须位于 `%LOCALAPPDATA%\Rose` 下、`tools=` 必须存在 `RoseCslol.exe`（FR-005）
- [x] T021 [US2] 复核 `cslol-bridge/injector/RoseCslolPaths.cs`：`game/client/lockfile` 只来自 config 与相对探测，补齐 `source=` 语义注释；缺失关键项必须返回 `Complete=false` → `--probe` 退码 3（FR-005/FR-006）
- [x] T022 [US2] 审计 `injection/overlay/cslol_manager.py` 中所有路径拼接（`Path(`、`os.path.join`），能由 `--probe` 取得的一律改为消费 `_probe_paths()`，不留第二套推导（FR-006）
- [x] T023 [US2] 跑 `tools/check-hardcoded-paths.ps1`：工作区必须 `0 hits` 且退码 0；`-Ref HEAD~3` 必须 ≥5 命中（自检探针有效，FR-006）
- [x] T024 [US2] 手工三布局验证：复制 `%LOCALAPPDATA%\Rose\config.ini` 改写 `leaguepath` 指向 `D:\GAME\lol\英雄联盟(26)` 之类路径，`--probe` 仍 exit 0（FR-011 前置）

**Checkpoint**: US2 与 US1 可同时成立。

---

## Phase 5: User Story 3 - 可分发：一个安装包、零手工 (Priority: P2)

**Goal**: 干净环境装完即用。

- [x] T025 [P] [US3] `cslol-bridge/setup/rose-inno.iss` 的 `[Run]` 增加安装后自检：`cmd /c ... RoseCslol.exe --probe > "%LOCALAPPDATA%\Rose\logs\install-probe.txt" 2>&1`，`flags: runhidden waituntilterminated`，失败不阻塞（FR-010 / R5）
- [x] T026 [P] [US3] `cslol-bridge/setup/rose-inno.iss` 校验 `[Files]` 覆盖 `_internal\Pengu Loader\plugins\rose-skin-bridge\index.js`，并确认 `[UninstallDelete]` 保留 `_internal\injection\tools\hashes.game.txt` 与用户数据（FR-010）
- [x] T027 [US3] `cslol-bridge/setup/build-inno.ps1` 构建后打印产物字节数与暂存文件数，便于回归比对（T028 的判据来源）
- [x] T028 [US3] 干净环境安装回归：`/VERYSILENT /CURRENTUSER /DIR=%TEMP%\rose-003` → 校验插件、`RoseCslol.exe --probe`、`install-probe.txt` 七行；随后 `unins000.exe /VERYSILENT` → 目录消失、`%LOCALAPPDATA%\Rose\skins` 保留（FR-010/FR-011）
- [x] T029 [US3] 中文/空格/括号路径回归：装到 `%TEMP%\Rose 换肤(测试)` 后跑 `--probe` 与 `--test 266 266033`，两者都必须成功（FR-011）

**Checkpoint**: US3 独立可交付。

---

## Phase 6: User Story 4 - 日志收敛与决策可见 (Priority: P3)

- [x] T030 [P] [US4] 审计 `cslol-bridge/injector/RoseCslolInjector.cs` 全部 `Log(` 调用：每个失败分支唯一、含"缺什么/怎么办"；删除重复刷屏点（FR-012）
- [x] T031 [US4] `PushServer`：重复 (champ,skin) 返回 `already` 且**不打日志**；与 `_userSkin` 冲突的 `session/phase` 打 `push: champ=N skin=M ignored (player picked K)`（FR-007）
- [x] T032 [US4] 游戏已运行场景：`_gameLive` 时走 `PopulateLive` 原地换包并打 `live overlay swapped`，禁止杀 `runoverlay`（FR-008 / R6-H3 之外的 live 语义）
- [x] T033 [US4] 加载名默认关闭复核：`ROSE_LOADING_NAME` 未设时 `set_pending_skin` 不打名字日志、删除遗留 `pending.json`；设 `1` 时才生成（FR-009）
- [x] T034 [US4] 新建 `tests/bugs/probe-log-noise.ps1`：同一 (champ,skin) 连推 5 次，`injector.log` 中 `push:` 行数必须为 1；落盘 `green-us4-log-noise.txt`

---

## Phase 7: Polish & Release

- [X] T035 [P] 更新 `tests/bugs/run-all.ps1`：纳入 `probe-sound-paths` / `probe-sound-cache` / `probe-log-noise`，输出 `probes: N passed, 0 failed`
- [X] T036 [P] 写 `specs/003-distributable-app-and-sound/validation.md`：每条 FR 对应实际证据（命令 + 输出摘要），未覆盖项单列
- [X] T037 重编注入器（`csc` → `%TEMP%\RoseCslol.exe`）并部署到 `D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe`；部署前 `Stop-Process RoseCslol,mod-tools,runoverlay`
- [X] T038 PyInstaller 重打包 Rose（`venv312` + `Rose.spec`）→ `robocopy dist\Rose D:\cslol\Rose /E /XF RoseCslol.exe` → 启动验证日志无 Traceback
- [X] T039 `build-inno.ps1 -Version 1.5.10` 重出安装包，记录字节数并与 T027 输出比对
- [X] T040 提交推送（`git -c http.proxy=http://127.0.0.1:30000 push`，token remote 用完恢复）并更新 release `v1.5.10-cslol` 资产（`curl.exe` 直连 `uploads.github.com`，HEAD 校验 200）

---

## Dependencies & Execution Order

- **Phase 2 阻塞所有用户故事**（T005–T010）
- **US1（T011–T019）与 US2（T020–T024）可并行**；US3、US4 在 Phase 2 后即可并行
- T037–T040 依赖所有选中的故事完成；T040 最后

## Notes

- 每条探针必须有"先红后绿"证据落盘 `tests/bugs/out/`
- 音效落位**禁止任何字面量目录拼接**（plan gate G7，本特性核心）
- 提交粒度：一个故事一次提交，前缀 `feat(003)` / `fix(003)` / `test(003)`
- 部署注入器前必须杀 `Rose,RoseCslol,mod-tools,runoverlay`，否则 `CS0016`/复制被拒
## Phase 8: Convergence

- [X] T041 Make every sound failure log carry one actionable line and use the SC-002 phrase: `soundfix: skin {n} ships no audio, borrowing the base bank`; on `mkoverlay`/`wad-make` failure add a summary line naming the tool, exit code and the file it choked on, then keep the raw output as `mt!` detail — in `cslol-bridge/injector/RoseCslolInjector.cs` (partial, SC-002 / FR-012)
- [X] T042 Add `tests/bugs/probe-sound-matrix.ps1`: for 5 champions x 2 skins (own-audio and borrowed-audio) assert each built `work\mods\sndfix_<skin>\WAD\<Champion>.wad.client` holds a bank whose size matches the index entry and that no run logs `no audio bank` for the own-audio cases — per SC-001 (partial)
- [X] T043 Add `tests/bugs/probe-layouts.ps1`: run `RoseCslol.exe --probe` against three layouts (default install dir, a path with Chinese characters and parentheses, a path with spaces) by pointing `leaguepath`/`clientpath` at fixtures in `%TEMP%`, asserting exit 0 and the same seven keys — per SC-004 (partial)
- [X] T044 Add `tests/bugs/probe-inject-timing.ps1`: push the same (champ, skin) twice against a warm cache and assert the second `injected champ=... in N ms` line is <= 1000 ms — in `tests/bugs/` per SC-003 (partial)
- [X] T045 Rewrite the sound steps of `specs/003-distributable-app-and-sound/quickstart.md` to the shipped layout (`work\mods\sndfix_<skin>\WAD\<Champion>.wad.client`, `--mods:rose_<skin>/sndfix_<skin>` with a slash separator) and replace the `soundfix: borrowing base audio` expectation — per T035 / FR-001 (partial)
- [X] T046 Reuse one `work\modscan` directory keyed by `<skin>` instead of accumulating `work\modscan_<skin>` per skin, and clean any stale ones on start — in `cslol-bridge/injector/RoseCslolInjector.cs` per plan cache-granularity decision (unrequested)
## Phase 9: Convergence

- [X] T047 Make the installer's `--probe` step non-fatal: add `ignoreerrors` to the `[Run]` entry that calls `RoseCslol.exe --probe` (or run it from `[Code]` and only log the seven paths), because on a machine where League is not installed yet the probe exits 3 and Inno reports the whole install as failed — in `cslol-bridge/setup/rose-inno.iss` per FR-010 / FR-011 (contradicts)
- [X] T048 Bound the injector's caches: prune `work\mods\rose_*`/`sndfix_*`/`namemod_*`, `work\sndfix-cache\<champ>`, `work\game\<champ>` and `overlay-cache\<champ>` entries that no `historic.json` / `pending.json` pick references (keep the active pick plus the newest N), and log the bytes freed — in `cslol-bridge/injector/RoseCslolInjector.cs` per FR-004 / plan cache-granularity decision (partial)
- [X] T049 Collapse multi-line failure reporting into one actionable line per branch: `mkoverlay` currently logs both `mkoverlay exit=N` and `mkoverlay failed (...)`, and the `ApplySoundFix` catch can add a second line after a specific `soundfix failed:` notice — in `cslol-bridge/injector/RoseCslolInjector.cs` per FR-012 (partial)
## Phase 10: Convergence

- [X] T050 Refresh the shipped docs to the 003 layout: replace every `... -> sndfix.wad.client` example with `work\mods\sndfix_<skin>\WAD\<Champion>.wad.client`, stop describing `ltk_launcher.exe` as the live path (Rose now starts `RoseCslol.exe` itself), drop the "the official installer overwrites the shim" scenario, and document `--probe` / `--test-sound` / `--prune` — in `cslol-bridge/README.md` and `cslol-bridge/docs/使用与更新手册.md` per FR-010 / US3 (partial)
- [X] T051 Make the install-time probe leave evidence: write the seven `key=value` lines to `%LOCALAPPDATA%\Rose\logs\install-probe.txt` (create the folder, UTF-8 without BOM, overwrite) from the `[Code]` probe step so the file the quickstart tells users to send actually exists — in `cslol-bridge/setup/rose-inno.iss` per FR-005 / SC-002 (contradicts)
## Phase 11: Convergence

- [X] T052 Make the silent `/DIR` fallback impossible to miss: an unquoted `/DIR=C:\path with spaces` is dropped by Inno and the package installs to the default `{autopf}\Rose` without any message — quote the value in `cslol-bridge/docs/使用与更新手册.md` and `specs/003-distributable-app-and-sound/quickstart.md` (`/DIR="C:\Games\Rose"`), and have `[Code]` compare `WizardDirValue`/`ExpandConstant('{app}')` with the `/DIR` parameter to log a `MsgBox`/`SuppressibleMsgBox` note when they differ — in `cslol-bridge/setup/rose-inno.iss` per FR-011 (partial)
- [X] T053 Align the borrowed-audio wording with what the injector actually writes: SC-002 expects `borrowed the base bank`, the injector logs `soundfix: skin {0} ships no audio, borrowing the base bank ({1})`, and `tests/bugs/probe-sound-matrix.ps1` asserts neither — pick one phrasing, assert it from the probe (own-audio case must NOT contain it), and update `spec.md` SC-002 plus the manual's troubleshooting row — in `specs/003-distributable-app-and-sound/spec.md`, `tests/bugs/probe-sound-matrix.ps1`, `cslol-bridge/docs/使用与更新手册.md` per FR-002 / SC-002 (contradicts)
- [X] T054 Give FR-012 an automated witness: add `tests/bugs/probe-failure-logs.ps1` that points `leaguepath` at a throwaway fixture without `Game`, triggers `--test <champ> <skin>`, and asserts the log holds exactly one `mkoverlay failed (exit=` line (no bare `mkoverlay exit=`), that it names the mods and game paths, and that a second run adds no duplicate for the same skin — in `tests/bugs/` per FR-012 (partial)

## Phase 12: Convergence

Only gaps that the current implementation does not yet satisfy are listed here; every earlier task stays as it landed.

- [X] T055 Widen the sound matrix to the size SC-001 promises: `tests/bugs/probe-sound-matrix.ps1` currently stops at `TargetPairs 4` over 3 champions, while SC-001 asks for 5 champions × 2 skins — raise `MinChampions` to 5 and `TargetPairs` to 10 (keep the no-events SKIP and the per-champion cap of 2, raise `MaxAttempts` to 30) and record the pair list in `tests/bugs/out/green-us1-sound-matrix.txt` — in `tests/bugs/probe-sound-matrix.ps1` per SC-001 (partial)
- [X] T056 Give SC-005 and SC-006 an automated witness: add `tests/bugs/probe-package.ps1` that silently installs `D:\cslol\_pack\Rose换肤版-1.5.10-setup.exe` to `%TEMP%\rose-probe-pkg` with a quoted `/DIR`, asserts `_internal\Pengu Loader\plugins\rose-skin-bridge\index.js` exists and contains `[RoseSkinBridge]` plus `ready`, asserts no `.py`/`.cs`/`.pdb`/`test` leak and `hashes.game.txt` has two hard links, then uninstalls and asserts the install directory is gone while `%LOCALAPPDATA%\Rose\skins` survives — in `tests/bugs/probe-package.ps1` per SC-005 / SC-006 (partial)
- [X] T057 Stop the design docs from describing a file that no longer exists: `plan.md` (step 4 of the sound pipeline, M1 acceptance) and `data-model.md` (`E1` state machine) still say the audio is packed into `sndfix.wad.client`, but the injector ships `work\mods\sndfix_<skin>\WAD\<Champion>.wad.client` — rewrite both to the shipped layout so the plan of record matches the code — in `specs/003-distributable-app-and-sound/plan.md`, `specs/003-distributable-app-and-sound/data-model.md` per FR-001 (contradicts)
