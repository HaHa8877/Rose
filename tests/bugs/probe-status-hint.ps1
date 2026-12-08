# FR-019 / SC-008: a failure the player can see has to name the subsystem and an action.
#
# `--status` reported the last failure verbatim, and a verbatim line is not actionable. This provokes
# a real build failure (point the config at an empty directory, so the game wad is not there), then
# asks `--status` whether it names a subsystem and a next step.
#
# The fixture path is ASCII on purpose: this probe is about the wording of a failure, not about how a
# Chinese path survives a console pipe (that is probe-layouts' job).

param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [int]$Champion = 266,
    [int]$Skin = 266033,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

. (Join-Path $PSScriptRoot '_common.ps1')

Write-Host 'probe: a failure says what to do'

$exe = Get-Injector
Check 'the injector is installed' ([bool]$exe) $exe
if (-not $exe) { Finish 'status-hint' $OutDir; exit 1 }

$config = Join-Path $env:LOCALAPPDATA 'Rose\config.ini'
$backup = $config + '.status-hint-bak'
$fake = Join-Path $env:TEMP 'rose-no-such-game'
$hadConfig = Test-Path $config
if ($hadConfig) { Copy-Item $config $backup -Force }

try {
    if (Test-Path $fake) { Remove-Item $fake -Recurse -Force }
    New-Item -ItemType Directory -Force -Path (Join-Path $fake 'DATA\FINAL\Champions') | Out-Null
    $body = "[General]`r`ninstalled_version = 1.5.10`r`nleaguepath=$fake`r`n"
    [IO.File]::WriteAllText($config, $body, [Text.Encoding]::Default)

    # A build has to fail for there to be a failure to phrase. The exit code is not the assertion.
    & $exe --test $Champion $Skin 2>&1 | Out-Null

    $s = (& $exe --status | Select-Object -Last 1) | ConvertFrom-Json
    Check 'status answered' ([bool]$s) 'parsed'
    Check 'status names the failed build' ([bool]$s.lastBuildFailure) ([string]$s.lastBuildFailure)
    Check 'the failure names its subsystem' ([string]$s.lastBuildFailure -match 'overlay|sound|suspend|mkoverlay') ([string]$s.lastBuildFailure)
    Check 'status offers a next step' ([bool]$s.nextStep) ([string]$s.nextStep)
    Check 'the next step names an action' ([string]$s.nextStep -match 'check|try|run|restart|free') ([string]$s.nextStep)
    Check 'the next step is not a repeat of the failure' ([string]$s.nextStep -ne [string]$s.lastBuildFailure) 'different text'
}
finally {
    if ($hadConfig) {
        # The config is small and frequently open; a single Copy-Item can lose the race and leave the
        # fixture in place, which makes the *next* probe fail for a reason that has nothing to do with it.
        for ($i = 0; $i -lt 5; $i++) {
            try { Copy-Item $backup $config -Force -ErrorAction Stop; break }
            catch { Start-Sleep -Milliseconds 300 }
        }
        Remove-Item $backup -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path $fake) { Remove-Item $fake -Recurse -Force -ErrorAction SilentlyContinue }
}

# After the fixture is gone, a normal build must work again - otherwise the probe left damage.
& $exe --test $Champion $Skin 2>&1 | Out-Null
Check 'the app still builds after the failure fixture is gone' ($LASTEXITCODE -eq 0) ("exit={0}" -f $LASTEXITCODE)

Finish 'status-hint' $OutDir
