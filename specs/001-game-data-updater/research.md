# Phase 0 Research: 游戏数据自更新与独立品牌化

**Input**: [spec.md](./spec.md) | **Plan**: [plan.md](./plan.md)

Technical Context 无遗留待澄清项；下面 8 条决策覆盖全部技术选择，每条给出 Decision / Rationale / Alternatives considered。

---

## R1. 索引分发通道

**Decision**: 用自有 GitHub Release 资产分发 `data-manifest.json` 与 `hashes.game.txt.zip`；清单走 `https://github.com/<repo>/releases/latest/download/data-manifest.json`（稳定重定向），资产走清单里给出的绝对 URL。

**Rationale**: 现役实现 `utils\download\hashes_downloader.py:42 get_latest_commit_sha()` 依赖社区仓库 `CommunityDragon/Data` 的 `hashes/lol` 目录提交，等于「别人不更新，我就不能更新」——这正是用户要切断的依赖。Release 资产天然版本化、可回滚、可下架，且公开仓不限速下载（相比 GitHub API 的匿名 60 次/小时）。

**Alternatives considered**:
- *GitHub API commits*（现状）：匿名限流，且提交即发布，无法「适配完成才发」。
- *Cloudflare R2 / 对象存储*：更好，但要账号与凭据管理，本期不做服务端。
- *仓库内 git 分支 + raw 链接*：233 MB 二进制进 git 会撑爆历史，raw 不支持大文件。

---

## R2. 版本锚点：用什么判定「索引是否过期」

**Decision**: 以游戏客户端 `LeagueClient.exe` / `League of Legends.exe` 的**文件构建号**（`GetFileVersionInfo` 的 `dwFileVersionLS`）为锚点，写入清单的 `clientBuild`。

**Rationale**: 现役 `.hashes_state.json` 存的是上游 commit SHA，只能判断「上游变没变」，不能判断「我的客户端是不是升级了」。构建号在客户端升级时必变（实测 `16.23.839.6851 → 16.23.840.6595`），且本地可零成本读取（`psutil` 已有，或 `ctypes.windll.version`）。

**Alternatives considered**:
- *客户端 exe 的 SHA256*：每次热更都变（含签名/时间戳），误判率极高。
- *`Riot client` 的 `lockfile` 里的 build*：LCU 未启动时拿不到。
- *固定日期*：迟钝，且小版本热更时无法区分资源是否变化。

---

## R3. 索引产物形态

**Decision**: 发布端把 `hashes.game.txt` 打成 `hashes.game-<clientBuild>.zip`（`CompressionLevel=Optimal`），清单记录 `size`（解压后）与 `sha256`（解压后内容）。

**Rationale**: 该文件 233,920,134 B 且高度可压缩（纯十六进制文本 + 路径），zip 后约 35–45 MB，用户在 4G/家宽下可接受。校验放在**解压后内容**上，避免「压缩包换了但内容没换」导致的假更新。

**Alternatives considered**:
- *裸 txt 直发*：最简单，但每次 233 MB，流量与耗时不可接受。
- *bsdiff/xdelta 增量*：省 90%+，但要在发布端保存历史基线，且客户端首次仍需全量；本期性价比不足。
- *zstd*：压缩率略优，但要在客户端引第三方依赖（虽然 `zstandard` 已在 requirements 里，但 Python 与外部工具链双端实现风险高）。

---

## R4. 下载与替换的原子性

**Decision**: 下载到 `<tools_dir>\.incoming\hashes.game.txt.<pid>.tmp` → 校验 `size` + `sha256` → `os.replace()` 到 `hashes.game.txt` → 更新 `data-manifest.local.json`。校验失败删除临时文件，旧文件原样保留。

**Rationale**: 注入器（`RoseCslol.exe` / `mod-tools`）在对局中会读该文件，若替换不是原子操作，可能读到半截内容导致 overlay 构建失败。`os.replace` 在同卷上是原子 rename。

**Alternatives considered**:
- *直接覆盖写*：非原子，游戏进行中更新必炸。
- *双文件 + 指针文件*：更严谨，但注入器是外部二进制（`mod-tools.exe` 只认固定文件名 `hashes.game.txt`），改不了指针逻辑。
- *先改名为 `.old` 再写*：中间存在「两文件都不存在」的窗口，仍不安全。

---

## R5. 版本号单一来源

**Decision**: `config.py:26 APP_VERSION` 为唯一真源；`build-inno.ps1` 读取它并通过 `ISCC /DMyAppVersion=<ver>` 注入安装器；构建后由脚本写出 `_internal\version.json`（`{"app":"1.5.10","clientBuild":"...","builtAt":"..."}`）；`publish-release.ps1` 在发布前比较「新版本 vs Release 列表里的最高版本」，不递增则拒绝。

**Rationale**: 现状 `rose-inno.iss:1` 注释与 `#define MyAppVersion "1.5.10"` 是手工维护的第二份真源，`main\__init__.py:424 _update_registry_version()` 又在运行时把 `APP_VERSION` 写回注册表 —— 三处任一手误就会出现「安装包 1.5.10、界面 1.5.9」。脚本化派生可把一致性变成构建失败而不是事后发现。

**Alternatives considered**:
- *`setuptools_scm` / git tag 派生*：仓库是 fork 分支开发，tag 与代码不同步，易出 `1.5.10+3.gabc` 这种不适合展示的版本。
- *只保留 `.iss` 里手写*：Python 侧还要读，仍要两份。

---

## R6. 埋点存储与上报时机

**Decision**: 事件写入 `%LOCALAPPDATA%\<brand.dataDir>\telemetry\events-YYYYMMDD.jsonl`（追加写，UTF-8，单行 JSON）；单日文件上限 500 KB、保留 30 天，超限丢最旧；不做网络上报，留 `TelemetryClient.flush()` 空实现作为将来转发挂点。

**Rationale**: 用户决策「先不做服务端」。本地 JSONL 零依赖、可离线、崩溃安全（追加写 + 无重写）。四类事件体积极小（每天几十条），500 KB 上限足够且能防异常刷屏。

**Alternatives considered**:
- *SQLite*：查询方便，但引入迁移与并发写问题，收益在全量上报阶段才体现。
- *直接 POST 到公有端点*（如自建 Worker）：需账号与可用性保障，且无网络时要有队列，本期超范围。
- *写进 Rose 主日志*：日志会被用户清理，且与诊断日志混在一起难统计。

---

## R7. 品牌配置形态

**Decision**: `%LOCALAPPDATA%\<dataDir>\brand.json`，字段 `{"name","iconPath","dataDir","repo","channel"}`；`utils\branding\profile.py` 内置缺省值（当前即「Rose 换肤版 / Rose / HaHa8877/Rose」），文件缺失或字段缺失时回落到缺省。

**Rationale**: 用户要求「到最后脱离 rose 名称」，但现在就重命名目录会破坏现役安装（`%LOCALAPPDATA%\Rose\historic.json`、硬链接 `_internal\injection\tools\hashes.game.txt`、Pengu 插件目录名）。配置档让**新代码**先不硬编码，迁移动作留到独立特性。

**Alternatives considered**:
- *编译期常量*：改名要重新发版两次（旧版读不到新名）。
- *注册表*：用户态配置放注册表不利于调试与备份。
- *环境变量*：易被外部篡改，且打包后不可控。

---

## R8. 客户端开关的呈现位置

**Decision**: 复用 `Pengu Loader\plugins\ROSE-SettingsPanel\index.js` 的既有设置区块，新增两项：`自动检查数据更新`（默认开）、`匿名使用统计`（默认开）。开关状态写 `config.ini [General] autoUpdateData=1 / telemetry=1`，由 Rose 侧 `get_config_option` 读取。

**Rationale**: 现役设置面板已有分组渲染与 i18n 骨架，新增两项成本最低；`config.ini` 已是 Rose 与注入器共享的配置面（`RoseCslolInjector.cs` 也读它）。

**Alternatives considered**:
- *新建独立面板*：与既有设置重复，且要新写一套样式。
- *只在托盘菜单*：发现性差，用户找不到关闭上报的地方（违反 FR-009 的「一键关闭」体验）。

---

## 未决但已记录（不阻塞本特性）

- **索引生成端到端自动化**：本期由 `make-manifest.ps1` 手工/半自动触发（复用 `wad-extract.exe` 与 `hash_updater.py` 的分片合并能力），CI 化留待下一步。
- **品牌全量迁移**：目录改名、ARP 名称、插件前缀改名需要独立 spec，涉及用户数据迁移与回滚。
- **上报服务端**：`TelemetryClient.flush()` 挂点已留，待有端点后实现。
