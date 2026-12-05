<#
003 T044: a pick only feels instant when the overlay is already cached. This probe warms two
skins, starts the injector's push server, then requires each subsequent pick to be applied in
under a second (SC-003) instead of the ten-plus seconds a cold build needs.
#>
param(
    [int]$Champion = 266,
    [int]$SkinA = 266033,
    [int]$SkinB = 266020,
    [int]$BudgetMs = 1000,
    [int]$MaxMs = 5000,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

$exe = 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe'
$bridge = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'
$logPath = Join-Path $bridge 'injector.log'

$failures = New-Object System.Collections.Generic.List[string]
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host ("  PASS  " + $what) }
    else { Write-Host ("  FAIL  " + $what); $script:failures.Add($what) | Out-Null }
}

function Lines([string]$path) {
    if (-not (Test-Path $path)) { return @() }
    return @(Get-Content $path)
}

function Push([int]$champ, [int]$skin) {
    try {
        $r = Invoke-RestMethod -Uri ("http://127.0.0.1:47312/?champ=" + $champ + "&skin=" + $skin + "&src=session") -TimeoutSec 10
        return [string]$r
    } catch { return "error: " + $_.Exception.Message }
}

Write-Host "probe: inject timing"

if (-not (Clear-ToolHolders)) {
    Skip-Probe 'inject timing' 'a Rose-started (elevated) injector is running and cannot be stopped from here'
}

# Warm both overlays so the measurement is about swapping, not building.
& $exe --test $Champion $SkinA | Out-Null
& $exe --test $Champion $SkinB | Out-Null

$before = (Lines $logPath).Count
$proc = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden
$ok = $false
for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Milliseconds 250
    try { Invoke-RestMethod -Uri "http://127.0.0.1:47312/?champ=0" -TimeoutSec 2 | Out-Null; $ok = $true; break } catch { }
}
Check $ok 'push server answered on 127.0.0.1:47312'

if ($ok) {
    $results = @()
    foreach ($pair in @(@($SkinA, 'A'), @($SkinB, 'B'))) {
        $skin = [int]$pair[0]
        $label = $pair[1]
        $startMark = (Lines $logPath).Count
        $reply = Push $Champion $skin
        Check ($reply -like 'ok*' -or $reply -like 'queued*' -or $reply -like 'already*') ("push {0} accepted (reply: {1})" -f $label, $reply)

        $ms = -1
        for ($i = 0; $i -lt 60; $i++) {
            Start-Sleep -Milliseconds 200
            $tail = @(Lines $logPath | Select-Object -Skip $startMark)
            $hit = $tail | Where-Object { $_ -match ("injected champ=" + $Champion + " skin=" + $skin + " in (\d+) ms") } | Select-Object -Last 1
            if ($hit -and ($hit -match "in (\d+) ms")) { $ms = [int]$Matches[1]; break }
            if ($tail | Where-Object { $_ -like '*live overlay swapped*' -and $_ -like ("*skin=" + $skin + "*") }) { $ms = 0; break }
        }
        $results += , @($label, $skin, $ms)
    }

    foreach ($r in $results) {
        $ms = [int]$r[2]
        Check ($ms -ge 0) ("pick {0} (skin {1}) reported a duration" -f $r[0], $r[1])
        Check ($ms -ge 0 -and $ms -le $MaxMs) ("pick {0} (skin {1}) applied in {2} ms (limit {3})" -f $r[0], $r[1], $ms, $MaxMs)
        Check ($ms -ge 0 -and $ms -le $BudgetMs) ("pick {0} (skin {1}) within the 1 s budget" -f $r[0], $r[1])
    }
}

if ($proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }

if ($failures.Count -gt 0) {
    (($failures | ForEach-Object { "FAIL: $_" }) -join "`r`n") | Set-Content -Path (Join-Path $OutDir 'red-us2-timing.txt') -Encoding UTF8
    Write-Host ("probe: inject timing FAILED ({0})" -f $failures.Count)
    exit 1
}
"PASS" | Set-Content -Path (Join-Path $OutDir 'green-us2-timing.txt') -Encoding UTF8
Write-Host "probe: inject timing OK"
exit 0
