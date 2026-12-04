# Data Model: 003-distributable-app-and-sound

## E1 `SoundBankPlan`

一次音效修复的计划描述（内存对象，不落盘）。

| 字段 | 类型 | 约束 |
|---|---|---|
| `championId` | int | > 0 |
| `skinId` | int | > 0，且 `skinId % 1000 != 0`（原皮不生成音效） |
| `eventsRelPath` | string | 形如 `assets/sounds/wwise2016/sfx/characters/<champ>/skins/base/<champ>_base_sfx_events.bnk`；必须来自 mod wad 解包结果 |
| `targetRelPath` | string | = `Path.GetDirectoryName(eventsRelPath)` + `/` + `<champ>_base_sfx_audio.bnk` |
| `audioSource` | enum | `skin` \| `base` \| `none` |
| `audioSrcPath` | string? | 游戏 wad 内真实相对路径（`skins/skinNN/...` 或 `skins/base/...`） |
| `audioBytes` | long | > 0，否则 `audioSource = none` 并跳过 |

状态机：`planning → resolving(audio) → packing(work\mods\sndfix_<skin>\WAD\<Champion>.wad.client) → cached(.json) → applied`；任一阶段失败 → `skipped(reason)`，不阻断皮肤注入。

## E2 `SndfixCacheEntry`（落盘）

`Work\sndfix-cache\<champ>\<skin>.json`

```json
{
  "schema": 1,
  "champion": 84,
  "skin": 84106,
  "eventsRelPath": "assets/sounds/.../skins/base/akali_base_sfx_events.bnk",
  "targetRelPath":  "assets/sounds/.../skins/base/akali_base_sfx_audio.bnk",
  "audioSource": "base",
  "audioBytes": 2447797,
  "modWadLength": 1998712,
  "builtAtUtc": "2026-12-04T12:00:00Z"
}
```

失效条件（任一命中即重建）：`modWadLength` 变化、`targetRelPath` 变化、wad 文件缺失、`schema != 1`。

## E3 `ChampionBankIndex`

`Work\game\<champ>\index.json`

```json
{ "schema": 1, "champion": "akali", "files": { "assets/sounds/.../skins/base/akali_base_sfx_audio.bnk": 2447797 } }
```

- 键必须是**解包真实相对路径**（小写、`/` 分隔），值 = 字节数。
- 解包完成才写 `.done`；`.done` 与 `index.json` 版本不一致视为未完成。

## E4 `PathProfile`

沿用 002：`config / game / client / lockfile / tools / pending / overlay` + `source ∈ {config, relative, missing}`，由 `RoseCslol.exe --probe` 以 7 行 `key=value` 输出，关键项缺失退码 3。

## E5 `PickIntent`

| 字段 | 类型 | 说明 |
|---|---|---|
| `champ` | int | 英雄 id |
| `skin` | int | 皮肤 id，`0` 或 `%1000==0` 表示原皮 |
| `source` | enum | `click` \| `session` \| `phase` \| `idle` |
| `accepted` | bool | `session/phase` 与 `_userSkin` 冲突时为 false 并记日志 |
