# Implementation Plan: 音效"成对替换"修复 + 全项目隐藏风险收敛

**Branch**: `004-sound-pairing` | **Date**: 2026-12-05 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/004-sound-pairing/spec.md`

## Summary

静音的根因不是路径，而是 **Wwise 的 events↔audio 配对被拆散**：`ApplySoundFix()` 把目标皮肤的 `*_sfx_audio.bnk` 写进 base 槽，`StripModEvents()` 同时删掉了 mod 自带的那份"已改写成指向该 audio media id"的 `*_base_sfx_events.bnk`，于是 overlay 里留下**游戏原版 events + 别人的 audio**（Yone 实测 media id 交集 0/78）→ 每个技能事件都解析不到音频。

技术方案：把"借音频"改成**成对搬运**。新增 `RoseCslolSound.cs`（Wwise bank 解析 + 配对判定 + 整对克隆），`ApplySoundFix` 改为三态 `same | clone-pair | untouched`，`StripModEvents` 整体移除；配对结果写入 marker v3 并由 `--sound-report` 离线复核。同时收敛取证中发现的 5 条系统性风险（live 累积覆盖新补丁、wad 往返有损、config.ini 乱码、注入不可观测、disabled 双真源）。

## Technical Context

**Language/Version**: C# 5（`csc.exe` .NET Framework 4.x，`/langversion` 未开新语法）；Python 3.11（Rose 主程序 / 注入管理层）

**Primary Dependencies**: `mod-tools.exe` 1,098,240 B（`mkoverlay`/`runoverlay`）、`wad-extract.exe` 831,488 B、`wad-make.exe` 933,888 B、`hashes.game.txt` 233,920,134 B、`cslol-dll.dll` 615,288 B；无第三方 NuGet 依赖（`System.IO.Compression` 内置）

**Storage**: 文件系统 —— overlay 缓存 `%LOCALAPPDATA%\Rose\cslol-bridge\overlay-cache\<champ>\<skin>`、工作区 `work\{mods,sndfix-cache,game,modscan}`、注入目录 `live`

**Testing**: PowerShell 探针 `cslol-bridge\tests\bugs\probe-*.ps1` + `run-all.ps1`（现有 10 个，全部离线、带 `-Root` 参数、`.ps1` 必须 UTF-8 **with BOM**）

**Target Platform**: Windows 10 19045 x64（本机验证），非提权默认、需要时提权重启注入器

**Project Type**: desktop-app + injector CLI（单仓库，`cslol-bridge` 目录）

**Performance Goals**: 缓存命中 `<2000 ms` 注入；首次构建单皮肤 `20–40 s`（解包 200 MB champion wad 是主要成本）；配对判定本身 `<50 ms`（只读 bank 头 + DIDX + HIRC 扫描）

**Constraints**: 不得再对 mod 的 `WAD\*.wad.client` 做 extract→make 往返（有损，见 R6）；`mkoverlay` 只接受与游戏同名的 wad；`sndfix_<skin>` 必须独立成 mod（cslol 拒收 `sndfix.wad.client`）

**Scale/Scope**: ~1706 行 `RoseCslolInjector.cs` + 新增 ~350 行 `RoseCslolSound.cs`；覆盖 5 英雄 × 2 皮肤验收；仓库 `specs\001..003` 已交付

## Constitution Check

`.specify/memory/constitution.md` 仍是未填充模板（占位符 `[PROJECT_NAME]` / `[PRINCIPLE_1_NAME]`），不构成可执行 gate。沿用 002/003 已生效的三条项目约束：

- **可回滚**：改文件前留 `<name>.bak-<timestamp>`，回答里给出回滚命令。
- **运行时验证优先于断言**：任何"修好了"必须有一条离线探针或 `--sound-report` 输出为证。
- **不写死路径**：`tools/check-hardcoded-paths.ps1` 保持 0 命中（`skins/base` 之类字面量不得出现在代码里，只能来自 wad 索引）。

Gate 结论：PASS（无违反项）。

## Project Structure

### Documentation (this feature)

```text
specs/004-sound-pairing/
├── spec.md              # 本功能规格（已写）
├── plan.md              # 本文件
├── research.md          # Phase 0：R1–R10 决策与实测证据
├── data-model.md         # Phase 1：SoundPair / SlotClone / CacheMarker v3 / LiveFingerprint
├── quickstart.md         # Phase 1：离线复核 + 进游戏复核步骤
├── contracts/
│   └── sound-pairing.md  # Phase 1：--sound-report 契约、不变式、退出码
└── tasks.md              # Phase 2 输出（/speckit-tasks，未生成）
```

### Source Code (repository root)

```text
cslol-bridge/
├── injector/
│   ├── RoseCslolInjector.cs   # 1706 行：队列/缓存/构建/注入
│   │   ├── :656  StripModEvents      → 删除（拆散配对的元凶）
│   │   ├── :1019 ApplySoundFix       → 重写为 same|clone-pair|untouched
│   │   ├── :1135 CacheMatches        → marker v3（JSON）
│   │   ├── :1341 ResolveSoundPlan    → 只读列举，不再落 rose-events.txt 兜底
│   │   └── :1466 PopulateLive        → 加 live 指纹校验与清理
│   ├── RoseCslolSound.cs      # 新增：Wwise BKHD/DIDX 解析、配对判定、整对克隆
│   ├── RoseCslolBanks.cs      # 5,595 B：ChampionBankIndex（FindBySuffix/FindExactName）
│   └── RoseCslolPaths.cs      # 5,925 B：--probe 七行、路径发现
├── tests/bugs/
│   ├── probe-sound-pairing.ps1  # 新增：配对 oracle（含 mixed 鉴别力自检）
│   ├── probe-live-fingerprint.ps1 # 新增：live 补丁指纹清理
│   ├── probe-sound-matrix.ps1   # 现有：10 对矩阵（改用 --sound-report）
│   └── run-all.ps1              # 10 → 12 个探针
└── setup/rose-inno.iss          # 安装包（不随本功能变更，除版本号）
```

**Structure Decision**: 单项目。注入器新增一个 partial 文件而不是继续膨胀 `RoseCslolInjector.cs`；所有新逻辑可在 `--test`/`--sound-report` 模式下脱离游戏运行，符合"离线 oracle"要求。

## Complexity Tracking

| Violation | Why Needed | Simpler Alternative Rejected Because |
|---|---|---|
| 新增 `RoseCslolSound.cs`（Wwise 二进制解析） | 配对不变式必须由 media id 集合判定，没有任何工具能给出该信息 | "看文件名成不成对"已证明无效：Yone base events 与 base audio 文件名完全成对，media id 却 0/78 相交 |
| 额外维护 `--sound-report` 入口 | SC-002 要求 oracle 有鉴别力（能抓出 mixed），必须可被探针单独调用 | 只靠 `--test` 的整链构建太慢（20–40 s/皮肤），无法在探针里做 10 对矩阵 |
