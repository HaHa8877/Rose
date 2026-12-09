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

# Never touch the live config: ROSE_CONFIG points the injector at this throwaway copy.
$config = Join-Path $env:TEMP 'rose-probe-status\config.ini'
$fake = Join-Path $env:TEMP 'rose-no-such-game'

try {
    if (Test-Path $fake) { Remove-Item $fake -Recurse -Force }
    New-Item -ItemType Directory -Force -Path (Join-Path $fake 'DATA\FINAL\Champions') | Out-Null
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $config) | Out-Null
    $body = "[General]`r`ninstalled_version = 1.5.10`r`nleaguepath=$fake`r`n"
    [IO.File]::WriteAllText($config, $body, [Text.Encoding]::Default)
    $env:ROSE_CONFIG = $config

    # A build has to fail for there to be a failure to phrase, and a cached overlay answers without
    # building at all - which is how this check used to pass on stale lines from earlier runs.
    $cached = Join-Path $env:LOCALAPPDATA ("Rose\cslol-bridge\overlay-cache\{0}\{1}" -f $Champion, $Skin)
    if (Test-Path $cached) { Remove-Item $cached -Recurse -Force -ErrorAction SilentlyContinue }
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
    $env:ROSE_CONFIG = $null
    $scratch = Split-Path -Parent $config
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path $fake) { Remove-Item $fake -Recurse -Force -ErrorAction SilentlyContinue }
}

# After the fixture is gone, a normal build must work again - otherwise the probe left damage.
& $exe --test $Champion $Skin 2>&1 | Out-Null
Check 'the app still builds after the failure fixture is gone' ($LASTEXITCODE -eq 0) ("exit={0}" -f $LASTEXITCODE)

# A build that worked must clear the failure, or the panel keeps sending the player to leaguepath.
$after = (& $exe --status | Select-Object -Last 1) | ConvertFrom-Json
Check 'a build that worked clears the last failure' (-not [string]$after.lastBuildFailure) ("[" + [string]$after.lastBuildFailure + "]")
$tail = @()
if ($after.logPath -and (Test-Path $after.logPath)) { $tail = Get-Content $after.logPath -Tail 120 }
Check 'the supported merge path is not logged as a failure' (-not (($tail -join "`n") -match 'overlay merge failed: self-merge')) 'no stale failure line'

Finish 'status-hint' $OutDir
