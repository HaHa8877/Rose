# Quickstart: 验证 003（声音落位 / 缓存 / 分发）

所有命令在 `D:\cslol\_repo\Rose` 下执行；`csc` 路径 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`。

## 1. 编译注入器

```powershell
Get-Process RoseCslol,mod-tools,runoverlay -ErrorAction SilentlyContinue | Stop-Process -Force
& 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' /nologo /target:exe /platform:anycpu /optimize+ `
  /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
  /out:"$env:TEMP\RoseCslol.exe" `
  cslol-bridge\injector\RoseCslolPaths.cs cslol-bridge\injector\RoseCslolInjector.cs
```

**期望**：仅 `warning CS0649: 字段 Injector._stop 从未赋值`；`$env:TEMP\RoseCslol.exe` 存在。
**失败判据**：出现 `error CS`（编译错）或输出文件被占用（先杀进程）。

## 2. 路径契约

```powershell
& "$env:TEMP\RoseCslol.exe" --probe; "exit=$LASTEXITCODE"
```

**期望**：7 行 `config= game= client= lockfile= tools= pending= overlay=`，`exit=0`。
**失败判据**：任一行为空或 `exit=3`。

## 3. 音效落位（核心）

```powershell
& "$env:TEMP\RoseCslol.exe" --test 84 84106
$wad = "$env:LOCALAPPDATA\Rose\cslol-bridge\work\mods\rose_84106\WAD\sndfix.wad.client"
Test-Path $wad
```

**期望**：日志出现 `soundfix: borrowing base audio`（84106 无专属音效），`sndfix.wad.client` 存在且**条目路径为** `assets/sounds/wwise2016/sfx/characters/akali/skins/base/akali_base_sfx_audio.bnk`。
**失败判据**：条目路径写成 `skins/skin106/...`（错目录）或 `sndfix.wad.client` 缺失。

## 4. 音效缓存

```powershell
& "$env:TEMP\RoseCslol.exe" --test 84 84106
Select-String -Path "$env:LOCALAPPDATA\Rose\cslol-bridge\injector.log" -Pattern 'extracting|soundfix: cached' | Select-Object -Last 3
```

**期望**：第二次只有 `soundfix: cached`，无 `extracting`；耗时 ≤1 s。
**失败判据**：仍出现 `soundfix: extracting <champ>.wad.client`。

## 5. 静态检查

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\check-hardcoded-paths.ps1; "exit=$LASTEXITCODE"
```

**期望**：`0 hits`，`exit=0`。
**失败判据**：任何 `C:\`、`D:\`、`英雄联盟`、`wegameapps` 命中。

## 6. 分发（干净环境）

```powershell
$p = 'D:\cslol\_pack\Rose换肤版-1.5.10-setup.exe'
Start-Process -FilePath $p -ArgumentList @('/VERYSILENT','/CURRENTUSER','/DIR=C:\Users\Public\rose-003') -Wait
Test-Path 'C:\Users\Public\rose-003\_internal\Pengu Loader\plugins\rose-skin-bridge\index.js'
Get-Content "$env:LOCALAPPDATA\Rose\logs\install-probe.txt" -ErrorAction SilentlyContinue
```

**期望**：插件存在；`install-probe.txt` 含 7 行 `key=value`。
**失败判据**：插件缺失或 probe 文件为空。

## 7. 回归（不退化）

```powershell
& "$env:TEMP\RoseCslol.exe" --test 266 266033     # bundle 深层 fantome
powershell -NoProfile -ExecutionPolicy Bypass -File tests\bugs\run-all.ps1
```

**期望**：`skin 266033 is inside a bundle folder` + `overlay ok`；`run-all.ps1` 输出 `probes: N passed, 0 failed`。
**失败判据**：`skin not downloaded` 或任一探针 FAIL。
