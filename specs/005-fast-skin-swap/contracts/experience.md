# Contract — 体验写入（音效 / 台词 / 加载画面）

适用范围：`RoseCslolSound.cs`（扩）、`RoseCslolInjector.cs` 的 `ApplyExperienceFix`。四项体验（模型由 mod 自带、音效、台词、加载画面）都必须满足"写完能验证、失败能回滚"。

---

## C1. 输出产物

单个皮肤的 overlay（`work\mods\sndfix_<skin>\WAD\<Champion>.wad.client`）允许包含：

| 类别 | 条目 | 何时写 |
|---|---|---|
| 音效 | `.../skins/base/<champ>_base_sfx_audio.bnk` | 恒写（配对成立时） |
| 音效 | `.../skins/base/<champ>_base_sfx_events.bnk` | 仅当 mod 未自带 events（`source=game-skin`） |
| 台词 | `.../VO/<locale>/.../base/<champ>_base_vo_{audio.bnk,audio.wpk,events.bnk}` | 三件套齐全时 |
| 加载图 | `.../skins/<skinNN>/<champ>loadscreen_NN.tex` | 存在时 |
| 加载图 | `.../skins/<skinNN>/<champ>loadscreen_NN_le.tex` | 存在时 |

**不允许**整包复制英雄 wad 的其余条目（那会让 overlay 变成 105 MB 的重复品）。

## C2. 台词三件套（原子）

来源：mod 的 `META/rose_sounds.json` 里 `"localized": true` 且目标路径含 `/VO/` 的每条 `copies`。

规则：

1. 只处理**客户端当前语言**的 wad（`Aatrox.<locale>.wad.client`），不叠加多语言
2. 三件套（`_vo_audio.bnk` / `_vo_audio.wpk` / `_vo_events.bnk`）必须**全部**在源皮肤里找到
3. 缺任一 → 整组不写，日志：

   ```
   vo: skipped {champ} skin {skin}: missing {file} in {locale} wad
   ```
4. 三件套写入后，回读 overlay 的 champion wad，确认三条都在且 `.wpk` 尺寸与源一致

`.wpk` 是 `Type=0` 裸字节，直接切片（15.9 MB 不做解压）。

## C3. 加载画面

源路径模式（同一皮肤目录下）：

```
assets/characters/<champ>/skins/<skinDir>/<champ>loadscreen<_suffix>.tex
assets/characters/<champ>/skins/<skinDir>/<champ>loadscreen<_suffix>_le.tex
```

规则：

1. 两张独立尝试，写成功几张记几张
2. 只有一张存在 → 写一张，日志 `loadscreen: {champ} skin {skin} has no _le variant`
3. 两张都没有 → `loadscreen: none`，**不算失败**（不少老皮肤确实没有）
4. 写完校验：解出 overlay 里的条目，`Length` 必须等于源条目 `UncompressedSize`，且前 4 字节为 `TEX\0`

## C4. 日志契约

一次构建必须能看出"做了什么、为什么没做"。允许出现的行：

```
build champ={c} skin={s} took {ms} ms (toc {a} ms, entries {b} ms, mkoverlay {d} ms, verified {e} ms)
sfx: paired {champ} skin {n} with its own events bank ({h}/{t} media ids, source={src})
sfx: base audio is already the skin bank for skin {n}
sfx: left skin {n} untouched: {reason}
vo: wrote {n} file(s) for {champ} skin {s} in {locale}
vo: skipped {champ} skin {s}: missing {file} in {locale} wad
vo: not declared by the mod for {champ} skin {s}
loadscreen: wrote {n} file(s) for {champ} skin {s}
loadscreen: {champ} skin {s} has no _le variant
loadscreen: none for {champ} skin {s}
experience: {champ}/{skin} model={m} sfx={f} vo={v} loadscreen={l}
```

**禁止**出现（004 已明令）：

```
dropped the mod's own sfx events bank
```

## C5. 回滚

任一项写入后校验失败：

- 只回滚该项（删掉对应条目），其余项保留
- 日志 `{category}: verification failed for {champ} skin {skin}, dropped it`
- 若音效回滚导致 overlay 为空 → 删整个 `sndfix_<skin>`，退回 mod 原样

## C6. 缓存标记

`work\sndfix-cache\<champ>\<skin>.json` 增加字段：

| 字段 | 说明 |
|---|---|
| `schema` | 3（沿用） |
| `eval` | 3（本特性递增；旧值一律视为过期） |
| `pairState` / `reason` | 音效结论（沿用） |
| `voState` | `written` / `skipped:<file>` / `not-declared` |
| `loadscreenFiles` | 0–2 |
| `gameWad` / `gameVoWad` | 各自的 `length:ticks` 指纹 |
| `builtAtUtc` | 时间戳 |

任一指纹不匹配 → 缓存失效、重建。

## C7. 探针断言

| 探针 | 断言 |
|---|---|
| `probe-vo-pairing.ps1` | 声明了 VO 的皮肤：overlay 里三条都在、`.wpk` 尺寸等于源；未声明的皮肤：零个 VO 条目且日志含 `not declared` |
| `probe-loadscreen.ps1` | 有 splash 的皮肤：overlay 条目能解出且头 4 字节 `TEX\0`；`_le` 存在时两张都在 |
| `probe-first-build.ps1` | 冷构建总耗时 ≤ 2,000 ms，且 `BuildTrace` 各段之和与总耗时差 ≤ 50 ms |
| `probe-cache-budget.ps1` | 连续构建 10 个皮肤后 `overlay-cache` 总量 ≤ 500 MB，且当前在用的那份没被删 |
