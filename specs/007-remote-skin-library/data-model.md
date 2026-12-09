# Data Model: 007 远程皮肤库

## CatalogSnapshot

一份仓库目录的本地快照。

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `collection` | str | `skins` / `classic` / `pbe` / `rainbow` / `emotes` / `finishers` / `wards` |
| `patch` | str | `index.json` 的 `patch`，例如 `"16.23"` |
| `sourceUrl` | str | 抓取时用的完整 URL |
| `fetchedAt` | iso8601 | 抓取时间（UTC） |
| `etag` | str? | HTTP ETag，用于条件请求 |
| `bytes` | int | 原始 JSON 字节数（实测 skins 352,305 B） |
| `champions` | dict[str, ChampionEntry] | 键是 catalog 侧英雄名（`MonkeyKing`、`Nunu`） |

不变量：`fetchedAt` 与 `patch` 必须同时存在；`champions` 为空时快照视为坏，回退到上一个好快照。

## ChampionEntry

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `name` | str | catalog 键名 |
| `skins` | dict[int, SkinEntry] | 每个 id 对应一个**可下载包** |
| `chromas` | dict[int, dict[int, str]] | 父皮肤 id → {chromaId: 名}；**不是独立包**，见下 |
| `forms` | dict[int, dict[int, str]] | 父皮肤 id → {formId: 名}，formId 在 9xx 段 |

## SkinEntry

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `skinId` | int | 例如 `266033` 拆成 champ 266 / skin 33；catalog 里是 `33` |
| `displayName` | str | `"Blood Moon Aatrox"`，同时是**包文件名**（去 `.fantome`） |
| `packagePath` | str | `skins/<Champion>/<displayName>.fantome` |
| `chromaPackages` | dict[int, PackageRef] | chromaId → 子目录里的包（`skins/<Champion>/<displayName>/<chromaName>.fantome`） |
| `formPackages` | dict[int, PackageRef] | 同上，form 用 |

**实测依据**：`skins/Aatrox` 有 9 个 `*.fantome` 与 7 个同名目录；目录里是变体包（`Blood Moon Aatrox/Paragon.fantome` 462,311 B、`DRX Aatrox/Elite.fantome` 458,531 B）。所以"父皮肤 = 一个包，chroma/form = 子目录里的另一个包"，两者都可独立下载。

## PackageRecord

缓存里一个已落地的包。

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `champId` / `skinId` | int | 与注入器一致 |
| `variant` | str? | `null`=父皮肤；否则 `chroma:<id>` / `form:<id>` |
| `path` | str | `skins\<champId>\<skinId>\<skinId>.fantome`（浅层）；变体写 `<skinId>-<variant>.fantome` |
| `url` | str | 来源 URL（本地导入时为 `import:<原文件名>`） |
| `sha256` | str | 落地后计算 |
| `bytes` | int | 文件大小 |
| `fetchedAt` | iso8601 | 下载完成时间 |
| `kind` | enum | `remote` / `imported` |
| `state` | enum | `ok` / `partial` / `corrupt` |
| `lastUsedAt` | iso8601 | LRU 依据 |

不变式：`state == ok` 时 `sha256` 必存在且与文件一致；`partial` 的文件名以 `.part` 结尾，永不被注入器看到（`ResolveFantome` 只认 `.fantome`）。

## DownloadJob

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `key` | tuple | `(champId, skinId, variant)`，并发合并的键 |
| `state` | enum | `queued` → `fetching` → `verifying` → `done` / `failed` |
| `failureKind` | enum? | `offline` / `http-4xx` / `http-5xx` / `checksum` / `no-space` / `unknown` |
| `attempts` | int | 重试次数（默认 2 次，指数退避 300/900 ms） |
| `bytesDone` / `bytesTotal` | int | 进度 |
| `result` | PackageRecord? | 成功时的记录 |

状态转移：

```
queued ──▶ fetching ──▶ verifying ──▶ done
             │             │
             └─▶ failed ◀──┘        (failureKind 决定 UI 文案与是否可重试)
```

`failed` 可回到 `queued`（用户点重试）；`done` 为终态。

## SourceConfig

| 字段 | 默认值 | 说明 |
| --- | --- | --- |
| `repo` | `HaHa8877/LeagueSkinsNew` | |
| `branch` | `main` | |
| `rawBase` | `https://raw.githubusercontent.com` | 便于换镜像 |
| `skinDir` | `skins` | |
| `catalogPath` | `index.json` | |
| `cacheBudgetBytes` | `1_500 * 1024 * 1024` | LRU 上限 |

变体 URL 模板（两种形状，实测）：

```
父皮肤: {rawBase}/{repo}/{branch}/{skinDir}/{Champion}/{DisplayName}.fantome
变体:   {rawBase}/{repo}/{branch}/{skinDir}/{Champion}/{DisplayName}/{VariantName}.fantome
```

两段都必须做 percent-encode（`Blood Moon Aatrox` → `Blood%20Moon%20Aatrox`；`Prestige Blood Moon Aatrox (2022)` 还要编码括号）。
