# Phase 1 Data Model — 音效配对

**Feature**: `004-sound-pairing` | 所有结构均可在 `--sound-report` 模式下脱离游戏实例构造。

## 1. `WwiseBank`（只读视图）

```csharp
// RoseCslolSound.cs
static class WwiseBank
{
    // DIDX 里出现的每个媒体条目
    public struct Media  { public uint Id; public uint Offset; public uint Size; }

    public static Media[]  ReadMedia(byte[] bank);          // DIDX → Media[]
    public static uint[]   ReadMediaIds(byte[] bank);       // 排序去重，供集合运算
    public static uint[]   CollectU32(byte[] bank);         // HIRC 段内的去重 u32（含噪声，仅用于包含判定）
    public static bool     IsBank(byte[] head);             // "BKHD" magic
    public static string   Sha256(byte[] bank);
}
```

不变式判定见 §4。`CollectU32` 故意不做 HIRC 结构解析：events bank 的 HIRC 只有 `(type:u8, size:u32, payload)` 三层，payload 内部布局随 Wwise 版本变化，**枚举 u32 再与 audio 的 media id 求交**既稳定又足以区分（实测 Yone 67/67、Aatrox 99/99、错配 0/78）。

## 2. `SoundSlot`（一个英雄在 overlay 里的落位）

| 字段 | 类型 | 说明 |
|---|---|---|
| `ChampionId` | int | 例 35 |
| `ChampionWadRel` | string | `DATA/FINAL/Champions/Yone.wad.client` |
| `EventsRel` | string | `.../skins/base/yone_base_sfx_events.bnk`（来自 wad 索引，不写死） |
| `AudioRel` | string | `.../skins/base/yone_base_sfx_audio.bnk` |
| `TargetSkinAudioRel` | string | `.../skins/skin65/yone_skin65_sfx_audio.bnk`（= 用户选的皮肤） |
| `TargetSkinEventsRel` | string \| null | `.../skins/skin65/yone_skin65_sfx_events.bnk`（游戏可能没有此文件） |

`EventsRel` / `AudioRel` 由 `ChampionBankIndex.Scan()`（`RoseCslolBanks.cs`）给出；禁止拼接字面量路径（`tools/check-hardcoded-paths.ps1` 必须 0 命中）。

## 3. `SoundPair`（判定结果）

```csharp
enum PairState { Same, ClonePair, Untouched }   // 对应 marker: "same" / "ok" / "untouched"
enum PairReason { None, NoTargetAudio, NoEventsAnywhere, MediaMismatch, ToolFailed, IdenticalBytes }

class SoundPair {
    PairState State; PairReason Reason;
    uint[]    EventsIds;      // 候选 events 的 u32 集合大小
    int       RefsHit;        // 命中目标 audio media 数
    int       MediaTotal;     // 目标 audio media 数
    string    EventsSha, AudioSha;
    string    Source;         // "mod" | "game-skin" | null
}
```

判定顺序（每个早退分支都写日志）：

1. 目标皮肤 audio 不存在 → `Untouched / NoTargetAudio`（`soundfix: skin 67 ships no sfx audio bank`）。
2. `SHA(base audio) == SHA(target audio)` → `Same / IdenticalBytes`（Aatrox 266033，不产生 sndfix 文件）。
3. 候选 events = mod 自带 base events（`Source="mod"`）；没有则用游戏 `TargetSkinEventsRel`（`Source="game-skin"`）；都没有 → `Untouched / NoEventsAnywhere`。
4. `RefsHit == MediaTotal && MediaTotal > 0` → `ClonePair`（`Source="mod"` 时 events 留在 mod，只搬 audio；`Source="game-skin"` 时 events+audio 都进 sndfix）。
5. 否则 → `Untouched / MediaMismatch`（日志给出 `events reference 0 of 78 media ids in the target bank`）。

## 4. 不变式（唯一正确性标准）

```
pairOk(events, audio)  ⇔  mediaTotal(audio) > 0  ∧  |u32In(events) ∩ mediaIds(audio)| == mediaTotal(audio)
```

- 应用于**候选对**（我们将写入的那一对），不应用于游戏原版 base 对（Aatrox 原版 base 对本身 0/99，见 research R7）。
- `ClonePair` 的产物必须在写入后**重新读盘复核**（同一不变式），复核失败即删除产物并降级为 `Untouched`。

## 5. `CacheMarker` v3（`work\mods\.ok` / `work\sndfix-cache\<champ>\<skin>.json`）

```json
{
  "schema": 3,
  "pairState": "ok",
  "reason": "None",
  "eventsSha": "6155CD2A…",
  "audioSha":  "26CB44A1…",
  "gameWad":   "170314727:638690221234567890",
  "builtAtUtc":"2026-12-05T10:31:07Z"
}
```

- `gameWad` = `size:lastWriteTimeUtc.Ticks`，用于补丁后自动失效。
- 读取规则：非 JSON / `schema != 3` / `pairState == "untouched"` 且原因不再是当前判定 / `gameWad` 不符 → 过期。
- 写入：`.ok.tmp` → `File.Replace`（原子），与现有 `SaveHistoric` 一致。

## 6. `LiveFingerprint`（`live\.fingerprint`）

```json
{"schema":1,"entries":["Aatrox.wad.client:111896021:638690221234567890", "..."],"sha256":"…"}
```

- 生成：对每个参与注入的 champion wad 取 `name:size:mtimeTicks`，排序后拼接取 SHA-256。
- 计算域：**游戏自身** `DATA\FINAL\Champions\*.wad.client` 的 `name:size:mtime` 集合（只 stat，不读内容），**不是** overlay 内容 —— 换英雄不是补丁，若按 overlay 取指纹会每次换人都误判"游戏数据变了"。
- 校验：`PopulateLive()` 开头比对；不符 → **递归**删除 `live` 下所有 `*.wad.client`（live 是 `DATA\FINAL\...` 树形镜像，只扫顶层会一个都删不到）再重建，日志 `live reset: game data changed (fingerprint mismatch)`。
- 注入后追加本次使用条目，保证同一补丁内不重复清空。

## 7. 状态机（overlay 缓存生命周期）

```
             ┌────────────── gameWad changed / marker missing ──────────────┐
             ▼                                                              │
[missing] ──build──► [Same: 无 sndfix] / [ClonePair: sndfix 有 bank] / [Untouched: 无 bank]
             │                     │                          │
             │                     └── CacheMatches(pairState, gameWad) ──► [hit]
             └── mediaMismatch ───► [Untouched] ── 下一局重新判定（不改 wad）
```

`Untouched` **也会缓存**（避免每局重解 200 MB wad），但 marker 记明原因，`--sound-report` 会把它列为"无音效修复"。

## 8. CLI 契约数据

`--sound-report <champ> <skin>` 输出（单行 JSON，UTF-8 无 BOM，stdout）：

```json
{"champion":35,"skin":35067,"pairState":"ok","reason":"None","source":"mod",
 "eventsRel":"…/skins/base/yone_base_sfx_events.bnk","audioRel":"…/skins/base/yone_base_sfx_audio.bnk",
 "eventsSha":"6155CD2A…","audioSha":"26CB44A1…","refsHit":67,"mediaTotal":67,
 "gameWad":"170314727:638690221234567890"}
```

退出码：`0` = `ok`/`same`（可以正常出声）；`4` = `untouched`（无修复）；`2` = 输入不可用（皮肤缺失/wad 缺失）。


## 版本化字段 `eval`

```json
{"schema":3,"eval":2,"pairState":"ok","reason":"None","source":"mod", …}
```

`eval` 记录**判定算法的版本**，与 `schema`（文件格式版本）分开：
`schema` 变了读不出来，`eval` 变了读得出来但不能信。任一不匹配即视为过期并重算（见 research R14）。
