# Implementation Plan: 游戏数据自更新与独立品牌化

**Branch**: `cslol-bridge` | **Date**: 2026-12-01 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/001-game-data-updater/spec.md`

## Summary

把「资源索引从哪来」从外部项目（社区 hashes 仓库）收回自己手里：新增一个自更新子系统，用**自有 GitHub Release 通道**分发「数据清单 + 资源索引」，以游戏客户端构建号为版本锚点判定是否需要更新，原子替换本地索引；同时把软件版本号收成单一来源并由发布脚本强制单调递增；埋点先落本地 JSONL（不做服务端），由后续转发器消费；品牌名走配置档（`brand.json`），代码里不再硬编码旧名。

技术落点很小：现有 `utils/download/hashes_downloader.py` 的「查上游 commit SHA → 下 9 个分片 → 合并」整条链路被替换为「查自有 `data-manifest.json` → 下单个索引资产 → 校验 → 原子替换」，注入侧（`RoseCslol.exe` + `mod-tools mkoverlay/runoverlay`）完全不动。

## Technical Context

**Language/Version**: Python 3.12.12（PyInstaller 6.3.0 onedir 打包，与现役 `Rose.exe` 一致）；客户端插件 JavaScript（Pengu Loader 插件，ES2020）；安装器 Inno Setup 7 脚本（Pascal Script）

**Primary Dependencies**: `requests` 2.31.0（已有）、`hashlib`/`json`/`os`/`pathlib`（标准库）、`psutil` 5.9.8（已有，用于进程与构建号读取）；构建链固定 `D:\cslol\_build\venv312`

**Storage**: 文件系统。游戏数据落在 `<安装目录>\_internal\injection\tools\`（`hashes.game.txt`、`champions.json`、新增 `data-manifest.local.json`）；用户态落在 `%LOCALAPPDATA%\Rose\`（`config.ini`、`historic.json`、`state\`、新增 `telemetry\`、`brand.json`）

**Testing**: `pytest`（仓库已有 `test/` 与 `injection/tests/`），自更新子系统新增 `utils/update/tests/`；安装包与硬链接用 PowerShell 冒烟脚本

**Target Platform**: Windows 10/11 x64（国服 LoL 客户端 + WeGame 提权链）

**Project Type**: desktop-app（Python 主体 + JS 客户端插件 + Inno Setup 安装器）

**Performance Goals**: 启动期更新检查 ≤ 3 s 超时内完成且不阻塞主流程；索引下载 ≤ 60 s（233 MB 量级，支持断点续传不需要）；上报写入 ≤ 5 ms/事件

**Constraints**: 更新检查失败必须静默降级；索引替换期间不得让 Rose 读到半截文件（必须原子替换）；不得在 `Program Files` 下写用户态文件（写 `%LOCALAPPDATA%`）；埋点默认开启但可一键关闭；安装包与索引资产名必须 ASCII（GitHub 会剥中文名）

**Scale/Scope**: 单机单用户；索引资产约 233 MB；4 类上报事件；1 个更新通道；品牌配置 1 份

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

`.specify/memory/constitution.md` 目前是**未填写的模板**（`[PRINCIPLE_1_NAME]` 等占位符原样保留），因此不构成可执行 gate。本 plan 改用 spec 的硬约束与仓库既成事实作为等效 gate：

| Gate | 来源 | 状态 |
|---|---|---|
| G1 单一版本号来源 | spec FR-005/006 | PASS — `config.py:26 APP_VERSION = "1.5.10"` 已是唯一真源，本特性只增加「构建时注入安装器 + 发布前校验」 |
| G2 不阻塞主流程 | spec FR-004、SC-006 | PASS — 更新检查放到后台线程，与既有 `Phase/Pengu Skin Monitor/WebSocket/LCU Monitor` 线程同构 |
| G3 失败可降级 | spec FR-003、US1-AC3 | PASS — 校验失败保留旧索引，注入链路读取「当前存在的文件」，不感知更新 |
| G4 不引入服务端 | 用户决策（m05369） | PASS — 上报只落本地 JSONL，post-hoc 转发 |
| G5 不改注入链路 | spec Assumptions | PASS — `injection/overlay/cslol_manager.py`、`RoseCslolInjector.cs`、`mod-tools` 零改动 |
| G6 品牌名不硬编码 | spec FR-011 | 需落地 — 现有 `ROSE-*` 插件名、`%LOCALAPPDATA%\Rose` 路径、ARP 名称仍是旧品牌；本特性引入 `brand.json` 但**不重命名既有目录**（迁移留到独立特性，见 Complexity Tracking） |

无 gate 违规需豁免。

## Project Structure

### Documentation (this feature)

```text
specs/001-game-data-updater/
├── plan.md              # 本文件
├── research.md          # Phase 0：8 条决策与取舍
├── data-model.md        # Phase 1：清单/本地状态/事件/品牌档
├── quickstart.md        # Phase 1：可运行验证场景
├── contracts/
│   ├── data-manifest.schema.json   # 发布端数据清单
│   └── telemetry-event.schema.json # 上报事件
└── tasks.md             # Phase 2（由 /speckit-tasks 生成，本命令不产出）
```

### Source Code (repository root)

```text
D:\cslol\_repo\Rose\
├── config.py                          # APP_VERSION 真源（改：增加版本/通道/品牌读取）
├── utils\download\
│   ├── hashes_downloader.py           # 改：上游 CommunityDragon 链路退役，转为自有通道适配层
│   ├── hash_updater.py                # 保留（分片合并工具，发布端生成索引时复用）
│   └── __init__.py                    # 改：导出调整
├── utils\update\                      # 新增：自更新子系统
│   ├── __init__.py
│   ├── manifest.py                    # 数据清单解析 + 兼容性判定（构建号匹配）
│   ├── downloader.py                  # 资产下载 + SHA256/长度校验 + 原子替换
│   ├── state.py                       # data-manifest.local.json 读写（当前索引版本）
│   ├── version.py                     # 版本号解析/比较/单调性校验
│   └── tests\                         # pytest
├── utils\telemetry\                   # 新增：埋点
│   ├── __init__.py
│   ├── client.py                      # 事件构造 + 本地 JSONL 落盘 + 上限轮转
│   ├── events.py                      # 四类事件常量与字段约束
│   └── tests\
├── utils\branding\                    # 新增：品牌配置
│   ├── __init__.py
│   └── profile.py                     # brand.json 加载 + 缺省合并 + 路径派生
├── main\__init__.py                   # 改：后台线程里启动一次「更新检查」（不阻塞 READY）
├── cslol-bridge\setup\
│   ├── rose-inno.iss                  # 改：版本号改由 /DMyAppVersion 单一注入
│   ├── build-inno.ps1                 # 改：构建前校验版本单调递增
│   └── make-manifest.ps1              # 新增：发布端生成 data-manifest.json
└── Pengu Loader\plugins\ROSE-SettingsPanel\index.js  # 改：新增「更新」与「数据上报」两个开关区块
```

**Structure Decision**: 沿用仓库既有 `utils/<域>/` 分层（`utils\download\`、`utils\core\`、`utils\system\` 已是这个形状），不引入新的顶层包。自更新、埋点、品牌各自独立成 `utils\update\`、`utils\telemetry\`、`utils\branding\`，三者互不 import，只在 `main\__init__.py` 编排层汇合 —— 这样埋点可以在更新失败时独立上报，品牌切换也不影响更新逻辑。

## Phase 0 输出摘要

`research.md` 固定 8 条决策，要点：

1. **通道**：自有 GitHub Release 资产（`data-manifest.json` + `hashes.game.txt`），不用 GitHub API commits（原 `HashesDownloader.get_latest_commit_sha()` 退役）。
2. **版本锚点**：客户端 `LeagueClient.exe` 的 `GetFileVersionInfo` 构建号；不再用 commit SHA。
3. **索引产物**：单一整文件 233 MB（`Compression=lzma2` 不适用二进制 txt，改为 zip 打包可省 60%+）。
4. **原子替换**：同目录临时文件 + `os.replace`，`fsync` 前不删旧文件。
5. **版本真源**：`config.py:26 APP_VERSION` → 构建脚本注入 `ISCC /DMyAppVersion` → 产物 `version.json` 三处由脚本派生，禁止手改。
6. **埋点**：本地 JSONL + 500 KB/日上限 + 30 日轮转；默认开，`config.ini [General] telemetry=0` 关闭。
7. **品牌**：`brand.json`（`name`/`icon`/`dataDir`/`repo`），缺省值编译进 `utils\branding\profile.py`；本特性只让**新代码**读它，旧路径保留。
8. **开关呈现**：复用 `ROSE-SettingsPanel` 既有设置项渲染，不新建面板。

## Phase 1 输出摘要

- `data-model.md`：4 个实体（DataManifest、LocalIndexState、TelemetryEvent、BrandProfile），含字段、约束、状态转换（`absent → checking → verified → current / stale / failed`）。
- `contracts/data-manifest.schema.json`：发布端清单（`schemaVersion`、`clientBuild`、`index`{`asset`,`size`,`sha256`,`generatedAt`}、`minAppVersion`）。
- `contracts/telemetry-event.schema.json`：`name` ∈ {`install`,`skin_applied`,`skin_failed`,`data_updated`}，`failureStage` ∈ {`injector_launch`,`overlay_build`,`wad_redirect`,`version_mismatch`}。
- `quickstart.md`：6 个可执行验证场景（含「伪造过期清单」「篡改 sha256」「断网」「关上报」）。

## 里程碑与验收顺序

| 阶段 | 交付 | 验收 |
|---|---|---|
| M1 自更新（US1） | `utils\update\*` + `make-manifest.ps1` + `hashes_downloader` 退役 | quickstart 场景 1–3 通过 |
| M2 版本单一来源（US2） | `version.py` + 构建脚本单调性校验 + 更新提示 | 连续两次发布版本号一致率 100% |
| M3 埋点（US3） | `utils\telemetry\*` + 设置面板开关 | 4 类事件落盘、关开关后零写入 |
| M4 品牌配置（US4） | `utils\branding\*` + 新代码读配置 | 新代码零硬编码旧名（旧路径迁移不在本特性内） |

## Complexity Tracking

| 项 | 为什么需要 | 更简单的做法为何不够 |
|---|---|---|
| 独立 `utils\update\` 包而非改 `hashes_downloader.py` 一处 | 更新逻辑要同时服务「索引」与「未来其他数据资产」，且要能被 pytest 单测覆盖；塞进 downloader 会让 233 MB 下载逻辑与版本判定耦合 | 直接在 downloader 里改，M1 能过，但 M2 版本判定与 M4 品牌通道无处安放，第三次改又要重写 |
| 品牌只做「配置档」不重命名既有目录 | 重命名 `%LOCALAPPDATA%\Rose`、`_internal\rose-cslol`、`ROSE-*` 插件目录会破坏现役安装与用户数据，风险远大于收益 | 一次性全量重命名需要迁移器 + 双目录共存 + 回滚，属于独立特性（US4 的 AC2 明确要求迁移成功，需单独出 spec） |
| 埋点先落本地文件 | 用户明确「先不做服务端」 | 直接接公有端点会引入可用性依赖与隐私面，且无网络时需额外降级路径 |
| 索引资产单独 zip 而非裸 txt | 233 MB 裸文本经 GitHub Release 分发，下载耗时与流量成本高 | 裸 txt 直下实现最简，但每次更新约 233 MB，zip 后可降到 ~40 MB |
