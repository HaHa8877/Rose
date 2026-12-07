# Data Model — 005 快速换肤

## 1. WadEntry（条目表的一行）

| 字段 | 类型 | 来源 | 说明 |
|---|---|---|---|
| `Hash` | `ulong` | TOC +0 | 路径哈希，与 `hashes.game.txt` 第一列同源 |
| `Offset` | `uint` | TOC +8 | 数据在 wad 内的绝对偏移 |
| `CompressedSize` | `uint` | TOC +12 | 压缩后字节数 |
| `UncompressedSize` | `uint` | TOC +16 | 解压后字节数 |
| `Type` | `byte` | TOC +20 | `3` = zstd，`0` = 裸字节；其它值整条跳过并记日志（R10/V3） |

校验不变式（用于判定"这个起点像不像 TOC"）：

```
CompressedSize > 0
UncompressedSize > 0
Offset + CompressedSize <= FileLength
Offset >= TocStart
```

## 2. WadArchive（一个 wad 文件的句柄）

| 字段 | 类型 | 说明 |
|---|---|---|
| `Path` | `string` | wad 绝对路径 |
| `FileLength` | `long` | 用于校验条目 |
| `TocStart` | `int` | 动态定位结果（Aatrox 主 wad 304、zh_CN 272） |
| `Entries` | `Dictionary<ulong, WadEntry>` | 哈希 → 条目 |
| `Stamp` | `string` | `length:lastWriteTicks`，缓存失效判据 |

状态机：

```
        ┌──────────── 文件 size:mtime 变了 ────────────┐
        ▼                                              │
   [Missing] ──定位 TOC──> [Loaded] ──取条目──> [Loaded] │
        ▲                     │                          │
        └────── 定位失败 ──────┴──── 降级调 wad-extract ──┘
```

## 3. EntryPayload（取出来的条目内容）

| 字段 | 类型 | 说明 |
|---|---|---|
| `Bytes` | `byte[]` | 已解压内容（裸字节条目直接切片） |
| `Length` | `int` | 必须等于 `UncompressedSize`，否则视为坏数据 |

## 4. HashIndex（路径哈希索引）

| 字段 | 类型 | 说明 |
|---|---|---|
| `Stamps` | `string` | 源 `hashes.game.txt` 的 `length:lastWriteTicks` |
| `Entries` | `ulong → uint` | hash → 路径串池偏移 |
| `Pool` | `string` | 路径串池（`\n` 分隔，小写正斜杠） |

加载目标 <100 ms（文本直读是 3,400 ms，所以必须是二进制）。

## 5. VoTriple（台词三件套）

| 字段 | 类型 | 缺失后果 |
|---|---|---|
| `AudioBnk` | 条目路径 | 48 B 空索引，缺了 Wwise 找不到流 |
| `AudioWpk` | 条目路径 | 15.9–17.9 MB 音频主体，缺了静音 |
| `EventsBnk` | 条目路径 | 事件表，缺了触发不全 |

不变式：三者要么全写、要么全不写（spec US3）。任一在游戏语言 wad 里找不到 → `VoState = Missing`，日志说明，整对跳过。

状态机：

```
[NotRequested] ──mod 声明 localized copies──> [Resolving]
[Resolving] ──三件套都在──> [Written]（回读校验）
[Resolving] ──缺任一──> [Skipped]（日志：缺哪个）
[Written] ──回读 media id 不匹配──> [Reverted]（整对回滚）
```

## 6. LoadscreenSet（加载画面）

| 字段 | 类型 | 说明 |
|---|---|---|
| `Splash` | 条目路径 | `skins\<skinNN>\<champ>loadscreen_NN.tex` |
| `SplashLe` | 条目路径 | `_le` 变体（边框） |
| `Written` | 计数 | 0–2 |

两者独立尝试：某皮肤只有一张时，只写存在的那张，并在日志里写明（不视为失败）。

## 7. ExperienceReport（一次构建的体验汇总）

单行 JSON，`--experience-report <champ> <skin>` 输出，供探针断言：

```
{"champ":266,"skin":266033,"model":"ok","sfx":"ok","vo":"written",
 "voFiles":3,"loadscreen":"both","loadscreenFiles":2,"ms":1580}
```

`vo` 取值：`written | skipped(missing:audio.wpk) | not-declared`；`loadscreen` 取值：`both | splash-only | none`。

## 8. CacheBudget（预算与驱逐）

| 字段 | 类型 | 说明 |
|---|---|---|
| `LimitBytes` | `long` | 500 MB 硬上限 |
| `Overlays` | `List<OverlayRecord>` | 按 `LastUsedUtc` 降序 |
| `EvictedCount` | `int` | 本次跑的驱逐数 |

驱逐规则：总量超限时从最久未用的开始删，**永不删当前正在用的那份**；删除后总量必须 ≤ 上限。日志 `cache budget: evicted {n} overlay(s), {freed} MB, now {total} MB / 500 MB`。

## 9. BuildTrace（为什么这次慢）

每条构建结束写一行：

```
build champ=266 skin=266033 took 1580 ms (toc 4 ms, entries 12 ms, mkoverlay 1510 ms, verified 54 ms)
```

用于回答"到底哪一步慢"，也是 `probe-first-build.ps1` 的断言依据（各阶段之和必须 ≈ 总耗时）。
