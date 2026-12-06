# Phase 0 Research — 音效配对与隐藏风险

**Feature**: `004-sound-pairing` | **Date**: 2026-12-05

所有数字都是本机实测（游戏 `D:\wegameapps\英雄联盟\Game`，dump 16.23；`%LOCALAPPDATA%\Rose`）。

## R1 · 静音的机制：events 与 audio 靠 media id 配对

Wwise bank 结构：`BKHD`（bank id/版本）+ `DIDX`（媒体索引：每条 `id:u32, offset:u32, size:u32`）+ `DATA`；events bank 只有 `HIRC`+`BKHD`，其 `HIRC` 里的 sound 对象用 **media id (u32)** 指向音频。

实测（对每个 audio bank 收集 DIDX id 集合，再在 events bank 字节里做 u32 命中统计）：

| champion | events bank | → 本皮肤 audio | → base audio |
|---|---|---|---|
| Yone | 游戏 `yone_base_sfx_events.bnk` 13,992 B | 0 / 67 | **78 / 78** |
| Yone | 游戏 `yone_skin65_sfx_events.bnk` 13,153 B | **67 / 67** | 0 / 78 |
| Yone | **mod 自带** `.../base/yone_base_sfx_events.bnk` 14,009 B（sha `6155CD2A5759D8F7…`） | **67 / 67** | 0 / 78 |
| Aatrox | 游戏 `aatrox_base_sfx_events.bnk` 30,821 B | 0 / 99 | 0 / 99（但命中 `mode_jade_…skin301` 90 / 167） |
| Aatrox | 游戏 `aatrox_skin33_sfx_events.bnk` 26,592 B | **99 / 99** | 99 / 99（两套 id 集合相同） |

media id 集合关系：
- Yone：base audio 78 个、skin65 audio 67 个，**交集 0**。
- Aatrox：`aatrox_base_sfx_audio.bnk` 与 `aatrox_skin33_sfx_audio.bnk` **字节完全相同**（1,952,251 B，SHA-256 `4C987598D290DAEE8E09BED39CC988E2F08E3BC434E57F51F32397F6DAC21C94`，逐字节差异 0）。

结论：**mod 作者把 base events 改写成了指向目标皮肤 media id 的版本**（Yone 67/67），配合 `rose_sounds.json` 的 `copies`（skin65 audio → base audio）构成一对。我们删掉 events 之后：

```
overlay base 槽 = 游戏原版 events(要 78 个 base id)  +  游戏 base audio 文件里装的 skin65 音频(只有 67 个别的 id)
→ 78 个引用全部落空 → 每个技能事件都静音
```

这就是"换肤正常、技能全哑"的确切原因。**决策**：以 media id 包含关系作为唯一判定依据（`eventsRefs ⊆ audioMedia`）。

## R2 · 删除 `StripModEvents()`

`RoseCslolInjector.cs:656` 的注释写着"the game's own events bank already knows how to play this champion, so the mod is shipped without one"—— 前提是错的：游戏原版 events 只知道**原版** media id。

**决策**：整体移除该函数、移除 `rose-events.txt` 的"记住目录"用途（`RecoverEventsDir` 保留仅为兼容历史缓存，读不到就直接不修）。mod 的 events 包一律保留。

## R3 · 让每个 bank 文件只由"一个 mod"提供（不依赖 merge 顺序）

`mkoverlay --mods:rose_<skin>/sndfix_<skin> --ignoreConflict` 的冲突优先级没有文档，也不该被猜。设计成**无冲突**：

| 场景 | events 由谁给 | audio 由谁给 |
|---|---|---|
| mod 自带且与目标 audio 配对（Yone 777065） | `rose_<skin>`（原样保留） | `sndfix_<skin>`（写 base 槽 audio） |
| mod 不带 events，游戏有目标皮肤整对 | `sndfix_<skin>`（写 base 槽 events） | `sndfix_<skin>`（写 base 槽 audio） |
| mod 自带 events 但与目标 audio **不**配对 | 不动 | 不动 → `untouched` |

三者都不需要覆盖对方文件，因此与 merge 顺序无关。

## R4 · `same` 短路

Aatrox 266033：目标 audio 与 base audio 同字节，写 1.95 MB 副本毫无意义。**决策**：写入前比对 SHA-256，相同则 `same` 且不产生任何 sndfix 文件（日志 `soundfix: base audio is already the skin bank`）。

## R5 · 失败即"整对不动"

`untouched` 是安全态：overlay 里 base 槽保持游戏原版 events+audio，声音与不换肤完全一致。**决策**：任何一步判定不出 `ok`，就不写任何 bank，并记录具体原因（缺 events / 缺 audio / 引用不匹配 / 工具失败）。绝不允许"只写了一半"。

## R6 · 禁止再用 `wad-extract`→`wad-make` 改 mod wad（有损）

证据：`266033.fantome` 的 `WAD/Aatrox.wad.client` 原始条目里就有 `e1cdb84dcb89036d.bnk`（2,560 B）—— 一个路径哈希不在 `hashes.game.txt` 里的条目。`wad-extract` 只能按哈希命名，`wad-make` 再用这个**文件名**当路径重新计算哈希 → 该条目的键值改变，游戏再也找不到它（原游戏里也不存在同名路径，等于永久丢失）。

我们对 `rose_266033` 做过一次 strip 往返（`2026/12/5 1:39:55`，576,613 B），条目从 5 个变 4 个（events 被删），`e1cdb84dcb89036d.bnk` 侥幸同名保留。**决策**：mod wad 只读；音效修复全部通过独立 `sndfix_<skin>` mod 表达。`ResolveSoundPlan` 只用 `wad-extract` 做**只读列举**（目录 `work\modscan\<skin>`），不再回写。

## R7 · oracle 的适用边界

Aatrox 的**游戏原版** base 对（events 30,821 B + audio 1,952,251 B）本身就不满足 `eventsRefs ⊆ audioMedia`（0/99，它指向 `mode_jade_…skin301` 的 90 个 id）。这说明该不变式在部分英雄上对"原版 base 槽"不成立。

**决策**：判定只针对**我们要写入的那一对**（候选 events + 候选 audio），并要求它们来自同一个"已配对样本"（同一皮肤的 events 与 audio，Yone 67/67、Aatrox skin33 99/99）。原始 base 对不作为基准，也不被改写。

## R8 · 缓存 marker v3

现状 `CacheMatches`（`RoseCslolInjector.cs:1135`）只认 `"snd" / "noevents" / "noaudio"` 三个字符串，无法表达"配对是否成立"。**决策**：`.ok` 改为 JSON：

```json
{"schema":3,"pairState":"ok","eventsSha":"…","audioSha":"…","gameWad":"<size>:<mtimeTicks>","builtAtUtc":"…"}
```

`CacheMatches` 读 JSON：`schema != 3` 或 `pairState == "mixed"` 或 `gameWad` 与当前游戏 wad 不一致 → 过期重建。旧版纯文本 marker 一律视为过期（向后安全）。

## R9 · `live` 按补丁清空

`live`（`%LOCALAPPDATA%\Rose\cslol-bridge\live`）实测累积 11 个英雄 wad + `Map30.wad.client`（622,521,824 B），合计约 2.3 GB，且 `PopulateLive()`（`:1466`）只做"新增/替换"，从不删除。补丁后这些旧 wad 会整体覆盖新游戏数据 —— 表现为"换肤贴图错乱 / 声音消失 / 崩"，而日志一切正常。

**决策**：`live\.fingerprint` 记录**游戏自身** `DATA\FINAL\Champions\*.wad.client` 的 `name:size:mtime` 集合的 SHA-256（只 stat，不读内容；按 overlay 取会误判换英雄为补丁）；注入前若与当前游戏不符，先**递归**清空 `live` 下的 `*.wad.client` 再重建。同时在日志写 `live reset: game data changed (fingerprint mismatch)`。

## R10 · 可观测性与编码（本次取证的副产品）

| 现象 | 证据 | 决策 |
|---|---|---|
| 今天 15:01–17:41 共 7 局，`injector.log` 最后写入 `2026/12/5 1:44:03`、`core.log` `1:42:58`，`pending.json` 不存在，`Rose.exe` 未运行 | 目录/进程实测 | `injector.log` 每局写 `inject-evaluated overlay=… files=N rc=…`；未注入时界面/日志给出明确"未注入"结论（FR-007） |
| `config.ini` 的 `leaguepath` = `D:\wegameapps\Ӣ������\Game`（乱码），而注入器日志里 `game=D:\wegameapps\英雄联盟\Game` 正常 | 文件实测 | 定位写入方（Python `config` 模块）与读取方（C++/C#）编码不一致，统一 UTF-8 无 BOM 并在读入后做替换字符检测 |
| `config.ini` `disabled =1`，loader 日志 `disabled flag: 0` | 两处实测 | 单一真源：config 只有一个 `disabled`，loader 只读不缓存；不一致时以文件为准并记录 |
| `mod-tools.exe` 偶发把 `mkoverlay` 当 `wad-extract` 解析（`[INF] Process dictionary` / `src = mkoverlay`），同参数手工重跑 exit 0 | `injector.log` 01:43:37/01:43:39/01:43:41 | 记录为已知偶发；构建失败后**自动重试一次**（间隔 500 ms），重试仍失败才报错（FR-009 附带） |

## R11 · 报告与构建必须看同一份输入（实测踩到的第五个真 bug）

`--sound-report` 原本只在 `work\mods\rose_<skin>` **已经存在**时才把皮肤 mod 的 wad 当候选 #1；没建过就只剩候选 #2（游戏自带 events）。矩阵探针一次跑 30 对时，先报告后构建，于是 11/11002、235/235001、145/145001、555/555001、777/777001 五个皮肤报告说 `source=game-skin`（该写 2 个文件），构建却按 `source=mod` 只写 1 个 —— 同一皮肤两套答案。

**决策**：报告路径改走 `ModWadForReport()`：`work\mods\rose_<skin>` 不在时，直接把 fantome 里的 wad 解到 `work\modscan-mod\<skin>`（纯扫描目录，按 fantome `len:ticks` 缓存）再用它当候选 #1。报告因此不写 `work\mods`、不写 `sndfix`、不碰 overlay/live/marker，但仍与构建判定完全一致。

## R12 · 缓存裁剪不能剪掉刚热好的 mod

`PruneCaches()` 启动时按"最多保留 6 个 mod 目录"裁剪 `work\mods\*`，而 `rose_<skin>` 一个只有几百 KB 到 3 MB：删它省不下空间，代价是下一次选该皮肤要重新解 fantome。实测一局内 `push 266033`（缓存命中）8 ms，紧接着 `push 266020`（mod 刚被裁掉）1076 ms，`injector.log` 明确写 `overlay cache stale … the skin mod was pruned, rebuilding`。

**决策**：mod 目录去掉数量上限，改为"两天没动才删"（仍保留 12 个兜底）。改后同一序列 10 ms / 25 ms。

## 待验证（实现阶段必须验证，不能假设）

- **V1**：`--sound-report` 对 Yone 777065 返回 `ok`，且 `eventsRefs=67/67`。
- **V2**：构造"删 events 只留 audio"的 overlay，`--sound-report` 返回 `mixed`（oracle 鉴别力）。
- **V3**：266/266033 返回 `same` 且 `sndfix_266033` 不生成（旧的 1,952,587 B 副本应消失）。
- **V4**：`live` 指纹不符时清空并重建，注入仍成功。


## R13 第二类失配：mod 自带改写 events、音频在游戏的另一个编号里（2026-12-05 追加）

Aatrox 266033 与 Yone 777065 都属于"mod 同时带 events 与 audio"的形态，按编号猜一次就够。
Akali 84107 暴露了第二种形态：**mod 只带改写过的 `akali_base_sfx_events.bnk`（26,726 B），不带任何 audio**。

- 它的 `rose_sounds.json` 把 `Skin103/Akali_Skin103_SFX_audio.bnk` 复制到 `Base/…`，即作者要的音频是**游戏 wad 里 skin103 的那份**（3,448,459 B，sha 不记，走内容判定）。
- 实测该 events（sha `91EDA5E45BD2D3AA5A08294A346113BE799EEE0A1A18CCCF3BE522DAFA84E790`）对 skin103 audio = `126/126`，对 skin102/09/61 = `0/131`、`0/157`、`0/149`。
- 旧 `ResolveAudioSource` 只找 `skins/skin107/…`（按皮肤编号），找不到就 `untouched/NoTargetAudio` —— 把作者写明的配对整对丢掉，overlay 变成"改写 events + 原版 base audio"，必然全哑。
- 同 bundle 的父皮肤 84103 返回 `ok/source=mod/126/126`，说明同一个 events bank 在正确编号下是成立的，只有 107 因编号不同被拒。

**结论（R1 的补充）**：不能按编号推断音频源；应"枚举候选 × 全覆盖判定"：
1. 音频候选 = 精确名（`_skin<NN>_sfx_audio.bnk`）优先，其后索引里所有 `*_sfx_audio.bnk`。
2. events 候选 = mod 自带优先（`source=mod`），再退到游戏 `_skin<NN>_sfx_events.bnk`（`source=game-skin`），最后一手 `SiblingEvents()`（把 audio 名里的 `_sfx_audio` 换成 `_sfx_events`）。
3. 交叉判定，**第一个 126/126（即 mediaTotal 全命中）即接受**；全不中则保留命中数最高者用于报告（`MediaMismatch`）。

## R14 结论版本化（Eval）

判定算法本身会改（R13 就是一次改写），而 marker/meta 里存的是**上一版算法的结论**。旧结论与新的正确结论在文本上不可区分：
`untouched/NoTargetAudio`（旧）与 `ok`（新）都是合法字符串，缓存只能看到"文件没变"。

因此 `SoundMarker` 增加 `Eval = 2`，`Serialize` 写 `"eval":2`，`CurrentEval()` 校验；
`CacheMatches` 与 meta 命中判断都要求 `eval` 匹配，否则当作过期重算。重算代价是一次构建（秒级），
代价远低于"答案错了却永远 cache hit"（实测 84/84002、103/103001、157/157001 三例卡在旧 `ok`）。

## R15 · overlay 里的地图 wad 是 mkoverlay 的附带产物，必须剔除

实测（2026-12-06）：`131\131001` 的 overlay 含 `Diana.wad.client` 135 MB 之外，还有
`Map11.wad.client` 2,071 MB 与 `Map12.wad.client` 1,320 MB，而该 mod 解包后只有三个文件
（`diana.skl` / `diana.skn` / `skin0.bin`），**不含任何地图资源**。`mod-tools.exe help` 没有
排除地图的开关（只有 `--noTFT` / `--ignoreConflict`），所以 16.4 GB 的 overlay 缓存里
有 9.75 GB 是纯浪费的地图副本。

判据：`work\mods\rose_<skin>\WAD\` 下有 `Map*.wad.client` 才说明 mod 真的改地图；
否则 overlay 的 `DATA\FINAL\Maps` 整棵删掉，游戏回落自己的地图（runoverlay 只替换
overlay 里存在的 wad）。落点：`TrimUnneededMapWads(overlayDir, modDir)`，在 mkoverlay
成功后、写 marker 之前调用。日志：`overlay: dropped N MB of unmodified map wads`。

## R16 · overlay 不再永久缓存（LRU=2）

overlay 是 135 MB–3.4 GB 的副本，但 20–40 s 就能重建。`PruneCaches` 不再按英雄分组
各留 3–5 个，而是全局按 `LastWriteTimeUtc` 只保留最近 `KeepOverlays = 2` 个（当前用的
加前一个），其余删除。`live` 同理：`PopulateLive` 现在会删掉不属于当前 overlay 的文件，
否则每玩一个皮肤就多一份 100–200 MB 的 champion wad 一直遮住游戏。

实测总量：`%LOCALAPPDATA%\Rose` 22.0 GB → **5.65 GB**（overlay-cache 16.4 GB → 239 MB，
live 462 MB → 107 MB），12 探针仍全绿。

## R17 - the overlay has to exist before the match starts (2026-12-06)

Symptom: a match with Orianna 61040 loaded without the skin even though `injector.log`
said `injected champ=61 skin=61040`, and `core.log` had no `redirected wad:` line at all.

Timeline from that run: push at 11:38:16, sound fix at 11:38:25, overlay + map trim done
at 11:38:48 - while `GameLogs/2026-12-06T11-38-29` shows the game itself started at
11:38:29. `mod-tools runoverlay` only hooks a game that is not running yet: started after
the match it prints `Status: Waiting for league match to start` and exits 0 immediately
(reproduced by hand against the same `live` directory). So the build won the log and lost
the match.

Two changes:

* `WarmOverlay(championId)` - the bridge names the champion on hover, long before a skin
  is confirmed, and `historic.json` already remembers what the player used for it. The
  overlay is built right there, so the push normally finds it in the cache. Building is
  the same `BuildBaseOverlay` call the injection path makes; it locks and caches, so
  nothing is built twice.
* `StartInjector` watches the runoverlay it started: an exit within 4 s while
  `_gameLive` is false is logged as `injector exited early (code 0): the game was already
  running, nothing was hooked` and remembered in `_earlyExitAt`. While the game process is
  actually up, a restart inside 30 s is refused instead of spinning; with no game process
  there is nothing to wait for and the next attempt runs normally.

Probe fix that came with it: `probe-inject-timing` warmed both overlays before starting
the injector, and the injector's start-up prune (LRU 2) then deleted the one pick B needed;
the warm-up now runs after the injector is up. It also matches log lines by their own
timestamp instead of a line offset, because Rose, the warmed builds and the probe all
append to `injector.log` at the same time.

## R18 - idle prefetch of every remembered skin (2026-12-06)

The overlay build is the only slow part that is still visible to the player (1.4 s warm,
15-30 s cold), so every skin Rose remembers is now built while the injector has nothing to
do:

* `StartPrefetcher()` starts a background loop next to the worker; `PrefetchOne()` returns
  immediately while `League of Legends.exe` is up or while the pick queue is not empty, and
  otherwise builds one overlay per pass (3 s apart) walking `historic.json`. One per pass
  keeps `BuildLock` free for a real pick - a pick that arrives mid-sweep simply takes the
  machine back and the sweep resumes later.
* `_prefetched` remembers every (champion, skin) it attempted, so a skin that is not
  downloaded is reported once (`prefetch overlay: 61/61040 is not downloaded yet, skipped`)
  instead of on every pass.
* `KeepOverlays` goes from 2 to 16: prefetching is pointless if the next start-up prune
  throws the results away. 16 covers the whole `historic.json` (15 entries) with slack.

Measured: 14 remembered skins built in 3 min 33 s (12:30:35 -> 12:34:08), overlay-cache
2,052 MB, and a later pick of `84/84107` lands on `overlay cache hit` + `injected ... in
7 ms`. `%LOCALAPPDATA%\Rose` total 7.61 GB, of which `skins` 4.05 GB is the fantome library
itself.

Cost paid for skins whose mod carries no map wad: `mkoverlay` still writes the 3-4 GB map
wads and `TrimUnneededMapWads` deletes them right after (Shaco 35068: `dropped 3,984 MB`).
That is 20-25 s of every such build and it now happens during idle time instead of on the
pick.
