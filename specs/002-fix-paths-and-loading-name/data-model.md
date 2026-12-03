# Phase 1 Data Model — 002-fix-paths-and-loading-name

三个实体，全部为运行时结构（无数据库）。落盘物只有 `pending.json` 与缓存目录名。

## E1 `PathProfile`

解析一次的路径快照；注入器与 `--probe` 共用。

| 字段 | 类型 | 约束 | 说明 |
| --- | --- | --- | --- |
| `configPath` | string? | 必须存在才参与解析 | `%LOCALAPPDATA%\Rose\config.ini` |
| `gameDir` | string? | config `leaguepath` 指向 `<root>\Game` 或 `<root>` | 用于 `mkoverlay --game:` 与 `soundfix` 取 wad |
| `clientPath` | string? | config `clientpath`；缺省由 `gameDir` 父级推 | 用于 `lockfile` 与 locale 查询 |
| `lockfile` | string? | `clientPath\lockfile` → `<root>\LeagueClient\lockfile` → `<root>\lockfile` | 无客户端时为 null，不视为错误 |
| `toolsDir` | string | 恒可解析 | `AppDomain.BaseDirectory` |
| `pendingFile` | string | `%LOCALAPPDATA%\Rose\cslol-bridge\pending.json` | 名字握手 |
| `overlayRoot` | string | `%LOCALAPPDATA%\Rose\cslol-bridge\overlay-cache` | 缓存根 |

**Source 枚举**：`config` / `relative` / `missing`。`--probe` 输出 `key=value`；值为 `missing` 时退出码 3。

**状态转换**：`unparsed → parsed (all present)` / `parsed-partial (lockfile missing 属正常)` / `missing (config 或 gameDir 缺失)`。

## E2 `LoadingNameRequest`（`pending.json`）

| 字段 | 类型 | 约束 |
| --- | --- | --- |
| `version` | int | 必须为 `2`；其它值视为不兼容→忽略并记日志 |
| `champ` | int | >0 |
| `skin` | int | >0；`skin % 1000 == 0` 时不得生成名字 |
| `locale` | string | `zh_CN` / `en_US` / …；未知回落 `en_us` |
| `extras` | string[] | mod 目录名列表（当前 `["ROSE-LoadingName"]`）；空数组表示"名字不可用" |
| `builtAt` | ISO8601 | 用于日志与调试，不参与判定 |

**陈旧判定**：`champ` 或 `skin` 与当前请求不一致 → `pending.json ignored (stale: champ/skin mismatch)`。

**原子写**：Python 侧写 `pending.json.tmp` 后 `os.replace`；读取方容错解析失败（当作空 extras 并记 `pending.json unreadable`）。

## E3 `OverlayCacheKey`

| 组成 | 例 |
| --- | --- |
| `champ` | `266` |
| `skin` | `266033` |
| `extrasSignature` | `n<sha1(extras joined)[0..8]>`，无 extras 时为空 |

目录：`overlay-cache/<champ>/<skin>`（无 extras）或 `overlay-cache/<champ>/<skin>-n1a2b3c4d`（有 extras）。
命中条件：`<dir>\.ok` 存在且 `<dir>\DATA\FINAL\Champions` 存在。

**失效**：签名变化 → 新目录；旧目录由清理任务按"最近 3 个 champ 之外删除"或超过 10 GB 时 LRU 删除（M4 附带，非阻塞）。

## 关系

```
PathProfile 1 ── * OverlayCacheKey   （overlayRoot 下）
PathProfile 1 ── 0..1 LoadingNameRequest （pendingFile，仅当前选择有效）
LoadingNameRequest.extras ──> OverlayCacheKey.extrasSignature
```
