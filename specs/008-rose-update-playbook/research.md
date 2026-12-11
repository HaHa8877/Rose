# Research: 008 Rose 更新手册

每条都带测量；"结论"只写被证据支持的判断。

## R1 — WAD 容器常量可以直接当契约用

`injection/wadalign/wad.py` 与我们的自研读取器给出同一组值：`HEADER_SIZE = 272`、`ENTRY_SIZE = 32`、条目数在 offset 268、路径哈希 `xxh64(lower(path))`。

实测：`Aatrox.zh_CN.wad.client` TOC 起点 272、21 条；`Aatrox.wad.client` 3,087 条。上游 `build.py` 与我们的 `RoseCslolWad.cs` 独立得出同一结论。

**结论**：补丁不会改变"怎么读"，只会改变"里面有什么"。因此读取器不需要随补丁更新，槽位索引缓存也不需要迁移。

## R2 — 槽位池过期只会"容量变小"，不会写坏文件

`host_slots.json` 结构：`{about, generated, slots}`，`slots` 是 **3,185 条纯路径字符串**（例 `assets/ux/tft/outofgame/raritygems/tft_standardgem_shortmobile_bot.tex`），`generated: 2026-12-09`。

其 `about` 原文：`Each is checked against the game's table before use.` 上游 `build.py` 里对应逻辑：借槽前按路径哈希在当前 `Global.wad.client` 的 TOC 里查，查不到就跳过。

证据：本机池生成于 12-09（补丁 16.23 期间），客户端 12-11 升到 **16.24**，用户在 12-11 19:46 之后实测换肤成功。

**结论**：槽位池不是"不重建就坏"，而是"不重建就少几个可借槽"。重建的收益是容量，不是正确性——所以它可以排在 `check` 之后，而不是补丁日第一步。

## R3 — 重建槽位池的真实代价：一张 233 MB 的表 + 一次全量扫描

上游生成器 `scripts/build_host_slots.py`（100 行）：`python scripts/build_host_slots.py --hashes path/to/hashes.game.txt --game "…\Game"`。它 import `GLOBAL_BORROW_SLOTS`、`prop_strings`、`wad_toc_file`，扫描 `Global.wad.client` 的 TOC，并读非 TFT 地图 wad 与 `UI.wad.client` 的 BIN 字符串，排除"游戏其实会加载"的文件（注释记着：借 `assets/maps/particles/tft/` 曾让游戏加载崩溃）。

哈希表来源：`raw.githubusercontent.com/CommunityDragon/Data/master/hashes/lol/hashes.game.txt.{0..8}` 九个分片合并；本机现有合并结果 `injection\tools\hashes.game.txt` 233,920,134 B / 2,343,515 行（2026-11-29）。

**结论**：重建需要网络 + 约 300 MB 临时空间 + 全盘扫描时间，属于"一周一次"的操作，不适合塞进补丁日 20 分钟预算；应在 `refresh --rebuild-slots` 里显式触发，并把哈希表下到临时目录、成功后删除。

## R4 — 脏状态有明确载体：`originals.pack` + 每个 wad 的 TOC

实测数据目录：`wadalign\originals.pack` **588,718 B**；`wadalign\plans` 12 个文件共 **1,610,455 B**；`wadalign\index` 每个 wad 一个 `.idx`，空 wad 是 **13 B**（只有头部）、有内容的 5,725–41,045 B（如 `Champions_Akali.wad.client.0069775e5c5edddce0fc.idx` 41,045 B）。

文件名里带 TOC 短哈希 ⇒ 游戏更新后旧 idx 自然不命中，会重建。

`originals.pack` 没有同样机制：它是"玩家里游戏文件里现在留着我的补丁"的记录。若关机前没还原、或游戏自更新覆盖，记录与文件就会错位。

**结论**：脏状态判定 = 对 `originals.pack` 里每个 wad，比较"记录时的 TOC 校验"与"现在的 TOC 校验"。不一致 → 记录作废，必须先还原（或声明放弃），再继续。

## R5 — 版本号只有两处可读，"exe 版本资源"是空的

- `%LOCALAPPDATA%\Rose\config.ini` → `installed_version = 1.6.3`（实测）。
- `D:\cslol\Rose\Rose.exe` → `ProductVersion` / `FileVersion` / `ProductName` **全为空**（PyInstaller 没写版本资源）。
- `cslol-bridge\docs\使用与更新手册.md` → 标题含版本（我们的手册，目前写的是 1.5.10）。
- 安装包名（我们用 Inno 打的那个）→ `VersionInfoVersion`。

**结论**：规格里说的"三处一致"实际是：`installed_version`、手册标题、安装包版本。`Rose.exe` 不能作为版本来源，`version-check` 必须显式跳过它并说明原因，不能因为读不到就判失败。

## R6 — 语言 wad 在本机是两份并存的

`DATA\FINAL\Champions\` 下同时有 `Aatrox.en_US.wad.client`（101,813,121 B）与 `Aatrox.zh_CN.wad.client`（125,508,577 B）。

上游 `build.py:1236`：`locale = locales[0] if len(locales) == 1 else None`。两份并存 ⇒ `locale=None` ⇒ 本地化 VO 路径保持 `en_US` ⇒ 补丁写进 `en_US` wad。

**结论**：这是上游在"多语言共存"安装上的真实缺陷。本规格不改它，但 `status` 必须把"客户端语言 / 将写入的语言 wad / 实际有几份语言 wad"三者都打出来，让这件事在报告里可见。

## R7 — 条件请求优于 GitHub API（沿用既有实现）

`utils\download\hash_updater.py` 头注释记录了取舍：`HEAD` + `ETag` 走 `raw.githubusercontent.com`，不计入 GitHub API 的 60 次/小时；此前用 commit 查询，每次启动 9 次、文件变化时 18 次。

本机还踩过：`raw.githubusercontent.com` 解析成 `0.0.0.0`（主网卡 DNS 指向 127.0.0.1，代理没起）⇒ 必须把"解析失败/连接被拒"报成网络不可达，不能报成"已是最新"。

**结论**：`sources.py` 用 `HEAD` + `ETag`/`Last-Modified` + 本地 `state.json`；任何网络异常一律 `state=unreachable` 并保留旧值。

## R8 — 探针必须能"跳过"而不是"假绿"

006/007 期间发生过：`probe-status-hint.ps1` 因为缓存命中让"构建失败"根本没发生，断言靠历史日志通过。修法是"断言前先删缓存，让失败真的发生"。

**结论**：四个新探针各自带前置条件（游戏未运行、有皮肤包、有网络），不满足时写 `out\<probe>-skip.txt` 并 exit 0，同时在汇总里标 `skipped` 而非 `passed`。
