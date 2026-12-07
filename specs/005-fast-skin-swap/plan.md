# Implementation Plan — 005 快速换肤

**Branch**: `005-fast-skin-swap` | **Date**: 2026-12-06 | **Spec**: [spec.md](./spec.md)
**Input**: Feature specification from `specs/005-fast-skin-swap/spec.md`

---

## Summary

现在换一个没见过的皮肤要 11–36 秒，因为注入器为了拿到"目标皮肤的音频/模型"会把整个 115 MB 的英雄 wad 解成 3,087 个文件落到磁盘，只为了读其中三五个。技术方案把这步换成**按条目直读**：解析 wad 的条目表（4.1 ms），用偏移+压缩尺寸直接切出需要的条目（每条 1–2 ms）。剩下的 `mkoverlay` 合并本身只要 1.5 秒，于是冷构建进 2 秒以内，缓存命中仍是 0 毫秒。

同时把"换肤看起来对不对"补齐到五项：模型（已有）、音效（004 已修）、**台词三件套**（`.bnk`+`.wpk`+`_vo_events.bnk`，现在零实现）、**加载画面**（`loadscreen_NN.tex` 与 `_le` 边框）。

---

## Technical Context

**Language/Version**:
- 注入器：C# 5（`csc` / .NET Framework 4.x，`/platform:anycpu /optimize+`，源序固定 `RoseCslolPaths.cs RoseCslolBanks.cs RoseCslolSound.cs RoseCslolInjector.cs`，新增 `RoseCslolWad.cs` 需排在 `RoseCslolInjector.cs` 之前）
- Rose 主程序：Python 3.12.12（`D:\cslol\_build\venv312`，PyInstaller 6.3.0）

**Primary Dependencies**:
- `mod-tools.exe` 1,098,240 B（`mkoverlay`）、`wad-extract.exe` 831,488 B（仅作为降级路径）、`hashes.game.txt` 233,920,134 B
- 新增 `libzstd.dll` ~730 KB（BSD，官方预编译）——注入器用它解 `typ=3` 条目
- `zstandard` 已在 Rose 的 venv 里可用，但**不引入到注入器路径**

**Storage**:
- overlay 缓存 `%LOCALAPPDATA%\Rose\cslol-bridge\overlay-cache\<champ>\<skin>`：单份 73–150 MB，**总预算 500 MB**（LRU 3–4 个）
- 哈希索引 `%LOCALAPPDATA%\Rose\cslol-bridge\work\hashes.idx`：二进制，带 `hashes.game.txt` 的 `size:mtime` 指纹
- 条目表缓存 `work\toc\<wadId>.idx`：每条 16 B × N 条（Aatrox ~50 KB），带 wad 的 `size:mtime`

**Testing**: `tests/bugs/*.ps1` 探针 + `run-all.ps1`（现 12 个，本次扩到 15）

**Target Platform**: Windows 10/11 x64，游戏以管理员启动，注入器需 UAC 提权

**Project Type**: 桌面应用（PyInstaller 打包）+ 原生注入器（C# 编译）

**Performance Goals**:
- 任意英雄任意皮肤**首次** ≤ **2,000 ms**
- 同英雄已缓存英雄数据的第二个皮肤 ≤ **1,000 ms**
- 完全命中 ≤ **50 ms**
- 哈希索引加载 ≤ **100 ms**（首次建索引 ≤ 5 s，一次性）

**Constraints**:
- overlay 必须由 `mkoverlay` 产出完整 wad（`cslol-dll` 是整 wad 替换），单份 73–150 MB 不可压缩
- 缓存总预算 500 MB 硬上限
- 不能修改游戏安装目录
- 注入器运行时要能在无 VC++ 运行库的机器上跑（现有工具均为静态 CRT，`libzstd.dll` 也需静态链接版）

**Scale/Scope**: 170+ 英雄 × 10–40 皮肤；本机现有 `historic.json` 13 条，预建覆盖全部下载过的皮肤

---

## Constitution Check

`.specify/memory/constitution.md` 为空模板，沿用仓库内既有三条约定（004 已按此执行）：

| 原则 | 本方案如何满足 |
|---|---|
| **可回滚** | 所有新缓存都建在 `%LOCALAPPDATA%\Rose` 下，删除目录即完全回滚，不触碰游戏目录；`overlay-cache` 已有 LRU，预算收紧只是数字变化 |
| **运行时验证优先** | 每项体验（音效/台词/加载图）写完后都用 `--pair-check` 式的回读校验确认，判据是"解出来的 bank 里确实含目标 media id"，不是"文件已复制" |
| **不写死路径** | 继续走 `ToolsDir = AppDomain.CurrentDomain.BaseDirectory` + `config.ini` 的 `leaguepath`；新增资源（`libzstd.dll`）按相对 exe 的路径解析，缺失即降级 |

**结论**：通过。无宪法违规项需要论证。

---

## Project Structure

### Documentation (this feature)

```
specs/005-fast-skin-swap/
├── spec.md                  # 需求（已写）
├── plan.md                  # 本文件
├── research.md              # R1–R10 实测证据（已写）
├── data-model.md            # 实体与状态机
├── contracts/
│   ├── wad-reader.md        # 条目直读的接口契约
│   └── experience.md        # 音效/台词/加载图的写入与校验契约
├── quickstart.md            # 编译、探针、手工复核
└── checklists/requirements.md
```

### Source Code (repository root)

```
cslol-bridge/injector/
├── RoseCslolPaths.cs         # 既有：路径解析（加 libzstd.dll 探测）
├── RoseCslolBanks.cs         # 既有：bank 索引
├── RoseCslolWad.cs           # 新增：WAD 条目直读（TOC 解析 + zstd/裸字节取条目）
├── RoseCslolSound.cs         # 既有：音效配对（扩 VO 三件套判定）
├── RoseCslolInjector.cs      # 既有：主流程（构建、缓存、CLI）
└── zstd/                     # 无源码，仅随包分发 libzstd.dll

injection/                    # Rose 主程序（Python）
├── overlay/cslol_manager.py  # 既有：注入器生命周期
└── core/manager.py           # 既有：启动即拉起注入器

tests/bugs/
├── probe-wad-reader.ps1      # 新增：条目直读正确性与速度
├── probe-first-build.ps1     # 新增：冷构建 ≤2 s
├── probe-cache-budget.ps1    # 新增：总缓存 ≤500 MB + LRU 行为
├── probe-vo-pairing.ps1      # 新增：台词三件套
└── run-all.ps1               # 12 → 15（再加 probe-loadscreen）
```

---

## 关键设计决定

### D1. 用条目直读取代整包解包（本方案的地基）

`work\game\<champ>` 现在只留 `.bnk` + `index.json`，导致每个新英雄都要全量解包（11–13 s）。改为：

1. 首次见到某英雄：读其 `*.wad.client` 的 TOC（4 ms），把 `hash → (offset, csz, usz, typ)` 存进 `work\toc\<wadId>.idx`
2. 需要 `aatrox_base_sfx_events.bnk` 时：查 `hashes.idx` 拿到 hash → 查 TOC 条目 → `seek` + `read csz` → zstd 解 → 得到 30,821 B
3. 整个过程 **1 ms**，不落盘 3,087 个文件

`wad-extract.exe` 保留为降级路径（`libzstd.dll` 缺失时）。

### D2. 语言 wad 独立处理（台词的落点）

VO 在 `Aatrox.zh_CN.wad.client`（125 MB），TOC 起点与主 wad 不同（272 vs 304），条目只有 21 条。同样按条目读，`.wpk` 走 `typ=0` 零拷贝切片（15.9 MB 不做解压，只定位）。

客户端语言从 `config.ini` / 游戏配置读，只写当前语言那一份，避免多语言叠加。

### D3. 三件套原子写入

`_vo_audio.bnk`（48 B 空索引）+ `_vo_audio.wpk`（主体）+ `_vo_events.bnk`（事件表）必须同时存在、同时缺失。任一缺失 → 整对不写，日志说明原因。判据来自 `rose_sounds.json` 的 `copies`（`localized: true` 那几条），不是我们自己猜。

### D4. 缓存预算与速度的交换

单份 overlay 73–150 MB 不可压。500 MB 预算 → LRU 3–4 个。为了让"3–4 个"够用，把**重建成本**压到 1.6 s：这就是 D1 存在的理由。命中 0 ms、未命中 1.6 s，用户体验上都是"立刻"。

### D5. 加载画面按皮肤写，不碰全局字符串表

`loadscreen_NN.tex` + `loadscreen_NN_le.tex` 都在英雄 wad 里，按条目替换即可。皮肤**名字**在 `Global.zh_CN.wad.client` 的全局 `lol.stringtable`，改它会影响所有英雄且客户端只认拥有的 skinId —— 所以只做"能对上就对、对不上明示"（FR-014），不做承诺。

---

## 分阶段实施

| 阶段 | 内容 | 验收 |
|---|---|---|
| P1 | `RoseCslolWad.cs`：TOC 动态定位、条目读取、`libzstd.dll` P/Invoke + 降级 | `probe-wad-reader.ps1`：Aatrox 3,086 条解析、3 条样本 usz 与解压一致、耗时 <10 ms |
| P2 | `hashes.idx` 二进制索引 + 指纹 | 加载 <100 ms；`hashes.game.txt` 变更后自动重建 |
| P3 | `work\game` 改为 `work\toc`，注入器改走条目直读 | `probe-first-build.ps1`：冷构建 ≤2 s，实测目标 1.6 s |
| P4 | 音效路径迁移到直读（保留 004 的配对逻辑与校验） | 现有 12 探针全绿 |
| P5 | 台词三件套（语言 wad + `rose_sounds.json` 的 `localized: true` 条目） | `probe-vo-pairing.ps1`：三件套齐全、media id 回读命中、缺一不写 |
| P6 | 加载画面（`tex` + `_le`） | `probe-loadscreen.ps1`：两张图都替换且能解码 |
| P7 | 缓存预算 500 MB + LRU 3–4 | `probe-cache-budget.ps1`：跑 10 个皮肤后总量 ≤500 MB |
| P8 | 文档、探针全套、打包发布 | `run-all.ps1` 15 绿 |

---

## Complexity Tracking

| 违反项 | 为什么必须 | 更简单的替代为什么不行 |
|---|---|---|
| 自己解析 WAD 二进制格式 | 整包解包 11–13 s 是全部慢的根源，只有按条目读能消除 | 官方工具只支持整包解；社区没有 C# 侧可直接用的 TOC 解析器 |
| 随包分发 `libzstd.dll` | .NET 4.x 无 zstd；条目 99% 是 zstd 帧 | 纯 C# 实现要引入数千行第三方代码；调子进程等于放弃收益 |
| 新增二进制哈希索引 | 2.34M 行文本每次加载 3.4 s | 直接读文本会让每次冷启动都多 3.4 s |
| 缓存上限 500 MB 而非全留 | 用户明确要求"不留特别大的缓存" | 全留能 0 ms，但会重新长到 7.6 GB（004 之前的状态） |
