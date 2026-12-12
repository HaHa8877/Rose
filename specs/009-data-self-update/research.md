# Phase 0 Research: 官方 Rose 1.6.3 的数据自更新能力

所有结论来自 2026-12-12 在本机的实测（`D:\cslol\Rose` = 作者官方 1.6.3，101.5 MB / 1,207 文件；`Rose.exe` 7,883,384 B；`_internal` 为 PyInstaller + python313 + numpy 2.5.4）。

---

## R1 — 1.6.3 换肤不需要皮肤包，因此没有"皮肤库"要更新

**Decision**: 本规格不包含皮肤内容的分发。

**Rationale**: 实测 `_internal\injection` 只有 `wadalign` 与 `mods_map.json`（153 B），安装目录里没有任何皮肤库；`injection/wadalign/` 的 13 个模块里没有任何下载代码（`requests|urllib|socket` 零命中），也没有进程操作（`OpenProcess|SuspendThread|VirtualAllocEx|CreateRemoteThread|WriteProcessMemory|LoadLibrary|SetWindowsHookEx` 零命中）。WadAlign 的做法是把**游戏本地已有的皮肤资源**（未购买也在磁盘上）按槽位重指向到 base 位置，所以"能不能用某皮肤"只取决于客户端是否已有该资源与 id。

**Alternatives considered**: 复用 007 的远程皮肤库（`skins\` 153.5 MB / 9,232 文件仍在本机残留）。否决理由：那是我们自己构建的 cslol 版本的输入格式（`.fantome`），1.6.3 根本不读它；继续提供等于维护一条死路径。

---

## R2 — 会过期的只有四类静态数据（实测清单）

**Decision**: 只维护下列四类，其余交给 1.6.3 自己。

| 数据 | 实测位置与体积 | 内置依据 |
|---|---|---|
| 21 语言皮肤表 | `%LOCALAPPDATA%\Rose\resources\<locale>\skin_ids.json`，388,308–687,084 B × 21，全部 12-10 23:19 | 安装时快照 |
| 路径哈希（9 分片） | `hash_updater_state.json` 里 9 个 ETag | 已有增量机制 |
| 槽位池 | `_internal\injection\wadalign\host_slots.json` 240,466 B / 3,185 条 | `generated: 2026-12-09` |
| TOC 索引 | `%LOCALAPPDATA%\Rose\wadalign\index\<wad>.<toc短哈希>.idx`，空 wad 13 B、有内容 5,725–41,045 B | 按 wad 的 TOC 哈希命名，自动失效 |

**Rationale**: `wadalign\{plans,originals.pack}` 是运行态缓存与原字节备份，由 1.6.3 自己管理（`recover_at_startup` 会还原），不需要外部干预。

**Alternatives considered**: 连 `plans` 一起清空以"保证干净"。否决理由：`plans` 是"约十分之一秒"复用的来源，清空等于让下一次选人变慢，且没有任何正确性收益。

---

## R3 — 皮肤表的格式与生成方式

**Decision**: 按 1.6.3 现有格式逐语言重建，键是官方 skin id 的十进制字符串，值是本地化显示名。

**Rationale**: 实测 `resources\zh\skin_ids.json`（433,030 B）内容为 `{"1000":"黑暗之女","1001":"哥特萝莉 安妮","1002":"小红帽 安妮",…}`。键 `1000` = 英雄 1（安妮）的 base 皮肤，即 `championId*1000 + skinNumber`，与数据源的 id 编码完全一致，可直接映射。21 个语言目录名（`ar cs default de el en es fr hu id it ja ko pl pt ro ru th tr vi zh`）与客户端 locale 不是一一对应（客户端是 `zh_CN`，目录是 `zh`），必须用显式映射表。

**Alternatives considered**: 保留 id 让 1.6.3 自己显示。否决理由：`skin_ids.json` 就是它唯一的名字来源，缺条目时列表里显示的是 id，等于新皮肤不可用。

---

## R4 — 数据源矩阵（CommunityDragon）

**Decision**: 全部数据来自 CommunityDragon 一处，四个入口。

| 用途 | 入口 | 实测 |
|---|---|---|
| 当前补丁号 | `raw.communitydragon.org/latest/content-metadata.json` | `{"version":"16.24.8469498+branch.releases-16-24.content.release"}`，200 |
| 皮肤 id/名字（默认语言） | `.../plugins/rcp-be-lol-game-data/global/default/v1/skins.json` | 6,652,697 B，200，每项含 `id/name/isBase/loadScreenPath/chromaPath/skinLines` |
| 皮肤 id/名字（本地化） | `.../global/<locale>/v1/skins.json` | `zh_cn` 实测 200 |
| 路径哈希九分片 | `api.github.com/repos/CommunityDragon/Data/contents/hashes/lol` | `hashes.game.txt.0..8` 合计 234,480,444 B |

**Rationale**: 皮肤 id 编码与补丁号都来自客户端自己的数据镜像，权威性与游戏一致；这正好解决此前"第三方仓库编号与游戏内序号不一致"的问题（266002 与 266033 曾被混用）。

**Alternatives considered**: GitHub Data 仓库只提供哈希，没有皮肤表（实测顶层只有 `hashes/` 与 `tools/`）；`global/<locale>/v1/chromas.json` 实测 404，chroma 信息只能从 `skins.json` 的 `chromaPath` 字段取。

---

## R5 — 皮肤名与"客户端仍存在但数据源暂时没有"的条目

**Decision**: 重建采用"补 + 修"，不删除。

**Rationale**: `skins.json` 是 `latest`（最新补丁）的快照，客户端可能落后一到两个补丁；此时数据源里的新 id 客户端还没有，客户端里有的旧 id 数据源可能已调整。若按数据源重建全表，会出现"客户端读到不存在的 id"与"客户端已有的皮肤从列表里消失"两种退化。做法是：以数据源为准更新与新增，保留客户端侧多出的条目并在报告里单列（FR-010）。

**Alternatives considered**: 完全以数据源覆盖。否决理由：会让落后补丁的客户端丢皮肤，属于用户可感知的退化。

---

## R6 — 哈希必须复用 1.6.3 已有的增量机制

**Decision**: 只读它的 ETag 状态（`hash_updater_state.json`）判断是否需要重下，不重复实现下载器。

**Rationale**: 实测该文件已保存 9 个分片的强 ETag（`W/"feff77f65c…"` 形式）——说明 1.6.3 自己就在做条件请求。我们的工具再下载一遍 223.6 MB 是纯浪费，且两条下载路径会互相覆盖。所以本工具对哈希只做"读状态 + 报告新鲜度"，需要新哈希时由槽位池重建那一步按需拉取到临时目录、用完即删。

**Alternatives considered**: 我们自己维护一份合并后的 `hashes.game.txt`（006 曾这么做，233,920,134 B / 2,343,515 行）。否决理由：1.6.3 不读合并表，它读的是自己的状态与分片，维护一份它不用的副本没有任何收益。

---

## R7 — 槽位池重建外包给上游生成器

**Decision**: 调 `scripts/build_host_slots.py`（随上游 MIT 源码），把 `--hashes <临时合并表> --game <实际安装路径>` 交给它，产物经自检后写入唯一例外位置。

**Rationale**: 生成器需要 `GLOBAL_BORROW_SLOTS`、`prop_strings`、`wad_toc_file` 三个内部依赖，以及"借某类槽位曾导致游戏加载崩溃"这类经验记录在注释里（`assets/maps/particles/tft/` 那条）。自己重写等于重新踩一遍这些坑。生成器输出 3,185 条路径，与现装池一致。

**Alternatives considered**: 自己从游戏 wad 里挑空槽。否决理由：槽位可用性判定涉及 TFT/Loot 槽的实际引用情况，上游已用实测排除了一批危险槽位。

---

## R8 — 写入边界：Rose 数据目录 + 一个显式例外

**Decision**: 默认只写 `%LOCALAPPDATA%\Rose`；写 `_internal\injection\wadalign\host_slots.json` 需要 `--allow-install-dir`，并强制备份。

**Rationale**: 皮肤表与索引在数据目录，随便写；槽位池在安装目录，且**必须**写在那里（1.6.3 从 `_internal` 读它）。这一处只能是例外，因此按宪法 III/IV 的要求做成：显式开关 + 写前备份 + 缺权限时明确失败（而不是静默只更新一半）+ 回滚覆盖。

**Alternatives considered**: 尝试用启动参数或环境变量指向数据目录里的槽位池。否决理由：1.6.3 是打包程序，没有这种入口；伪造一个只会变成"看起来改了但没生效"。

---

## 未决项（留给实现阶段验证）

- **U1**: 21 语言目录里 `default` 与 `en` 的差别（两份都 388,3xx B，差 9 B）——重建时是否两份都要写。
- **U2**: `resources\` 下是否有 1.6.3 会校验的摘要文件（目前只见到 21 个目录，没有 manifest）。
- **U3**: 槽位池重建期间 1.6.3 正在运行的影响（它是启动时读一次还是每次读）；未知，因此实现时按"游戏在跑就拒绝"处理，与补丁写入同一闸门。
