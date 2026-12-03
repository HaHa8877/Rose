# Bug assessment — `soundfix failed: 系统找不到指定的文件。`

- Slug: `soundfix-file-not-found`
- Reported: 2026-12-03 20:49–20:51（用户提供的 injector.log 片段）
- Component: `cslol-bridge/injector/RoseCslolInjector.cs`（`RoseCslol.exe`）
- Severity: **high**（对那台机器完全无法换肤：push 到达但每次 build 失败，且每 2 s 重试一次刷日志）

## 1. 症状（原始日志）

```
20:50:15 | push: champ=266 skin=266033
20:50:15 | soundfix: extracting Aatrox.wad.client
20:50:15 | soundfix failed: 系统找不到指定的文件。
20:50:15 | build failed: 系统找不到指定的文件。
20:50:17 | soundfix: extracting Aatrox.wad.client      <- 2 秒后重复，永不成功
```

同时同一台机器一直 `idle heartbeat: lockfile=none champ=0`。

## 2. 根因（三个路径缺陷，都在注入器侧）

### R1 `config.ini` 路径写死成开发机

```csharp
var candidates = new List<string> { @"D:\cslol\Rose\config.ini", Path.Combine(ToolsDir, "config.ini") };
```

Rose 真正的配置文件在 **`%LOCALAPPDATA%\Rose\config.ini`**（`config.py:37 get_config_file_path()` → `config_dir / "config.ini"`，编码 mbcs）。两个候选路径在其他机器上都不存在 → `ReadIni()` 返回空字典 → `ResolveGameDir()` 退回硬编码的 `D:\wegameapps\英雄联盟\Game`，那台机器装在 `D:\GAME\lol\英雄联盟(26)\Game` → 游戏目录解析为 `null`。

### R2 `lockfile` 位置猜错

`FindLockfile()` 只看 `<root>\lockfile`。实测本机真实位置是 **`D:\wegameapps\英雄联盟\LeagueClient\lockfile`**（Riot 官方版才是 install root 下）。因此即使 config 正确也永远 `lockfile=none`。`config.ini` 里本来就有 `clientpath = D:\wegameapps\英雄联盟\LeagueClient`，却没用。

### R3 工具缺失/目录错时抛裸异常，掩盖真实原因

`RunTool()` 直接 `Process.Start(tool)`；`wad-extract.exe` / `mod-tools.exe` 不存在（被杀软删、旧包、或 `ToolsDir` 指错）时抛 `Win32Exception: 系统找不到指定的文件`，被外层 `catch` 记成 `soundfix failed` / `build failed`，看不出缺的是哪个文件、路径是什么。

## 3. 复现

本机（config 正确）无法复现 `file not found`；但用日志里的路径推断即可复现 `lockfile=none`：

```
Start-Process RoseCslol.exe          # 修复前
injector.log -> league root=? lockfile=none      # 即使 LeagueClient\lockfile 存在
```

## 4. 修复方案（已实现）

1. `ReadIni()` 改为 `ConfigCandidates()` 有序探测：`%LOCALAPPDATA%\Rose\config.ini` → `<exe>\..\..\config.ini` → `<exe>\..\config.ini` → …；编码改 `Encoding.Default`（mbcs）；命中的路径打一行 `config: <path>`（只打一次）。
2. `LockfileCandidates()`：`config.clientpath` → `<root>\LeagueClient` → `<root>` → 游戏目录父级同理 → 最后两个硬编码兜底；`LockfileCandidates()` 用 `clientpath` 优先。
3. 工具存在性前置判断：`!File.Exists(WadExtract)` → `soundfix skipped: missing tool <path>`；`!File.Exists(ModTools)` → `mkoverlay skipped: missing tool <path>`；游戏目录为 null 时提示去查 `config.ini` 的 `leaguepath`。
4. 启动诊断补齐：`config:` / `game=` / `league root=… lockfile=…` / `tools dir=` 四行，任何路径问题一眼可见。

## 5. 验收标准

- 启动日志出现 `config: C:\Users\<u>\AppData\Local\Rose\config.ini`、`game=<真实 Game 目录>`、`lockfile=<真实 lockfile 路径>`（客户端开着时）。
- 缺工具时日志明确写出缺失文件的完整路径，且不再抛 `系统找不到指定的文件`。
- 正常机器上 `--test 266 266033` 仍能 `mkoverlay exit=0` + `overlay ok`。

## 6. 影响面

只改 `RoseCslolInjector.cs`（独立 exe，不进 PyInstaller 包），需要重打 setup.exe 才能分发。Python/客户端插件无需改动。
