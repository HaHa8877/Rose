# Phase 0 Research — 002-fix-paths-and-loading-name

每条：Decision / Rationale / Alternatives considered。R9–R14 是读代码时发现的**隐藏 bug**，与 spec 的 5 条已知缺陷一起收口。

## R1 路径解析收敛为 `PathProfile`

- **Decision**：新增 `RoseCslolPaths.cs`，一次解析出 `configPath / gameDir / clientPath / lockfile / toolsDir / pending / overlayCache / work`，每个字段带 `Source`（`config` / `relative` / `missing`）。注入器所有路径都从这里取。
- **Rationale**：现在 `ResolveGameDir()`、`FindLockfile()`、`ReadIni()`、`LeagueRootFromConfig()` 各自散着写，改一处漏一处（`lockfile` 位置错就是这么来的）。
- **Alternatives**：①只在原函数里加候选——治不了发散，第三个 bug 还会长出来；②读注册表 `RiotClientInstalls.json`——国服没有稳定键，收益低。

## R2 配置来源与编码

- **Decision**：只认 `%LOCALAPPDATA%\Rose\config.ini`（`config.py:37` 的唯一定义），编码用 `Encoding.Default`（mbcs/GBK），容忍坏字节；找不到时**不猜**，`--probe` 报 `config=missing`。
- **Rationale**：Rose 自己就是这么读的；旧实现还试 `D:\cslol\Rose\config.ini`，在别人机器上必然空。
- **Alternatives**：读注册表 `HKCU\Software\Rose` —— Rose 根本没写键。

## R3 `lockfile` 与语言共用 `clientPath`

- **Decision**：`clientPath` 取 config 的 `clientpath`，`lockfile = clientPath\lockfile`；缺失时再试 `<root>\LeagueClient\lockfile`、`<root>\lockfile`。LCU 凭据与 `region-locale` 查询都基于同一个 `lockfile`。
- **Rationale**：实测本机 lockfile 在 `...\英雄联盟\LeagueClient\lockfile`，而旧实现只看 `<root>\lockfile`。
- **Alternatives**：扫全盘找 `lockfile` —— 慢且会命中多个客户端。

## R4 删除全部硬编码（含中文目录名）

- **Decision**：删除 `RoseCslolInjector.cs:119,146-148` 与 `cslol_manager.py:200` 的 `D:\wegameapps`、`C:\Riot Games`、`英雄联盟` 字面量；Python 端改为"从 `PathProfile` 等价规则推导"，或直接调用注入器 `--probe` 拿 JSON。
- **Rationale**：`--probe` 已经要把这些算一遍，Python 再抄一份必然漂移。
- **Alternatives**：两边各维护一份规则 —— 已经在踩这个坑。

## R5 overlay 缓存键纳入 `extrasSignature`

- **Decision**：目录名 `overlay-cache/<champ>/<skin>`，有 extras 时 `<skin>-n<sig8>`（sig8 = `extrasSignature` 的 SHA1 前 8 位）。
- **Rationale**：现在缓存键只有 champ/skin，`pending.json` 晚到时先建了无名 overlay 并写 `.ok`，之后名字就永远补不上（已知缺陷 1）。
- **Alternatives**：缓存命中后再比对 `pending.json` mtime —— 判断复杂、仍需重建，不如让 key 本身表达。

## R6 `pending.json` 版本戳与陈旧检测

- **Decision**：写入 `{version:2, champ, skin, locale, extras:[...], builtAt}`；读取时 `champ/skin` 不匹配 → `pending.json ignored (stale: champ/skin mismatch)` 并以空 extras 构建。
- **Rationale**：现在只有 `champ/skin/extras`，读不到匹配项时静默返回空列表（已知缺陷 5），用户看到"皮肤换了名字没换"且无日志。
- **Alternatives**：按 mtime 判定新鲜度 —— 时钟不可靠，且换选同皮肤仍会误判。

## R7 名字后到 → 自动补建并重注入（去抖 300 ms）

- **Decision**：注入器在构建前后各查一次 `pending.json`；若首次构建时 extras 为空但随后出现匹配的 `pending.json`，在 300 ms 去抖窗口结束后重建 `-n<sig>` 变体并重启注入器一次。同一 `(champ,skin,sig)` 只做一次。
- **Rationale**：Python 侧建表要解 fantome + 写 stringtable + `wad-make`，实测 2–5 s，早于推送不可能保证。
- **Alternatives**：①让 Python 先建好名字再推送 —— 把选人阶段的等待推到 5 s 以上，不可接受；②干脆不重注入 —— 名字永久缺失。

## R8 `--probe` 输出契约

- **Decision**：`RoseCslol.exe --probe` 按固定顺序输出 7 行 `key=value`（`config/game/client/lockfile/tools/pending/overlay`），全 `missing` 时退出码 3，部分缺失退出码 0 但在对应行写 `missing`。
- **Rationale**：测试探针与 Python 侧都靠它，必须是稳定文本契约而不是日志。
- **Alternatives**：输出 JSON —— .NET 4.0 无内置 JSON 序列化，手写反而更脆。

## R9（隐藏 bug）`ApplySoundFix` 可能选中错误的 wad

- **Decision**：从 mod `WAD\` 里挑 wad 时**排除** `Global.*.wad.client` 与 `sndfix.wad.client`，并要求文件名 stem 能在 `<game>\DATA\FINAL\Champions\<stem>.wad.client` 找到；否则 `soundfix skipped: no champion wad in mod`。
- **Rationale**：`ApplyLoadingName` 会往 `WAD\` 里折叠 `Global.zh_cn.wad.client`（3.2 MB），而 `wads[0]` 取的是 `Directory.GetFiles` 的**枚举顺序**（NTFS 非字典序）→ 可能把 `Global.zh_cn` 当英雄名 → `soundfix: no game wad Global.zh_cn`。
- **Alternatives**：按字典序排序取第一个 —— 仍可能拿到 `Global.*`（G < 小写 champ? 大小写混排不可靠）。

## R10（隐藏 bug）`runoverlay` 可能多实例

- **Decision**：注入器保存上一个 runoverlay 的 `Process`，新注入前 `Kill()` 并等待 300 ms；`KillStrays()` 保留作为兜底。
- **Rationale**：当前 `StartInjector` 只杀 `mod-tools`，旧 runoverlay 仍在跑并持有旧 overlay 的 hook → "先选 A 再选 B 仍显示 A" 的第二个成因。
- **Alternatives**：只依赖 cslol-dll 的"后注入覆盖"——实测不可靠（旧进程退出时才解 hook）。

## R11（隐藏 bug）每次构建都整份复制 overlay 到 `overlay` 目录

- **Decision**：镜像改为**目录联接（junction）**：`mklink /J overlay <cache dir>`，失败再退回复制；且只在缓存目录变化时重建。若旧 `overlay` 是真目录且被占用，记一行日志并跳过。
- **Rationale**：`Aatrox.wad.client` 单文件 111 MB，复制一次 3–5 s，纯浪费；且复制期间旧 runoverlay 可能读到半份文件。
- **Alternatives**：删掉镜像 —— Rose 旧代码仍读 `injection/overlay`，不能直接删。

## R12（隐藏 bug）`RunTool` 无超时

- **Decision**：`RunTool` 加 `timeoutMs`（extract 180 s / mkoverlay 300 s / runoverlay 不设），超时 `Kill()` 并返回 -1，日志写明工具名与耗时。
- **Rationale**：wad 损坏或磁盘满时 `wad-extract` 会挂死，Worker 线程永久卡住 → 后续选皮全部无响应。
- **Alternatives**：靠用户重启 —— 已在现场发生，不可接受。

## R13（隐藏 bug）日志每次 append 都 `Directory.CreateDirectory` 且 `Encoding.UTF8` 带 BOM

- **Decision**：启动时建一次目录；`File.AppendAllText(..., new UTF8Encoding(false))`；单条日志加毫秒时间戳。
- **Rationale**：`injector.log` 首字节是 BOM（`Get-Content`/grep 都受影响），且每行一次系统调用。
- **Alternatives**：换 `StreamWriter` 常驻 —— 注入器可能被强杀，丢尾部日志，不如逐行 append 安全。

## R14（隐藏 bug）idle 轮询与推送两条入队路径语义不一致

- **Decision**：idle 循环统一走 `Enqueue(champ, skin)`（与 HTTP 推送同一去重规则），删掉 `Queue.Add` 直插；`enqueued` 日志只在 key 变化时打。
- **Rationale**：现在 idle 路径不经过 `LastPushed` 去重，可能在推送后立刻重注入同一个皮肤。
- **Alternatives**：去掉 idle 路径 —— 客户端插件被禁用时就没有兜底了。

## R15 测试探针形态

- **Decision**：`tests/bugs/` 三个 PowerShell 脚本：`check-hardcoded-paths.ps1`（复用 `tools/` 版本并加"对 `504c639` 应报 ≥5"自检）、`check-pending-stale.ps1`（伪造 `pending.json` 调 `--test`，断言日志含 `stale` 且退出码 2/0）、`check-locale.ps1`（伪造 `config.ini` 用临时目录，断言 `--probe` 的 `client` 行与 `pending` 行）。
- **Rationale**：不引入 pytest/vstest 依赖；注入器是独立 exe，黑盒探针足够。
- **Alternatives**：给 C# 加单测工程 —— 需要 msbuild/NuGet，与"零外部依赖"冲突。

## R16 Python 侧线程去抖与陈旧写

- **Decision**：`_prepare_loading_name` 用单调递增 `_name_generation`；线程结束时比对 generation，过期结果不写 `pending.json`；写文件用临时文件 + `os.replace` 原子替换。
- **Rationale**：快速改选 A→B 时，A 的建表线程可能后完成并覆盖 B 的 `pending.json`（隐藏 bug，现场表现为"选了 B 显示 A 的名字"）。
- **Alternatives**：串行队列 —— 会让 B 等 A 的 5 s 建表时间。
