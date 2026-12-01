#Requires -Version 5.1
<#
.SYNOPSIS
    用 Inno Setup 7 把 Rose 换肤版打成单文件 setup.exe。

.DESCRIPTION
    build-setup.ps1（WiX/Burn）的替代方案：依赖更少、压缩率更高、卸载更干净。
    生产/测试分离：test/tests/__pycache__/.git/config/datastore/logs/overlay 等
    开发文件由 rose-inno.iss 的 [Files] Excludes 排除，不进包。

    前置：
      * 已构建好的 Rose 目录（Rose.exe + _internal\），默认 D:\cslol\Rose
      * Inno Setup 7 的 ISCC.exe，默认 D:\APP\Inno Setup 7\ISCC.exe

.EXAMPLE
    .\build-inno.ps1
    .\build-inno.ps1 -SrcRoot D:\cslol\Rose -Version 1.5.11 -OutDir D:\cslol\_pack
#>
[CmdletBinding()]
param(
    [string]$SrcRoot = 'D:\cslol\Rose',
    [string]$OutDir = 'D:\cslol\_pack',
    [string]$Version = '1.5.10',
    [string]$Iscc = 'D:\APP\Inno Setup 7\ISCC.exe'
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$iss = Join-Path $here 'rose-inno.iss'

if (-not (Test-Path $iss)) { throw "找不到脚本：$iss" }
if (-not (Test-Path $Iscc)) { throw "找不到 ISCC.exe：$Iscc（先安装 Inno Setup 7）" }
if (-not (Test-Path (Join-Path $SrcRoot 'Rose.exe'))) { throw "源目录里没有 Rose.exe：$SrcRoot" }
if (-not (Test-Path (Join-Path $SrcRoot '_internal\rose-cslol\RoseCslol.exe'))) {
    throw "源目录里没有 _internal\rose-cslol\RoseCslol.exe：$SrcRoot"
}
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

Write-Host "[1/2] 编译 $iss" -ForegroundColor Cyan
Write-Host "      Src=$SrcRoot  Out=$OutDir  Ver=$Version"
& $Iscc "/Qp" "/DSrc=$SrcRoot" "/DOut=$OutDir" "/DMyAppVersion=$Version" $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC 编译失败，退出码 $LASTEXITCODE" }

Write-Host "[2/2] 结果" -ForegroundColor Cyan
Get-ChildItem $OutDir -Filter "*$Version*setup.exe" |
    Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 2) } }, LastWriteTime |
    Format-Table -AutoSize
