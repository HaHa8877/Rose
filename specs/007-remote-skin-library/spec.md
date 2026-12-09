# Feature Specification: 皮肤来源换成远程仓库，删掉本地库扫描

**Feature Branch**: `cslol-bridge`
**Created**: 2026-12-09
**Status**: Draft
**Input**: 用户 m17074 ——「使用这个仓库源 https://github.com/HaHa8877/LeagueSkinsNew，然后把寻找本地皮肤的那一套方式删除，做成 aatrox 的那种，从这个仓库下载皮肤」

## Context and Problem Evidence

现在的 Rose 把皮肤当作**本地资产库**：启动后扫描 `%LOCALAPPDATA%\Rose\skins`，把 9,155 个 `.fantome` 全部当作可用皮肤，注入时再从里面挑一个。这条路带来三类成本，全部实测：

| 事实 | 数值 | 来源 |
| --- | --- | --- |
| 本地库体积 | `skins` 4,045.5 MB / 9,155 个 fantome；`classic` 640.4 MB / 1,807 个 | 目录实测 |
| 其中"重包"（带 `.skl/.skn`） | 9,029 / 9,155 | 逐包读 wad 条目 |
| 重包的构建代价 | `mod-tools` 重写两张地图 3,391 MB，构建 **8–16 s** | `injector.log`：`overlay: dropped 3,391 MB of unmodified map wads` |
| 同一个英雄的轻包 | Aatrox 1,562 ms（热）/ 4,141 ms（冷）、Diana 3,866 ms，**overlay 无地图** | 本机实测 |
| 首启扫描的库统计 | `state\core\app_status.py` 13 处、`injection\mods\storage.py` 13 处、`injection\mods\fantome.py` 12 处引用本地库 | 代码枚举 |

而 Aatrox 的形态是**按需下载**：`{skinId}.zip` 从它的 Gitee 仓库拉，本地只留被用过的那一个。它的日志证明这一步只有 2 秒级成本，且不带地图。

用户这次指定的源是 `https://github.com/HaHa8877/LeagueSkinsNew`，实测特性：

- 11.54 GB、`default_branch=main`、README 自称 Sunshine 官方库，覆盖 live 16.23。
- 目录：`skins/`（9,831 包 / 173 英雄）、`classic/`（1,807）、`PBE/`（41）、`rainbow/`（566）、`emotes/`（2,130）、`finishers/`（7）、`wards/`（265），以及各自的 `index.json`。
- `index.json`（352,305 B）结构：`{ patch, champions: { <ChampionName>: { skins: {<id>: "<显示名>"}, chromas: {...}, forms: {...} } } }`。实测 `champions.Diana.skins` = `{1:"Dark Valkyrie Diana", …, 77: …}`，共 16 个。
- 包路径：`skins/<ChampionName>/<显示名>.fantome`（空格需 percent-encode）。
- 包内：`META\info.json`（170 B，`Name/Author/Version/Description`）、`META\build.json`（16,403 B）、`META\sunshine-ltk.json`（5,418 B）、`WAD\<Champion>.wad.client`。
- wad 内容：5 个条目，**没有 `<champ>.skl/.skn`、没有 `_base.skl/.skn`、没有 `Map*.wad.client`**，靠 `data/characters/<champ>/skins/skin0.bin`（8,323 B）重定向到游戏内已有资源。

> 结论：换源不只是"换一个 URL"，而是**把"皮肤是本地资产"这件事从产品里去掉**。本地扫描正是重包的来源，也是 8–16 s 的来源。

## User Scenarios & Testing *(mandatory)*

### User Story 1 - 打开就能看到能和不能用的皮肤 (Priority: P1)

用户在 Rose 里打开皮肤页，看到按英雄分组的皮肤列表（名字来自仓库 `index.json`），点一个就开始下载，下载完立刻可注入；没点过的皮肤不占磁盘。

**Why this priority**: 这是"做成 Aatrox 那种"的核心——目录来自网络、内容按需落地。没有它，其余优化都只是给旧库打补丁。

**Independent Test**: 删掉 `%LOCALAPPDATA%\Rose\skins` 整棵树与 `classic`，启动 Rose，皮肤页仍能列出英雄与皮肤名；选 Aatrox → Blood Moon，能在 ≤10 s 内下载并可注入，`%LOCALAPPDATA%\Rose` 下只多出这个包与它的构建产物。

**Acceptance Scenarios**:

1. **Given** 本机没有 `skins` 目录，**When** 启动 Rose 并进入皮肤页，**Then** 列表在 3 s 内可用，且不出现"未找到皮肤库"之类错误。
2. **Given** 列表可见，**When** 用户点一个从未下载过的皮肤，**Then** 显示下载进度，完成后该皮肤可被注入，且本地只存在这一个包。
3. **Given** 该皮肤已下载，**When** 用户再次选它，**Then** 不再发起网络请求（离线也能用）。

### User Story 2 - 本地不再有"库"这个概念 (Priority: P1)

`%LOCALAPPDATA%\Rose\skins`、`classic` 不再被枚举、统计、迁移、镜像；启动路径里没有"扫描 9,155 个包"这一步。

**Why this priority**: 用户明确要求"把寻找本地皮肤的那一套方式删除"。留着扫描，就还会有人把 4.7 GB 的重包塞回去，8–16 s 的老问题会原地复活。

**Independent Test**: 在两个目录里各放 1,000 个假 `.fantome`，启动 Rose：日志与状态里不出现任何"扫描/统计到 N 个皮肤"的记录，首启耗时与空目录一致（差异 <200 ms）。

**Acceptance Scenarios**:

1. **Given** 目录里有大量历史包，**When** Rose 启动，**Then** 不读它们、不统计、不报错。
2. **Given** 用户把某个包手工拖进界面，**When** 松手，**Then** 它被显式导入到下载缓存并可用（这是导入，不是发现）。
3. **Given** 老用户升级，**When** 首次运行，**Then** 界面明确告知"本地库不再作为皮肤来源"，并给出释放磁盘的入口。

### User Story 3 - 下载是可见、可重试、可离线的 (Priority: P1)

每次下载都有状态（排队/下载中/已完成/失败+原因），失败能重试，已下载的在断网时照常可用。

**Why this priority**: 换源把"读本地"变成"走网络"，网络失败必须是一等公民，否则用户只会看到"点了没反应"。

**Independent Test**: 断网选一个未下载皮肤 → 明确失败原因与重试按钮；恢复网络重试 → 成功。已有缓存的皮肤在断网下注入正常。

**Acceptance Scenarios**:

1. **Given** 网络不可用，**When** 用户选未下载皮肤，**Then** 5 s 内给出"网络不可用"并可重试。
2. **Given** 同一皮肤被重复请求，**When** 用户连点，**Then** 只发一次请求，其余等待同一结果。
3. **Given** 下载中断，**When** 重试，**Then** 不留下半截文件被当成可用包。

### User Story 4 - 补丁与仓库版本对得上 (Priority: P2)

`index.json` 的 `patch` 与客户端版本不一致时，界面提示"仓库是 16.23，客户端是 16.24"，但仍允许尝试。

**Why this priority**: 换源后版本错配从"用户自己装错包"变成"产品拉错包"，必须可见。

**Independent Test**: 把缓存里的 `index.json` 改成 `patch: "0.0"`，重启后皮肤页出现版本提示，且不阻塞浏览。

**Acceptance Scenarios**:

1. **Given** 仓库 patch ≠ 客户端版本，**When** 打开皮肤页，**Then** 顶部出现一条可关闭的提示。
2. **Given** 提示存在，**When** 用户仍选择某皮肤，**Then** 允许下载与注入（只是警告）。

### User Story 5 - 只是本地导入仍可用 (Priority: P2)

用户自己做的、或从别处拿到的 `.fantome`，可以显式导入并注入，但不会因此重新出现"扫描目录"的行为。

**Independent Test**: 导入一个自制包 → 出现在"已导入"分组 → 可注入；重启后仍在（因为落在缓存目录），但目录里其它未导入的包不会被发现。

**Acceptance Scenarios**:

1. **Given** 一个自制 `.fantome`，**When** 用户导入，**Then** 它可用且被标记为"本地导入"。
2. **Given** 缓存目录里另有未导入的包，**When** 重启，**Then** 它们不出现。

### Edge Cases

- 仓库里英雄目录名与 `champions.json` 的英雄名不一致（如 `Nunu & Willump`、`Wukong` 与 `MonkeyKing`）。
- 皮肤名含空格、`&`、`'`、括号 → URL 编码必须正确。
- 同名皮肤在不同英雄下重名（如 "Prestige Edition"）。
- `index.json` 拉取失败但缓存里有旧版本 → 用旧版本并提示"目录可能过期"。
- 用户选中的皮肤在仓库里已被删除（404）→ 说明"该皮肤已从仓库移除"，不是网络错误。
- 客户端版本为 PBE 或 Classic → 仓库有 `PBE/`、`classic/` 两套目录，需要按游戏模式选集合。
- 磁盘不足（<100 MB）→ 拒绝下载并说清楚。
- 已下载的包损坏（zip 校验失败）→ 删除并允许重下。
- 仓库改名/迁移 → 源地址必须可配置，不能硬编码在多处。

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: 皮肤目录 MUST 以仓库的 `index.json` 为唯一来源（英雄 → 皮肤 id → 显示名，含 chromas/forms），本地不再有"库清单"。
- **FR-002**: MUST 支持从 `https://raw.githubusercontent.com/HaHa8877/LeagueSkinsNew/<branch>/skins/<Champion>/<Name>.fantome` 下载单个包，并对路径做 percent-encode。
- **FR-003**: MUST 只下载用户实际选择（或即将注入）的包；MUST NOT 在启动、浏览、切换英雄时批量同步整个仓库。
- **FR-004**: 下载缓存 MUST 落在可清理的位置，并有字节预算与 LRU 淘汰；MUST 记录每个包的来源 URL 与下载时间，以便判断是否需要更新。
- **FR-005**: 系统 MUST NOT 在启动或任何常规路径中枚举 `%LOCALAPPDATA%\Rose\skins`、`classic`；与本地库相关的扫描、统计、迁移、镜像逻辑 MUST 被移除或改为不可达。
- **FR-006**: 首启到皮肤页可用 MUST ≤3 s（网络正常），且 MUST NOT 因缺少本地库而报错或阻塞。
- **FR-007**: 显式导入（拖入文件、菜单导入）MUST 保留：包落到同一缓存目录，并被标记来源为"本地导入"。
- **FR-008**: `index.json` 的 `patch` 与客户端版本不一致时 MUST 提示，且 MUST NOT 阻塞浏览与注入。
- **FR-009**: 下载失败 MUST 给出可区分的失败类别（网络不可用 / HTTP 4xx / HTTP 5xx / 校验失败 / 磁盘不足），并提供重试入口。
- **FR-010**: 已下载的包 MUST 在断网时可用；MUST NOT 因目录刷新失败而丢弃缓存。
- **FR-011**: 皮肤显示名 MUST 取自 `index.json`；客户端在线时 MUST 优先用客户端自己的本地化名（按补丁号缓存，客户端关着也用缓存）；两者都缺时 MUST 回退到仓库给的英文名，而不是显示 id。
- **FR-012**: 本地 MUST NOT 保存仓库全量内容；缓存体积 MUST 与"用户实际用过的皮肤"成正比。
- **FR-013**: 清空缓存后 MUST 仍能工作（重新下载），且不要求用户重装。
- **FR-014**: 同一皮肤被并发请求时 MUST 合并为一次下载。
- **FR-015**: 皮肤、`classic`、PBE、rainbow、emotes、finishers、wards 各自使用自己的索引与集合选择规则，互不覆盖。
- **FR-016**: 源地址（仓库、分支、目录模板）MUST 集中在一处配置，便于将来换源。
- **FR-017**: 已存在的 `historical`/注入链路 MUST 继续按"英雄 → 皮肤 id"工作，不依赖包在本地的旧命名。

### Key Entities

- **CatalogEntry**: 英雄名、皮肤 id、显示名、集合（skins/classic/PBE/rainbow）、chroma/form 归属、下载 URL。
- **Package**: 本地缓存的一个 `.fantome`，字段：来源 URL、sha256、字节数、下载时间、来源种类（remote / imported）、状态（ok / partial / corrupt）。
- **DownloadJob**: 皮肤 id、目标路径、状态机（queued → fetching → verifying → done / failed(kind)）、重试次数。
- **CatalogSnapshot**: `patch`、抓取时间、来源 URL、包数；过期标记。

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: 冷启动到皮肤页可交互 ≤3 s（网络正常），且与本地库是否存在无关。
- **SC-002**: 已缓存皮肤从点击到可注入 ≤1.5 s；未缓存且包 ~0.5 MB 时 ≤10 s。
- **SC-003**: 用新源包构建 overlay ≤4 s，overlay 内 `Map*.wad.client` 数量为 0（Aatrox / Diana 实测 1.5–4 s、0 地图）。
- **SC-004**: `%LOCALAPPDATA%\Rose` 在只玩过 5 个皮肤时 ≤800 MB（含构建缓存），且不再出现 4 GB 级 `skins` 目录。
- **SC-005**: 在完全没有本地库的机器上，浏览→下载→注入全链路可用率 100%。
- **SC-006**: 下载/目录失败 0 例静默：每次失败都有可见状态与原因。
- **SC-007**: 断网时已缓存皮肤注入成功率 100%。
- **SC-008**: 卸载后除缓存目录外无残留。

## Assumptions

- 仓库可公开只读访问（无需 token）；`raw.githubusercontent.com` 可用。
- 仓库沿用 Sunshine 的包格式（`META/*.json` + `WAD/<Champ>.wad.client`），且包不含模型文件（已实测三个包）。
- 用户的游戏是 live 16.23 系列；PBE/Classic 只在对应模式启用。
- 现有注入链路（`RoseCslol.exe`）接受任意 `.fantome` 路径，不需要改格式。
- 允许把"本地库"降级为"用户显式导入"，而不是完全禁止本地包。
- 网络代理由系统/客户端处理，产品不自带代理配置。

## Dependencies

- 仓库索引：`index.json`、`classic/index.json`、`PBE/index.json`、`rainbow/index.json`、`emotes-index.json`、`finishers-index.json`、`wards-index.json`。
- 现有下载器代码（`utils\download\skin_downloader.py`、`smart_skin_downloader.py`、`repo_downloader.py`）目前指向 `darkseal-org/lol-skins`，需要改为可配置源或替换。
- 现有本地库消费方（`state\core\app_status.py`、`injection\mods\storage.py`、`injection\mods\fantome.py`、`injection\core\injector.py`、`utils\core\paths.py`）需要逐一改口径。

## Out of Scope

- 自建/镜像仓库、P2P 分发。
- 皮肤预览图与视频的托管：仓库里的包不含图片，旧图源（`darkseal-org/lol-skins`）已全部 404，产品目前不提供缩略图（见 research R-preview）。
- 皮肤授权与账号体系。
