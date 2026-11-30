# Rose 换肤版 —— 编译改版注入器（shim + RoseCslol.exe）
# 用法： powershell -NoProfile -ExecutionPolicy Bypass -File build-injector.ps1 -RoseRoot "D:\cslol\Rose"
param(
    [Parameter(Mandatory = $true)][string]$RoseRoot
)
$ErrorActionPreference = 'Stop'
$Csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
$Src = Join-Path (Split-Path -Parent $Here) 'injector'
$Tools = Join-Path $RoseRoot '_internal\rose-cslol'
$InjTools = Join-Path $RoseRoot '_internal\injection\tools'

foreach ($p in @($Tools, $InjTools)) {
    if (-not (Test-Path $p)) { throw "目录不存在: $p（先装一份 Rose，再跑本脚本）" }
}
if (-not (Test-Path $Csc)) { throw "找不到 csc.exe: $Csc（需要 .NET Framework 4.x）" }

# 注入器在跑的时候编译会 CS0016，先停掉
Get-Process RoseCslol -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

Write-Host '==> 编译 RoseCslol.exe' -ForegroundColor Cyan
& $Csc /nologo /target:exe /platform:anycpu /optimize+ `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
    /out:"$Tools\RoseCslol.exe" (Join-Path $Src 'RoseCslolInjector.cs')
if ($LASTEXITCODE -ne 0) { throw '注入器编译失败' }

Write-Host '==> 编译 ltk_launcher.exe（shim）' -ForegroundColor Cyan
if (-not (Test-Path (Join-Path $InjTools 'ltk_launcher.orig.exe'))) {
    Copy-Item (Join-Path $InjTools 'ltk_launcher.exe') (Join-Path $InjTools 'ltk_launcher.orig.exe')
    Write-Host '    已备份原版 ltk_launcher.exe -> ltk_launcher.orig.exe'
}
& $Csc /nologo /target:exe /platform:anycpu /optimize+ `
    /out:"$InjTools\ltk_launcher.exe" (Join-Path $Src 'rose_shim.cs')
if ($LASTEXITCODE -ne 0) { throw 'shim 编译失败' }

Write-Host ''
Write-Host ("完成：{0} / {1}" -f (Join-Path $Tools 'RoseCslol.exe'), (Join-Path $InjTools 'ltk_launcher.exe')) -ForegroundColor Green
Write-Host ('自检：& "' + (Join-Path $Tools 'RoseCslol.exe') + '" --test 82 82055') -ForegroundColor DarkGray
