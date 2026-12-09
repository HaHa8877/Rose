# Requirements Checklist — 007 远程皮肤库

## 完整性

- [x] 每个用户故事都可独立测试，且有 Given/When/Then 验收场景
- [x] 每条 FR 都能映射到至少一个验收场景或 SC
- [x] 边界情况覆盖命名怪异、URL 编码、重名、404、版本错配、磁盘不足、包损坏、换源
- [x] 明确列出"要删的东西"（FR-005）与被保留的例外（FR-007 显式导入）
- [x] Out of Scope 写清了不做什么（自建仓库、预览托管、账号体系）

## 事实核对（本次实测，非推断）

- [x] 仓库体积 11.54 GB、分支 `main`、`skins/` 9,831 包 / 173 英雄（README + API）
- [x] `index.json` 352,305 B，结构 `{patch, champions.<Name>.{skins,chromas,forms}}`
- [x] `champions` 用 `MonkeyKing`、`Nunu`（`Wukong` 不存在）——已写进边界情况
- [x] `classic/index.json`、`PBE/index.json`、`rainbow/index.json` 均 HTTP 200
- [x] 包内只有 `META/{info,build,sunshine-ltk}.json` + `WAD/<Champ>.wad.client`
- [x] 包内无 `.skl/.skn`、无 `Map*.wad.client`（Aatrox 两包、Diana 一包）
- [x] 构建实测：Aatrox 4,141 ms 冷 / 1,562 ms 热、Diana 3,866 ms，overlay 0 地图
- [x] 对照：旧库同英雄 12,661–13,161 ms（先生成 3,391 MB 地图再删）
- [x] 本地库 4,045.5 MB / 9,155 包，其中 9,029 个重包

## 判据

- [x] 可测试：SC 全部是数值或可枚举结果（≤3 s、≤1.5 s、≤800 MB、0 地图、100%）
- [x] 不自相矛盾：保留本地导入（FR-007）与删除本地扫描（FR-005）不冲突——前者是显式动作，后者是自动发现
- [x] 不预设实现：FR 只约束行为（来源、缓存、失败类别），不指定目录名与类名
- [x] 可回滚：FR-016 要求源地址集中配置，换回旧源只需改一处
