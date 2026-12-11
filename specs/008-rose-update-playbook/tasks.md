# Tasks: Rose 更新手册（008）

**Input**: `specs/008-rose-update-playbook/`（spec.md、plan.md、research.md、data-model.md、contracts/cli.md、quickstart.md）

**Prerequisites**: plan.md ✅、spec.md ✅、research.md ✅、data-model.md ✅、contracts/cli.md ✅

**Tests**: 本项目的"测试"就是探针（`tests/bugs/run-all.ps1` 是绿的唯一定义，宪法 Development Workflow）。四个探针任务已列入，且必须先写、先红、再实现。

**Organization**: 按用户故事分阶段；US1 = 补丁日（P1），US2 = 跟版日（P2），US3 = 报告（P3）。

## Format: `[ID] [P?] [Story] Description`

- **[P]**: 不同文件、无未完成依赖，可并行
- **[Story]**: US1 / US2 / US3

## Path Conventions

- 新代码：`tools/rose_update/`（不进 `injection/`——那是 vendored 地盘，跟版会被覆盖）
- 探针：`tests/bugs/probe-update-*.ps1`
- 文档：`cslol-bridge/docs/`

---

## Phase 1: Setup

**Purpose**: 包骨架、路径与日志约定

- [x] T001 修订宪法到 1.1.0：在 `.specify/memory/constitution.md` 第 IV 条下新增 `IV-a. Sole exception: checksum-preserving WAD patches`（六项条件：TOC 不变、原字节先落盘、可还原、TOC 变更即跳过、每次写入必有日志、例外不外延），并更新 Sync Impact Report 与版本行
- [x] T002 建立 `tools/rose_update/__init__.py`、`tools/rose_update/cli.py` 骨架：`argparse` 子命令 `status|check|refresh|version-check|vendor-diff`，`--json` 全局开关，`main()` 只做分发
- [x] T003 [P] 在 `tools/rose_update/paths.py` 定义路径解析：`--game`/`--data` 覆盖、默认 `D:\wegameapps\英雄联盟` 与 `%LOCALAPPDATA%\Rose`、`config.ini` 用 `Encoding.Default` 读（本机实测 ANSI），`leaguepath` 含中文路径
- [x] T004 [P] 在 `tools/rose_update/logs.py` 定义日志约定：`update:` / `check:` / `refresh:` / `version:` / `vendor:` 五个前缀，行格式 `prefix: key=value`，供探针 grep（对应 `contracts/cli.md` 各命令的日志行）

---

## Phase 2: Foundational（阻塞全部用户故事）

**Purpose**: 四个只读基元 —— 补丁、数据源、状态、报告

- [x] T005 在 `tools/rose_update/patch.py` 实现 `PatchState`：读 `LeagueClient.exe` 文件版本四段 → `patch` 取前两段（实测 `16.24.847.876 → 16.24`），`locale` 取值顺序 `config.ini` → LCU → `null`，`locale_wads` 列出该英雄目录实际语言 wad（字段约束见 `data-model.md` `PatchState.patch` / `PatchState.locale` / `PatchState.locale_wads`）
- [x] T006 在 `tools/rose_update/sources.py` 实现 `DataSource` 与条件请求：`HEAD` + `ETag`/`Last-Modified`，本地 `state.json` 记指纹；网络异常一律 `state=unreachable`，不得落成"已最新"（`data-model.md` `DataSource.state`；理由见 research R7）
- [x] T007 在 `tools/rose_update/state.py` 实现 `DirtyState`：解析 `originals.pack` 的每个 wad 记录，比对记录 TOC 校验与当前 TOC；输出 `clean|applied|orphaned`（`data-model.md` `DirtyState.verdict` / `WadRecord.match`）
- [x] T008 [P] 在 `tools/rose_update/state.py` 实现 `free_bytes()` 与游戏运行探测（`League of Legends.exe` / `LeagueClientUx.exe`），阈值 `0.30 GB` 对应槽位重建（FR-007；`contracts/cli.md` 退出码 9）
- [x] T009 [P] 在 `tools/rose_update/report.py` 实现 `UpdateReport` 容器与 JSON 渲染（schema=1），并留 Markdown 渲染函数签名（US3 填实现）
- [x] T010 在 `tools/rose_update/slots.py` 读取 `host_slots.json`（`{about,generated,slots}`，实测 3,185 条纯路径），实现 `SlotPool` 与 `verdict`：抽检/全量在 `Global.wad.client` TOC 中是否存在，`fine ≥95%`、`thin 50–95%`、`rebuild <50% 或文件缺失`（`data-model.md` `SlotPool.valid_ratio` / `SlotPool.verdict`；**不按日期判定**，research R2）

**Checkpoint**: 基元就绪；US1/US2/US3 均可开始

---

## Phase 3: User Story 1 - 补丁日后确认还能换肤 (P1) 🎯 MVP

**Goal**: `status` 说清现状，`check` 用真实包证明能构建，`refresh` 只刷该刷的。

**Independent Test**: 在一台补丁已更新的机器上只跑 `status` + `check`，不改任何文件，看到 `wrote_game=false game_unchanged=true` 与一个成功的计划。

### 探针（先写，先红）

- [x] T011 [P] [US1] `tests/bugs/probe-update-status.ps1`：断言 `update: patch=` 行存在、`patch` 两段格式、`slot_pool` 行含 `count=` 与 `verdict=`、`dirty=` 行、`update: manual=` 行；游戏在跑时 `refresh` 退出码 8
- [x] T012 [P] [US1] `tests/bugs/probe-update-check.ps1`：跑 `check --package <本机一个 .fantome>`，断言 `wads>=1`、`slots>=1`、`patch_bytes>1000`、`wrote_game=false`、`game_unchanged=true`；再断言自检前后游戏 wad 的 `size`+`mtime` 完全相同

### 实现

- [x] T013 [US1] `status` 子命令：组装 `PatchState` + `DataSource[]` + `DirtyState` + 磁盘，打印 `contracts/cli.md` 规定的五行，退出码 `0/3/4/5`
- [x] T014 [US1] `check` 子命令：调 `injection.wadalign.build.build_patch([package], final_dir, map_id)` **只构建**；记录被触及 wad 的 `size`+`mtime` 前后值；产出 `SelfCheckReport`（`data-model.md` `SelfCheckReport.wrote_game` / `SelfCheckReport.game_unchanged`）
- [x] T015 [US1] `check` 的拒绝路径：游戏在跑 → `check: refused, the game is running (pid …)` + 退出码 8；构建失败 → 退出码 6 并打印 `PackageError` 文案
- [x] T016 [US1] `refresh --only index,plans,names,catalog`：四项各自 try；`index` 删 `wadalign\index`（会重建）、`plans` 按包指纹保留有效项、`names` 按补丁换键、`catalog` 条件请求（`data-model.md` `DataSource.fingerprint`）
- [x] T017 [US1] `refresh --rebuild-slots`：下载 `hashes.game.txt.{0..8}` 到临时目录 → 合并 → 调上游 `scripts/build_host_slots.py --hashes … --game …` → 校验产物（`slots` 非空且 `valid_ratio` 可算）→ 原子替换 → 删临时表；日志 `refresh: hashes downloaded 9 parts … removed after use`
- [x] T018 [US1] `refresh` 幂等契约：相同补丁 + 相同指纹第二次运行不写任何文件（比对运行前后目录 `LastWriteTime` 集合），`--force` 才强写（FR-003 / SC-002）
- [x] T019 [US1] `refresh` 的磁盘与脏状态闸门：`orphaned` → 退出码 5 并给还原指引；`free < need` → 退出码 9 并报 `need=`

**Checkpoint**: 补丁日流程可独立使用（MVP）

---

## Phase 4: User Story 2 - 跟上游版本 (P2)

**Goal**: `vendor-diff` 说清上游改了什么、删了什么；`version-check` 拦下三处不一致；回退有标记。

**Independent Test**: 在干净检出上跑 `vendor-diff --remote …`（只 fetch，不改工作树）+ `version-check --expect 1.6.3`，看到白名单 14 个路径与一致结论。

### 探针（先写，先红）

- [ ] T020 [P] [US2] `tests/bugs/probe-update-version.ps1`：断言三来源被逐一列出、`exe` 来源标记 `skipped (no version resource)` 且不计失败、故意传 `--expect 9.9.9` 时退出码 3 且指出哪个来源不同
- [ ] T021 [P] [US2] `tests/bugs/probe-update-vendorediff.ps1`：用本地已有 `refs/remotes/uptmp/*` 跑，断言输出含 `commits=` 与 `files=`、`touched_vendored` 全部落在白名单、`removed=` 能列出 `injection/loadingname`（若该 ref 有删）

### 实现

- [ ] T022 [US2] `vendor-diff`：`git fetch` 必须显式 `-c http.proxy= -c https.proxy=`（本机 git config 存着已死的 `127.0.0.1:7897`）；统计提交/文件；白名单判定 `injection/wadalign/**`、`scripts/build_host_slots.py`、`injection/wadalign/test_*.py`
- [ ] T023 [US2] `vendor-diff` 的 `removed_deps`：把白名单服务过的 import（`from injection.wadalign.mods import …`、`hash_updater`、`loadingname`、`windows_account`）在目标 ref 上逐个查存在性；有删即退出码 3（FR-009）
- [ ] T024 [US2] `version-check`：三来源 = `config.ini` 的 `installed_version`、`cslol-bridge/docs/使用与更新手册.md` 标题、安装包名/`VersionInfoVersion`；`Rose.exe` 版本资源为空 → 记录跳过（`data-model.md` `UpgradeReport.version_sites`；research R5）
- [ ] T025 [US2] 回退：升级前写 `rollback_tag`（`upgrade/<from>-<to>-<date>`），并在报告里给出一条 `git reset --hard <tag>` + 清理未跟踪产物的命令（FR-012）
- [ ] T026 [US2] 白名单替换辅助：把上游 `injection/wadalign/**` 与 `scripts/build_host_slots.py` 从指定 ref 检出到工作树，其余路径只报告不动（**默认 dry-run**，`--apply` 才写）

**Checkpoint**: 跟版日可独立使用；任一探针红则不推进 tag

---

## Phase 5: User Story 3 - 一页看得懂的对照表 (P3)

**Goal**: 每次更新留一份 JSON + 一页 Markdown，同源生成，能回答"上次改了什么"。

**Independent Test**: 连续两次 `refresh`，报告显示第二次"全部未变化"并给出两次耗时对比；`manual_todo` 只含需要人决定的项。

- [ ] T027 [P] [US3] `report.py` 的 Markdown 渲染：一张表（应用版本、补丁号、每项数据旧值/新值/状态/耗时）+ 一节"需要你决定的"（`manual_todo`）（`data-model.md` `UpdateReport.manual_todo`，FR-017）
- [ ] T028 [P] [US3] 失败行的三要素：`为什么失败 / 保留了什么旧值 / 重试命令`，缺一即视为渲染失败（SC-004）
- [ ] T029 [US3] `report.py` 落盘：`%LOCALAPPDATA%\Rose\logs\update-<YYYYMMDD-HHMMSS>.{json,md}`，并在 `status` 里给出"最近一次报告"路径与结论
- [ ] T030 [US3] `status` 增加"人工项与自动项"两栏；断言二者不混（探针 T011 已含 `update: manual=` 行）

---

## Final Phase: Polish & Cross-Cutting

- [ ] T031 `refresh` 与 `check` 共用"游戏在跑则拒绝"的实现，避免两份判定（宪法 I：不重复实现可观测边界）
- [ ] T032 [P] 把四个探针注册进 `tests/bugs/run-all.ps1`（25 → 29），并要求"不满足前置条件时写 `out\<probe>-skip.txt` 且标记 skipped 而非 passed"（research R8）
- [ ] T033 [P] `cslol-bridge/docs/使用与更新手册.md` 增加"补丁日 / 跟版日"两节，内容取自 `quickstart.md`，并更新标题版本号
- [ ] T034 跑一次 `quickstart.md` 的 A 路径（真机、真包），把实测数字填回 `validation.md`
- [ ] T035 [P] `specs/008-rose-update-playbook/validation.md`：记录宪法 1.1.0 修订、四探针结果、一次真实 `status`/`check` 输出
- [ ] T036 全套探针回归（29 passed 或明确 skipped），任一红则本规格未完成

---

## Dependencies

```
Phase 1 (T002-T004) → Phase 2 (T005-T010) → US1 (T011-T019) → US2 (T020-T026) → US3 (T027-T030) → Polish
```

- T001（宪法）已完成，是 T017（重建槽位池写共享数据）之外**唯一**的写盘相关前置；`check`/`status` 不依赖它。
- US1 的 `check`（T014）依赖 T006（sources）与 T009（report），不依赖 `slots`（T010）。
- US2 全部只读，可与 US1 并行；`probe-update-vendorediff` 依赖本地已有 `uptmp` ref（已存在）。
- US3 依赖 US1 产出的 `UpdateReport` 实例（T016 之后才能连续两次对比）。

## Parallel Example: US1

```powershell
# 两个探针可同时写（不同文件）
Task: "probe-update-status.ps1"      # tests/bugs/probe-update-status.ps1
Task: "probe-update-check.ps1"       # tests/bugs/probe-update-check.ps1

# 实现阶段可并行：status 与 check 互不依赖
Task: "T013 status 子命令"
Task: "T014 check 子命令（只构建）"
```

## Implementation Strategy

**MVP = US1**：`status` + `check` 两个只读命令就能覆盖"补丁日我不知道还能不能换肤"这个最痛的问题，而且**不写游戏、不写共享数据**，在宪法 IV-a 的写盘路径启用之前就能交付。

**增量**：
1. Phase 1–2 → 基元就绪
2. US1 的 T013/T014 → 立刻可用（只读）
3. US1 的 T016–T019 → 刷新能力（写数据目录，仍不碰游戏）
4. US2 → 跟版日
5. US3 → 留档

## Notes

- 全部任务的 `--json` 输出必须是 `data-model.md` 的对象，stdout 只有一份 JSON（`contracts/cli.md` 全局契约）
- 任何 `except` 都必须落一行 `update: failed <step> (<type>: <message>)`，禁止静默空返回（宪法 I）
- 探针断言失败时先确认"失败真的发生了"（006 的教训：缓存命中让失败没发生，探针假绿）

---

## 实测进度（2026-12-12）

`status` / `check` / `refresh` / `version-check` / `vendor-diff` 五个命令都已实现并跑过真机；
两个探针（`probe-update-status.ps1`、`probe-update-check.ps1`）绿。数字与命令见 `validation.md`。

T001–T019 全部 `[x]`。仍未做：T020–T031、T033–T036。

本轮新增的三条环境事实（会影响以后的判断）：
1. 本机装的是**作者官方 1.6.3**，`_internal` 里没有 `rose-cslol`；`run-all.ps1` 因此在"我们的构建不在场"时跳过 23 个产品探针并打印原因（`4 passed, 0 failed, 23 skipped`）。
2. `venv312` 原本没有 numpy（上游 `xxh3_align.py` 硬依赖），已装 2.5.5；这是自检工具的运行前提，不是产品依赖。
3. `refresh --rebuild-slots` 与"游戏在跑则拒绝"两条路径**已实现但未实测**，探针在无法验证时会写明 `refusal path untested`，不会伪装成通过。