# Implementation Plan: 皮肤来源换成远程仓库（007）

**Branch**: `cslol-bridge` | **Date**: 2026-12-09 | **Spec**: [spec.md](./spec.md)
**Input**: `/speckit-plan` after 007 spec（用户 m17074 / m17094）

## Summary

把"皮肤 = 本地资产库"改成"皮肤 = 远程目录 + 按需下载"。新增一个 `skinlib` 包负责目录（仓库 `index.json` 快照）、下载（单包 `.fantome`）与缓存（沿用注入器已经在读的布局），UI 改为从目录取数据；同时移除本地库的自动扫描、统计与 `classic` 镜像。

关键约束来自实测：新源的包**不含 `.skl/.skn`、不含地图**，构建 1.5–4 s（旧库同英雄 12–13 s）；注入器已支持 `skins\<champ>\<skin>\<skin>.fantome` 与 bundle 深层两种路径，所以**缓存布局不需要改，也不需要改 C#**。

## Technical Context

**Language/Version**: Python 3.12（PyInstaller 6.3.0 打包）、C# 5（csc .NET 4.x，仅当需要时）
**Primary Dependencies**: `requests`（已有）、`zipfile`/`hashlib`（标准库）；不新增第三方包
**Storage**: `%LOCALAPPDATA%\Rose\skins`（包缓存，沿用）、`%LOCALAPPDATA%\Rose\cache\catalog`（目录快照）
**Testing**: `tests\bugs\*.ps1` 探针套件（现 20 个）+ Python 单测
**Target Platform**: Windows 10/11 x64
**Project Type**: 桌面应用（Tauri 无关；本仓为 Python 外壳 + C# 注入器）
**Performance Goals**: 首启到皮肤页 ≤3 s；已缓存点击到可注入 ≤1.5 s；未缓存（~0.5 MB）≤10 s
**Constraints**: 不得批量同步 11.5 GB；缓存与"用过的皮肤"成正比；断网可用已缓存包
**Scale/Scope**: 173 英雄 / 9,831 皮肤目录；单机会用到 10–100 个包

## Constitution Check

本仓 `.specify\memory\constitution.md` 未填具体条文，沿用前三轮已执行的三条硬约束：

| 约束 | 本计划如何满足 |
| --- | --- |
| 改动可回滚 | 源地址集中在 `skinlib/source.py`；删除的扫描路径以"门闩常量 + 保留函数体注释"方式下线，一个常量即可回退 |
| 运行时验证优先于断言 | 每个阶段配探针：目录快照、下载状态机、缓存预算、注入链路端到端 |
| 不写死路径 | 包缓存用 `get_user_data_dir()`；源用配置常量；测试用 `ROSE_CONFIG`/环境变量注入，不碰活配置 |

**Gate: PASS**

## Project Structure

### Documentation (this feature)

```
specs/007-remote-skin-library/
├── spec.md            # 已完成
├── plan.md            # 本文件
├── research.md        # R1–R10
├── data-model.md      # CatalogSnapshot / CatalogEntry / PackageRecord / DownloadJob
├── contracts/
│   ├── catalog.md     # index.json 结构与快照规则
│   ├── download.md    # URL 模板、状态机、失败类别、并发合并
│   └── cache.md       # 路径布局、来源标记、字节预算
├── quickstart.md      # 手工验证序列
└── checklists/requirements.md
```

### Source Code (repository root)

```
skinlib/                     # 新增包
├── __init__.py
├── source.py                # 源配置：repo / branch / 路径模板 / 集合定义（唯一改动点）
├── catalog.py               # index.json 拉取、解析、快照缓存、patch 比对
├── client.py                # HTTP：超时、重试、UA、代理沿用系统
├── downloader.py            # DownloadJob 状态机、并发合并、sha256 校验
└── cache.py                 # 路径布局、来源标记、LRU 字节预算

ui/handlers/skin_display_handler.py   # 列表数据源改为 catalog；加"下载"状态
ui/chroma/panel.py                    # chroma/form 来自 catalog 的 chromas/forms
ui/chroma/selection_handler.py        # 选中未下载项 → 触发下载
state/core/app_status.py              # 去掉"本地库 N 个皮肤"的统计口径
utils/core/paths.py                   # get_skins_dir 保留为缓存根，注释改为"缓存"；classic 入口标弃用
utils/download/skin_sync.py           # scan() 下线（保留函数体注释），sync 仅用于导入
utils/download/skin_downloader.py     # 指向 darkseal-org 的实现下线
utils/download/smart_skin_downloader.py  # 同上
utils/download/repo_downloader.py     # manifest 增量同步保留，仅用于"导入目录"

tests/bugs/probe-catalog.ps1          # 新增：目录快照与解析
tests/bugs/probe-download.ps1         # 新增：单包下载/校验/失败类别/并发合并
tests/bugs/probe-cache-budget.ps1     # 新增：字节预算与来源标记
run-all.ps1                           # 20 → 23
```

**Structure Decision**: 新逻辑全部落在 `skinlib/`，UI 只改数据来源不重写；注入器（C#）不动——它已经会读 `skins\<champ>\<skin>\<skin>.fantome` 与深层 bundle 路径，下载落盘到同一路径即可复用现有构建链路。

## Phase 0: Research（见 research.md）

结论摘要：

- R1 仓库结构与索引字段（实测 `index.json` 352,305 B、`champions.<Name>.{skins,chromas,forms}`、`MonkeyKing`/`Nunu` 命名）
- R2 包内容（仅 `META/*.json` + `WAD/<Champ>.wad.client`，无模型/无地图）
- R3 注入器路径解析（浅/深两种布局；1,966 浅 / 7,189 深的历史统计）
- R4 现有下载器指向 `darkseal-org/lol-skins`，需换源或下线
- R5 本地库消费方清单（5 个文件）
- R6 名字来源取舍（catalog 显示名 vs LCU 内建名）
- R7 版本错配策略（提示不阻塞）
- R8 并发合并
- R9 磁盘预算
- R10 待验证项

## Phase 1: Design

- `contracts/catalog.md`：`index.json` 字段表、快照文件名 `catalog-<collection>.json`、ETag/`patch` 过期判定。
- `contracts/download.md`：URL 模板 `https://raw.githubusercontent.com/{repo}/{branch}/{dir}/{Champion}/{Name}.fantome`、percent-encode 规则、状态机、五类失败。
- `contracts/cache.md`：`skins\<champ>\<skin>\<skin>.fantome`、旁边 `<skin>.source.json`（url/sha256/bytes/fetchedAt/kind）、LRU 预算默认 1,500 MB。
- `data-model.md`：四个实体与状态转移。

## Phase 2: Tasks 概览（详细任务在 `/speckit-tasks`）

| 阶段 | 目标 | 完成判据 |
| --- | --- | --- |
| P1 目录 | `skinlib/source.py` + `catalog.py`，能拉到并解析 `index.json`，写快照 | 断网时用快照；两次启动只拉一次 |
| P2 下载 | `downloader.py` 单包下载、校验、并发合并、失败分类 | 三个包实测成功；断网/404/磁盘不足各有明确状态 |
| P3 UI 接线 | 列表来自 catalog，未下载显示下载入口，进度可见 | 冷机（无 `skins` 目录）能浏览并完成一次下载→注入 |
| P4 删本地扫描 | `skin_sync.scan()`、`classic` 镜像、`app_status` 统计下线 | 放 1,000 个假包启动，日志 0 扫描、耗时不变 |
| P5 验证与发布 | 三个新探针 + 全量套件 + 打包 | `probes: 23 passed, 0 failed` |

## Complexity Tracking

| 决定 | 为什么需要 | 更简单的替代为何不够 |
| --- | --- | --- |
| 独立 `skinlib` 包 | 目录/下载/缓存三件事互相独立，且都要能被探针单独调用 | 塞进 `utils/download/` 会让"源"与"缓存"接口继续和其它下载器纠缠 |
| 目录快照落盘 | 断网要能浏览；`index.json` 352 KB 每次启动都拉会慢且费流量 | 每次直连会让首启在弱网下超 3 s |
| 下载落到注入器现有布局 | C# 侧零改动，风险最低 | 新布局要同时改 `ResolveFantome` 与 `live` 镜像，收益为零 |
| 保留"显式导入" | 用户自制包是真实需求；导入是显式动作，不构成"扫描" | 完全禁止会让自制包无处可用 |
| 旧下载器下线而非改造 | 它们指向 `darkseal-org/lol-skins`，与本 spec 的源、布局、命名都不同 | 同时维护两套源会让"为什么这个包快那个慢"重新变成谜 |
