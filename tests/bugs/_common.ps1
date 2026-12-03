# Shared helpers for the 002 probes. Dot-source this file.
$ErrorActionPreference = 'Stop'
if (-not $Root) { $Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$BridgeDir = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'
$InjectorCandidates = @(
    (Join-Path $Root 'RoseCslol.exe'),
    'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe',
    (Join-Path $env:TEMP 'RoseCslol.exe')
)
function Get-Injector {
    foreach ($c in $InjectorCandidates) { if ($c -and (Test-Path $c)) { return $c } }
    return $null
}
function Invoke-Probe([string]$exe) {
    $out = & $exe --probe 2>&1
    $map = @{}
    foreach ($line in $out) {
        if ($line -match '^([a-z]+)=(.*)$') { $map[$matches[1]] = $matches[2].Trim() }
    }
    return [pscustomobject]@{ Exit = $LASTEXITCODE; Lines = @($out); Map = $map }
}
function Get-LastLog([int]$n = 40) {
    $p = Join-Path $BridgeDir 'injector.log'
    if (-not (Test-Path $p)) { return @() }
    return @(Get-Content $p -Tail $n)
}
$script:Results = New-Object System.Collections.ArrayList
function Check([string]$Name, [bool]$Ok, [string]$Detail = '') {
    [void]$script:Results.Add([pscustomobject]@{ Name = $Name; Ok = $Ok; Detail = $Detail })
    $tag = if ($Ok) { 'PASS' } else { 'FAIL' }
    Write-Host ("  [{0}] {1}{2}" -f $tag, $Name, $(if ($Detail) { " - $Detail" } else { '' }))
}
function Finish([string]$Probe, [string]$OutDir) {
    $bad = @($script:Results | Where-Object { -not $_.Ok })
    $text = @()
    $text += "probe=$Probe"
    foreach ($r in $script:Results) { $text += ('{0} {1} {2}' -f $(if ($r.Ok) { 'PASS' } else { 'FAIL' }), $r.Name, $r.Detail) }
    $text += "summary: $($script:Results.Count) checks, $($bad.Count) failed"
    if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Force -Path $OutDir | Out-Null }
    $file = Join-Path $OutDir ("{0}-{1}.txt" -f $Probe, $(if ($bad.Count) { 'red' } else { 'green' }))
    $text | Set-Content $file -Encoding UTF8
    Write-Host ("  -> {0}" -f $file)
    if ($bad.Count) { exit 1 } else { exit 0 }
}