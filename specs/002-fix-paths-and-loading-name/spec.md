# Feature Specification: 消除硬编码路径 + 修正加载界面皮肤名称

**Feature Branch**: `002-fix-paths-and-loading-name`

**Created**: 2026-12-03

**Status**: Draft

**Input**: User description: "/speckit-specify 修复当前的bug，记得提前测试，目前硬编码和皮肤加载界面的皮肤名称bug最多"

## 背景与现状证据

两类缺陷已在真实日志与代码中确认：

**A. 硬编码路径（5 处，全部是绝对路径或中文目录名）**

| 位置 | 内容 | 后果 |
| --- | --- | --- |
| `cslol-bridge/injector/RoseCslolInjector.cs:119` | `@"D:\wegameapps\英雄联盟\Game"`、`@"C:\Riot Games\League of Legends\Game"` | 装在 `D:\GAME\lol\英雄联盟(26)` 的机器解析不到游戏目录 → `soundfix: no game wad` / `mkoverlay` 失败 |
| 同文件 `:146-148` | `D:\wegameapps\英雄联盟\LeagueClient`、`...\英雄联盟`、`C:\Riot Games\League of Legends` | 同上，`lockfile=none` 永不恢复 |
| `injection/overlay/cslol_manager.py:200` | `for root in (Path("D:/wegameapps"), Path("C:/Riot Games"))` | 语言探测失败 → 加载名走错语言表 |
| `RoseCslolInjector.cs:56-75`（已修一版） | `D:\cslol\Rose\config.ini` | 已在 `504c639` 改为 `%LOCALAPPDATA%\Rose\config.ini` 优先，但仍保留整机绝对路径兜底 |

**B. 加载界面皮肤名称**

现有实现依赖 `pending.json` 握手：Python 侧 `cslol_manager.set_pending_skin()` → `_prepare_loading_name()` 起线程建 `ROSE-LoadingName` mod → 写 `{"champ","skin","extras"}`；注入器 `ReadPendingExtras()` 读取并把 extras 折叠进皮肤 mod（`ApplyLoadingName`），缓存目录带 `-named` 后缀。已知失败模式：

1. **时序竞争**：`set_pending_skin()` 只在 `injector.inject_skin()` 里调用；若注入器先收到 push 并完成构建（缓存命中或秒建），`pending.json` 尚未写好 → overlay 无名字，且之后不会重建（`.ok` marker 只按 extras 签名判定，而签名变化发生在 mod 目录，不在 overlay 缓存）。
2. **换选不更新**：先选 A 再选 B 时，A 的 `-named` 缓存可能被复用（缓存 key 只有 champ/skin，没带 extras 签名版本）。
3. **语言回落**：`_client_locale()` 依赖 `D:\wegameapps\*`、`C:\Riot Games\*` 扫 lockfile（与 A 同类问题）；失败即回落 `en_us`，中文客户端出现英文/原名。
4. **无 fantome**：皮肤未下载时直接 `return null`（这是对的），但用户看到的是"没反应"，日志里没有"请先在 Rose 里导入该皮肤"的可读提示语（当前有英文 `skin not downloaded: ...`）。
5. **名字与皮肤不一致**：extras 折叠发生在 mod 目录构建期；若 `pending.json` 里是上一次选择的 `champ/skin`，`ReadPendingExtras()` 匹配不上就静默返回空列表（无日志），表现为"皮肤换了、名字没换"。

## User Scenarios & Testing *(mandatory)*

### User Story 1 - 任意安装位置都能正确解析路径 (Priority: P1)

用户把游戏装在任意盘符/任意中文目录名（`D:\GAME\lol\英雄联盟(26)`、`E:\腾讯游戏\LoL`），Rose 与注入器仍能找到游戏目录、`lockfile`、客户端语言、皮肤库与工具目录。

**Why this priority**: 这是"别人机器完全不能用"的直接原因；不修，后面所有功能在第三方机器上都是 0。

**Independent Test**: 在 `%LOCALAPPDATA%\Rose\config.ini` 写入任意 `leaguepath`/`clientpath`（指向临时伪造目录树），运行 `RoseCslol.exe --probe`，检查输出的 5 个路径是否全部指向该伪造树而不是任何硬编码默认值。

**Acceptance Scenarios**:

1. **Given** config 里 `leaguepath=<X>\Game`、`clientpath=<X>\LeagueClient`，**When** 运行 `--probe`，**Then** 输出 `game=<X>\Game`、`lockfile=<X>\LeagueClient\lockfile`（文件存在时），且日志不含任何 `D:\wegameapps` / `C:\Riot Games`。
2. **Given** config 缺失或 `leaguepath` 目录不存在，**When** 运行 `--probe`，**Then** 输出 `game=none` 并给出一句可操作的修复提示（改 config 或重新在 Rose 设置里选路径），进程不崩。
3. **Given** 全仓库源码，**When** 执行静态检查脚本，**Then** `*.cs`/`*.py`（排除测试、locale）中不出现 `D:\cslol`、`D:\wegameapps`、`C:\Riot Games`、`英雄联盟` 这类绝对路径或中文目录字面量。

---

### User Story 2 - 加载界面显示所选皮肤的名称 (Priority: P1)

玩家在 Rose 里选"暗裔剑魔 亚托克斯"的某个皮肤，进入对局加载界面时看到的皮肤名与该皮肤一致，中文客户端显示中文名，英文客户端显示英文名。

**Why this priority**: 用户明确点名"皮肤加载界面的皮肤名称 bug 最多"；这是换肤效果的核心可感知部分。

**Independent Test**: 清空 `%LOCALAPPDATA%\Rose\cslol-bridge` 缓存，运行 `RoseCslol.exe --test <champ> <skin>`，检查生成的 overlay 目录里是否包含 `DATA/FINAL/Localized/Global.<locale>.wad.client`，且 `pending.json` 与请求的 champ/skin 一致。

**Acceptance Scenarios**:

1. **Given** 首次选择皮肤 S（无缓存），**When** 注入，**Then** overlay 目录名带 `-named`，且含 `Localized/Global.<client locale>.wad.client`；日志出现 `loading name: folded ...`。
2. **Given** 已注入皮肤 A，**When** 在选人界面改选皮肤 B，**Then** 最终生效的 overlay 是 B，且名字是 B 的名字（不得出现"B 的模型 + A 的名字"）。
3. **Given** 客户端语言为 `zh_CN`，**When** 注入任意已下载皮肤，**Then** `pending.json` 与 mod 目录使用 `zh_cn` 表；日志 `client locale zh_CN`。
4. **Given** 皮肤 fantome 不存在，**When** 玩家选中它，**Then** 不注入任何皮肤，日志给出一句中文可读提示"该皮肤尚未在 Rose 中导入"，且不覆盖当前已生效皮肤。
5. **Given** `pending.json` 属于上一次选择的 champ/skin，**When** 注入器读取它，**Then** 明确日志 `pending.json ignored (stale: champ/skin mismatch)`，并按"无名字"构建（不得静默）。

---

### User Story 3 - 先有失败测试，再有修复 (Priority: P2)

为每个 bug 先写可复现的自动检查，修复后检查转绿；任何人后续回归都能立刻发现。

**Why this priority**: 用户要求"记得提前测试"；这批 bug 都是环境相关、难以靠肉眼回归的类型。

**Independent Test**: 在修复提交前运行测试脚本，必须看到与 bug 对应的失败；修复后同一脚本全绿。

**Acceptance Scenarios**:

1. **Given** 未修复的代码，**When** 运行 `tests/bugs/` 下的探针，**Then** 至少出现 3 条失败（硬编码路径、stale pending、language 回落）。
2. **Given** 修复后的代码，**When** 运行同一套探针，**Then** 全部通过，且不含 skip。

---

### User Story 4 - 出问题时日志能自证 (Priority: P3)

用户贴日志就能定位：路径来自哪个配置、选了哪个皮肤、名字折叠成功与否。

**Why this priority**: 前两轮排障都因为日志缺关键路径而多花了时间。

**Independent Test**: 制造 3 种失败（无 config、无 lockfile、无 fantome），检查日志各出现一条明确指出原因的中文/英文单行。

**Acceptance Scenarios**:

1. **Given** 任意一次注入尝试，**When** 查看 `injector.log`，**Then** 能看到 `config=`、`game=`、`lockfile=`、`pending=`、`extras=`、`injected ... in N ms` 六类信息（同一皮肤选择内各至少一条）。
2. **Given** 失败发生，**When** 查看日志，**Then** 失败行的措辞指明"缺什么/哪个路径"，并附完整路径。

---

### Edge Cases

- `config.ini` 用 GBK 写入但含 UTF-8 行（Rose 历史版本混写）→ 解析不得抛异常。
- `leaguepath` 指向 `<root>\Game` 与 `<root>` 两种写法都要能识别。
- 客户端未启动（无 lockfile）时注入器必须继续服务 HTTP 推送，不阻塞。
- 同一次对局内多次改选皮肤（≥3 次）→ 最后一次生效，中途失败的构建不得污染缓存。
- 皮肤 ID 形如 `266033` / `80038`：`skin % 1000` 为 0 的"原皮"不得尝试改名字。
- 中文皮肤名含 `&`、`<`、`"` 等字符时写入 stringtable 不得破坏表结构。
- 安装目录含空格或中文（`C:\Program Files\Rose`、`D:\我的游戏\Rose`）。

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: 注入器与 Python 端 MUST 从 `%LOCALAPPDATA%\Rose\config.ini`（`leaguepath`/`clientpath`）推导游戏目录与 `lockfile`，并支持 `<root>\Game` 与直接 `<root>` 两种写法。
- **FR-002**: 所有硬编码绝对路径（`D:\cslol`、`D:\wegameapps`、`C:\Riot Games`、中文目录名）MUST 从生产代码中删除；允许的兜底只能基于"相对自身 exe 目录"或"配置值"。
- **FR-003**: 新增静态检查脚本 `tools/check-hardcoded-paths.ps1`，扫描 `*.cs`/`*.py`/`*.js`（排除 `test*/`、`.git`、locale 资源），命中黑名单即非零退出；MUST 可在 CI/本地一条命令运行。
- **FR-004**: 客户端语言探测 MUST 使用 `config.clientpath` 优先，其次 `<root>\LeagueClient`、`<root>`；失败时回落 `en_us` 并记录 `client locale unknown -> en_us`。
- **FR-005**: 加载名 mod MUST 与皮肤 overlay 的缓存键绑定：缓存键包含 `extras signature`（当前仅 mod 目录含签名），改动选择或名字内容必须使旧 overlay 缓存失效重建。
- **FR-006**: `pending.json` MUST 带版本与时间戳；当其中 `champ/skin` 与本次请求不一致时，注入器 MUST 忽略并记录 `pending.json ignored (stale: ...)`。
- **FR-007**: 当 `pending.json` 缺失或名字未就绪时，注入器 MUST 仍能注入皮肤（名字为默认英雄名），并在名字就绪后（同一皮肤选择内）自动补建带名字的 overlay 并重新注入，不得要求用户重新选皮。
- **FR-008**: 皮肤 fantome 不存在时 MUST 不注入、不覆盖当前生效皮肤，并输出中文可读提示（同时保留英文关键字便于日志检索）。
- **FR-009**: `RoseCslol.exe` MUST 提供 `--probe` 子命令，一次输出 `config/game/lockfile/clientpath/tools dir/pending` 六行路径并退出码 0；路径缺失时退出码 3 并说明缺失项。
- **FR-010**: 注入器日志 MUST 覆盖 `config=`、`game=`、`lockfile=`、`pending=`、`extras=`、`injected ... in N ms` 六类事件；同一选择内每类至少出现一次。
- **FR-011**: 加载名表写入 MUST 支持 `zh_CN` 与 `en_US` 至少两种语言，且语言与 `pending.json` 记录的 locale 一致；未知语言回落 `en_us` 并记录。
- **FR-012**: 新增 `tests/bugs/` 下 3 个探针（硬编码路径静态检查、stale pending 处理、locale 解析），每个探针 MUST 在修复前失败、修复后通过。
- **FR-013**: 现有换肤主链路（`mkoverlay` → `runoverlay` → 游戏内 `redirected wad`）MUST 保持不变，回归用 `RoseCslol.exe --test 266 266033` 与真实对局各一次验证。

### Key Entities

- **PathProfile**：一次运行内解析出的路径集合（`configPath`、`gameDir`、`lockfile`、`clientPath`、`toolsDir`、`pendingPath`、`overlayCacheDir`），带 `source` 字段标明每个值来自 config/相对自身/缺失。
- **LoadingNameRequest**：`{champ, skin, locale, extras[], builtAt, version}`，落盘为 `pending.json`，用于"名字就绪 → 补建 overlay"的握手。
- **OverlayCacheKey**：`{champ, skin, extrasSignature}` → 目录 `overlay-cache/<champ>/<skin>[-named-<sig8>]`。

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: 静态检查脚本对当前仓库返回 0 命中；对修复前的 `504c639` 版本返回 ≥5 命中（证明检查有效）。
- **SC-002**: 在 3 种不同安装布局（默认 `D:\wegameapps`、`D:\GAME\lol\英雄联盟(26)`、含空格路径）下，`--probe` 输出的 `game`/`lockfile` 全部正确，人工核对 0 错误。
- **SC-003**: 同一对局内连续改选 3 次皮肤，最终加载界面名字与最后选择一致，`injector.log` 中不出现 `stale` 之外的歧义行。
- **SC-004**: 中文客户端新增皮肤首次注入的端到端耗时 ≤ 25 s（含解包 + 建 overlay），缓存命中 ≤ 2 s；名字折叠失败率 0。
- **SC-005**: `tests/bugs/` 3 个探针：修复前 ≥3 失败、修复后 0 失败 0 skip。
- **SC-006**: 用户侧回归：第三方机器（`D:\GAME\lol` + `D:\app\LOLRose`）装上包后，日志出现 `config=`/`game=`/`lockfile=` 三行且 `lockfile` 非 `none`。

## Assumptions

- `%LOCALAPPDATA%\Rose\config.ini` 是 Rose 唯一的配置来源（已由 `config.py:37` 确认），不引入第二份配置。
- 加载名实现继续复用 `injection/loadingname/loading_name.py`（不重写 stringtable 逻辑），只修正路径、语言与握手时序。
- 不改注入方式（仍是 `mkoverlay` + `runoverlay`），不碰 `cslol-dll.dll`。
- 测试以本地探针 + 手工对局验证为主，不引入 CI 服务。

## Out of Scope

- 皮肤资源下载器（`specs/001-game-data-updater`）与埋点/品牌化。
- MSI/Burn 打包路线（已废弃，统一 Inno Setup）。
- 客户端 UI（Pengu 插件）的视觉改动。
