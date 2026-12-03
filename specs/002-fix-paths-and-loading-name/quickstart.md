# Quickstart — 验证 002 的修复（可运行，无需读实现）

前置：`D:\cslol\Rose`（现役安装）、`D:\cslol\_repo\Rose`（仓库）、`csc.exe` 路径 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`。所有命令在 PowerShell 5.1 下可跑。

## 1 编译注入器（每次改 `.cs` 后）

```powershell
$csc='C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out="$env:TEMP\RoseCslol.exe"
Get-Process RoseCslol -ErrorAction SilentlyContinue | Stop-Process -Force
& $csc /nologo /target:exe /platform:anycpu /optimize+ `
  /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
  /out:"$out" 'D:\cslol\_repo\Rose\cslol-bridge\injector\RoseCslolInjector.cs' 'D:\cslol\_repo\Rose\cslol-bridge\injector\RoseCslolPaths.cs'
Copy-Item $out 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' -Force
```

判据：`exit=0`，无 `error CS`。

## 2 路径自检（任意布局都该成立）

```powershell
& 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' --probe
```

期望（本机）：

```
config=C:\Users\29978\AppData\Local\Rose\config.ini
game=D:\wegameapps\英雄联盟\Game
client=D:\wegameapps\英雄联盟\LeagueClient
lockfile=D:\wegameapps\英雄联盟\LeagueClient\lockfile
tools=D:\cslol\Rose\_internal\rose-cslol
pending=C:\Users\29978\AppData\Local\Rose\cslol-bridge\pending.json
overlay=C:\Users\29978\AppData\Local\Rose\cslol-bridge\overlay-cache
```

失败判据：出现 `game=missing` 或退出码 3 → 去改 `%LOCALAPPDATA%\Rose\config.ini` 的 `leaguepath`。

## 3 硬编码静态检查

```powershell
& 'D:\cslol\_repo\Rose\tools\check-hardcoded-paths.ps1' -Root 'D:\cslol\_repo\Rose'
```

期望：`0 hits`，退出码 0。
自检有效性：`git stash` 或 `git checkout 504c639 -- .` 后重跑，应报 ≥5 命中且退出码 1。

## 4 加载名端到端（无缓存）

```powershell
Remove-Item "$env:LOCALAPPDATA\Rose\cslol-bridge\overlay-cache\266" -Recurse -Force -ErrorAction SilentlyContinue
& 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' --test 266 266033
Get-Content "$env:LOCALAPPDATA\Rose\cslol-bridge\injector.log" -Tail 12
```

期望日志：

```
config: ...\config.ini
game=...\Game
league root=... lockfile=...\lockfile
pending: ok champ=266 skin=266033 extras=ROSE-LoadingName
loading name: folded WAD\Global.zh_cn.wad.client
mkoverlay exit=0 ... Writing wad: DATA/FINAL/Localized/Global.zh_CN.wad.client
overlay ok: ...\overlay-cache\266\266033-n1a2b3c4d
```

失败判据：`overlay ok` 路径无 `-n` 后缀 → 名字没进缓存键（R5 未生效）。

## 5 陈旧 `pending.json`

```powershell
$p="$env:LOCALAPPDATA\Rose\cslol-bridge\pending.json"
'{"version":2,"champ":1,"skin":1001,"locale":"zh_CN","extras":["ROSE-LoadingName"],"builtAt":"2026-12-03T00:00:00"}' | Set-Content $p -Encoding UTF8
& 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' --test 266 266033
Select-String -Path "$env:LOCALAPPDATA\Rose\cslol-bridge\injector.log" -Pattern 'stale|ignored' | Select-Object -Last 2
```

期望：出现 `pending.json ignored (stale: champ/skin mismatch)`，且 `overlay ok` 路径**不带** `-n` 后缀。

## 6 语言回落

```powershell
$cfg="$env:LOCALAPPDATA\Rose\config.ini"
Copy-Item $cfg "$cfg.bak"
(Get-Content $cfg) -replace '^clientpath=.*','clientpath=C:\nope' | Set-Content $cfg -Encoding UTF8
& 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' --probe
Move-Item "$cfg.bak" $cfg -Force
```

期望：`client=C:\nope`、`lockfile=missing`、退出码 0；日志 `client locale unknown -> en_us`（不崩）。

## 7 主链路回归（真实对局）

1. 启动 `D:\cslol\Rose\Rose.exe`（首次会弹一次 UAC = 注入器自提权）。
2. 客户端选皮 → 进选人 → 进对局。
3. 看 `%LOCALAPPDATA%\Rose\cslol-bridge\injector.log`：

```
push: champ=266 skin=266033
injected champ=266 skin=266033 in NNNN ms
mt| [DLL] info: redirected wad: DATA/FINAL/Champions/Aatrox.wad.client
mt| [DLL] info: redirected wad: DATA/FINAL/Localized/Global.zh_CN.wad.client
```

失败判据：出现两条以上 `injector pid=` 且 pid 不递增/未杀旧进程 → R10 未生效；加载界面名字仍是英雄名 → R5/R7 未生效。

## 8 探针（先红后绿，US3）

```powershell
& 'D:\cslol\_repo\Rose\tests\bugs\run-all.ps1'
```

修复前期望：≥3 条 `FAIL`；修复后期望：`3 passed, 0 failed, 0 skipped`。
