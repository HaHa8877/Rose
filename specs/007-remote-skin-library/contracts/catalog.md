# Contract: catalog（目录）

## C1 — 拉取

- 每个集合一次请求：`GET {rawBase}/{repo}/{branch}/{catalog}`（skins 集合 = `index.json`）。
- 必须带 `If-None-Match`（有 `etag` 时）；`304` 视为成功，复用内存快照，不重写文件。
- 超时 10 s；失败重试 1 次（间隔 800 ms）；两次失败后使用磁盘快照。

## C2 — 解析

- 顶层必须是对象，含 `champions`；缺失则该次抓取作废。
- 每个 champion 的 `skins` 必须是 `{id: 显示名}`；`chromas`/`forms` 必须是 `{父id: {子id: 名}}`，允许缺失。
- 解析出 `SkinEntry` 时，`packagePath` 用 catalog 的**原始显示名**拼接（不 trim、不改大小写），因为文件名与之逐字对应。
- 任何单个 champion 解析失败只跳过该英雄并计数，不整体失败。

## C3 — 快照

- 落盘 `%LOCALAPPDATA%\Rose\cache\catalog\catalog-<collection>.json` + 同名 `.meta.json`（patch/fetchedAt/etag/bytes）。
- 原子写：先 `.tmp` 再 `os.replace`。
- 打开时若 `meta.patch` 与 `champions` 缺失，视为坏快照，尝试上一个 `.bak`。

## C4 — 过期与版本

- `meta.patch` ≠ 客户端版本 → 目录可用，但对外暴露 `patchMismatch = true`（UI 顶部提示，不阻塞）。
- `fetchedAt` 超过 24 h 且网络可用时后台刷新一次，刷新失败不改变当前可用状态。

## C5 — 只读约定

- 目录层不得写包、不得改缓存、不得触发下载；`catalog` 只能被 UI 与 `downloader` 读取。

## C6 — 性能上限

- 冷解析 352 KB JSON ≤ 400 ms；命中 `.meta` 且未过期时 ≤ 20 ms；首启到列表可用 ≤ 3 s（含网络）。

## C7 — 命名映射

- 英雄名映射顺序：`champions.json`（id→name） → catalog 键名精确匹配 → 大小写不敏感匹配 → 失败则跳过并记一条日志。
- 已知例外：`MonkeyKing`（非 `Wukong`）、`Nunu`（非 `Nunu & Willump`）。这两个名称必须出现在映射表里，不允许硬编码在 UI 中。
