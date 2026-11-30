# Rose 换肤版 —— 打 MSI 安装包（微软 Windows Installer，WiX 工具链）
# 用法： powershell -NoProfile -ExecutionPolicy Bypass -File build-msi.ps1 `
#            -RoseRoot "D:\cslol\Rose" -WixBin "D:\cslol\_wix\bin" [-Version 1.5.10.0]
param(
    [Parameter(Mandatory = $true)][string]$RoseRoot,
    [Parameter(Mandatory = $true)][string]$WixBin,
    [string]$Version = '1.5.10.0',
    [string]$OutFile
)
$ErrorActionPreference = 'Stop'
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
$Bridge = Split-Path -Parent $Here
$Installer = Join-Path $Bridge 'msi'
$Work = Join-Path $env:TEMP ('rose-msi-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$Stage = Join-Path $Work 'stage\Rose'

foreach ($t in @('heat.exe', 'candle.exe', 'light.exe')) {
    if (-not (Test-Path (Join-Path $WixBin $t))) { throw "缺少 $t：$WixBin（下载 wix311-binaries.zip 解压即可）" }
}
if (-not $OutFile) { $OutFile = Join-Path (Get-Location) ("Rose换肤版-{0}-x64.msi" -f $Version) }

Write-Host '==> 暂存文件' -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $Stage | Out-Null
# 排除：重复的哈希字典（只留 rose-cslol 一份）、旧卸载器
robocopy $RoseRoot $Stage /E /NFL /NDL /NJH /NJS /NP /XF hashes.game.txt unins000.dat unins000.exe | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy 失败 ($LASTEXITCODE)" }
$hash = Join-Path $RoseRoot '_internal\rose-cslol\hashes.game.txt'
if (-not (Test-Path $hash)) { throw "找不到哈希字典: $hash" }
Copy-Item $hash (Join-Path $Stage '_internal\rose-cslol\hashes.game.txt') -Force

Write-Host '==> heat 收集组件' -ForegroundColor Cyan
$components = Join-Path $Work 'Components.wxs'
& (Join-Path $WixBin 'heat.exe') dir $Stage -cg RoseFiles -dr INSTALLDIR -gg -g1 -sfrag -srd -sreg -scom -arch x64 `
    -var var.StageDir -out $components | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'heat 失败' }

Write-Host '==> candle 编译' -ForegroundColor Cyan
Push-Location $Work
try {
    & (Join-Path $WixBin 'candle.exe') -nologo -ext WixUIExtension -arch x64 `
        -dStageDir="$Stage" -dProductVersion="$Version" `
        -dIconFile="$RoseRoot\icon.ico" `
        -dLicenseRtf="$Installer\license.rtf" `
        -dBannerBmp="$Installer\banner.bmp" `
        -dDialogBmp="$Installer\dialog.bmp" `
        (Join-Path $Installer 'Product.wxs') $components
    if ($LASTEXITCODE -ne 0) { throw 'candle 失败' }

    Write-Host '==> light 打包（cab 压缩，300 MB 约需 20 s）' -ForegroundColor Cyan
    & (Join-Path $WixBin 'light.exe') -nologo -ext WixUIExtension -cultures:zh-CN `
        -out $OutFile 'Product.wixobj' 'Components.wixobj'
    if ($LASTEXITCODE -ne 0) { throw 'light 失败' }
}
finally { Pop-Location }

Remove-Item $Work -Recurse -Force -ErrorAction SilentlyContinue
$f = Get-Item $OutFile
Write-Host ''
Write-Host ("完成: {0}  {1:N1} MB" -f $f.FullName, ($f.Length / 1MB)) -ForegroundColor Green
Write-Host ('验证: msiexec /a "{0}" /qn TARGETDIR="%TEMP%\msi-test"' -f $OutFile) -ForegroundColor DarkGray
