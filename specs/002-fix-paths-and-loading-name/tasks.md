---
description: "Task list — 002 修复硬编码路径与加载界面皮肤名称错误"
---

# Tasks: 修复硬编码路径与加载界面皮肤名称错误

**Feature**: `specs/002-fix-paths-and-loading-name/spec.md`
**Plan**: `specs/002-fix-paths-and-loading-name/plan.md`
**Research**: `specs/002-fix-paths-and-loading-name/research.md`（R1–R16）
**Data model**: `specs/002-fix-paths-and-loading-name/data-model.md`（E1–E3）
**Quickstart**: `specs/002-fix-paths-and-loading-name/quickstart.md`（8 组验证）

**Tests**: 本特性明确要求测试先行（US3，spec FR-09），探针用 PowerShell 脚本，不引入 pytest/vstest（R15）。

**Organization**: 按用户故事分组，每个故事可独立实现与独立验证。

## Format: `[ID] [P?] [Story] Description`

- **[P]**: 不同文件、无依赖，可并行
- 每条任务都写死精确文件路径

## Path Conventions

- 注入器（C#）：`D:\cslol\_repo\Rose\cslol-bridge\injector\`
- Python 侧：`D:\cslol\_repo\Rose\injection\overlay\`
- 静态检查与构建：`D:\cslol\_repo\Rose\tools\`
- 探针：`D:\cslol\_repo\Rose\tests\bugs\`
- 安装器：`D:\cslol\_repo\Rose\cslol-bridge\setup\`

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: 建目录、建编译脚本、钉住基线，避免后面重复手工操作。

- [X] T001 建探针目录与占位说明：`tests/bugs/README.md`（写清"先红后绿"约定与运行方式）
- [X] T002 [P] 建静态检查脚本骨架 `tools/check-hardcoded-paths.ps1`（参数 `-Root`，输出 `N hits` 与命中行，命中即退码 1；先只扫 `.cs`）
- [X] T003 [P] 建一键编译脚本 `tools/build-injector.ps1`：`csc.exe`（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）先编到 `%TEMP%\RoseCslol.exe` 再 `Copy-Item -Force` 到 `D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe`（规避 `CS0016 另一个进程正在使用`）
- [X] T004 [P] `.gitignore` 追加构建产物：`cslol-bridge/injector/*.exe`、`tests/bugs/out/`
- [X] T005 保存改造前的行为基线：把当前 `%LOCALAPPDATA%\Rose\cslol-bridge\injector.log` 尾部 200 行复制到 `tests/bugs/baseline-injector.log`（供后续 diff）

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: `PathProfile` / `--probe` 契约 / 缓存键签名 / 进程与工具守卫 — 所有用户故事都依赖这套地基。

**⚠️ CRITICAL**: 本阶段不完成，US1/US2 无法开始。

- [X] T006 新建 `cslol-bridge/injector/RoseCslolPaths.cs`，实现 E1 `PathProfile`：字段 `Config/Game/Client/Lockfile/Tools/Pending/Overlay` + `Source` 枚举 `config|relative|missing`（R1）
- [X] T007 `RoseCslolPaths.cs`：`ConfigCandidates()` 只保留 `%LOCALAPPDATA%\Rose\config.ini` → `<exe>\..\..\config.ini` → `<exe>\..\config.ini`，用 `Encoding.Default` 读（R2）
- [X] T008 `RoseCslolPaths.cs`：`Resolve()` 从 config 的 `leaguepath`/`clientpath` 推出 `Game = <root>\Game`、`Client = <root>\LeagueClient`、`Lockfile = <client>\lockfile`（R3）
- [X] T009 `RoseCslolPaths.cs`：`Tools = <exe 所在目录>`、`Pending/Overlay = %LOCALAPPDATA%\Rose\cslol-bridge\{pending.json,overlay-cache}`；任一路径不存在则 `Source=missing` 且**不再回退任何硬编码**
- [X] T010 `RoseCslolInjector.cs`：新增 `--probe` 入口，输出固定 7 行 `config= / game= / client= / lockfile= / tools= / pending= / overlay=`；`game` 或 `lockfile` 缺失时退出码 3（R8，E1 契约）
- [X] T011 `RoseCslolInjector.cs`：把原有 `ReadIni`/`LeagueRootFromConfig`/`ResolveGameDir`/`FindLockfile`/`FindGameDir` 全部改为委托 `PathProfile`（删掉重复实现）
- [X] T012 `RoseCslolInjector.cs`：启动诊断改为一次 `LogProfile(p)`，输出 `config=/game=/client=/lockfile=/tools=`（每进程一次，R13）
- [X] T013 [P] `RoseCslolInjector.cs`：`RunTool()` 增加超时（`wad-extract` 180 s、`wad-make` 180 s、`mkoverlay` 300 s），超时即 `taskkill /f /t` 并记 `tool timeout: <name> after <n> s`（R12）
- [X] T014 [P] `RoseCslolInjector.cs`：工具存在性守卫前置到每次调用前，缺失记 `soundfix skipped: missing tool <path>` / `mkoverlay skipped: missing tool <path>`，不再抛裸 `Win32Exception`（R3 延伸）
- [X] T015 [P] `RoseCslolInjector.cs`：`StartInjector()` 注入前先 `KillStrays()` 杀残留 `runoverlay`（按映像名 `runoverlay` + 命令行含 `--overlay` 双重判定），再起新进程（R10）
- [X] T016 [P] `RoseCslolInjector.cs`：overlay 镜像从"整份复制"改为 `mklink /J` 目录联接（已存在则先 `cmd /c rmdir`），失败退回 `CopyDir`（R11）
- [X] T017 [P] `RoseCslolInjector.cs`：日志改为单例 `StreamWriter`（`FileMode.Append` + `new UTF8Encoding(false)`），不再每行 `CreateDirectory`（R13）
- [X] T018 编译验证：`tools/build-injector.ps1` 产出 `RoseCslol.exe`（预期 27–30 KB），`--probe` 七行与 `quickstart.md` 第 2 节一致
- [X] T019 Python 侧读契约：`injection/overlay/cslol_manager.py` 新增 `_probe_paths()`（`subprocess.run([injector, "--probe"], timeout=5)` 解析 `key=value`，退码 3 时返回 `{"game": None}`）并在 `start_patcher_early()` 里用它代替自建的目录猜测（R4）
- [X] T020 [P] `injection/overlay/cslol_manager.py`：`_client_locale()` 改为先读 `_probe_paths()["client"]`，再读 `%LOCALAPPDATA%\Rose\config.ini` 的 `clientpath`，彻底删掉 `Path("D:/wegameapps")`/`Path("C:/Riot Games")` 两处硬编码（R4）
- [X] T021 [P] `injection/overlay/cslol_manager.py`：`pending.json` 写入升级为 E2 `LoadingNameRequest`（`version:2`、`champ`、`skin`、`locale`、`extras`、`builtAt`），用 `os.replace` 原子落盘（R6/R16）

**Checkpoint**: `--probe` 在本机与一台"非默认布局"机器上都给出正确七行；注入器编译通过。

---

## Phase 3: User Story 1 - 零硬编码路径（Priority: P1）🎯 MVP

**Goal**: 任何安装布局（`D:\GAME\lol\...`、`C:\Riot Games\...`、`D:\wegameapps\...`）都能靠 config 找到游戏与 lockfile，仓库内不再出现 5 处硬编码。

**Independent Test**: `quickstart.md` 第 2 节（`--probe`）+ 第 3 节（静态检查 `0 hits`）。

### Tests for US1（先写且必须先失败）

- [X] T022 [P] [US1] `tests/bugs/01-probe-contract.ps1`：跑 `--probe`，断言七行齐全、`game`/`lockfile` 非 `missing`、退出码 0；缺项则 FAIL
- [X] T023 [P] [US1] `tests/bugs/02-no-hardcoded-paths.ps1`：调 `tools/check-hardcoded-paths.ps1`，断言 `0 hits` 且退码 0
- [X] T024 [US1] 在改动前跑这两个探针，记录 `FAIL` 输出到 `tests/bugs/out/red-us1.txt`

### Implementation for US1

- [X] T025 [US1] 删 `cslol-bridge/injector/RoseCslolInjector.cs:119` 两条硬编码游戏目录（`D:\wegameapps\英雄联盟\Game`、`C:\Riot Games\League of Legends\Game`）
- [X] T026 [US1] 删 `cslol-bridge/injector/RoseCslolInjector.cs:146-148` 三个 lockfile 兜底目录
- [X] T027 [US1] 删 `injection/overlay/cslol_manager.py:200` 的两条硬编码根目录（连同 `_client_locale` 的目录扫描循环）
- [X] T028 [US1] `tools/check-hardcoded-paths.ps1` 扩展扫描范围到 `*.py`/`*.cs`/`*.js`（排除 `test*/`、`node_modules`、`ROSE-I18n/locales`），命中正则 `[A-Za-z]:\\\\|英雄联盟|wegameapps|Riot Games`
- [X] T029 [US1] `cslol_manager.py` 在 `game_dir` 为 `None` 时记一行可诊断日志 `[INJECT] cslol: leaguepath missing in config.ini` 并软失败（返回 1，不抛异常）
- [ ] T030 [US1] `Pengu Loader/plugins/rose-skin-bridge/index.js`：注入器回 `no-skin`/`skin-not-downloaded` 时在客户端控制台打一条中文提示（不弹 UI，保持无界面）

**Checkpoint**: US1 两个探针转绿；把 `%LOCALAPPDATA%\Rose\config.ini` 的 `leaguepath` 改成不存在的路径时 `--probe` 退码 3 且不崩。

---

## Phase 4: User Story 2 - 加载名与皮肤原子一致（Priority: P1）

**Goal**: 选什么皮肤，加载界面就显示对应皮肤名；名字晚到要自动补建重注入；换选不串、缓存不复用错。

**Independent Test**: `quickstart.md` 第 4/5 节（缓存键带 `-n` 后缀；陈旧 pending 打日志且不生效）。

### Tests for US2（先写且必须先失败）

- [X] T031 [P] [US2] `tests/bugs/03-cache-key-signature.ps1`：清缓存后 `--test 266 266033`，断言 `overlay ok` 路径匹配 `\\<skin>-n[0-9a-f]{8}$`
- [X] T032 [P] [US2] `tests/bugs/04-stale-pending.ps1`：写入 champ/skin 不匹配的 `pending.json`，断言日志出现 `pending.json ignored (stale:`，且产物路径**不带** `-n` 后缀
- [X] T033 [US2] 改动前跑 T031/T032，记录 `FAIL` 到 `tests/bugs/out/red-us2.txt`

### Implementation for US2

- [X] T034 [US2] `RoseCslolInjector.cs`：实现 `ExtrasSignature(extras)`（`sha1` 前 8 位十六进制），`CacheDir()` 在有 extras 时返回 `<skin>-n<sig>`（R5，E3）
- [X] T035 [US2] `RoseCslolInjector.cs`：`ReadPendingExtras()` 只接受 `champ`/`skin` 与本轮一致的 `pending.json`，版本号必须为 `2`，否则 `pending.json ignored (stale: champ/skin mismatch)` / `(stale: version)`（R6）
- [X] T036 [US2] `RoseCslolInjector.cs`：`ApplyLoadingName()` 不再把 extras 折叠进皮肤 mod，改为把 `work\mods\<extra>` 作为独立 mod 传给 `mkoverlay --mods:`，并确认 cslol 接受（若仍被拒，回退折叠但保持签名入键）
- [X] T037 [US2] `RoseCslolInjector.cs`：`BuildOverlay` 的 `wads[0]` 改为按英雄名过滤（`<champ>*.wad.client` 且排除 `Global.*`），修 R9
- [X] T038 [US2] `RoseCslolInjector.cs`：新增 `RequestRebuild(champ, skin, extrasSig)` 300 ms 去抖，同一 `(champ,skin,sig)` 只重建一次；重建成功后若当前注入的皮肤仍是该皮肤则重注入（R7）
- [X] T039 [US2] `injection/overlay/cslol_manager.py`：引入 `_name_generation` 单调计数，`_build_loading_name` 开始与结束各取一次，结束时不匹配则丢弃结果（R16）
- [X] T040 [US2] `injection/overlay/cslol_manager.py`：`_write_pending()` 写 `version:2`、`builtAt`（UTC ISO8601）、`locale`，并先写 `<pending>.tmp` 再 `os.replace`
- [X] T041 [US2] `injection/overlay/cslol_manager.py`：fantome 缺失时写中文可诊断日志 `[INJECT] cslol: 皮肤未下载 skin=<id>（英雄 <champ>），请先在 Rose 里导入`，且**不**覆盖当前皮肤、不写 `pending.json`
- [X] T042 [US2] 重编注入器（`tools/build-injector.ps1`）并跑 `--test 266 266033`，确认日志出现 `loading name: extras=ROSE-LoadingName sig=xxxxxxxx` 与 `-n` 后缀目录

**Checkpoint**: US2 两个探针转绿；真实对局里加载界面显示"暗裔剑魔 亚托克斯"而非"暗裔剑魔"。

---

## Phase 5: User Story 3 - 测试先行（Priority: P2）

**Goal**: 三个缺陷各有一条可重复的 PowerShell 探针，先红后绿，任何人可一键复核。

**Independent Test**: `tests/bugs/run-all.ps1` 输出 `3 passed, 0 failed`。

- [X] T043 [P] [US3] `tests/bugs/run-all.ps1`：顺序跑 `01/02/03/04` 四个探针，打印 `N passed, M failed, K skipped`，任一失败退码 1
- [X] T044 [P] [US3] `tests/bugs/_common.ps1`：统一前置（`$env:ROSE_CSLOL_TEST=1`、`--test <champ> <skin>`、结束清理 `overlay-cache\<champ>`）供四个探针 dot-source
- [X] T045 [US3] `tests/bugs/README.md` 补一张"探针 ↔ 缺陷 ↔ 回归提交"对照表（含 `504c639` 基线自检说明）
- [X] T046 [US3] 把 `run-all.ps1` 接进 `tools/build-injector.ps1` 的可选开关 `-Verify`（编译后自动跑探针）

**Checkpoint**: 在 `504c639` 的代码上跑 `run-all.ps1` 应 ≥3 条 FAIL；在当前代码上全 PASS。

---

## Phase 6: User Story 4 - 日志可诊断（Priority: P3）

**Goal**: 一份日志就能看出"配置在哪、游戏在哪、lockfile 在哪、工具在哪、推送发生了什么"。

- [X] T047 [US4] `RoseCslolInjector.cs`：统一六类事件行（`profile` / `push` / `build` / `inject` / `skip` / `error`），字段 `key=value` 便于 grep
- [X] T048 [US4] `RoseCslolInjector.cs`：idle 轮询改走 `Enqueue()`（复用 `LastPushed` 去重），不再直连队列（R14）
- [X] T049 [US4] `RoseCslolInjector.cs`：日志首字节无 BOM（`new UTF8Encoding(false)`），并在首行写 `build=<file version> pid=<pid>` 便于定位版本

**Checkpoint**: `Select-String -Pattern '^push:|^inject:|^skip:'` 能一把筛出全部关键事件。

---

## Phase 7: Polish & Cross-Cutting Concerns

- [X] T050 [P] 跑 `quickstart.md` 全部 8 组，逐条勾对期望输出与失败判据，偏差记进 `specs/002-fix-paths-and-loading-name/validation.md`
- [X] T051 重打包 Rose（`D:\cslol\_build\venv312\Scripts\python.exe -m PyInstaller --noconfirm --clean Rose.spec`，cwd `D:\cslol\_repo\Rose`），部署到 `D:\cslol\Rose`（旧目录改 `Rose.bak-<stamp>`）
- [X] T052 重打安装包 `D:\cslol\_repo\Rose\cslol-bridge\setup\build-inno.ps1 -SrcRoot D:\cslol\Rose -OutDir D:\cslol\_pack -Version 1.5.10`
- [X] T053 安装/卸载回归：`/VERYSILENT /CURRENTUSER /DIR=%TEMP%\rose-002`，断言 `leaks=0`、`RoseCslol.exe` 就位、`unins000.exe /VERYSILENT` 后目录消失且 `%LOCALAPPDATA%\Rose\historic.json` 保留
- [ ] T054 三布局实测 `--probe`（`cslol-bridge/injector/RoseCslolInjector.cs`）：`D:\wegameapps\英雄联盟`、改 `%LOCALAPPDATA%\Rose\config.ini` 的 `leaguepath` 复现 `D:\GAME\lol\英雄联盟(26)`、`C:\Riot Games\League of Legends`（若存在），三份输出记入 `specs/002-fix-paths-and-loading-name/validation.md`
- [X] T055 提交并推送：`git -c http.proxy=http://127.0.0.1:1080 push origin cslol-bridge`
- [X] T056 更新 release `v1.5.10-cslol`（`D:\cslol\_pack\publish-release.ps1 -File D:\cslol\_pack\Rose换肤版-1.5.10-setup.exe`）

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (T001–T005)**：无依赖，立即开始
- **Foundational (T006–T021)**：依赖 Setup；**阻塞**所有用户故事
- **US1 (T022–T030)**、**US2 (T031–T042)**、**US3 (T043–T046)**、**US4 (T047–T049)**：均依赖 Foundational；US2 的 T037/T038 依赖 T034/T035
- **Polish (T050–T056)**：依赖 US1+US2+US3 完成

### Within Each User Story

- 探针先写并确认 **FAIL**（T022–T024、T031–T033），再动实现
- 路径解析（T006–T012）先于缓存键（T034）与 pending 校验（T035）
- 编译验证（T018/T042）在每个 C# 改动批次后跑

### Parallel Opportunities

- T001–T005 中带 `[P]` 的可并行
- T013–T017 四个互不重叠的方法体可并行改
- T019–T021 Python 侧与 T013–T017 C# 侧可并行
- US1 的 T022/T023 探针、US3 的 T043/T044 可并行
- T047–T049 与 US1/US2 并行不冲突（同文件不同区域，需顺序编入）

---

## Implementation Strategy

### MVP（只做 US1）

1. Setup + Foundational
2. US1（零硬编码 + `--probe` + 静态检查）
3. **STOP & VALIDATE**：`--probe` 在第三方布局机器正确 → 先发一版救急包

### 增量交付

1. US1 → 路径正确（解决"别人机器 lockfile=none"）
2. US2 → 加载名与皮肤一致（解决"名字不显示"与"先选 A 显示 A"）
3. US3 → 探针固化，防止回退
4. US4 + Polish → 日志、打包、发布

---

## Notes

- `[P]` = 不同文件、无依赖
- 每条 C# 任务都指明"改哪个文件、哪个方法"，避免歧义
- 探针必须先红后绿（T024/T033 是硬门禁）
- 每个 Checkpoint 都可独立交付验证
- 硬编码一律删除，不留兜底（plan Complexity Tracking 第 1 条）
