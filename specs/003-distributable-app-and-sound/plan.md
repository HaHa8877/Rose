# Implementation Plan: 可分发换肤应用 + 声音加载修复

**Branch**: `003-distributable-app-and-sound` | **Date**: 2026-12-04 | **Spec**: `specs/003-distributable-app-and-sound/spec.md`

## Summary

两件事一起做：把「换肤后声音不加载」按游戏 wad 的真实目录结构彻底修好（不再扁平化解包、不再字面量拼 `skins/base`），并把这套东西收敛成一个可直接分发的安装包（插件随包、注入器就绪、任意安装路径可用）。技术底座沿用 002 已建立的 `--probe` 路径契约与零硬编码静态检查。

## Technical Context

| 项 | 值 |
|---|---|
| Language / Runtime | C# 5（`csc.exe` 4.0.30319，`/target:exe /platform:anycpu /optimize+`）；Python 3.12.12 |
| 打包 | PyInstaller 6.3.0 onedir（`Rose.spec`）；Inno Setup 7（`D:\APP\Inno Setup 7\ISCC.exe`） |
| 底层工具 | `wad-extract.exe` 831,488 B、`wad-make.exe` 933,888 B、`mod-tools.exe` 1,098,240 B、`cslol-dll.dll` 615,288 B（均在 `_internal\rose-cslol\`） |
| 目标平台 | Windows 10/11 x64；国服 WeGame 与 Riot 客户端 |
| 现有注入器 | `cslol-bridge/injector/RoseCslolInjector.cs`（约 1,100 行）+ `RoseCslolPaths.cs` |
| 现有 Python 桥 | `injection/overlay/cslol_manager.py`（`CslolOverlayManager`） |
| 测试 | `tests/bugs/*.ps1`（PowerShell 探针，不引入 pytest） |
| 无澄清项 | 0 |

## Constitution Check

`.specify/memory/constitution.md` 仍是占位符模板（`[PRINCIPLE_1_NAME]` 未填），无法作为可执行 gate。按 002 的等价 gate 继续，并新增两条针对本特性的：

| Gate | 判据 | 当前 |
|---|---|---|
| G1 零硬编码 | `tools/check-hardcoded-paths.ps1` 对工作区 0 命中 | PASS |
| G2 可诊断 | 每个失败分支一条含"缺什么/怎么办"的日志 | 需补齐（音效分支） |
| G3 不退化主链路 | 皮肤注入、live overlay、玩家点击优先不回归 | PASS（有探针） |
| G4 失败要软 | 缺音效包 → 用默认包；全都没有 → 跳过并记日志，不静音、不炸 | **待实现** |
| G5 测试先行 | 新增探针必须先红后绿 | 待建 |
| G6 可回滚 | 每步可 `git revert`，安装包保留旧资产 | PASS |
| **G7 路径来自真实数据** | 音效落地路径只能来自 mod wad / 游戏 wad 解包出的真实相对路径 | **待实现（本特性核心）** |
| **G8 分发零手工** | 干净环境装完即用：插件已部署、`--probe` 退码 0 | 需复验 |

## 关键设计（对应 spec 的 FR）

### D1 音效落位：从 mod 自己的 events 包推导目标目录（FR-001/FR-002）

游戏 wad 实测布局（Akali）：
```
assets/sounds/wwise2016/sfx/characters/akali/skins/base/akali_base_sfx_audio.bnk
assets/sounds/wwise2016/sfx/characters/akali/skins/skin02/akali_skin02_sfx_audio.bnk
...
```
皮肤 mod 实测内容（84106）：
```
assets/characters/akali/skins/base/akali.skl|.skn
assets/sounds/wwise2016/sfx/characters/akali/skins/base/akali_base_sfx_events.bnk   26,726 B
data/characters/akali/skins/skin0.bin
```
**算法**：
1. 解 mod wad，收集所有 `*_sfx_events.bnk` 的**真实相对路径** → 得到 events 目录集合（如 `.../skins/base/`）。
2. 对每个 events 目录，目标音频路径 = 同目录下 `<champion>_base_sfx_audio.bnk`（因为 events 包已把"该皮肤的音效事件"重定向到 base 槽）。
3. 音频来源优先级：游戏 wad 内 `skins/skinNN/<champ>_skinNN_sfx_audio.bnk`（NN = skinId % 1000，两位/三位补零，实测存在 `mode_jade_akali_skin301_...` 这类前缀变体，用后缀匹配）→ 否则 `skins/base/<champ>_base_sfx_audio.bnk`。
4. 用 `wad-make` 把 stage 打成一个**以英雄 wad 命名的** wad（`<Champion>.wad.client`），放进独立 mod 目录 `work\mods\sndfix_<skin>\WAD\`：cslol 只合并「文件名等于游戏已有 wad」的 wad，名字对不上会报 `Failed to find base wad for: <名字>`；条目路径 = 步骤 2 的目标路径。

### D2 解包缓存保留相对路径（FR-003）

`EnsureChampionBanks()` 当前 `Path.GetFileName` 扁平化 → 改为把整个解包树按原样放进 `Work\game\<champ>\`（保留 `assets\...`），索引改为 `Dictionary<string relPath, long size>`，`BankLock` 串行不变。

### D3 缓存键（FR-004）

`Work\sndfix-cache\<champ>\<skin>.wad.client` + 同名 `.json` 记录来源与大小，命中直接复制，不再解包。

### D4 分发（FR-010/FR-011）

`rose-inno.iss` 继续用 `[Files] _internal\*` 递归（已含 `Pengu Loader\plugins\rose-skin-bridge`），`ArchitecturesInstallIn64BitMode` 不变；新增安装后自检：`[Run]` 里执行 `RoseCslol.exe --probe` 并把结果写入 `%LOCALAPPDATA%\Rose\logs\install-probe.txt`（失败只记录，不阻塞安装）。

### D5 日志收敛（FR-012）

音效分支只三条：`soundfix: using skin audio <file>`、`soundfix: borrowing base audio`、`soundfix skipped: no events bank in <mod>`；每 `(champ,skin)` 只打一次（`_loggedSound` 集合）。

## Project Structure

```
cslol-bridge/injector/
├─ RoseCslolInjector.cs      # 改：EnsureChampionBanks 保留相对路径、ApplySoundFix 重写、_loggedSound
└─ RoseCslolPaths.cs         # 不改（002 已落地）
injection/overlay/
└─ cslol_manager.py          # 改：音效结果缓存清理、--probe 复用（已有）
cslol-bridge/
├─ setup/rose-inno.iss       # 改：安装后 --probe 自检
└─ tools/
   ├─ build-injector.ps1     # 不改
   └─ check-hardcoded-paths.ps1
tests/bugs/
├─ probe-sound-paths.ps1     # 新：mod wad 内 events 目录 vs sndfix 条目路径一致
├─ probe-sound-cache.ps1     # 新：二次注入不再解包（日志无 extracting）
└─ run-all.ps1               # 改：纳入上面两个
specs/003-distributable-app-and-sound/{spec,plan,research,data-model,quickstart,tasks}.md
```

## Milestones

| 里程碑 | 内容 | 验收 |
|---|---|---|
| M1 | D1+D2：路径真实化、音效落位正确 | `--test 84106` 的 `work\mods\sndfix_<skin>\WAD\<Champion>.wad.client` 内条目路径与 mod events 目录一致；对局有声 |
| M2 | D3：音效缓存 | 二次注入日志无 `extracting`，≤1 s |
| M3 | D5+D4：日志收敛、安装自检 | 三布局 `--probe` 退码 0；干净环境装完即用 |
| M4 | 探针与回归 | `run-all.ps1` 全绿；重打 Rose 与 setup.exe |
| M5 | 发布 | release `v1.5.10-cslol` 资产替换并 HEAD 200 |

## Complexity Tracking

| 复杂度 | 决策 | 理由 |
|---|---|---|
| 不做"音频重命名到 base 名"的旧方案 | 删除 | 路径哈希随目录/文件名变化，重命名会让游戏按原路径找不到 → 静音 |
| 不引入第三方 wad 库 | 复用 `wad-extract`/`wad-make` | 与 cslol 生态一致，避免重写 hash 表 |
| 不做在线音效库 | 只用游戏自带 + mod 自带 | 与"本地皮肤库"总方针一致 |
| 加载界面皮肤名默认关闭 | 保留开关 `ROSE_LOADING_NAME` | 名字 mod 仍在关键路径上耗时，先保换肤与音效 |
