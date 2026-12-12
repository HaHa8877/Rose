# Implementation Plan: 官方 Rose 1.6.3 的数据自更新能力

**Branch**: `009-data-self-update` | **Date**: 2026-12-12 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/009-data-self-update/spec.md`

## Summary

给作者官方 Rose 1.6.3 加一层外挂的数据维护工具：读出客户端补丁号与内置数据的生成依据，判断哪些数据已过期，按需重建皮肤的 21 语言 id→名字表、路径哈希与槽位池，每次写入前备份、可一键回滚，全程不碰可执行文件。

技术路线的核心判断来自实测：1.6.3 换肤时从**游戏本地 wad** 取皮肤资源，不下载皮肤内容；它真正会过期的只有四类静态数据（语言皮肤表、九分片哈希、槽位池、TOC 索引），其中只有前两类需要从外部数据源拉、第三类需要用上游自带的生成器重算、第四类会自动失效。因此本工具是纯数据层，不涉及任何注入或进程操作。

## Technical Context

**Language/Version**: Python 3.12（`D:\cslol\_build\venv312`，与 008 同一环境）

**Primary Dependencies**: 标准库 `urllib`（沿用 008 的决定，不用 `requests`，让系统代理自动生效）、`xxhash` 4.0.1（路径哈希与摘要）、`numpy` 2.5.5（上游 `xxh3_align.py` 硬依赖）、`zstandard`（槽位池自检时解压 wad 条目）

**Storage**: 文件。写入面只有 `%LOCALAPPDATA%\Rose\{resources,wadalign,state}` 与唯一的安装目录例外 `_internal\injection\wadalign\host_slots.json`；备份与报告落在 `%LOCALAPPDATA%\Rose\data-backup\<批次>\` 与 `logs\`

**Testing**: 项目既有探针体系（`tests/bugs/probe-*.ps1` + `run-all.ps1`），新增 4 个探针；不引入 pytest（008 已确认这套 PowerShell 探针能验产物）

**Target Platform**: Windows 10/11；WeGame 国服与 Riot 国际服客户端（补丁号取实际安装路径，不用全局默认）

**Project Type**: CLI（外挂维护工具，不修改被测程序）

**Performance Goals**: 自检 < 5 s；21 语言皮肤表全部重建 < 60 s、单语言 < 5 s；哈希增量检查 < 3 s（304 命中时）；槽位池重建 < 3 min（含 223 MB 哈希下载一次）

**Constraints**: 不写游戏目录；不修改 `Rose.exe` 与 `_internal` 下任何可执行文件；游戏运行时拒绝所有写入；每次写入前必须落盘备份；回滚后逐字节一致；单一数据源失败不得阻断其它项

**Scale/Scope**: 21 种语言 × ~3,000 条皮肤映射；9 个哈希分片共 223.6 MB（本地合并后约 2.34 M 行）；槽位池 3,185 条路径

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| 原则 | 本规格如何满足 | 结论 |
|---|---|---|
| **I. Observable Failure**（不可静默失败） | FR-016 要求逐项输出"项名/动作/结果/依据"，FR-017 要求输出改了什么文件多少字节，SC-005 要求任一过期项都可见 | PASS |
| **II. Verify Artifacts, Not Intentions**（验产物不验意图） | FR-014 槽位池重建后必须用游戏当前 wad 自检，失败即丢弃；FR-004 回滚后逐字节校验；SC-006 用摘要证明未改可执行文件 | PASS |
| **III. Versioned State**（状态带版本） | FR-007 用内容哈希或数据源版本判断新鲜度，不看 mtime；FR-003 备份带时间戳与批次号 | PASS |
| **IV. Bounded, Explicit Dependencies**（依赖有界且显式） | FR-001 默认只写 Rose 数据目录；FR-002 把写 `_internal` 定为唯一例外并要求显式开关 + 备份 + 缺权限时明确失败；数据源只有 CommunityDragon 一站 | PASS |
| **IV-a. WAD 补丁例外** | **不适用**：本工具不写游戏目录、不写任何 wad | N/A |
| **V. Reversible by Default**（默认可逆） | FR-003 写前备份、FR-004 可回滚、Edge Case 要求识别"上次没写完"并提示回滚 | PASS |

**Gate result**: 无违规，不需要 Complexity Tracking。

## Project Structure

### Documentation (this feature)

```text
specs/009-data-self-update/
├── plan.md              # 本文件
├── research.md          # Phase 0：数据源矩阵与实测事实
├── data-model.md        # Phase 1：实体与状态机
├── quickstart.md        # Phase 1：可跑的验收步骤
├── contracts/
│   └── cli.md           # Phase 1：命令、退出码、日志契约
├── checklists/
│   └── requirements.md  # 规格质量检查
└── tasks.md             # Phase 2（/speckit-tasks 产出）
```

### Source Code (repository root)

```text
tools/rose_data/
├── __init__.py
├── __main__.py       # python -m tools.rose_data
├── cli.py            # 五个子命令 + 退出码
├── paths.py          # Rose 安装/数据/config 定位，locale 映射
├── logs.py           # 可 grep 的契约行与 --json 开关
├── patch.py          # 补丁号三态：客户端 vs 内置依据
├── sources.py        # 数据源探测（HEAD + ETag，304 视为 current）
├── skins.py          # 21 语言皮肤表重建与差集
├── slots.py          # 槽位池重建（调上游生成器）+ 自检
├── backup.py         # 基线、批次备份、回滚
├── state.py          # 游戏运行探测、磁盘、上次运行残局
└── report.py         # JSON + Markdown 同源报告

tests/bugs/
├── probe-data-status.ps1     # 只读：补丁号/数据新鲜度/不写入
├── probe-data-skins.ps1      # 皮肤表重建：条目、语言隔离、不删客户端仍有的
├── probe-data-slots.ps1      # 槽位池：备份、自检、失败回退
└── probe-data-rollback.ps1   # 回滚：逐字节一致、残局识别
```

**Structure Decision**: 放在 `tools/rose_data/`，与 008 的 `tools/rose_update/` 并列。理由：`injection/` 是 vendored 地盘（跟版时会被覆盖），工具必须活在它之外；两个工具面向不同对象（008 管我们自己构建的代码跟版，009 管作者官方安装的数据新鲜度），不合并。

## Complexity Tracking

> 无宪法违规，本节留空。

| Violation | Why Needed | Simpler Alternative Rejected Because |
|-----------|------------|-------------------------------------|
| — | — | — |
