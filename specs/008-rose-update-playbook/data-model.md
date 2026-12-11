# Data Model: 008 Rose 更新手册

全部持久化结构都带 `schema` 整数；算法变了就 +1，旧结构按"不存在"处理（宪法 III）。

## PatchState — 补丁归属

| 字段 | 类型 | 说明 |
|---|---|---|
| `schema` | int | 当前 `1` |
| `patch` | str | 形如 `16.24`；取自客户端可执行文件版本前两段 |
| `client_exe` | str | 实际读的路径（`…\LeagueClient\LeagueClient.exe`） |
| `exe_version` | str | 原始四段版本 `16.24.847.876` |
| `observed_at` | iso8601 | 读取时刻 |
| `locale` | str\|null | `zh_CN` 等；来源 `config.ini` → LCU → `null` |
| `locale_wads` | list[str] | 该英雄目录里实际存在的语言 wad 名单（用于暴露"两份并存"） |

**不变量**：`patch` 只能由文件版本推出，不接受手填；`locale=null` 时 `status` 必须显式说明"语言未知，台词落点不可判"。

## DataSource — 一项会过期的数据

| 字段 | 类型 | 说明 |
|---|---|---|
| `schema` | int | `1` |
| `key` | str | `slot_pool` / `index_cache` / `plans` / `names` / `catalog` |
| `path` | str | 本地落点（目录或文件） |
| `kind` | enum | `file` / `dir` / `derived` |
| `bound_to` | enum | `patch` / `package` / `upstream` |
| `fingerprint` | str | 该数据的现状指纹（行数 / 文件数 / 字节数 / TOC 短哈希） |
| `state` | enum | `current` / `stale` / `missing` / `unreachable` / `skipped` |
| `detail` | str | 人话原因，失败时必填 |
| `refresh` | str | 可复制的刷新命令 |

**状态语义**：`unreachable`（网络拿不到）与 `stale`（拿到了但比本地新）是两件事，报告里不得合并。

## SlotPool — 可借槽位

| 字段 | 类型 | 说明 |
|---|---|---|
| `schema` | int | `1` |
| `generated` | date | 上游写入的日期 |
| `count` | int | 实测 `3,185` |
| `valid_ratio` | float | 在当前 `Global.wad.client` 里真实存在且可借的比例（抽检或全量） |
| `verdict` | enum | `fine` / `thin` / `rebuild` — `fine` ≥95%，`thin` 50–95%，`rebuild` <50% 或文件缺失 |

**判据**：`verdict` 只看"能用的比例"，不看日期。日期只进报告，不参与判定（R2）。

## DirtyState — 游戏里是否还留着补丁

| 字段 | 类型 | 说明 |
|---|---|---|
| `schema` | int | `1` |
| `pack_present` | bool | `originals.pack` 是否存在 |
| `pack_bytes` | int | 实测基线 `588,718` |
| `wads` | list[WadRecord] | 每个被记录过的 wad |
| `consistent` | bool | 全部记录与当前 TOC 一致 |
| `verdict` | enum | `clean` / `applied`（一致，说明补丁还在游戏里）/ `orphaned`（不一致，必须还原或放弃） |

`WadRecord`：`game`（wad 名）、`toc_sha256`（记录时的 TOC 校验）、`size`、`slots`（槽位数）、`now_toc_sha256`、`match`（bool）。

## SelfCheckReport — 只读自检结果

| 字段 | 类型 | 说明 |
|---|---|---|
| `schema` | int | `1` |
| `package` | str | 用的皮肤包路径 + 字节数 |
| `patch` | str | 构建时认定的补丁 |
| `wads` | int | 计划触及的 wad 数（实测 5） |
| `slots` | int | 槽位总数（实测 6） |
| `patch_bytes` | int | 补丁净字节（实测 `866,775`） |
| `build_ms` | int | 构建耗时（冷 `1,269` / 热 `408`） |
| `wrote_game` | bool | 必须为 `false` |
| `game_unchanged` | bool | 前后 size + mtime 全等 |
| `verdict` | enum | `ok` / `failed` / `skipped` |

## UpgradeReport — 跟版记录

| 字段 | 类型 | 说明 |
|---|---|---|
| `schema` | int | `1` |
| `from_version` / `to_version` | str | `1.6.2 → 1.6.3` 之类 |
| `commits` / `files` | int | 上游差异计数（实测一次 `27 / 212`） |
| `touched_vendored` | list[str] | 只应包含 `injection/wadalign/**`、`scripts/build_host_slots.py` |
| `removed_deps` | list[str] | 我们依赖但上游已删（历史：`loadingname/`、`hash_updater.py`、`windows_account.py`） |
| `version_sites` | list[{site,value,match}] | 三处版本号及是否一致 |
| `rollback_tag` | str | 回退标记名 |

## UpdateReport — 一次刷新的总报告

`{schema, at, patch, sources: [DataSource], slot_pool: SlotPool, dirty: DirtyState, self_check: SelfCheckReport|null, manual_todo: [str], elapsed_ms}`

**不变量**：`manual_todo` 只装"必须人决定"的项（重建槽位池、改版本号）；能自动的项出现在 `sources` 里并带 `refresh` 命令。二者不得混（FR-017）。
