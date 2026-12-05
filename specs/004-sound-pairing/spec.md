# Feature Specification: 音效"成对替换"修复 + 全项目隐藏风险收敛

**Feature Branch**: `004-sound-pairing`

**Created**: 2026-12-05

**Status**: Draft

**Input**: User description: "/speckit-plan 修复皮肤音效加载不进去的bug（已经修过很多次了，请重视修复方式，找出代码或者路径问题），顺便检查整个项目是否存在隐藏风险"

## 背景：为什么"修了很多次还是没声音"

本仓库从 002 开始一共改过五次音效路径/落位逻辑，每次都在**路径**上找原因（目录对不对、文件名对不对、缓存命不命中）。2026-12-05 的取证把原因定死在**数据配对**上，与路径无关：

Wwise bank 里，`*_sfx_events.bnk` 用 **media id** 指向 `*_sfx_audio.bnk` 里的音频。实测（同一份游戏 wad，`--ignoreConflict` 无关）：

| events bank | 指向本皮肤 audio | 指向 base audio |
|---|---|---|
| `yone_base_sfx_events.bnk`（游戏原版 13,992 B） | — | 78 / 78 |
| `yone_skin65_sfx_events.bnk`（游戏 13,153 B） | 67 / 67 | 0 / 67 |
| 皮肤 mod 自带 `yone_base_sfx_events.bnk`（14,009 B） | 67 / 67（= skin65 的 id） | 0 / 78 |

Yone 的 base audio 有 78 个 media id、skin65 audio 有 67 个，**交集为 0**。所以：

- 把 skin65 的 audio 复制进 base 槽（`ApplySoundFix` 现在做的事），却让**游戏原版 base events** 留在 overlay 里（`StripModEvents` 把 mod 自带的、已经改写成指向 skin65 id 的 events 包删了）→ base events 要的 78 个 id 全都不在 → **每一个技能事件都解析不到音频 = 全哑**。
- 阿卡丽/永恩这类"贴图换肤"的 mod，作者恰恰在 wad 里放了**改写过的 base events 包**就是为了和 audio 成对。我们把它删掉，等于亲手拆散了配对。

结论：**events 与 audio 必须成对替换，任何"只换一半"的操作都必然静音**。这条不变式此前没有写进设计，也没有任何自动校验，所以每次修都只能靠玩家听结果 —— 这就是"修了很多次"的机制原因。

## User Scenarios & Testing *(mandatory)*

### User Story 1 - 换肤后技能音效必须能响（Priority: P1）

玩家选中一款皮肤进入对局，皮肤槽位的 **events 包**与**audio 包**必须来自同一来源（同一皮肤，或同为游戏原版），不允许出现"events 指 A、audio 是 B"的混合状态。

**Why this priority**: 静音是该功能唯一"看不出来但一听就废"的故障，且已经复发五次。

**Independent Test**: 离线即可判定 —— 对任意 `(champion, skin)` 构建 overlay 后，用 media id 包含关系校验配对；无需进游戏。

**Acceptance Scenarios**:

1. **Given** mod 自带 `<champ>_base_sfx_events.bnk`，**When** 构建 overlay，**Then** 该 events 包**不得**被删除；overlay 中 base 槽的 audio 必须与它配对（引用集合 ⊆ audio 的 media 集合）。
2. **Given** mod 不带 events 包、且目标皮肤在游戏里自带配对 bank，**When** 构建 overlay，**Then** base 槽同时写入目标皮肤的 events+audio（整对克隆），或**整对不动**；二者之一，绝不允许只写 audio。
3. **Given** 目标 audio 与 base audio 内容完全相同（实测 266/266033：`aatrox_base_sfx_audio.bnk` 与 `aatrox_skin33_sfx_audio.bnk` SHA-256 相同，1,952,251 B），**When** 构建，**Then** 判定为 `same`，不产生任何写入，日志写 `soundfix: base audio is already the skin bank`。
4. **Given** 无法建立配对（缺 events、缺 audio、或游戏自身数据不满足不变式），**When** 构建，**Then** 该皮肤回落到"整对不动"，日志写明确原因，**永不**产生混合状态。
5. **Given** 同一皮肤已有旧缓存（`nosnd` / `noevents` / 旧 schema），**When** 再次进入对局，**Then** 缓存按新 schema 判定为过期并重建。

---

### User Story 2 - 配对可离线验证（Priority: P1）

任何人（含 CI/探针）都能在不启动游戏的前提下证明"这一版不会静音"，而不是靠玩家打完一局反馈。

**Why this priority**: 用户明确要求"重视修复方式"。没有 oracle 的修复只能是又一次盲改。

**Independent Test**: `tests/bugs/probe-sound-pairing.ps1` 用游戏 wad 真数据跑，输出每皮肤的 `pair=ok|mixed|same|skip` 与 media id 计数，全部 `ok|same|skip` 才算通过。

**Acceptance Scenarios**:

1. **Given** 游戏 wad 与任意 fantome，**When** 跑配对探针，**Then** 对 5 个英雄 × 2 皮肤各给出 `eventsRefs`/`audioMedia`/`missing` 三元组。
2. **Given** 历史 bug 复现（把 mod 的 events 删掉、只留 audio），**When** 跑探针，**Then** 必须报 `mixed`（证明探针能抓到该 bug）。
3. **Given** 注入器 `--sound-report <champ> <skin>`，**When** 运行，**Then** 输出机器可读的一行 JSON 与退出码 0（ok）/4（mixed）。

---

### User Story 3 - 隐藏风险收敛（Priority: P2）

把取证过程中发现的、会以"新 bug"形式反复回来的系统性问题记录并处理。

**Why this priority**: 用户要求"顺便检查整个项目是否存在隐藏风险"。它们不是本次静音的直接原因，但每一个都能在下次被误判成"音效又坏了"。

**Independent Test**: 每条风险在 `research.md` 里有证据与处置（修 / 记录 / 明确不修），并至少有一条探针或日志能观测到它。

**Acceptance Scenarios**:

1. `live` 目录按皮肤累积（实测 11 个英雄 wad + `Map30.wad.client` 622 MB），补丁后旧 wad 会覆盖新游戏数据 → 必须有"补丁指纹不符即清空 live"的机制。
2. `wad-extract`/`wad-make` 往返对有损条目（`e1cdb84dcb89036d.bnk`，fantome 原样存在但路径不在 `hashes.game.txt`）会改名 → 记录为已知损失，禁止再用该往返改 mod wad。
3. `%LOCALAPPDATA%\Rose\config.ini` 的 `leaguepath` 被写成乱码 `D:\wegameapps\Ӣ������\Game` → 必须定位写入方并统一编码。
4. 注入成功与否没有可观测结论（今天 15:01–17:41 七局 `injector.log`/`core.log` 完全没有记录，即**根本没注入**）→ 需要"未注入"显式日志与界面状态。
5. `config.ini` 的 `disabled =1` 与 loader 日志 `disabled flag: 0` 矛盾 → 需要单一真源。

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: overlay 中任一 `*_sfx_events.bnk` 所引用的 media id 集合，必须是同一皮肤槽位 `*_sfx_audio.bnk` media 集合的子集。
- **FR-002**: 禁止单独写入 audio 而不处理同槽位 events；`StripModEvents` 的"删 events"行为必须移除。
- **FR-003**: 音效修复的三种结果 `same` / `clone-pair` / `untouched` 必须显式记录，且都不产生混合状态。
- **FR-004**: 提供离线判定入口 `--sound-report <championId> <skinId>`，输出 `pair`、`eventsRefs`、`audioMedia`、`missing`、`source`，退出码 0/4。
- **FR-005**: 缓存 marker 升级到 schema 3，记录 `pairState`、`eventsSha`、`audioSha`；旧 marker 一律重建。
- **FR-006**: `live` 目录必须记录"游戏 wad 指纹"（`Game\DATA\FINAL\Champions` 下目标 wad 的 SHA-256 或 size+mtime），指纹变化即清空 live 后重建。
- **FR-007**: 每局必须能回答"注入成功了吗"：`injector.log` 记录 `inject-evaluated`（含 overlay 路径、文件数、runoverlay 退出码）。
- **FR-008**: `config.ini` 的读写编码必须统一（Python 与 loader/注入器一致），`leaguepath` 不得出现替换字符。
- **FR-009**: 上述每条都必须有对应探针；`run-all.ps1` 的通过数以实际为准。

### Key Entities

- **SoundPair**：一个皮肤槽位的 `(eventsRelPath, audioRelPath, eventsRefs, audioMedia, state)`。
- **SlotClone**：把源皮肤槽位的 events+audio **整对**写入目标槽位的操作（唯一允许的音效替换方式）。
- **PairState**：`ok | same | mixed | skip`。
- **CacheMarker v3**：`.ok` 文件内容改为 JSON（`schema`,`pairState`,`eventsSha`,`audioSha`,`gameWad`）。
- **LiveFingerprint**：`live/.fingerprint` 记录游戏 wad 集合指纹。

## Success Criteria *(mandatory)*

- **SC-001**: 对游戏内 5 个英雄 × 2 皮肤，`--sound-report` 全部返回 `ok` 或 `same`（0 个 `mixed`）。
- **SC-002**: 故意构造"删 events 只留 audio"的 overlay，探针必须报 `mixed`（oracle 有鉴别力）。
- **SC-003**: 266/266033 场景判定为 `same` 且不写任何 bank（现状会写 1.95 MB 无意义副本）。
- **SC-004**: 缓存重建后第二次进入对局 `injected ... in <2000 ms`（不重复解包 200 MB）。
- **SC-005**: `run-all.ps1` 全部探针绿；新增探针至少 2 个（配对、live 指纹）。
- **SC-006**: `research.md` 里每条隐藏风险都有"证据 / 处置 / 观测手段"三列齐全。

## Assumptions

- 游戏 wad 的 bank 布局与 16.23 一致；补丁后由 SC-004/FR-006 的指纹机制吸收变化。
- 玩家侧仍由 Rose GUI 启动并保持常驻（今天 17:25 的对局未注入是运行方式问题，不是代码问题，但需要 FR-007 让它可见）。
