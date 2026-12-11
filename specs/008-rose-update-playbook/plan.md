# Implementation Plan: Rose 更新手册（008）

**Branch**: `008-rose-update-playbook` | **Date**: 2026-12-12 | **Spec**: [spec.md](./spec.md)

**Input**: 规格 008 —— 让"补丁日"和"跟版日"变成 20 分钟 / 1 小时内的确定性流程。

## Summary

三件事，全部走命令行、全部可被探针断言：

1. **`rose-update status`** —— 只读。报当前补丁、每一项数据的归属补丁、脏状态（游戏里是否还留着上一局的补丁）、磁盘余量。
2. **`rose-update check`** —— 只读自检。用一个真实皮肤包构建一次补丁计划，报 wad 数/槽位数/字节数/耗时，并证明游戏文件未被修改（前后大小 + mtime）。
3. **`rose-update refresh`** —— 逐项刷新：槽位池（可选重建）、槽位索引缓存、放置计划、皮肤名缓存键。每项独立成败。

跟版另有一条：**`rose-update vendor-diff`** 报"上游从 X 到 Y 改了什么、触及哪些 vendored 路径、哪些依赖被删"，以及 **`rose-update version-check`** 校验三处版本号一致。

## Technical Context

- **语言/运行时**：Python 3.13（安装包内 python313），依赖只用 stdlib + `xxhash` + `zstandard` + `numpy`（后三个安装包已带）。
- **被测对象**：作者官方 1.6.3（`D:\cslol\Rose\Rose.exe` 7,883,384 B），`injection/wadalign/` 为其注入内核。
- **数据目录**：`%LOCALAPPDATA%\Rose`（`config.ini` 的 `installed_version=1.6.3`、`wadalign\{index,plans,originals.pack}`、`cache\names`、`skins`、`logs`）。
- **游戏**：`D:\wegameapps\英雄联盟\Game`，客户端补丁 `16.24.847.876 → 16.24`；`DATA\FINAL` 下语言 wad 同时存在 `en_US` 与 `zh_CN`。
- **关键常量**（已实测）：WAD `HEADER_SIZE=272`、`ENTRY_SIZE=32`、条目数在 offset 268、`path_hash=xxh64(lower(path))`。
- **槽位池**：`host_slots.json` 240,466 B / **3,185 条纯路径**，`about` 自述"Each is checked against the game's table before use"，`generated: 2026-12-09`。⇒ 过期只损失容量，不会写坏文件。
- **重建生成器**：上游 `scripts/build_host_slots.py`（100 行），需要 CommunityDragon 的 `hashes.game.txt` + `--game`。
- **探针栅栏**：`tests/bugs/run-all.ps1` 是"绿"的唯一定义。

## Constitution Check

| 原则 | 结论 |
|---|---|
| I 可观测失败 | 合规：每个刷新项都要报"旧值→新值/失败原因/重试命令"，禁止 `except: pass`。 |
| II 验证产物 | 合规：自检必须回读产物（`Patch.wads/slots/size`）并比对游戏 wad 的 size+mtime，不看退出码。 |
| III 版本化状态 | **需要设计**：槽位索引缓存文件名已含 TOC 短哈希（合规）；报告与脏状态记录必须带 `schema`；名字缓存已按补丁分文件。 |
| IV 有界依赖 | **冲突，必须修订宪法**：现行条文写"Writes into the game directory are NOT permitted"，而 wadalign 的设计就是写游戏 wad（靠"大小/校验与原件一致 + 原字节留底 + 启动还原"通过游戏自检）。 |
| V 可撤销 | 合规（`originals.pack` + `applied.json` + 启动还原），但要把"未还原就重启"列为必须检测的脏状态。 |

**Gate**：Principle IV 的修订必须在任何"写游戏文件"的实现之前完成（Phase 0）。在那之前，本计划只交付只读的 `status` / `check` / `vendor-diff` / `version-check`。

## 设计决策

- **D1 — 只做 CLI，不做界面。** 三条命令 + 一份报告。理由：这条流程的使用者只有我；Tk 在托盘线程里会冻（006/007 已踩过）。
- **D2 — 刷新用条件请求，不用 GitHub API。** 沿用 `hash_updater.py` 的做法：`HEAD` + `ETag`/`Last-Modified`。理由：无 token 时 API 只有 60 次/小时，而 `raw.githubusercontent.com` 不计配额；本机已出现过"代理未开 → 域名解析成 0.0.0.0"，必须报"网络不可达"而不是"无更新"。
- **D3 — 槽位池重建外包给上游脚本。** 不自写生成器：`scripts/build_host_slots.py` 依赖 `GLOBAL_BORROW_SLOTS` 与 BIN 字符串扫描的既有实现，重写只会分叉。哈希表下载到**临时目录**，成功后即删（不随包、不进 git）。
- **D4 — 版本校验读产物，不读源码常量。** 三处目标：安装器写入的 `installed_version`（`%LOCALAPPDATA%\Rose\config.ini`）、我们打的安装包名/`VersionInfoVersion`、`cslol-bridge/docs/使用与更新手册.md` 的标题行。**`Rose.exe` 不作为来源**——实测其 `ProductVersion`/`FileVersion` 全空（PyInstaller 未写版本资源），`version-check` 必须显式记录"跳过该来源及原因"，而不是判失败（见 R5）。
- **D5 — 脏状态以 `originals.pack` + TOC 为准。** 判定：`originals.pack` 里记录的每个 wad 当前 TOC 是否还与记录一致。不一致即"游戏已更新，记录作废"，必须先还原再继续；不允许在脏状态上叠加新补丁。
- **D6 — 报告单一来源。** 一份 JSON（机器读）+ 一页 Markdown（人读），都由同一个 `Report` 对象渲染，避免两边说法不一致。
- **D7 — 语言显式取值。** 不从"语言 wad 的个数"推断客户端语言（上游 `build.py:1236` 的缺陷）；取值顺序：`config.ini` → LCU → 报错。仅用于把"台词会落在哪个 wad"写进报告，本规格不改上游行为。

## 交付物结构

```
tools/rose_update/
  __init__.py
  patch.py        # 补丁号、客户端路径、语言取值
  sources.py      # 数据源清单 + 条件请求 + 指纹
  state.py        # 脏状态（originals.pack + TOC）、磁盘余量
  check.py        # 只读自检（调 wadalign.build_patch，不写盘）
  slots.py        # 槽位池判定与重建（调上游 scripts/build_host_slots.py）
  version.py      # 三处版本号校验
  report.py       # Report 对象 + JSON/Markdown 渲染
  cli.py          # status / check / refresh / vendor-diff / version-check
tests/bugs/
  probe-update-status.ps1
  probe-update-check.ps1
  probe-update-slots.ps1
  probe-update-version.ps1
```

## 需求覆盖（FR → 落点）

| FR | 落点 |
|---|---|
| 001 补丁与数据归属 | `status`（`patch.py` + `sources.py`） |
| 002 单一刷新入口 | `refresh`（`cli.py`） |
| 003 幂等 <3 s | `sources.py` 指纹 + ETag；契约"相同指纹不写盘" |
| 004 逐项独立成败 | `refresh` 每项独立 try，聚合 `sources[]` |
| 005 只读自检 | `check`（`check.py`） |
| 006 游戏运行时拒绝 | `state.py` 探测进程；`check`/`refresh` 拒绝（退出码 8） |
| 007 磁盘检查 | `state.py` `free_bytes`，阈值 0.30 GB 对应槽位重建 |
| 008 上游升级入口 | `vendor-diff`（白名单） |
| 009 被删依赖检测 | `vendor-diff` 的 `removed_deps` |
| 010 版本三处一致 | `version-check`（`version.py`） |
| 011 报告 | `report.py`（JSON + Markdown 同源） |
| 012 可回退 | quickstart 的 tag + 清理步骤；`report.rollback_tag` |
| 013 不可达 vs 已更新 | `DataSource.state` 的 `unreachable` / `stale` 分离 |
| 014 版本同步三处 | 同 010（`installed_version` / 手册 / 安装包） |
| 015 槽位池判定与重建 | `slots.py`：`verdict` 按可用比例，重建外包上游脚本 |
| 016 脏状态先还原 | `state.py` `DirtyState`，`orphaned` → 退出码 5 |
| 017 人工项与自动项分离 | `UpdateReport.manual_todo` |

## 分阶段

- **Phase 0（阻塞）** 宪法修订 v1.0.0 → v1.1.0：为"写游戏目录"开一条有条件的例外（校验保持、原字节留底、启动还原、TOC 变更即跳过），并写明它替代的是哪一条旧条文。
- **Phase 1** `status`：补丁号、每项数据的归属、脏状态、磁盘余量。只读。
- **Phase 2** `check`：只读自检 + 游戏文件未改动的证明。
- **Phase 3** `refresh`：索引缓存 / 计划缓存 / 名字缓存键；槽位池判定，重建交给显式开关（`--rebuild-slots`）。
- **Phase 4** `version-check` 与 `vendor-diff`。
- **Phase 5** 四个探针 + 手册（补丁日 / 跟版日各一节）。

## Complexity 记录

- **多了一棵 `tools/rose_update/`**：接受。理由：不能塞进 `injection/`（那是 vendored 地盘，跟版会被覆盖）。
- **不自写槽位池生成器**：接受上游脚本的 CLI 契约（`--hashes` / `--game`），并把它的路径当作 vendored 边界的一部分记录。
- **只读自检会花 1–2 s 构建一次补丁计划**：接受。这是"证明还能换肤"的唯一可信证据。
