<#
.SYNOPSIS
Build RoseCslol.exe and (optionally) copy it into an installed Rose.
#>
[CmdletBinding()]
param(
    [string]$Root,
    [string]$InstallDir = 'D:\cslol\Rose',
    [switch]$NoDeploy,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { Write-Host "csc.exe not found: $csc"; exit 2 }

$sources = @(
    (Join-Path $Root 'cslol-bridge\injector\RoseCslolInjector.cs'),
    (Join-Path $Root 'cslol-bridge\injector\RoseCslolPaths.cs')
)
foreach ($s in $sources) {
    if (-not (Test-Path $s)) { Write-Host "missing source: $s"; exit 2 }
}

$stage = Join-Path $env:TEMP 'RoseCslol.exe'
& $csc /nologo /target:exe /platform:anycpu /optimize+ `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
    /out:$stage @sources
if ($LASTEXITCODE -ne 0) { Write-Host "compile failed (exit $LASTEXITCODE)"; exit 2 }
$size = (Get-Item $stage).Length
Write-Host "built $stage ($size bytes)"

if (-not $NoDeploy) {
    $dest = Join-Path $InstallDir '_internal\rose-cslol\RoseCslol.exe'
    if (Test-Path (Split-Path $dest)) {
        Get-Process RoseCslol -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Milliseconds 300
        Copy-Item $stage $dest -Force
        Write-Host "deployed $dest"
    } else {
        Write-Host "install dir not found, skipped deploy: $InstallDir"
    }
}

if ($Verify) {
    $runAll = Join-Path $Root 'tests\bugs\run-all.ps1'
    if (Test-Path $runAll) { & $runAll -Root $Root } else { Write-Host "no run-all.ps1" }
}
exit 0