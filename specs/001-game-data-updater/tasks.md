---

description: "Task list for 001-game-data-updater"
---

# Tasks: 游戏数据自更新与独立品牌化

**Input**: Design documents from `/specs/001-game-data-updater/`

**Prerequisites**: [plan.md](./plan.md)、[spec.md](./spec.md)、[research.md](./research.md)、[data-model.md](./data-model.md)、[contracts/](./contracts/)

**Tests**: 本特性未要求 TDD，故不含独立测试任务；验证以 [quickstart.md](./quickstart.md) 的 7 个场景 + 各阶段 Checkpoint 为准。

**Organization**: 按 spec 的 4 个用户故事分阶段，US1/US2 同为 P1（前者先做，后者依赖其 `version.py`），US3、US4 独立可并行。

## Format: `[ID] [P?] [Story] Description`

- **[P]**: 可与同阶段其他任务并行（不同文件、无未完成依赖）
- **[Story]**: US1 / US2 / US3 / US4
- 所有任务均带绝对可定位的仓库相对路径

## Path Conventions

仓库根 = `D:\cslol\_repo\Rose`。Python 主体在 `utils\`、`main\`、`injection\`；客户端插件在 `Pengu Loader\plugins\`；安装器在 `cslol-bridge\setup\`。

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: 建三个新包的骨架与共用配置项，不写业务逻辑

- [ ] T001 创建 `utils\update\__init__.py`，导出 `DataManifest`、`LocalIndexState`、`IndexUpdater` 三个名字（占位，实现留在后续任务）
- [ ] T002 [P] 创建 `utils\telemetry\__init__.py`，导出 `TelemetryClient`、`EventName`、`FailureStage`
- [ ] T003 [P] 创建 `utils\branding\__init__.py`，导出 `BrandProfile`、`load_brand_profile`
- [ ] T004 在 `config.py` 增加三个配置项读取：`AUTO_UPDATE_DATA`（`[General] autoUpdateData`，默认 1）、`TELEMETRY_ENABLED`（`[General] telemetry`，默认 1）、`DATA_UPDATE_CHECK_INTERVAL_H`（默认 6）
- [ ] T005 [P] 在 `utils\core\paths.py`（若无则新建）增加 `user_data_dir()`，先返回现有 `%LOCALAPPDATA%\Rose`，为后续品牌化留单点

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: 四个实体与三个横切工具，任何用户故事都依赖

**⚠️ CRITICAL**: 本阶段完成前不得开始任何用户故事

- [ ] T006 在 `utils\update\manifest.py` 实现清单解析与校验：强制 `DataManifest.schemaVersion` 只接受 `1`（`data-model.md` 的 `DataManifest.schemaVersion`），`DataManifest.clientBuild` 按 `^\d+\.\d+\.\d+\.\d+$` 校验，缺字段即抛 `ManifestError`
- [ ] T007 [P] 在 `utils\update\manifest.py` 实现 `DataManifest.index` 子对象校验：`DataManifest.index.size` 必须 `> 0` 且为 int，`DataManifest.index.sha256` 必须 `^[a-f0-9]{64}$`，`DataManifest.index.url` 必须 `https://` 前缀
- [ ] T008 [P] 在 `utils\update\manifest.py` 实现 `minAppVersion` 兼容判定（`DataManifest.minAppVersion` 为可选，缺失视为兼容），比较委托 T010 的 `version.py`
- [ ] T009 在 `utils\update\state.py` 实现 `LocalIndexState` 的读写：字段严格对应 `data-model.md` 的 `LocalIndexState.clientBuild` / `LocalIndexState.sha256` / `LocalIndexState.installedAt` / `LocalIndexState.sourceUrl` / `LocalIndexState.lastCheckAt` / `LocalIndexState.lastCheckResult` / `LocalIndexState.lastError`；文件路径 `<tools_dir>\data-manifest.local.json`，UTF-8 无 BOM
- [ ] T010 在 `utils\update\version.py` 实现语义化版本解析与比较 `parse_version`、`compare_versions`，仅接受 `^\d+\.\d+\.\d+$`（`DataManifest.minAppVersion` 与 `APP_VERSION` 共用）
- [ ] T011 [P] 在 `utils\update\state.py` 实现检查节流判定 `should_check(state, now, interval_h)`：`LocalIndexState.lastCheckResult ∈ {current, updated}` 且 `LocalIndexState.lastCheckAt` 距今 < interval 时返回 False
- [ ] T012 在 `utils\update\downloader.py` 实现原子替换 `atomic_replace(src_tmp: Path, dest: Path)`：同卷 `os.replace`，失败时删除临时文件并保留旧文件
- [ ] T013 [P] 在 `utils\update\downloader.py` 实现 `download_to(url, dest_tmp, timeout=60, progress=None)`，写 `.incoming\` 目录；网络异常抛 `DownloadError` 且不触碰目标文件
- [ ] T014 [P] 在 `utils\update\downloader.py` 实现 `verify_zip(path_tmp, expect_size, expect_sha256)`：解压到临时目录、按 `DataManifest.index.size` 与 `DataManifest.index.sha256` 校验解压后内容
- [ ] T015 在 `utils\branding\profile.py` 实现 `BrandProfile` 数据类与 `load_brand_profile()`：字段对应 `BrandProfile.name` / `BrandProfile.shortName` / `BrandProfile.dataDir` / `BrandProfile.repo` / `BrandProfile.channel` / `BrandProfile.iconPath`；文件缺失或字段缺失回落缺省
- [ ] T016 [P] 在 `utils\branding\profile.py` 增加 `BrandProfile.dataDir` 安全校验：拒绝绝对路径与 `..`，非法时回落缺省并记 warning
- [ ] T017 [P] 在 `utils\telemetry\events.py` 定义 `EventName`（`install` / `skin_applied` / `skin_failed` / `data_updated`，取自 `TelemetryEvent.name`）与 `FailureStage`（`injector_launch` / `overlay_build` / `wad_redirect` / `version_mismatch`，取自 `TelemetryEvent.failureStage`）
- [ ] T018 在 `utils\update\__main__.py` 提供 CLI：`--tools --data --manifest --client-build [-v]`，输出一行终态（`current|updated|stale|failed`），失败退出码 1；供 quickstart 场景 1–4 直接调用

**Checkpoint**: `python -m utils.update --help` 可用，三个包导入无误

---

## Phase 3: User Story 1 - 版本自动获取（Priority: P1）🎯 MVP

**Goal**: 软件自己判断索引是否过期，从自有通道取回新索引并原子替换，不依赖外部项目节奏

**Independent Test**: [quickstart.md](./quickstart.md) 场景 1–4 全绿（最新不重下 / 过期则替换 / 篡改 sha 拒绝 / 断网降级）

- [ ] T019 [US1] 在 `utils\update\downloader.py` 实现 `IndexUpdater.check_and_update(tools_dir, data_dir, manifest_url, client_build)` 主流程：取清单 → 校验 → 节流 → 下载 → 校验 → 原子替换 → 写 `LocalIndexState`
- [ ] T020 [US1] 在 `utils\update\downloader.py` 实现构建号比对：读本地 `LocalIndexState.clientBuild` 与实参 `client_build`，相同且磁盘 `sha256` 匹配 `LocalIndexState.sha256` 时直接返回 `current` 且不写盘
- [ ] T021 [US1] 在 `utils\update\downloader.py` 实现失败路径：任何异常收敛为 `failed`，写 `LocalIndexState.lastError`（≤ 200 字符），**不得**修改 `LocalIndexState.sha256` 与 `LocalIndexState.clientBuild`
- [ ] T022 [P] [US1] 在 `utils\update\buildinfo.py` 实现 `local_client_build()`：用 `ctypes.windll.version` 读 `LeagueClient.exe` 的 `dwFileVersionLS`；文件不存在返回空串
- [ ] T023 [US1] 改造 `utils\download\hashes_downloader.py`：`HashesDownloader.get_latest_commit_sha()`（原 42 行）与 `download_and_merge_hashes()`（原 164 行）标记 deprecated 并改调 `IndexUpdater`；`ensure_hashes_file()` 保留同名入口以兼容既有 import
- [ ] T024 [P] [US1] 在 `main\__init__.py` 启动序列中新增后台线程 `DataUpdateThread`（与 `Phase`/`WebSocket` 线程同构），仅在 `AUTO_UPDATE_DATA` 为真时运行，异常吞掉只记日志，不改变 `APP STATUS`
- [ ] T025 [P] [US1] 在 `main\__init__.py` 启动日志中打印一行 `[UPDATE] data index <clientBuild> <result>`（`result` 取 `LocalIndexState.lastCheckResult`），便于排障
- [ ] T026 [US1] 在 `cslol-bridge\setup\make-manifest.ps1` 实现发布端清单生成：入参 `-ZipPath -ClientBuild -AssetUrl -MinAppVersion`，输出 `data-manifest.json`，字段严格符合 `contracts\data-manifest.schema.json`，其中 `DataManifest.index.asset` 由 `-ZipPath` 的文件名派生（必须 ASCII、`.zip` 结尾），`DataManifest.index.generatedAt` 取 zip 文件的 `LastWriteTime` 并格式化为 ISO-8601 带时区，`DataManifest.index.size` / `DataManifest.index.sha256` 取自 zip 解压后的 `hashes.game.txt`
- [ ] T027 [P] [US1] 在 `cslol-bridge\setup\make-manifest.ps1` 增加 zip 打包分支：调用现成 `wad-extract.exe` 与 `hash_updater.py` 的分片合并能力产出 `hashes.game.txt`，再用 `Compress-Archive -CompressionLevel Optimal` 打包为 `hashes.game-<clientBuild>.zip`
- [ ] T028 [US1] 在 `Pengu Loader\plugins\ROSE-SettingsPanel\index.js` 增加「数据索引」只读状态行：显示 `LocalIndexState.lastCheckResult` 与 `LocalIndexState.installedAt`，失败时显示 `LocalIndexState.lastError`

**Checkpoint**: 场景 1–4 通过；断网时启动耗时不变，旧索引仍可注入换肤

---

## Phase 4: User Story 2 - 软件版本号与发布节奏自主可控（Priority: P1）

**Goal**: 版本号单一来源、三处一致、发布流程拒绝不递增

**Independent Test**: 连续两次发布，安装包属性 / 「关于」/ `version.json` 三处一致且单调递增（quickstart 场景 5）

- [ ] T029 [US2] 在 `utils\update\version.py` 增加 `current_app_version()` 读 `config.py:26 APP_VERSION`，全仓禁止第二处硬编码版本号（新增 `grep` 校验脚本在 T035）
- [ ] T030 [P] [US2] 在 `utils\update\buildinfo.py` 增加 `write_version_json(out_dir)`，产物 `_internal\version.json`：`{"app","clientBuild","builtAt"}`
- [ ] T031 [US2] 改造 `cslol-bridge\setup\build-inno.ps1`：从 `config.py` 解析 `APP_VERSION` 作为 `MyAppVersion` 传给 `ISCC /DMyAppVersion=`，删除 `rose-inno.iss` 里手写的 `#define MyAppVersion "1.5.10"`
- [ ] T032 [P] [US2] 在 `cslol-bridge\setup\rose-inno.iss` 保留 `#ifndef MyAppVersion` 兜底，并在 `[Files]` 增加 `_internal\version.json`（随构建生成，不手工维护）
- [ ] T033 [US2] 在 `D:\cslol\_pack\publish-release.ps1` 增加发布前单调性校验：取 Release 列表里最高版本与 `-Version` 比较，不递增则 `throw "版本号未递增"`，并增加 `-DryRun` 开关供 quickstart 场景 5 使用
- [ ] T034 [P] [US2] 在 `main\__init__.py:424 _update_registry_version()` 增加启动时校验：注册表 `DisplayVersion` 与 `APP_VERSION` 不一致则回写并在日志记 `[UPDATE] registry version synced <old> -> <new>`
- [ ] T035 [P] [US2] 在 `cslol-bridge\setup\build-inno.ps1` 增加构建前自检：递归扫描 `*.py`、`*.iss`、`*.spec`，若出现 `APP_VERSION` 之外的 `\d+\.\d+\.\d+` 字面量则 warning 列出文件行号
- [ ] T036 [US2] 在 `Pengu Loader\plugins\ROSE-SettingsPanel\index.js` 的「关于」区块显示 `BrandProfile.name` + 当前版本 + `LocalIndexState.clientBuild`，数据取自现有 bridge 状态接口

**Checkpoint**: 场景 5 通过；改版本只需动 `config.py` 一处

---

## Phase 5: User Story 3 - 关键路径埋点（Priority: P2）

**Goal**: 四类事件落本地 JSONL，可一键关闭，带脱敏

**Independent Test**: quickstart 场景 6（两行事件、detail 已脱敏、关开关后零写入）

- [ ] T037 [US3] 在 `utils\telemetry\client.py` 实现 `TelemetryClient.record(name, **fields)`：组装 `TelemetryEvent`（字段见 `data-model.md` 的 `TelemetryEvent.ts` / `TelemetryEvent.appVersion` / `TelemetryEvent.clientBuild` / `TelemetryEvent.os`），单行 JSON 追加写
- [ ] T038 [P] [US3] 在 `utils\telemetry\client.py` 实现落盘路径派生：`%LOCALAPPDATA%\<BrandProfile.dataDir>\telemetry\events-YYYYMMDD.jsonl`
- [ ] T039 [US3] 在 `utils\telemetry\client.py` 实现开关短路：`TELEMETRY_ENABLED` 为假时 `record()` 直接 return，不创建目录、不写文件
- [ ] T040 [P] [US3] 在 `utils\telemetry\privacy.py` 实现 `sanitize(text)`：替换 `C:\Users\<name>` → `C:\Users\*`、IPv4 → `*.*.*.*`、`DataCenter` 主机名；输出截断到 `TelemetryEvent.detail` 的 500 字符上限
- [ ] T041 [US3] 在 `utils\telemetry\client.py` 实现容量控制：单日文件超 500 KB 轮转为 `.1`，保留 30 天，超限删最旧；单条事件 > 4 KB 时截断 `detail`
- [ ] T042 [P] [US3] 在 `utils\telemetry\client.py` 实现 `flush()` 空实现 + docstring 说明「服务端接入点」，保证将来替换不改调用方
- [ ] T043 [US3] 在 `main\__init__.py` 首次启动（无 `LocalIndexState` 且无 telemetry 目录）时记录一条 `install` 事件（`TelemetryEvent.name = install`），用 `%LOCALAPPDATA%\<dataDir>\state\installed.flag` 保证只发一次
- [ ] T044 [US3] 在 `injection\core\injector.py` 的 `inject_skin()` 成功分支记录 `skin_applied`（填 `TelemetryEvent.champion` / `TelemetryEvent.skinId` / `TelemetryEvent.durationMs`）
- [ ] T045 [US3] 在 `injection\core\injector.py` 的失败分支记录 `skin_failed` 并判定 `TelemetryEvent.failureStage`：`RoseCslol.exe` 未起 → `injector_launch`；`mkoverlay` 非 0 → `overlay_build`；注入后未见改道 → `wad_redirect`；构建号不匹配 → `version_mismatch`
- [ ] T046 [P] [US3] 在 `utils\update\downloader.py` 更新成功/失败时记录 `data_updated` 事件，`detail` 带上 from/to 构建号
- [ ] T047 [P] [US3] 在 `Pengu Loader\plugins\ROSE-SettingsPanel\index.js` 增加「匿名使用统计」开关，写 `config.ini [General] telemetry`，并附一行说明「只发送换肤成功/失败与索引更新，不含账号与路径」

**Checkpoint**: 场景 6 通过；关开关后 telemetry 目录不再增长

---

## Phase 6: User Story 4 - 品牌与命名独立（Priority: P3）

**Goal**: 新代码零硬编码旧品牌名，名称/图标/目录/仓库全部走配置档

**Independent Test**: 在 `brand.json` 里改名后重启，新增界面元素显示新名；旧路径不受影响

- [ ] T048 [US4] 在 `utils\branding\profile.py` 实现 `brand_profile_path(data_dir)` 与首次运行自动写出缺省 `brand.json`（字段同 `BrandProfile` 六项）
- [ ] T049 [P] [US4] 在 `main\__init__.py` 窗口标题与托盘提示改用 `BrandProfile.name` / `BrandProfile.shortName`（替换现有硬编码 `Rose` 标题）
- [ ] T050 [P] [US4] 在 `main\__init__.py` 中 `_update_registry_version()` 的注册表键名改为从 `BrandProfile.shortName` 派生，避免新品牌继续写旧卸载项
- [ ] T051 [US4] 在 `cslol-bridge\setup\rose-inno.iss` 的 `AppName` / `AppId` / `OutputBaseFilename` 改为由 `build-inno.ps1` 从 `brand.json` 注入的 `#define`，脚本内不再出现品牌字面量
- [ ] T052 [P] [US4] 在 `utils\update\downloader.py` 的清单 URL 改为从 `BrandProfile.repo` + `BrandProfile.channel` 拼装，去掉硬编码仓库名
- [ ] T053 [P] [US4] 新增 `specs\001-game-data-updater\contracts\brand.schema.json` 描述 `brand.json` 结构，并在 `utils\branding\profile.py` 的 docstring 引用
- [ ] T054 [US4] 在 `cslol-bridge\README.md` 增加「品牌切换」小节：改 `brand.json` 三个字段（`name`/`shortName`/`dataDir`）后重装即生效，并明确「旧目录迁移不在本特性范围」

**Checkpoint**: 改 `brand.json` 后新界面与安装包显示新名；旧 `%LOCALAPPDATA%\Rose` 数据仍被读取

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: 一致性校验、文档、回归

- [ ] T055 [P] 运行 [quickstart.md](./quickstart.md) 全 7 个场景并记录结果，场景 7（`RoseCslol.exe --test 266 266033`）必须 `overlay ok`
- [ ] T056 [P] 扫描 `utils\download\hashes_downloader.py` 与 `utils\download\__init__.py`，`Select-String -Pattern 'CommunityDragon'` 应为 0 命中（确认上游依赖已退役）
- [ ] T057 [P] 全仓扫描 `hashes.game.txt` 的写入点，确认只剩 `utils\update\downloader.py` 一处可写（其他位置只读）
- [ ] T058 用 `D:\cslol\_build\venv312` 重打包（`PyInstaller --noconfirm --clean Rose.spec`），确认 `_internal\version.json` 随包生成，`Rose.exe` 启动无 `Fatal error detected`
- [ ] T059 用 `build-inno.ps1` 出安装包，静默安装到临时目录，确认 `version.json` 存在、`data-manifest.local.json` 未被安装器覆盖
- [ ] T060 [P] 更新 `cslol-bridge\README.md` 的功能矩阵（新增「数据自更新 / 埋点 / 品牌配置」三行）与 `Pengu Loader\plugins\ROSE-SettingsPanel` 的文案键补齐 20 个 locale

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**：无依赖，可立即开始
- **Foundational (Phase 2)**：依赖 Setup 完成，**阻塞全部用户故事**
- **US1 (Phase 3)**：依赖 Foundational；是 MVP
- **US2 (Phase 4)**：依赖 Foundational + T010（`version.py`）；与 US1 的 T030 共享 `buildinfo.py`，建议在 US1 后做
- **US3 (Phase 5)**：依赖 Foundational；与 US1/US2 无强依赖，可并行
- **US4 (Phase 6)**：依赖 Foundational + T015/T016；与 US1–US3 可并行
- **Polish (Phase 7)**：依赖所需用户故事完成

### User Story Dependencies

- **US1 (P1)**：无跨故事依赖，独立可测（场景 1–4）
- **US2 (P1)**：技术依赖 US1 的 `version.py`/`buildinfo.py`，但验收独立（场景 5）
- **US3 (P2)**：完全独立（场景 6），仅消费 `BrandProfile.dataDir` 决定落盘位置
- **US4 (P3)**：独立（品牌改名验证），不改 US1/US3 的判定逻辑

### Within Each User Story

模型 → 服务 → 接线 → 界面文案。US1 内部顺序：`manifest` 校验 → `IndexUpdater` 主流程 → `main` 后台线程 → 发布端脚本。

### Parallel Opportunities

- Phase 1：T002、T003、T005 可并行
- Phase 2：T007/T008（manifest 校验不同分支）、T011（节流）、T013/T014（下载与校验）、T016（安全校验）、T017（枚举）可并行；T006→T007/T008、T012→T013/T014 有先后
- Phase 3：T022/T024/T025/T027/T028 明显可并行
- Phase 5：T038/T040/T042/T046/T047 可并行
- Phase 6：T049/T050/T052/T053 可并行
- Phase 7：T055/T056/T057/T060 可并行

---

## Parallel Example: User Story 1

```powershell
# 三条互不冲突的并行线
Task: "T022 [US1] utils\update\buildinfo.py 读 LeagueClient.exe 构建号"
Task: "T024 [US1] main\__init__.py 新增 DataUpdateThread 后台线程"
Task: "T027 [US1] cslol-bridge\setup\make-manifest.ps1 zip 打包分支"
```

---

## Implementation Strategy

### MVP First（仅 US1）

1. 完成 Phase 1 + Phase 2（阻塞项）
2. 完成 Phase 3（US1）
3. **STOP 并验证**：跑 quickstart 场景 1–4
4. 此时软件已能「自己更新索引」，可先发布一版给用户兜底

### Incremental Delivery

1. Setup + Foundational → 骨架就绪
2. US1 → 验证 → 发布（MVP：不再依赖别人的 hashes）
3. US2 → 验证 → 发布（版本号可自主管理）
4. US3 → 验证 → 发布（能看到真实失败分布）
5. US4 → 验证 → 发布（可换品牌）
6. Polish 全量回归 + 重打包 + 出安装包

### 关键风险位

- **T014 解码校验**：必须先解压再算 sha256，否则「zip 换了内容没换」会假通过；这一步错误会导致换肤全挂
- **T023 退役上游**：`hashes_downloader.py` 仍有 `__init__.py` 导出引用，改签名时同步 `utils\download\__init__.py`
- **T031 版本注入**：`rose-inno.iss` 里 `#define` 与 `ISCC /D` 同名会覆盖，务必只留 `/D` 一条路径
- **T059 安装器行为**：安装器不得覆盖 `data-manifest.local.json`（属用户态，装完应保留）

---

## Notes

- `[P]` = 不同文件、无未完成依赖
- 每个用户故事可独立完成并独立验收，不必等前一个故事全绿
- 每个 Checkpoint 后建议提交一次（`git commit`），便于回滚
- 禁止把 `hashes.game.txt` 写死进安装包（233 MB × 硬链接已由既有 `mklink /H` 处理）
