# Implementation Plan: 消除硬编码路径 + 修正加载界面皮肤名称

**Branch**: `002-fix-paths-and-loading-name` | **Date**: 2026-12-03 | **Spec**: `specs/002-fix-paths-and-loading-name/spec.md`

**Input**: `/speckit-plan 修复已知和隐藏的bug`

## Summary

两类缺陷共用一条根因链：**注入器把"环境"当常量**。路径写死成开发机布局，加载名握手把"名字"当成皮肤之后的可选补丁。计划把路径解析收敛成一个可测试的 `PathProfile`，把加载名从"外部 extras 文件"改为**皮肤缓存键的一部分**，并为 6 个读代码发现的隐藏 bug（见 research R9–R14）一起收口。

## Technical Context

- **注入器**：C# 5（`csc.exe` 4.0.30319，`/target:exe /platform:anycpu /optimize+`），无 NuGet，单文件 `cslol-bridge/injector/RoseCslolInjector.cs`（710 行）。
- **宿主**：Python 3.12.12 + PyInstaller 6.3.0 onedir（`Rose.exe`），签名改动需重打包。
- **打包**：Inno Setup 7（`D:\APP\Inno Setup 7\ISCC.exe`），`cslol-bridge/setup/rose-inno.iss` + `build-inno.ps1`。
- **外部工具**：`mod-tools.exe`、`wad-extract.exe`、`wad-make.exe`、`cslol-dll.dll`（`_internal/rose-cslol/`）、`hashes.game.txt`（硬链接共享）。
- **数据**：`%LOCALAPPDATA%\Rose\{config.ini, historic.json, skins\<champ>\<skin>\<skin>.fantome}`、`%LOCALAPPDATA%\Rose\cslol-bridge\{injector.log, pending.json, overlay-cache, work}`。
- **目标平台**：Windows 10/11 x64；国服（腾讯 ACE）与 Riot 官方客户端都要正确。
- **测试**：PowerShell 探针（`tools/check-hardcoded-paths.ps1`）+ 注入器 `--probe`/`--test` + 真实对局手工回归。无 CI。

## Constitution Check

`.specify/memory/constitution.md` 仍是未填写的模板（`[PRINCIPLE_1_NAME]` 等占位符），不构成可执行 gate。按仓库既有约定给出等效门禁：

| Gate | 判据 | 结论 |
| --- | --- | --- |
| G1 零硬编码 | 静态检查脚本 0 命中 | 需落地（FR-002/003）|
| G2 可诊断 | 一次注入至少 6 类日志事件 | PASS 设计已含 |
| G3 不退化主链路 | `mkoverlay` → `runoverlay` → `redirected wad` 不变 | PASS（FR-013）|
| G4 失败要"软" | 缺 config/缺 lockfile/缺 fantome/缺工具都不得崩、不得覆盖已生效皮肤 | 需补（R9–R14）|
| G5 测试先行 | 探针先红后绿 | 需落地（US3）|
| G6 可回滚 | 每步改动可独立 revert；不新增外部依赖 | PASS |

## Project Structure

### Documentation

```
specs/002-fix-paths-and-loading-name/
├── spec.md            # 已生成
├── plan.md            # 本文件
├── research.md        # 8 条决策 + 6 个隐藏 bug
├── data-model.md      # PathProfile / LoadingNameRequest / OverlayCacheKey
├── quickstart.md      # 7 个可运行验证场景
└── checklists/requirements.md
```

### Source（改动面）

```
cslol-bridge/injector/RoseCslolInjector.cs   # 主要改动：路径、缓存键、注入器生命周期、日志
cslol-bridge/injector/RoseCslolPaths.cs       # 新增：PathProfile 解析（便于单测/复用）
injection/overlay/cslol_manager.py            # 语言探测、pending 版本戳、线程去抖
injection/loadingname/loading_name.py         # 语言选择与表路径（已有 _LOCALE_HINT，补 config 来源）
tools/check-hardcoded-paths.ps1               # 新增：静态检查
tests/bugs/                                   # 新增：3 个探针（PowerShell）
cslol-bridge/setup/rose-inno.iss             # 打包纳入 tests/tools（仅脚本，不含测试数据）
```

## Milestones

- **M1（P1-a）路径止血**：`PathProfile` + `--probe` + 删除 5 处硬编码 + 静态检查脚本。产出：任意布局 `--probe` 正确。
- **M2（P1-b）加载名一致**：缓存键带 `extrasSignature`、`pending.json` 版本戳与陈旧检测、名字后到自动重建重注入。
- **M3（P2）测试先行**：3 个探针先红；`--probe` 退码约定；CI 友好输出。
- **M4（P3）隐藏 bug 收口**：soundfix wad 选择、runoverlay 单实例、mirror 复制瘦身、RunTool 超时、日志 BOM、idle 循环与推送去重统一。
- **M5 发布**：重编注入器 → 重打 Rose（仅 Python 改动时）→ 重打 setup.exe → 三布局实测 → 更新 release。

## Complexity Tracking

| 复杂度来源 | 取舍 | 理由 |
| --- | --- | --- |
| 新增 `RoseCslolPaths.cs` 而非在单文件里改 | 拆一个文件 | 路径解析是本次最大风险面，独立文件便于 `--probe` 单测与后续复用（`csloc_manager.py` 也要同一套规则） |
| overlay 缓存键带签名后缀 | 目录名多一段 | 避免"名字后到 → 需要递归删旧缓存"的复杂失效逻辑，签名变了就是新目录，旧目录按 LRU 清理 |
| 自动重建重注入 | 多一次 runoverlay 重启 | 用户不重选也能拿到正确名字；用 300 ms 去抖 + 单实例注入器避免抖动 |
| 保留 `D:\wegameapps` 等作为最后兜底 | 与 G1 冲突 | **不保留**：兜底只允许"相对 exe 目录"或"config 值"；硬编码全部删除，宁可让 `--probe` 明确报缺失 |
