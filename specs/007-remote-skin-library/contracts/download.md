# Contract: download（下载）

## C1 — URL 模板

```
父皮肤: {rawBase}/{repo}/{branch}/skins/{Champion}/{DisplayName}.fantome
变体:   {rawBase}/{repo}/{branch}/skins/{Champion}/{DisplayName}/{VariantName}.fantome
```

- 每个路径段单独 `quote(seg, safe='')`，再以 `/` 连接（空格→`%20`，括号→`%28`/`%29`，`'`→`%27`，`&`→`%26`）。
- `Champion` 用 catalog 键名原样；不得替换成客户端别名。

## C2 — 请求

- `GET`，`User-Agent: Rose/<version>`，`Accept: application/octet-stream`。
- 超时：连接 10 s、读取 30 s；`500 ≤ status < 600` 重试 1 次（800 ms）。
- 不跟随 `3xx` 到非 `rawBase` 的域；出现则按 `http-4xx` 处理并记录目标域。
- 代理沿用系统设置（不读取 `HTTP_PROXY` 之外的配置，不写任何代理）。

## C3 — 落地

1. 写 `<target>.part`（流式，边写边计数）。
2. 完成后算 `sha256` 与 `bytes`，写入 `PackageRecord`。
3. 原子 `os.replace` 到 `<target>`；失败删除 `.part`。
4. `ResolveFantome` 只认 `.fantome`，所以 `.part` 期间注入器不会读到半成品。

## C4 — 失败分类（必须可区分）

| `failureKind` | 触发 | UI 文案要点 |
| --- | --- | --- |
| `offline` | DNS/连接失败、`requests.ConnectionError` | 网络不可用，可重试 |
| `http-4xx` | 404/403/410 等 | 该皮肤可能已从仓库移除（404）/ 无权限（403） |
| `http-5xx` | 500/502/503 | 仓库暂时不可用，稍后重试 |
| `checksum` | zip 打不开或 `sha256` 与记录不符 | 下载内容损坏，已删除，可重下 |
| `no-space` | 写盘 `OSError(ENOSPC)` 或剩余空间 < 100 MB | 磁盘不足 |
| `unknown` | 其它 | 附原始异常类型 |

禁止把 `4xx` 报成"网络不可用"，也禁止静默（每次都必须在 `DownloadJob` 留下终态）。

## C5 — 并发合并

- 键 `(champId, skinId, variant)`；同键并发只有一个 `fetching`，其余 `await` 同一结果。
- 不同键允许并行，上限 3 条连接。
- 取消：UI 关闭或切换英雄时取消未开始的 `queued` 任务；`fetching` 允许完成并保留缓存。

## C6 — 去重与复用

- 目标文件已存在且 `state == ok` 且大小与记录一致 → 直接 `done`，不发请求。
- 记录存在但文件缺失 → 视为未下载，重新拉取并覆盖记录。

## C7 — 与注入链路

- 下载完成只写缓存，不触发构建；构建仍由注入器的 `push`/`--test`/hover 预取发起。
- 下载失败不得删除已存在的旧包（宁可继续用旧版本，也不要让用户"点了反而没了"）。

## C8 — 可观测

每次下载必须留下一条日志：`skinlib: fetch {champ}/{skin}{variant?} -> {bytes} B in {ms} ms ({url})` 或 `skinlib: fetch failed {champ}/{skin}{variant?}: {failureKind} ({reason})`。
