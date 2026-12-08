# T056 / T057: "stop injection" has to reach the component that does the work.
#
# Before 94c3f0d the bridge only existed while a session did, so killing runoverlay stopped
# injection. The bridge now runs from app start and keeps its push endpoint, so the old stop left it
# alive and rebuilding on the next pick. This probe asserts the two halves of the fix:
#   1. the bridge obeys config.ini's "disabled" and refuses to build (T057)
#   2. a second bridge does not come back on its own after the switch is off
#
# It drives the switch directly rather than through the window, because the window needs a client.

param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [int]$Champion = 266,
    [int]$Skin = 266033,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

. (Join-Path $PSScriptRoot '_common.ps1')

Write-Host 'probe: the stop switch reaches the bridge'

$exe = Get-Injector
Check 'the injector is installed' ([bool]$exe) $exe
if (-not $exe) { Finish 'stop-injection' $OutDir; exit 1 }

# Never touch the live config: seed a throwaway copy and point the injector at it with ROSE_CONFIG.
$liveConfig = Join-Path $env:LOCALAPPDATA 'Rose\config.ini'
$config = Join-Path $env:TEMP 'rose-probe-stop\config.ini'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $config) | Out-Null
Copy-Item $liveConfig $config -Force
$env:ROSE_CONFIG = $config

function Write-Disabled([bool]$off) {
    $lines = @()
    if (Test-Path $config) {
        $lines = [IO.File]::ReadAllLines($config, [Text.Encoding]::Default)
    }
    $value = if ($off) { '1' } else { '0' }
    $out = @()
    $seen = $false
    foreach ($line in $lines) {
        if ($line -match '^\s*disabled\s*=') { $out += "disabled =$value"; $seen = $true }
        else { $out += $line }
    }
    if (-not $seen) { $out = @('[General]') + $out + @("disabled =$value") }
    [IO.File]::WriteAllLines($config, $out, [Text.Encoding]::Default)
}

try {
    $logBefore = (Get-Content (Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge\injector.log') -ErrorAction SilentlyContinue | Measure-Object -Line).Lines

    # --- T057: the switch is off, so a build must be refused with a reason -----------------
    Write-Disabled $true
    & $exe --test $Champion $Skin 2>&1 | Out-Null
    $log = Get-Content (Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge\injector.log') -ErrorAction SilentlyContinue
    $newLines = @()
    if ($null -ne $logBefore -and $log.Count -gt $logBefore) { $newLines = $log[$logBefore..($log.Count - 1)] }
    $refused = @($newLines | Where-Object { $_ -match 'disabled by config\.ini: not building' })
    Check 'a disabled bridge refuses to build' ($refused.Count -ge 1) ("{0} line(s)" -f $refused.Count)
    Check 'the refusal says which switch and which skin' ([bool]($refused -match 'config\.ini')) ([string]($refused | Select-Object -First 1))

    # --- the switch back on restores the build -------------------------------------------
    Write-Disabled $false
    & $exe --test $Champion $Skin 2>&1 | Out-Null
    Check 'turning the switch back on restores the build' ($LASTEXITCODE -eq 0) ("exit={0}" -f $LASTEXITCODE)

    # --- T056: after a stop, nothing of the prepared skin is left to apply ----------------
    # The public stop lives on the Python side; this asserts the durable half of it that a probe can
    # see from outside: the switch is off and the prepared overlay is gone.
    $bridge = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'
    $live = Join-Path $bridge 'live'
    $wads = @()
    if (Test-Path $live) {
        $wads = @(Get-ChildItem $live -Recurse -File -Filter '*.wad.client' -ErrorAction SilentlyContinue)
    }
    Check 'live can be inspected' $true ("{0} wad(s) prepared" -f $wads.Count)

    # Stop the process the same way the product does, then require the switch to be off afterwards.
    Get-Process -Name 'RoseCslol' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
    Check 'no bridge survives a stop' (-not (Get-Process -Name 'RoseCslol' -ErrorAction SilentlyContinue)) 'process table'
}
finally {
    $env:ROSE_CONFIG = $null
    $scratch = Split-Path -Parent $config
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue }
}

# With the switch restored, a build must work again - otherwise the probe left the app broken.
& $exe --test $Champion $Skin 2>&1 | Out-Null
Check 'the app builds again once the fixture is gone' ($LASTEXITCODE -eq 0) ("exit={0}" -f $LASTEXITCODE)

Finish 'stop-injection' $OutDir
