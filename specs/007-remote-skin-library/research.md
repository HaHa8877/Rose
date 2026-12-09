# Research: 007 远程皮肤库

所有数字都是 2026-12-09 在本机实测，不是推断。

## R1 — 仓库与索引的真实结构

`GET /repos/HaHa8877/LeagueSkinsNew`：`private=false`、`default_branch=main`、`size=12,101,046 KB`（11.54 GB）、`pushed_at=2026-11-23T22:07:28Z`、desc "League of Legends and League Classic .fantome packages: skins, chromas, emotes and wards. Built for Sunshine."

顶层：`.github/`、`.gitignore`、`PBE/`、`README.md`(6,516 B)、`classic/`、`emotes-index.json`(284,633 B)、`emotes/`、`finishers-index.json`(1,693 B)、`finishers/`、`index.json`(352,305 B)、`rainbow/`、`skins/`、`wards-index.json`(30,212 B)、`wards/`。

README 给出的规模：skins 9,831（173 英雄）、rainbow 566（151 英雄）、PBE 41、classic 1,807（86 英雄）、emotes 2,130、finishers 7、wards 265；"Updated for live patch 16.23, with PBE 16.24 packages prepared for live"。

`index.json` 顶层只有两个键：`patch`、`champions`。`champions.<Name>` 有 `skins` / `chromas` / `forms` 三个字典，值是**显示名**：

```json
"champions": { "Diana": { "skins": { "1": "Dark Valkyrie Diana", "2": …, "77": … }, "chromas": {...}, "forms": {...} } }
```

实测 `champions.Diana.skins` 16 项、`chromas` 9 项（2,12,18,27,37,47,54,64,76）。

**命名坑（实测）**：`champions` 里是 `MonkeyKing`、`Nunu`；`Wukong` **不存在**。所以英雄名不能从 LCU 的 `alias` 直接拼，必须先用现有 `champions.json` 做映射，映射不到再按 catalog 里的键名顺序兜底。

`classic/index.json`、`PBE/index.json`、`rainbow/index.json` 均 HTTP 200（已实测）。

## R2 — 包内容与构建成本

三份实测（`Expand-Archive` 后 `--wad-info` / `--wad-read`）：

| 包 | 大小 | wad | 条目 | `.skl/.skn` | 地图 |
| --- | --- | --- | --- | --- | --- |
| `skins/Aatrox/Blood Moon Aatrox.fantome` | 462,249 B | `Aatrox.wad.client` 460,546 B | 5 | 无 | 无 |
| `skins/Aatrox/DRX Aatrox.fantome` | 458,470 B | 455,903 B | 5 | 无 | 无 |
| `skins/Diana/Dark Valkyrie Diana.fantome` | 153,476 B | 150,310 B | 4 | 无 | 无 |

包内固定四件：`META\info.json`（170 B，`Name/Author/Version/Description`）、`META\build.json`（16,403 B 或 11,374 B）、`META\sunshine-ltk.json`（5,418 B 或 1,233 B）、`WAD\<Champion>.wad.client`。

内容靠 `data/characters/<champ>/skins/skin0.bin`（8,323 B）把资源重定向到游戏内已有的目标皮肤。

用 Rose 构建（`--test`）：Aatrox 4,141 ms 冷 / 1,562 ms 热、Diana 3,866 ms，overlay 都是 2 文件、**0 张地图**。对照旧库重包：`64/64072` 12,661 ms、`131/131001` 13,161 ms，日志 `overlay: dropped 3,390 MB of unmodified map wads`。

⇒ 换源直接消灭 8–16 s 那条路径，不需要再动 `mod-tools` 的映射逻辑。

## R3 — 注入器怎么找包（决定缓存布局）

`cslol-bridge\injector\RoseCslolInjector.cs` 的 `ResolveFantome(int championId, int skinId)`：

- 先试 `%LOCALAPPDATA%\Rose\skins\<champId>\<skinId>\<skinId>.fantome`；
- 再试 bundle 深层 `skins\<champId>\<bundle>\<skinId>\<skinId>.fantome`。原注释记录：历史上 1,966 个浅层、7,189 个深层，只读浅层会让 78% 的库"看起来没下载"。

⇒ 下载直接把包写到**浅层**规范路径即可，C# 零改动；深层路径继续作为历史残留兼容。

## R4 — 现有下载器指向别的源

- `utils\download\skin_downloader.py`（11,091 B）：`repo_url = "https://github.com/darkseal-org/lol-skins"`，`get_repo_contents` / `download_champion_skins` / `download_all_skins` / `cleanup_old_skins` / `download_skins_on_startup`。
- `utils\download\smart_skin_downloader.py`（14,913 B）：同源，带 `_wait_for_rate_limit`、`_handle_rate_limit_response`、批量请求。
- `utils\download\repo_downloader.py`（9,219 B）：`sync_from_manifest` / `download_incremental_updates` / `get_skin_stats`，走 manifest。
- `utils\download\skin_sync.py`：有 `scan()`（277 行）等文件系统扫描。

这些实现与 007 的源、目录结构、命名规则都不同（`darkseal-org` 的包与 Sunshine 包不是同一种产物）。**保留两套会让"为什么这个包快那个慢"重新变成谜**，因此按 plan 的 D5 下线前两个，`repo_downloader` 仅保留给"导入目录"。

## R5 — 本地库的消费方（要改口径的地方）

`Select-String -Pattern 'skins_dir|get_skins_dir|skins_root|scan_skins|SKINS_DIR|fantome'` 的命中集中在：

| 文件 | 命中 | 现状 |
| --- | --- | --- |
| `injection\mods\storage.py` | 13 | 包存取与统计 |
| `state\core\app_status.py` | 13 | "本地库 N 个皮肤"的统计口径 |
| `injection\mods\fantome.py` | 12 | 解析/校验 fantome |
| `injection\overlay\cslol_manager.py` | 11 | 构建前解析包路径 |
| `injection\mods\manifest.py` | 11 | manifest |
| `injection\core\injector.py` | 9 | 注入入口 |
| `utils\core\paths.py` | 5 | `get_skins_dir()`、`classic_dir`（296 行） |
| `ui\chroma\preview_manager.py` | 5 | 预览取包 |
| `utils\download\*.py` | 20 | 三个下载器 |

`app_status.py` 与 `paths.py` 是"库口径"的入口，其余多为路径消费者，改口径后不必逐个重写。

## R6 — 皮肤名从哪来

catalog 的显示名是英文（`Dark Valkyrie Diana`）。现有 `threads\utilities\skin_name_resolver.py` 走 LCU 拿内建名（中文）。

取舍（2026-12-10 定案）：**主标题即名字，走"客户端本地化名 > catalog 英文名"**。客户端名按补丁号缓存在 `cache/names/names-<patch>.json`，所以关着客户端也是同一种语言；缓存过期或客户端不认识这只皮肤时回落 catalog 名。**不显示 id**：行只在映射不到 game id 时才整条跳过。

## R7 — 版本错配

`index.json.patch = "16.23"`；客户端版本可从 `LeagueClientUx` 进程或 lockfile 取。策略：不一致时在皮肤页顶部给一条可关闭提示（`spec FR-008`），不阻塞——因为 Sunshine 的包是按资源哈希重定向的，跨一个小版本通常仍可用，硬拦会造成"明明能用却不让用"。

## R8 — 并发合并

用户连点、或 hover 预取与点击同时发生时会重复请求同一个包。做法：`downloader` 内维护 `dict[(champ,skin)] -> Future`，第二个请求 await 第一个的结果；下载先写 `*.part`，校验 sha256 后原子改名。

## R9 — 磁盘预算

现状：本地库 4,045.5 MB（`skins`）+ 640.4 MB（`classic`）。新方案默认预算 **1,500 MB**，LRU 按"最后使用时间"淘汰，且**永不淘汰当前注入中的包与 `historical` 记着的包**。已实测构建缓存（overlay/work/live）在 007 之前已被压到 ~740 MB（006 T011/T046），两者相加仍在 2.5 GB 内，远低于旧库的 4.7 GB。

## R10 — 待验证（写进 tasks 的前门）

1. `skins\` 目录里 173 英雄名与 `champions.json` 的 id→name 映射是否 100% 覆盖（`MonkeyKing`/`Nunu` 已确认是 catalog 侧名）。
2. `raw.githubusercontent.com` 在本机需走代理（实测直连 `000`，代理 200）——产品不能自带代理，但要给"网络不可用"的准确分类，而不是把 407 当 404。
3. `META\sunshine-ltk.json` 是否含必要元数据（LTK 补丁器用），若 006 的链路不读它则忽略。
4. 同一皮肤在 `PBE/` 与 `skins/` 同时存在时的优先级。
5. 用户点了 `chroma`（如 Diana 64 的 2/12/18…）时，是下载父皮肤包再选 chroma，还是 catalog 里有独立条目——需实测 `index.json` 的 `chromas` 是否含独立下载名。
## R11 — 预览图没有来源（2026-12-10）

旧图源 `darkseal-org/lol-skins` 已退役：`skins/<champ>/<skin>/<skin>.png`、`splash.png` 全部 404；`HaHa8877/LeagueSkins{,New}`（main 与 master）与 `Alban1911/LeagueSkins` 各命名也全部 404。包本身只有 `WAD/<Champ>.wad.client` + `META/info.json`，**没有图片**。本机仅 42 张旧图（`skins\<champ>\<full>\<full>.png`）。

结论：`ensure._fetch_preview` 改成"有本地图就用，没有就不请求"，默认关闭网络取图；`ROSE_PREVIEW_FETCH=1` 保留给将来有源时。要真缩略图只有两条路：客户端在线读 `/lol-game-data/assets/v1/champion-splashes/<champ>/<skin>.jpg`，或换一个新图源。**不显示假图、不显示占位**是当前选择。