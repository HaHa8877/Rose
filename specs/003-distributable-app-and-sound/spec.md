# Feature Specification: 可分发换肤应用 + 声音加载修复

**Feature Branch**: `003-distributable-app-and-sound`

**Created**: 2026-12-04

**Status**: Draft

**Input**: User description: "做一个可分发的lol换肤应用；目前解决bug，声音不加载问题和其他隐藏bug"

## User Scenarios & Testing *(mandatory)*

### User Story 1 - 换肤后英雄声音与皮肤匹配（Priority: P1）

玩家选中一款皮肤进入对局。该皮肤自带的语音、技能音效、回城音乐应当按皮肤播放；皮肤没有自带音效时应回落到默认音效，绝不能静音。

**Why this priority**: 声音不对（静音或错音）会让换肤在体感上"没做完"，比贴图错误更刺耳。这是当前用户第三次反馈的问题，也是唯一还在生效范围内的功能 bug。

**Independent Test**: 只装声音修复、不装任何其他改动，打一局带专属音效的皮肤（如传说/神话皮）与一局无专属音效的皮肤（阿卡丽 84106），听对局内技能音与人声。

**Acceptance Scenarios**:

1. **Given** 皮肤 mod 内含 `assets/sounds/.../skins/base/<champion>_base_sfx_events.bnk`，**When** 进入对局，**Then** 音效包必须落在与该 events 包**同一目录**（`skins/base/`），文件名对该目录合法，且能听到声音。
2. **Given** 游戏本身为该皮肤提供了 `<champion>_skinNN_sfx_audio.bnk`，**When** 打该皮肤，**Then** 使用该皮肤自己的音频包，而不是默认音频包。
3. **Given** 游戏未为该皮肤提供音频包，**When** 打该皮肤，**Then** 回落到默认音频包并在日志中明确写出"borrowing the base bank"，不允许静音。
4. **Given** 同一皮肤第二次进入对局，**When** 注入，**Then** 复用音效缓存，不重复解包游戏 wad（不再出现 10–15 秒延迟）。

---

### User Story 2 - 音效/贴图路径不写死、不猜（Priority: P1）

任意安装位置、任意客户端语言、任意英雄，注入器都能自行定位游戏、客户端、lockfile、工具目录、皮肤库，且音效包按游戏 wad 内的真实相对路径落位，不依赖任何硬编码目录或猜测的路径模板。

**Why this priority**: 上一轮已经修过一次硬编码（`D:\wegameapps\...`），随后又出现"路径猜错导致 soundfix failed"。只要还有猜，其他用户的机器就一定复现。

**Independent Test**: 在三个不同安装布局（默认 WeGame / 自定义盘符 / 含括号与中文的目录）下运行 `RoseCslol.exe --probe`，七行输出必须全部指向真实存在的位置；`tools/check-hardcoded-paths.ps1` 必须 0 命中。

**Acceptance Scenarios**:

1. **Given** 游戏装在 `D:\GAME\lol\英雄联盟(26)`，**When** 运行 `--probe`，**Then** `game=` 与 `lockfile=` 均正确且 `exit 0`。
2. **Given** 音效包来源未知，**When** 打包音效 mod，**Then** 目标相对路径由**游戏 wad 解包出的真实路径**或**mod 自身 events 包所在目录**推导，代码中无任何 `skins/base` 之类字面量拼接。
3. **Given** 任一源码文件，**When** 运行静态检查，**Then** 不含盘符绝对路径与中文安装目录字面量。

---

### User Story 3 - 可分发：一个安装包、零手工步骤（Priority: P2）

新用户拿到 `Rose换肤版-x.y.z-setup.exe`，双击安装（可自选目录），首次启动即完成：客户端插件部署、注入器就绪、皮肤库识别。不需要装 LTK Manager、不需要手工复制 dll、不需要改配置文件。

**Why this priority**: 这是"可分发的应用"的定义。当前安装包已经能装，但首启仍可能出现"插件没部署/注入器路径不对"的用户侧问题。

**Independent Test**: 在干净用户配置（删除 `%LOCALAPPDATA%\Rose` 仅保留 skins）下安装并启动，进一次选人，检查客户端插件是否生效、注入器是否被拉起。

**Acceptance Scenarios**:

1. **Given** 干净环境，**When** 安装并启动，**Then** `%LOCALAPPDATA%\Rose\Pengu Loader\plugins\rose-skin-bridge\index.js` 存在且客户端出现 `[RoseSkinBridge] ready` 日志。
2. **Given** 卸载，**When** 卸载完成，**Then** 安装目录完全消失，`%LOCALAPPDATA%\Rose\skins` 与 `historic.json` 保留。
3. **Given** 安装目录含中文/空格，**When** 安装并启动，**Then** 注入器 `--probe` 仍能解析出全部路径。

---

### User Story 4 - 其他隐藏 bug 收口（Priority: P3）

注入器日志可直接回答"为什么没换肤"：每个决策点有且仅有一条日志（不刷屏、不静默），丢弃某次推送必须写明原因。

**Why this priority**: 前三轮所有问题都是靠读日志定位的；日志噪音与静默分支本身是 bug 来源。

**Independent Test**: 构造 6 种失败场景（皮肤不在库、游戏已启动、名字晚到、工具被杀软删除、lockfile 未就绪、玩家改选），每种只产生一条明确日志。

**Acceptance Scenarios**:

1. **Given** 同一次选人反复轮询，**When** 推送相同 champ/skin，**Then** 日志只出现一次 `push:`，重复时返回 `already`。
2. **Given** 玩家点了 A 又点 B，**When** Rose 回声推 A，**Then** 日志出现 `ignored (player picked B)` 且注入的是 B。

### Edge Cases

- 皮肤 fantome 在 bundle 子目录（`skins/<champ>/<bundle>/<skin>/<skin>.fantome`）→ 必须能找到。
- 游戏已在运行（`Found League`）后才到达的推送 → 不得杀死既有 hook；用 live 目录原地换包。
- 杀软删除 `wad-extract.exe` / `mod-tools.exe` → 必须报"缺哪个文件"，不得报 `系统找不到指定的文件`。
- `%LOCALAPPDATA%\Rose\config.ini` 不存在（新用户首启）→ `--probe` 退码 3，Rose 侧给出可操作提示。
- 皮肤 mod 同时带 `skins/base` 与 `skins/skinNN` 两套 events → 各自配对音频，互不覆盖。

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: 音效 mod 的目标路径必须由 mod wad 内 events 包的真实相对目录推导，禁止字面量拼接 `skins/base`。
- **FR-002**: 音频来源优先级：同名皮肤音频包 > 默认音频包；两者皆无时记录 `no audio bank` 并跳过，不得生成空 wad。
- **FR-003**: 游戏 wad 解包缓存必须保留相对路径（不得扁平化），以便按真实路径取用。
- **FR-004**: 音效结果按 `(champion, skin)` 缓存，命中时不重新解包游戏 wad。
- **FR-005**: `--probe` 必须输出 7 行 `key=value`，任一关键项缺失退码 3。
- **FR-006**: 所有路径来源只能是 config、`--probe`、或相对 exe 的探测，不得含盘符字面量。
- **FR-007**: 只有客户端轮播点击（`src=click`）可以改写"玩家选择"与 `historic.json`；`session`/`phase` 推送与之冲突时丢弃并记录。
- **FR-008**: 游戏已运行时不得杀死 `runoverlay`；改为替换 live overlay（硬链接）并在日志说明。
- **FR-009**: 加载界面皮肤名默认关闭，需 `ROSE_LOADING_NAME=1` 显式开启；关闭时删除遗留 `pending.json`。
- **FR-010**: 安装包必须包含客户端桥插件与注入器工具链，卸载时清理安装目录但保留用户数据。
- **FR-011**: 安装与运行必须支持含中文/空格/括号的路径。
- **FR-012**: 每条失败分支只写一条日志，且包含可操作信息（缺什么、怎么办）。

### Key Entities

- **SoundBankPlan**: `championDirPath`、`eventsRelPath`、`audioSource`（`skin|base|none`）、`targetRelPaths[]`
- **PathProfile**: `config/game/client/lockfile/tools/pending/overlay` + `source(config|relative|missing)`
- **PickIntent**: `champ`、`skin`、`source(click|session|phase)`、`accepted`

## Success Criteria *(mandatory)*

- **SC-001**: 带专属音效的皮肤，对局内音效 100% 有声（抽测 5 个英雄 × 2 款皮肤）。
- **SC-002**: 无专属音效的皮肤回落到默认音效，日志出现 `borrowing the base bank`。
- **SC-003**: 同一皮肤第二次对局，从 `push` 到 `injected` ≤ 1 秒（缓存命中）。
- **SC-004**: 三种安装布局下 `--probe` 全部 `exit 0`；静态检查 0 命中。
- **SC-005**: 干净环境安装 → 首次选人，客户端日志出现 `[RoseSkinBridge] ready`。
- **SC-006**: 卸载后安装目录不存在，`%LOCALAPPDATA%\Rose\skins` 仍存在。

## Assumptions

- 游戏 wad 解包工具 `wad-extract.exe` / `wad-make.exe` / `mod-tools.exe` 与 `cslol-dll.dll` 随包分发，不依赖用户已安装 cslol。
- 国服（腾讯 ACE）与 Riot 客户端布局差异通过 config `leaguepath`/`clientpath` 与 `--probe` 消化，不做版本分支。
- 加载界面皮肤名不作为本次交付条件（默认关闭）。
