# Contract — WAD 条目直读

适用范围：`cslol-bridge/injector/RoseCslolWad.cs`（新增）。所有调用方（音效配对、台词、加载画面）都通过本契约访问游戏 wad。

---

## C1. 打开

```
WadArchive WadArchive.Open(string wadPath)
```

- **不得**写任何文件到游戏目录。
- 打开时只读前 1,024 B 头部 + 定位 TOC；不读条目数据。
- 结果按 `wadPath` 缓存在进程内，`Stamp`（`length:lastWriteTicks`）变化即重新定位。

判据（全部满足才算定位成功）：

| 条目数 | 要求 |
|---|---|
| 主 champion wad | ≥ 500 |
| 语言 wad | ≥ 5 |

少于阈值 → `TocStart = 0`、`Entries` 为空，日志：

```
wad: could not locate the entry table in {file} (best run {n} entries at {offset})
```

调用方必须能接受"空档案"并降级（见 C6）。

## C2. 定位算法

在 `0..1024` 上按步长 16 试起点，对每个起点连续解析，条目必须满足：

```
CompressedSize > 0
UncompressedSize > 0
Offset + CompressedSize <= FileLength
Offset >= TocStart
Type <= 8            // 先宽后严，遇到连续 2 条不合法即停
```

取"连续条目数最多"的起点。**不允许**把头部某个固定偏移当作 TOC 偏移（实测 Aatrox 与 zh_CN 不同）。

## C3. 取条目

```
bool WadArchive.TryRead(string relativePath, out byte[] bytes)
bool WadArchive.TryReadHash(ulong hash, out byte[] bytes)
```

步骤：

1. `HashIndex` 把 `relativePath`（小写、正斜杠）转成 `hash`
2. `Entries[hash]` → `WadEntry`
3. `Type`：
   - `0` → `seek(Offset)` + `read(CompressedSize)`，直接返回（**要求 `CompressedSize == UncompressedSize`**）
   - `3` → `seek` + `read(CompressedSize)` → `ZSTD_decompress` 到 `UncompressedSize`
   - 其它 → `false` + 日志 `wad: unsupported entry type {t} for {path}`
4. 解压结果的 `Length` 必须等于 `UncompressedSize`，否则 `false` + 日志

失败一律返回 `false`，**不抛异常给调用方**。

## C4. 性能契约

| 动作 | 上限 |
|---|---|
| `Open()`（含 TOC 定位，Aatrox 3,086 条） | 20 ms |
| `TryRead` 单个 ≤100 KB 条目 | 5 ms |
| `TryRead` 单个 `.wpk`（15.9 MB，裸字节） | 15 ms（内容是切片拷贝） |

超限视为实现缺陷，`probe-wad-reader.ps1` 直接 FAIL。

## C5. zstd 依赖

- 首选 `DllImport("libzstd.dll")` 的 `ZSTD_decompress`。
- `libzstd.dll` 缺失或 `DllImport` 抛 `DllNotFoundException`：
  - 进程内**只记一次** `wad: libzstd.dll not found, falling back to wad-extract`
  - 之后所有 `Type=3` 的 `TryRead` 返回 `false`
  - 调用方走 C6 降级

## C6. 降级

`WadArchive` 不可用时，调用方可调用既有 `wad-extract.exe` 全量解包到 `work\game\<champ>`（004 的老路径）。降级必须：

- 在日志里明确 `wad: falling back to the slow path for {file}`
- 完成后行为与 004 一致（功能不丢，只是慢 10 倍）

**禁止**静默降级。

## C7. 不变量

| 编号 | 不变量 |
|---|---|
| I1 | 任何 `TryRead` 成功返回的 `bytes.Length == WadEntry.UncompressedSize` |
| I2 | `Open()` 之后 `FileLength` 与磁盘一致（读取时若不一致则丢弃缓存重新打开） |
| I3 | 条目数据只读，永不回写；wad 文件句柄以 `FileShare.Read` 打开，允许游戏同时读 |
| I4 | 同一进程内对同一 wad 只保留一份 `Entries` 字典 |
