---
description: "Task list for 003-distributable-app-and-sound"
---

# Tasks: 可分发换肤应用 + 声音加载修复

**Input**: `specs/003-distributable-app-and-sound/`（spec.md / plan.md / research.md / data-model.md / quickstart.md）

**Tests**: 本特性要求测试先行（spec 的 G5），用 PowerShell 探针，不引入 pytest/vstest。

**Organization**: 按用户故事分阶段；P1 优先，US1/US2 可并行。

## Format: `[ID] [P?] [Story] Description`

- **[P]**: 可并行（不同文件、无依赖）
- **[Story]**: US1 声音、US2 路径、US3 分发、US4 日志

---

## Phase 1: Setup (Shared Infrastructure)

- [ ] T001 创建 `specs/003-distributable-app-and-sound/` 已存在的骨架确认（spec/plan/research/data-model/quickstart 齐备），无代码改动
- [ ] T002 [P] 在 `tests/bugs/_common.ps1` 增加 `Invoke-Injector` 辅助函数（编译后可 `--probe`/`--test`/`--test-sound`，返回 stdout 与 exit code），路径 `tests\bugs\_common.ps1`
- [ ] T003 [P] 确认 `D:\cslol\Rose\_internal\rose-cslol\{wad-extract.exe,wad-make.exe,mod-tools.exe,cslol-dll.dll}` 存在并在 `tools\build-injector.ps1` 的校验里输出尺寸

---

## Phase 2: Foundational (Blocking Prerequisites)

**⚠️ CRITICAL**: 以下完成前不要动音效逻辑。

- [ ] T004 新增 `cslol-bridge/injector/RoseCslolBanks.cs`：`ChampionBankIndex` 数据结构（`assets/...` 相对路径为键、字节数为值），含 `Load(champDir)`/`Save()`/`TryGet(relPath)`
- [ ] T005 在 `RoseCslolInjector.cs` 的 `EnsureChampionBanks()` 中**保留相对路径**：解包到 `Work\game\<champ>\` 原树，索引写 `index.json`（schema=1），完成后才写 `.done`（消除 R2/H2）
- [ ] T006 删除 `EnsureChampionBanks()` 里的 `Path.GetFileName` 扁平化复制逻辑（同文件）
- [ ] T007 在 `ApplySoundFix` 增加 `_loggedSound`（`HashSet<string>`，键 `champ:skin`），保证每皮肤只打一次音效日志（H3）
- [ ] T008 新增 `static string SoundCacheDir(int champ, int skin)` 与 `SndfixCacheEntry` 读写（`Work\sndfix-cache\<champ>\<skin>.json`，schema=1，含 `modWadLength`），路径 `cslol-bridge/injector/RoseCslolInjector.cs`（H4）

**Checkpoint**: 银行索引与缓存结构就绪，可开始 US1。

---

## Phase 3: User Story 1 - 换肤后声音与皮肤匹配 (Priority: P1) 🎯 MVP

**Goal**: 皮肤自带音效用自己的、没有就用默认、禁止静音；路径按 mod events 目录真实推导。

**Independent Test**: `--test 84 84106`（无专属音效）与 `--test 266 266033`（有专属音效），检查 `sndfix.wad.client` 条目路径 + 进对局听声。

### Tests for User Story 1（先写、先红）

- [ ] T009 [P] [US1] 新建 `tests/bugs/probe-sound-paths.ps1`：断言 `sndfix.wad.client` 内的音频条目目录 == mod wad 内 `*_sfx_events.bnk` 的目录；对当前代码必须 FAIL 并落盘 `tests/bugs/out/red-us1-sound-paths.txt`
- [ ] T010 [P] [US1] 新建 `tests/bugs/probe-sound-cache.ps1`：连续两次 `--test`，第二次日志不得含 `extracting`；对当前代码 FAIL（无缓存键失效判定）

### Implementation for User Story 1

- [ ] T011 [US1] 实现 `SoundBankPlan ResolveSoundPlan(int champ, int skin, string modWadPath)`：解 mod wad 取 `*_sfx_events.bnk` 相对目录 → 目标 `<champ>_base_sfx_audio.bnk` 同目录，路径 `cslol-bridge/injector/RoseCslolInjector.cs`（D1/FR-001）
- [ ] T012 [US1] 实现音频来源解析 `ResolveAudioSource(plan, index)`：优先 `skins/skinNN/` 后缀匹配 `_skin<NN>_sfx_audio.bnk`，否则 `skins/base/` 的 base 包，返回 `(source, relPath, bytes)`（FR-002/R4）
- [ ] T013 [US1] 重写 `ApplySoundFix`：用 T011/T012 的结果 `wad-make` 出 `sndfix.wad.client`（条目路径 = `plan.targetRelPath`），不再拼任何 `skins/base` 字面量（H1）
- [ ] T014 [US1] 无 events 包或音频全缺时走 fail-soft：`soundfix skipped: no events bank in <mod>` / `soundfix: no audio bank`，不生成空 wad（FR-002/G4）
- [ ] T015 [US1] 写 `SndfixCacheEntry` 并接入缓存命中/失效（T008 的结构），命中日志 `soundfix: cached <champ>/<skin>`（FR-004）
- [ ] T016 [US1] 新增 `--test-sound <champ> <skin>` 入口：只做 T011–T014 并打印 plan JSON，便于无对局验证（H5）
- [ ] T017 [US1] 跑 T009/T010 探针，必须转绿并落盘 `tests/bugs/out/green-us1-*.txt`

**Checkpoint**: US1 独立可用（声音正确 + 缓存生效）。

---

## Phase 4: User Story 2 - 路径不写死、不猜 (Priority: P1)

**Goal**: 任意布局/语言/英雄都能定位；音效落位只信真实数据。

**Independent Test**: 三布局 `--probe` 全 0；静态检查 0 命中。

- [ ] T018 [P] [US2] 扩充 `tests/bugs/probe-paths.ps1`：新增断言「`sndfix.wad.client` 与 `pending.json` 路径不落在安装目录内」「`--probe` 的 `overlay=` 指向 `%LOCALAPPDATA%`」
- [ ] T019 [US2] 复核 `RoseCslolPaths.cs`：确保 `--probe` 的 `game/client/lockfile` 只来自 config 与相对探测（不改逻辑，只补 `Source` 输出与注释）
- [ ] T020 [US2] 把 `injection/overlay/cslol_manager.py` 里剩余任何路径拼接改为调用 `--probe`（grep `Rose` 下 `os.path.join` 与 `Path(` 的可疑硬编码）
- [ ] T021 [US2] 跑 `tools/check-hardcoded-paths.ps1`，确保工作区 0 命中、`-Ref HEAD` 仍能报 ≥5（探针自检）

**Checkpoint**: US2 与 US1 可同时成立。

---

## Phase 5: User Story 3 - 可分发：一个安装包、零手工 (Priority: P2)

**Goal**: 干净环境装完即用。

- [ ] T022 [P] [US3] `cslol-bridge/setup/rose-inno.iss`：`[Run]` 增加 `--probe` 自检（输出 `%LOCALAPPDATA%\Rose\logs\install-probe.txt`，失败不阻塞）
- [ ] T023 [P] [US3] `cslol-bridge/setup/rose-inno.iss`：确认 `[Files]` 含 `Pengu Loader\plugins\rose-skin-bridge\index.js`，且 `[UninstallDelete]` 保留 `_internal\injection\tools\hashes.game.txt` 与用户数据
- [ ] T024 [US3] `cslol-bridge/setup/build-inno.ps1`：构建后打印产物大小与内嵌文件数，便于回归比对
- [ ] T025 [US3] 用 `/VERYSILENT /CURRENTUSER /DIR=%TEMP%\rose-003` 安装 → 校验插件、`--probe`、`install-probe.txt`；再卸载校验目录消失、`skins` 保留

**Checkpoint**: US3 独立可交付。

---

## Phase 6: User Story 4 - 日志收敛 (Priority: P3)

- [ ] T026 [P] [US4] 审计 `RoseCslolInjector.cs` 所有 `Log(` 调用，确保失败分支唯一且含"缺什么/怎么办"（H3/H6、FR-012）
- [ ] T027 [US4] `PushServer` 对重复推送返回 `already` 且不打日志；冲突推送打 `ignored (player picked N)`（FR-007）
- [ ] T028 [US4] 新增 `tests/bugs/probe-log-noise.ps1`：同一 (champ,skin) 连推 5 次，`push:` 行数 == 1

---

## Phase 7: Polish & Release

- [ ] T029 [P] 更新 `specs/003-distributable-app-and-sound/validation.md`（探针结果表 + 未覆盖项）
- [ ] T030 重编注入器并部署到 `D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe`（先 `Stop-Process RoseCslol,mod-tools,runoverlay`）
- [ ] T031 PyInstaller 重打包 Rose（`venv312`，`Rose.spec`）并 `robocopy dist\Rose D:\cslol\Rose /E /XF RoseCslol.exe`
- [ ] T032 `build-inno.ps1 -Version 1.5.10` 重出 `setup.exe`，记录大小
- [ ] T033 装/卸回归 + `tests/bugs/run-all.ps1` 全绿（含新探针）
- [ ] T034 提交推送（`git -c http.proxy=http://127.0.0.1:30000 push`，token remote）并更新 release `v1.5.10-cslol` 资产（`curl.exe` 直连 `uploads.github.com`）

---

## Dependencies

- Phase 2 阻塞所有用户故事（T004–T008）
- US1（T009–T017）与 US2（T018–T021）可并行；US3/US4 在 Foundational 后即可并行
- T030–T034 依赖所有选中的故事完成

## Notes

- 每条探针必须有"先红后绿"证据落盘到 `tests/bugs/out/`
- 音效路径禁止任何字面量目录拼接（G7 是本特性核心 gate）
- 提交粒度：一个故事一次提交，消息带 `feat(003)` / `fix(003)` 前缀
