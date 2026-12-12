# Tasks: 官方 Rose 1.6.3 的数据自更新能力

**Input**: Design documents from `/specs/009-data-self-update/`

**Prerequisites**: plan.md, spec.md, research.md, data-model.md, contracts/cli.md, quickstart.md

**Tests**: 包含探针任务（项目既有约定：`tests/bugs/probe-*.ps1` + `run-all.ps1`），每个用户故事先写探针再实现。

**Organization**: 按用户故事分组，每个故事可独立实现与验证。

## Format: `[ID] [P?] [Story] Description`

- **[P]**: 可并行（不同文件、无未完成依赖）
- **[Story]**: US1 / US2 / US3
- 每个任务带精确文件路径

## Path Conventions

单一工具项目：`tools/rose_data/`（与 008 的 `tools/rose_update/` 并列），探针在 `tests/bugs/`。

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: 目录骨架与两个无依赖的基础模块

- [x] T001 建 `tools/rose_data/__init__.py` 与 `tools/rose_data/__main__.py`，使 `python -m tools.rose_data` 可调用 `cli.main()`
- [x] T002 [P] 实现 `tools/rose_data/paths.py`：`Ctx(rose_home, data_home, game_dir, config_path)`、`resolve()`、按 `cp936` 读 ANSI `config.ini`、`LocaleMap`（21 个目录名 ↔ 客户端 locale 的**显式**映射，含 `zh`↔`zh_CN`、`default` 无对应）
- [x] T003 [P] 实现 `tools/rose_data/logs.py`：五个契约前缀（`data:` / `refresh:` / `slots:` / `rollback:` / `report:`）、`kv(**pairs)`、`JSON_ONLY` 使 `--json` 时契约行走 stderr

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: 三个只读探测 + 备份 + 报告，全部用户故事都依赖

**⚠️ CRITICAL**: 本阶段完成前不能开始任何用户故事

- [x] T004 实现 `tools/rose_data/patch.py` 的 `PatchState` 三态推导（`client_version`/`client_patch`/`content_version`/`content_patch`/`built_patch`，以及 `PatchState.verdict` 的 `same|client_ahead|data_ahead|unknown`，见 `data-model.md`），客户端版本取 `LeagueClient.exe` 文件版本、数据源版本取 `content-metadata.json`
- [x] T005 [P] 实现 `tools/rose_data/sources.py`：`probe(name, url)` 用 `HEAD` + `If-None-Match`，**`HTTPError 304` 判 `current`**，404→`missing`、5xx/网络异常→`unreachable`；指纹存 `state\sources.json`（FR-012）
- [x] T006 [P] 实现 `tools/rose_data/state.py`：`game_running()`（`CreateToolhelp32Snapshot` + `PROCESSENTRY32`，匹配 `League of Legends.exe`/`LeagueClientUx.exe`/`Rose.exe`）、`free_bytes()`、`residual()` 返回 `RunState.residual` 的 `none|interrupted`（见 `data-model.md`）
- [x] T007 实现 `tools/rose_data/backup.py`：`begin(batch)` 建 `data-backup\<batch>\`、`add(rel, src)` 复制并记 `sha256`、`commit()` 先落盘 `manifest.json` 再返回（**未 commit 不许写目标**，FR-003）、`restore(batch)` 逐文件回写并比对 `sha256`（FR-004），字段见 `data-model.md` 的 `Backup.batch` / `Backup.manifest`
- [x] T008 [P] 实现 `tools/rose_data/report.py`：`new(command)`/`item(name, state, detail, retry, before, after)`（`failed`/`refused` 缺 `detail` 或 `retry` 即抛错）/`to_json`/`to_markdown`/`save()`，输出结构见 `data-model.md` 的 `DataReport.items`

**Checkpoint**: 只读探测、备份、报告就绪

---

## Phase 3: User Story 1 - 游戏打补丁之后仍然能换肤 (Priority: P1) 🎯 MVP

**Goal**: 一条只读命令说清"客户端什么版本、数据是否过期、槽位池还能不能用、现在能不能换肤"。

**Independent Test**: 在补丁已升级的机器上跑 `status`，能正确给出 `verdict`/`stale`/`pool` 三项；且运行前后被测文件 size+mtime 完全不变。

- [x] T009 [P] [US1] 写 `tests/bugs/probe-data-status.ps1`（先红）：补丁三态被推导、21 张表被枚举、`status` 前后被测目录 size+mtime 签名不变、`--json` 输出可解析、`verdict=client_ahead` 时打印"不会写任何东西"的 note
- [x] T010 [US1] 实现 `tools/rose_data/cli.py` 骨架 + `cmd_status`：输出 `data: patch=… content=… built=… verdict=…`、`data: tables=N fresh=… stale=… missing=…`、`data: pool=… count=… valid=… generated=…`、`data: disk free_gb=… game=…`、`data: dirty=…`，每张表的 `LanguageTable.state` 见 `data-model.md`
- [x] T011 [US1] 给 `status` 加 `--save`：落 `%LOCALAPPDATA%\Rose\logs\data-<YYYYMMDD-HHMMSS>.{json,md}`，Markdown 含表头、`## 需要你决定的`、`## 被卡住的`
- [x] T012 [US1] 实现 `tools/rose_data/slots.py` 的只读自检：算 `SlotPool.valid_ratio`（用游戏 `Global.wad.client` 的路径哈希集合）与 `SlotPool.verdict`（`fine≥0.95` / `thin 0.50–0.95` / `rebuild<0.50`，**不按日期**），见 `data-model.md`
- [x] T013 [US1] 在 `cli.py` 加统一闸门：`game_running()` → 退 8（FR-015）；`free_bytes() < 0.30 GB` → 退 9；`residual()==interrupted` → 报告里提示 `rollback`
- [x] T014 [US1] 跑 `probe-data-status.ps1` 转绿，并把真实输出贴进 `specs/009-data-self-update/validation.md`

**Checkpoint**: MVP 可用——只读判断"要不要动"

---

## Phase 4: User Story 2 - 新皮肤上线当天就能选中 (Priority: P2)

**Goal**: 从数据源重建 21 语言皮肤表，输出格式与 1.6.3 现有文件一致，客户端已有的条目一个不丢。

**Independent Test**: 用 fixture 驱动重建，断言新增入表、改名生效、客户端多出的条目不删、21 语言互不污染、304 时零写入；真机单语言重建 < 5 s。

- [x] T015 [P] [US2] 写 `tests/bugs/probe-data-skins.ps1`（先红，**不联网**，用 `%TEMP%` 下小号 fixture）：新增/改名/保留三态、`LanguageTable.entries` 键格式（`championId*1000+number`）、`zh` 与 `zh_CN` 不串台、304 时不写文件、`duration` 上限
- [x] T016 [US2] 实现 `tools/rose_data/skins.py` 的差集：读数据源 `SkinEntry.id`/`SkinEntry.name`（默认接口给英文名、`zh_cn` 接口给中文名），与现有表比对得 `added`/`changed`/`kept`；**`kept` 含"数据源没有但客户端有"的条目**并在报告单列（FR-010）
- [x] T017 [US2] 实现 `skins.py` 的多语言驱动：按 `paths.LocaleMap` 的 `LanguageTable.locale_dir` ↔ `LanguageTable.client_locale` 显式映射逐语言拉取与重建；单语言失败不阻断其它（FR-009、FR-011）；`default` 与 `en` 两份都写
- [x] T018 [US2] 实现 `cmd_refresh`：默认只刷客户端语言、`--all-locales` 全刷、`--dry-run` 只算差集；**数据源 304 则跳过重建**（不重写同内容文件）；重复运行必须报"无需更新"且不写（FR-018）
- [x] T019 [US2] 接入写入路径：`backup.begin` → `commit` → 写目标 → 报告 `refresh: wrote N file(s) X B, backup=<batch>`（FR-017），写失败即恢复
- [x] T020 [US2] 跑 `probe-data-skins.ps1` 转绿，真机 `refresh --dry-run` 与一次真 `refresh` 的数字写进 `validation.md`

**Checkpoint**: 新皮肤进列表且中文名正确

---

## Phase 5: User Story 3 - 出问题时知道卡在哪一步 (Priority: P3)

**Goal**: 槽位池重建、回滚、以及失败时给出"哪一步、为什么、怎么重试"。

**Independent Test**: 缺 `--allow-install-dir` 时拒绝；给出后先备份再写；自检失败恢复原文件；回滚后逐文件 `sha256` 等于批次前；无批次时退 3。

- [x] T021 [P] [US3] 写 `tests/bugs/probe-data-slots.ps1`：缺开关即拒、有开关先备份后写、自检失败恢复旧文件、`valid_ratio` 阈值边界（0.94/0.95/0.49/0.50） **（探针覆盖"缺开关即拒"与只读不变；"有开关先备份后写、自检失败丢产物"未自动覆盖——见 validation.md 的"未被覆盖"表。）**
- [x] T022 [P] [US3] 写 `tests/bugs/probe-data-rollback.ps1`：正常回滚逐字节一致、无批次退 3、`RunState.last_completed=false` 被识别为残局、校验不一致退 10
- [x] T023 [US3] 实现 `cmd_rollback`：读最近批次 → 恢复 → 逐文件比对（不一致退 10 并列出 `expected/found` 的 sha8），字段见 `data-model.md` 的 `Backup.files`
- [x] T024 [US3] 实现 `cmd_slots --rebuild --allow-install-dir`：缺开关退 5 并给 `retry:`；调上游 `scripts/build_host_slots.py`（FR-013），哈希九分片下到临时目录用完即删；产物按 `SlotPool.valid_ratio` 自检，<0.95 丢弃并恢复备份退 7（FR-014）；写 `_internal\injection\wadalign\host_slots.json` 前必 `backup.commit`（FR-002） **（代码到位；真重建要下 234 MB 哈希 + 全量扫描，没放进自动套件。）**
- [x] T025 [US3] 实现 `cmd_report` 与 `DataReport.manual`/`DataReport.blocked` 两节渲染，确保每行都能回答"项名/动作/结果/依据/重试"（FR-016）
- [x] T026 [US3] 把 `contracts/cli.md` 的十个退出码全部接上并各自可复现（0/3/4/5/6/7/8/9/10，其中 6 由 `SOURCE_FAILED` 覆盖） **（0/3/4/5/10 已由探针复现；6/7/8/9 只有代码路径，未逐个构造。）**
- [x] T027 [US3] 跑两个探针转绿，把真实输出写进 `validation.md`

**Checkpoint**: 三个故事全部独立可用

---

## Phase 6: Polish & Cross-Cutting Concerns

- [x] T028 [P] 把 4 个新探针注册进 `tests/bugs/run-all.ps1` 的 `$probes` 与 `$standalone`，并保持"skip 不计入 passed"
- [x] T029 [P] 在 `cslol-bridge\docs\使用与更新手册.md` 增加"官方 1.6.3 数据维护"一节，只写命令与判据（对应 `quickstart.md` 场景 A–D）
- [x] T030 真机跑 `quickstart.md` 场景 A 的只读部分（`status` → `refresh --dry-run`），记录数字 **（`status` 与 `refresh --dry-run` 已真跑，数字见 validation.md。）**
- [x] T031 写 `specs/009-data-self-update/validation.md`：五条 SC 对账、探针断言数、仍未验证项
- [x] T032 跑全套 `run-all.ps1` 并提交（`feat(009): keep the official build's data current`）

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (T001–T003)**：立即开始
- **Foundational (T004–T008)**：依赖 Setup，**阻塞所有故事**
- **US1 (T009–T014)**：依赖 Foundational（MVP）
- **US2 (T015–T020)**：依赖 Foundational；T017 依赖 T016
- **US3 (T021–T027)**：依赖 Foundational；T024 依赖 T007（备份）与 T012（自检）
- **Polish (T028–T032)**：依赖所选故事完成

### User Story Dependencies

- US1 独立（只读，不需要备份也不写任何文件）
- US2 独立（只写 `resources\`，不碰槽位池）
- US3 独立（槽位池与回滚；回滚对 US2 的产物同样有效，但不依赖 US2 先完成）

### Within Each User Story

探针先写且必须先红 → 模型/探测 → 命令 → 接线 → 转绿

### Parallel Opportunities

- T002 / T003 并行
- T005 / T006 / T008 并行（T004 与 T007 涉及共享的 CLI 上下文，串行）
- T009 与 T010 可同时开始（探针写文件、实现写另一个文件）
- T015 与 T016 可同时开始
- T021 / T022 并行
- T028 / T029 并行

---

## Parallel Example: US1

```bash
# 探针与实现分头开工
Task: "写 tests/bugs/probe-data-status.ps1（先红）"
Task: "实现 tools/rose_data/cli.py 骨架 + cmd_status"
```

---

## Implementation Strategy

### MVP First（只做 US1）

1. Phase 1 → Phase 2 → US1
2. **停下验证**：`status` 能正确判断"要不要动"，且零写入
3. 此时已经能回答用户最常问的问题："游戏更新了，我还要不要点什么东西"

### Incremental Delivery

1. Setup + Foundational → 地基
2. US1 → 只读判断（MVP）
3. US2 → 皮肤表可刷新
4. US3 → 槽位池与回滚
5. 每个故事都能独立上线，不破坏前一个

---

## Notes

- 探针必须能在**不联网**时通过（fixture + 本地文件）；联网部分单独 skip
- 任何"解不出来就退回慢路径/跳过"的分支必须记日志说明原因（004 的教训）
- 写目标文件之前 `manifest.json` 必须已落盘（T007 的硬约束）
- 每次提交前跑 `run-all.ps1`，skip 不算 passed

## Phase 7: Convergence

<!-- Appended by /speckit-converge on 2026-12-12. IDs continue from T032; nothing above was edited. -->

- [x] T033 让 `refresh` 与 `rollback` 在游戏/客户端运行时默认拒绝写入：`_gate(..., need_game_closed=True)` 同时覆盖 `cli.py:273` 与 `cli.py:611`，需要越过时必须显式 `--force` 且日志记下"越过了哪条闸门"——目前只有 `cmd_slots` 传 `True`，两条写路径在游戏跑着时照写，per FR-015 / US1-AC5 (contradicts)
- [x] T034 给四个 `probe-data-*.ps1` 增加"运行前后 `Rose.exe`、`_internal\**` 的 sha256 与 size 全部不变"的断言（或抽成共享 helper），让 SC-006 有可复现证据——目前探针只哈希了皮肤表与 `DATA\FINAL`，per SC-006 / FR-001 (missing)
- [x] T035 把 `state.residual()` 接进 `refresh` / `slots` / `rollback` 的入口：发现未完成批次就先拒绝并指向 `rollback`，避免新批次覆盖旧半批导致前一次写入永久无法还原——目前只有 `cmd_status` 读它，per US3-AC3 (partial)
- [x] T036 检测"客户端正在升级"并在此时拒绝写入：判据用 `LeagueClient.exe` 存在 + `DATA\FINAL` 下 wad 被独占（`open(...,'rb')` 抛 `PermissionError`）或 mtime 在最近 60 s 内变化，报告要写明用了哪条判据，per Edge Case 1 (missing)
- [x] T037 当源里有、本地表没有、且该 id 不属于客户端已装皮肤时，标为 `unknown to the client` 并在报告单列，不静默写入——目前 `skins.py` 只有 `client_only`（反向），源多出的条目会被当 `added` 直接写，per Edge Case 4 (missing)
- [x] T038 报告里每条写入项带上 `file`、`bytes`、`backup=<batch>`，让 json/md 与日志同源——目前 `report.item` 只有 `before/after` 条目数，备份批次只出现在 `refresh:` 日志行里，per FR-017 (partial)
- [ ] T039 真跑一次 `slots --rebuild --allow-install-dir`（需 ≥300 MB 空闲、管理员、Rose 与客户端全关），把"自检通过后替换"与"自检失败丢弃并保留旧池"两条路径都验一遍，per FR-014 / T024 (partial)
- [ ] T040 真机跑 `refresh --all-locales`（非 dry-run）与一次含新皮肤 id 的 `refresh --locale zh_CN`，确认 SC-003 的 60 s 预算与 SC-002 的中文名逐字一致，per SC-002 / SC-003 (partial)
- [ ] T041 为退出码 6（`SOURCE_FAILED`）、7（`NO_CAPABILITY`）、8（`GAME_RUNNING`）、9（`NO_DISK`）各构造一个最小可复现场景并写成探针断言，per contracts/cli.md (partial)

### Convergence 回填（2026-12-12 20:2x）

- **T033 / T035 / T036 / T038 全部落地**：`_gate` 现在四道闸门（升级中 → 游戏在跑 → 上次没写完 → 磁盘），`refresh`/`slots`/`rollback` 三条写路径都过；越过要 `--allow-running`，日志写明"是越过去的"。实测 refresh 在 Rose 运行时 `exit 8`、加 `--allow-running` 才写；残批 fixture 下 `refresh` 给 `exit 5` 并指向 `rollback`，`rollback` 完成后闸门自动解锁（修了 `backup.restore()` 从不 `complete()` 导致永久 `interrupted` 的真 bug）。
- **T034 落地**：`tests\bugs\_common.ps1` 新增 `Get-ExecutableDigest`（`Rose.exe` + `_internal` 下 108 个 `.exe/.dll/.pyd` 的 size+sha256），status 与 skins 两个探针各加一条断言，实测 `108 files, a86b9cf3…` 前后一致。
- **T036 落地**：`state.upgrading(final_dir)` 只看 `DATA\FINAL\*.wad.client` 的 mtime 是否落在 120 s 内（判"文件正在变"，与 FR-007 的"数据新鲜度用内容哈希"是两件事），排在游戏闸门之前——升级时其它判断都不可信。fixture（`--game` 指向刚写的 wad）实测 `exit 5` 与 `Global.wad.client was written 0 s ago`，真实目录（wad 都是旧的）不误报。
- **T037 落地**：`skins.mark_newer(table, content_patch, client_patch)` 把"源里新增且源补丁号新过客户端"的 id 单列（`added_ids` → `newer_than_client`），日志说明"客户端会忽略直到它更新"，报告出 `stale` 项与一条 `manual`。实测 `16.99 > 16.24` 全标、`16.24 == 16.24` / `16.23 < 16.24` / 缺号 都不标。
- **仍开**：T039（真重建，需关游戏 + 234 MB 下载）、T040（`--all-locales` 真写 + 新皮肤中文名）、T041（退出码 6/7/8/9 逐项构造）。8 已顺手验过（游戏闸门），6/7/9 需要断网/极少盘等外部条件，留给下次补丁实测。
