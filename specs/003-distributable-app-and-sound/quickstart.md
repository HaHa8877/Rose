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

音效不再是 `sndfix.wad.client`，而是**独立 mod 目录** `work\mods\sndfix_<skin>\WAD\<英雄>.wad.client`：
cslol 只接受「文件名等于游戏已有 wad」的 wad，叫 `sndfix` 会被拒（`error: Failed to find base wad for: sndfix`）。

```powershell
& "$env:TEMP\RoseCslol.exe" --test-sound 84 84106        # 只解析，不建 overlay
& "$env:TEMP\RoseCslol.exe" --test 84 84106
$wad = "$env:LOCALAPPDATA\Rose\cslol-bridge\work\mods\sndfix_84106\WAD\Akali.wad.client"
Test-Path $wad
```

**期望**：`--test-sound` 输出 JSON，`audioSource` 为 `skin`（英雄自带该皮肤音效）或 `base`（借原皮音效）；
日志出现 `soundfix: skin 106 ships no audio, borrowing the base bank (akali_base_sfx_audio.bnk)` 或 `soundfix: using <bank> at <path>`；
`sndfix_84106\WAD\Akali.wad.client` 存在，解开后条目路径落在 `assets/sounds/wwise2016/sfx/characters/akali/skins/base/`。
若该 fantome 本身不带 events bank，日志是 `soundfix skipped: no events bank in Akali.wad.client`，游戏保留自带音效，不算失败。
**失败判据**：`sndfix` 目录缺失且日志没有 `no events bank`；或条目落在 `skins/` 之外的槽位；或 `mkoverlay failed`。

## 4. 音效缓存

```powershell
Remove-Item "$env:LOCALAPPDATA\Rose\cslol-bridge\overlay-cache\84" -Recurse -Force -ErrorAction SilentlyContinue
& "$env:TEMP\RoseCslol.exe" --test 84 84106
Select-String -Path "$env:LOCALAPPDATA\Rose\cslol-bridge\injector.log" -Pattern "extracting|soundfix: cached|overlay cache hit" | Select-Object -Last 4
```

**期望**：第一次解包，第二次只有 `overlay cache hit`（音效缓存命中时日志为 `soundfix: cached 84/84106`），整体 ≤1 s。
**失败判据**：第二次仍出现 `extracting 84106.fantome` 或 `soundfix: extracting`。

## 5. 静态检查

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\check-hardcoded-paths.ps1; "exit=$LASTEXITCODE"
```

**期望**：`0 hits`，`exit=0`。
**失败判据**：任何 `C:\`、`D:\`、`英雄联盟`、`wegameapps` 命中。

## 6. 分发（干净环境）

```powershell
$p = 'D:\cslol\_pack\Rose换肤版-1.5.10-setup.exe'
$a = @('/VERYSILENT','/CURRENTUSER','/DIR="C:\Users\Public\rose-003"')   # 值必须带引号，否则 Inno 静默回退到 {autopf}\Rose
Start-Process -FilePath $p -ArgumentList $a -Wait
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
