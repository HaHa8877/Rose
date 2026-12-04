# Research: 声音不加载的根因与落位策略

**Feature**: 003-distributable-app-and-sound | **Date**: 2026-12-04

## R1 — 声音为什么"不加载"：三条独立原因，全部已定位

| # | 现象 | 根因 | 证据 |
|---|---|---|---|
| A | 换了皮肤但音效仍是默认（或部分事件没声音） | 音效 wad 条目被写到 `assets/sounds/wwise2016/sfx/characters/<champ>/skins/base/`，而游戏按 `skins/skinNN/` 路径哈希查皮肤音频包 → 查不到，回落失败 | 游戏 wad 实测：`skins/skin02/akali_skin02_sfx_audio.bnk` 等 15 个都在 `skins/skinNN/` 下，`skins/base/` 只有 base 包 |
| B | 皮肤音频包"明明有却没被用" | `EnsureChampionBanks()` 用 `Path.GetFileName` 把解包结果扁平化，真实目录丢失，`ApplySoundFix` 再按字面量拼 `skins/base/` | `soundfix: kept 32 sound banks for Akali` 之后仍 `borrowing the base bank` |
| C | events 包与音频包不配对 | 皮肤 mod 只带 `skins/base/<champ>_base_sfx_events.bnk`（把事件重定向到 base 槽），音频必须写到**同一目录**才配对成功 | mod 84106 解包只有 `skins/base/akali_base_sfx_events.bnk`（26,726 B） |

**决策**：落位路径一律从 **mod 自身 events 包的真实相对目录**推导（D1），音频来源优先游戏提供的 `skins/skinNN/` 包。

- **Rationale**: 两者都是运行时真实数据，无字面量、无版本表；mod 换了 events 目录，代码自动跟随。
- **Alternatives considered**: ①维护 `skinId → 目录名` 映射表（数据来源不可靠，已证明 ddragon/communitydragon 不可达）；②把所有音频同时写进 base 与 skinNN 两处（体积翻倍、且 events 只认一处，无收益）。

## R2 — 解包必须保留相对路径

- **Decision**: `Work\game\<champ>\` 保存完整解包树（`assets\...`），索引 `Dictionary<relPath,size>`。
- **Rationale**: 路径本身就是游戏的查表键（xxh3 of lowercase path + 文件名）；扁平化等于销毁键。
- **Alternatives**: 只存 `name → bytes` 内存字典（每次启动重复解包 15 s，且丢路径）。

## R3 — 音效缓存粒度

- **Decision**: `Work\sndfix-cache\<champ>\<skin>.wad.client` + `.json` 元数据（来源、大小、生成时间）。
- **Rationale**: 同一皮肤第二局必须 ≤1 s；换皮肤才重建。
- **Alternatives**: 按 `(champ, modHash)` 缓存（皮肤 mod 极少变，收益低、复杂度高）。

## R4 — 皮肤音频包的匹配规则

- **Decision**: 后缀匹配 `"_skin" + NN + "_sfx_audio.bnk"`，`NN` 取 `skinId % 1000` 的两位补零形式；同时接受任意前缀（实测存在 `mode_jade_akali_skin301_sfx_audio.bnk`）。
- **Rationale**: 文件名不统一，但后缀稳定。
- **Alternatives**: 精确名 `<champ>_skin<NN>_sfx_audio.bnk`（会漏掉 301 这类带前缀的）。

## R5 — 分发自检

- **Decision**: 安装器最后一步跑 `RoseCslol.exe --probe`，输出写 `%LOCALAPPDATA%\Rose\logs\install-probe.txt`，失败不阻塞。
- **Rationale**: 用户报"没效果"时，第一份可诊断证据就在那里。
- **Alternatives**: 安装时校验文件哈希（对杀软误删无帮助）。

## R6 — 6 个隐藏 bug（本轮必须一并收口）

| # | 位置 | 问题 | 处置 |
|---|---|---|---|
| H1 | `ApplySoundFix` | 字面量 `skins/base` 拼路径 | D1 改为真实目录 |
| H2 | `EnsureChampionBanks` | 扁平化丢路径 | D2 |
| H3 | `ApplySoundFix` | 无 `_loggedSound`，每局重复三行 | D5 每 (champ,skin) 一次 |
| H4 | `sndfix-cache` | 无失效机制，mod 更新后仍用旧 wad | 缓存键加 `modWadLength` |
| H5 | `--test` 路径 | 不跑 `ApplySoundFix` 的 fail-soft 分支，测不出"全都缺"场景 | 增加 `--test-sound` 仅嗅探 |
| H6 | 安装器 | 装完不验证 `--probe` | R5 |

## R7 — 不可行的路线（避免重复试错）

- `raw.communitydragon.org` / `ddragon` / `cdn.jsdelivr.net` 在本机全部 403/SSL 失败 → 不能在线取音效。
- 由 `skinId` 反查英文皮肤名：游戏 `Global.en_US.wad.client` 用 xxh3 键，试过 10 种键模板 × 4 个 id 全 0 命中 → 不做。
- Aatrox 有自有服务端按 skinId 下发 fantome（带 `binding.key`），本项目不复制该架构。
