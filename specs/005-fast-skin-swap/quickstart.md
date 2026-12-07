# Quickstart — 005 快速换肤

## 编译注入器

源序固定，`RoseCslolWad.cs` 必须在 `RoseCslolInjector.cs` 之前：

```powershell
cd D:\cslol\_repo\Rose\cslol-bridge\injector
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:exe /platform:anycpu /optimize+ `
   /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
   /out:"$env:TEMP\RoseCslol.exe" `
   RoseCslolPaths.cs RoseCslolBanks.cs RoseCslolWad.cs RoseCslolSound.cs RoseCslolInjector.cs
```

部署（exe 被运行中的 Rose 占用，必须先改名）：

```powershell
$dst = 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe'
Move-Item $dst "$dst.old-$(Get-Date -f yyyyMMddHHmmss)" -ErrorAction SilentlyContinue
Copy-Item "$env:TEMP\RoseCslol.exe" $dst
```

`libzstd.dll` 放在同一目录（`_internal\rose-cslol\`），安装包需把它列入 `[Files]`。

## 手工验证条目直读

```powershell
$exe = 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe'
$game = 'D:\wegameapps\英雄联盟\Game'

# TOC 解析 + 速度
& $exe --wad-info "$game\DATA\FINAL\Champions\Aatrox.wad.client"
# 期望：entries=3086  tocStart=304  toc=4.x ms

# 取单条目并校验 usz
& $exe --wad-read "$game\DATA\FINAL\Champions\Aatrox.wad.client" `
        "assets/sounds/wwise2016/sfx/characters/aatrox/skins/base/aatrox_base_sfx_events.bnk"
# 期望：30821 bytes, type=3, 1.x ms

# 语言 wad（TOC 起点与主 wad 不同）
& $exe --wad-info "$game\DATA\FINAL\Champions\Aatrox.zh_CN.wad.client"
# 期望：entries=21  tocStart=272
```

## 手工验证体验写入

```powershell
# 音效 + 台词 + 加载画面 一次性结论
& $exe --experience-report 266 266033
# 期望：{"champ":266,"skin":266033,"model":"ok","sfx":"ok","vo":"written","voFiles":3,"loadscreen":"both","loadscreenFiles":2,...}

# 只看台词
& $exe --vo-report 266 266033
```

## 测冷构建速度

```powershell
# 删掉该皮肤的 overlay，逼它重建
Remove-Item "$env:LOCALAPPDATA\Rose\cslol-bridge\overlay-cache\266\266033" -Recurse -Force
& $exe --build 266 266033
# 期望日志：build champ=266 skin=266033 took 1xxx ms (toc 4 ms, entries 12 ms, mkoverlay 1510 ms, verified 54 ms)
```

## 探针

```powershell
cd D:\cslol\_repo\Rose\tests\bugs
.\probe-wad-reader.ps1      # 条目直读正确性 + 速度
.\probe-first-build.ps1     # 冷构建 ≤2 s
.\probe-cache-budget.ps1    # 总缓存 ≤500 MB + LRU
.\probe-vo-pairing.ps1      # 台词三件套
.\probe-loadscreen.ps1      # 加载画面
.\run-all.ps1               # 全套（15 个）
```

`run-all.ps1` 期望输出 `probes: 15 passed, 0 failed`。

探针坑（004 已踩过）：

- `_common.ps1` 的 `Check([string]$Name,[bool]$Ok,[string]$Detail='')` 与局部 `Check([bool]$ok,[string]$what)` 签名不同，别混用
- `[System.IO.File]::ReadAllText` 用进程 CWD，不给绝对路径会读错文件
- Rose 以管理员启动时注入器停不掉 → 用 `Clear-ToolHolders` / `Skip-Probe`，别假红

## 清缓存

```powershell
$b = "$env:LOCALAPPDATA\Rose\cslol-bridge"
Remove-Item "$b\overlay-cache\*" -Recurse -Force
Remove-Item "$b\work\toc\*" -Recurse -Force
Remove-Item "$b\work\hashes.idx" -Force -ErrorAction SilentlyContinue
Remove-Item "$b\live\*" -Recurse -Force -ErrorAction SilentlyContinue
```

## 实战复核

装好包，用 Rose 启动游戏，进一局选一个**没玩过**的皮肤，然后：

```powershell
$log = "$env:LOCALAPPDATA\Rose\cslol-bridge\injector.log"
Get-Content $log -Tail 40 | Select-String 'build champ=|sfx:|vo:|loadscreen:|experience:'
```

命中时看 `build ... took 0 ms` 或 `overlay cache hit`；首次看 `took 1xxx ms` 与各阶段分解。

## 回滚

```powershell
# 注入器
Move-Item 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe' `
          'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe.broken' -Force
Rename-Item 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe.bak-20261205' 'RoseCslol.exe'
```

代码回滚：`git -C D:\cslol\_repo\Rose revert <本特性提交>`，然后重新编译按上面步骤部署。
缓存回滚：删 `%LOCALAPPDATA%\Rose\cslol-bridge` 下 `overlay-cache`、`work`、`live` 三个目录，下次启动自动重建。
