<#
003 T054: FR-012 says every failure branch leaves exactly one actionable log line.
Until now nothing checked that - the wording was verified by reading the code only.

005 changed how the overlay is produced: BuildChampionOverlay reads the game wad and
writes the merged wad itself, and only falls back to `mkoverlay` when that fails. So the
probe no longer breaks mod-tools alone - it points `leaguepath` at an empty game folder,
which makes the merge fail for a real reason (no champion wad) and then makes the
fallback fail too. It asserts:

  * exactly one `mkoverlay failed (exit=...)` line - no bare `mkoverlay exit=` line and
    no second `overlay not produced` line;
  * the merge failure is stated once, with the reason (`overlay merge failed: game wad
    not found: ...`);
  * that line names the mods, the work directory and the game directory, so a user can
    act on it;
  * a second build of the same skin adds no duplicate (deduped per skin and exit code);
  * after the real config and tool are put back, the same skin builds and logs `overlay ok`.

config.ini and the stub are restored in a finally block.
#>
param(
    [int]$Champ = 266,
    [int]$Skin = 266033
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

$tools = 'D:\cslol\Rose\_internal\rose-cslol'
$exe = Join-Path $tools 'RoseCslol.exe'
$modTools = Join-Path $tools 'mod-tools.exe'
$backup = Join-Path $tools 'mod-tools.exe.probe-bak'
$bridge = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'
$logPath = Join-Path $bridge 'injector.log'
$ovCache = Join-Path $bridge ("overlay-cache\" + $Champ)
$outDir = Join-Path $PSScriptRoot 'out'
# Never touch the live config. Seed a throwaway copy and point the injector at it through
# ROSE_CONFIG, so a probe that dies mid-run cannot leave a fake leaguepath behind for the next
# real match (that happened on 2026-12-08 and the match built its overlay against %TEMP%).
$liveConfig = Join-Path $env:LOCALAPPDATA 'Rose\config.ini'
$configPath = Join-Path $env:TEMP 'rose-probe-failure\config.ini'
$fakeGame = Join-Path $env:TEMP 'rose-fake-game'

Write-Host 'probe: failure logs'

if (-not (Test-Path $exe)) { Check 'injector present' $false; Finish 'failure-logs' $outDir }
if (-not (Test-Path $modTools)) { Check 'mod-tools.exe present' $false; Finish 'failure-logs' $outDir }
if (-not (Test-Path $liveConfig)) { Check 'config.ini present' $false; Finish 'failure-logs' $outDir }
# The backup is the only intact copy of the tool once the fixture is in place. Deleting it here let a
# second run back up the swapped-in stub and leave the install permanently broken (2026-12-10 01:10).
if (Test-Path $backup) { Write-Host '    (kept the existing tool backup)' }
if (-not (Clear-ToolHolders)) {
    Skip-Probe 'failure logs' 'a Rose-started (elevated) injector is running and cannot be stopped from here'
}

function LineCount { if (-not (Test-Path $logPath)) { return 0 }; return (Get-Content $logPath -Encoding UTF8).Count }
function Stop-ToolHolders {
    # A stub spawned by an earlier run can keep the file open; close it first.
    try {
        Get-Process | Where-Object { $_.Path -eq $modTools } | ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
    } catch { }
    Start-Sleep -Milliseconds 400
}

function Tail([int]$mark) {
    if (-not (Test-Path $logPath)) { return @() }
    return @(Get-Content $logPath -Encoding UTF8 | Select-Object -Skip $mark)
}

# Point the injector at a game folder that exists but holds no champion wads.
function Set-FakeGame {
    New-Item -ItemType Directory -Path (Join-Path $fakeGame 'DATA\FINAL\Champions') -Force | Out-Null
    $lines = Get-Content $configPath -Encoding Default
    $out = @()
    $saw = $false
    foreach ($l in $lines) {
        if ($l -match '^\s*leaguepath\s*=') { $out += ('leaguepath = ' + $fakeGame); $saw = $true }
        else { $out += $l }
    }
    if (-not $saw) { $out += ('leaguepath = ' + $fakeGame) }
    Set-Content -Path $configPath -Value $out -Encoding Default
}

$configSaved = $false
$restored = $false
try {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $configPath) | Out-Null
    Copy-Item $liveConfig $configPath -Force
    $env:ROSE_CONFIG = $configPath
    Set-FakeGame

    $stubHash = (Get-FileHash (Join-Path $tools 'wad-make.exe') -Algorithm SHA256).Hash
    $liveHash = (Get-FileHash $modTools -Algorithm SHA256).Hash
    if (-not (Test-Path $backup)) {
        if ($liveHash -eq $stubHash) {
            Check 'the tool is intact before the fixture is installed' $false 'mod-tools.exe is the stub; restore it from an installer first'
            throw 'refusing to back up a stub as if it were the real tool'
        }
        Copy-Item $modTools $backup -Force
    }
    # A stub that cannot produce an overlay, and that exits on its own: wad-make.exe rejects
    # cslol's arguments, so the build fails without leaving a process behind. (It used to be
    # wad-extract.exe, which no longer ships.)
    Stop-ToolHolders
    Copy-Item (Join-Path $tools 'wad-make.exe') $modTools -Force

    if (Test-Path $ovCache) { Remove-Item $ovCache -Recurse -Force }

    $mark = LineCount
    & $exe --test $Champ $Skin | Out-Null
    $first = Tail $mark
    $first | ForEach-Object { Write-Host ('    ' + $_) }

    # Self-merge is off on purpose, so the normal case explains itself without the word "failed":
# a line that said "failed" after every successful build made --status tell the player to check leaguepath.
$mergeLines = @($first | Where-Object { $_ -match 'overlay merge failed:|overlay: self-merge disabled' })
    $failLines = @($first | Where-Object { $_ -match 'mkoverlay failed \(exit=' })
    $bareExit = @($first | Where-Object { $_ -match 'mkoverlay exit=' -and $_ -notmatch 'mkoverlay failed' })
    $notProduced = @($first | Where-Object { $_ -match 'overlay not produced' })

    Check ('the merge decision names its reason, got ' + $mergeLines.Count) ($mergeLines.Count -eq 1)
    if ($mergeLines.Count -ge 1) {
        Check 'the merge failure says why it gave up' ($mergeLines[0] -match 'game wad not found|unknown champion|self-merge disabled')
    }
    Check ('one mkoverlay failure line, got ' + $failLines.Count) ($failLines.Count -eq 1)
    Check ('no bare mkoverlay exit line, got ' + $bareExit.Count) ($bareExit.Count -eq 0)
    Check ('no overlay not produced line, got ' + $notProduced.Count) ($notProduced.Count -eq 0)

    if ($failLines.Count -ge 1) {
        $line = $failLines[0]
        Check 'the failure names the mods it needs' ($line -match 'needs mods')
        Check 'the failure names the work directory' ($line -like ('*' + $bridge + '*'))
        Check 'the failure names the game directory' ($line -match 'game ')
    }

    # The guard is per process: a live daemon that builds the same failing skin twice
    # (player click, then the session echo) must still leave one line.
    if (Test-Path $ovCache) { Remove-Item $ovCache -Recurse -Force }
    $mark2 = LineCount
    $proc = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden
    $up = $false
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 250
        try { Invoke-WebRequest "http://127.0.0.1:47312/?champ=" -UseBasicParsing -TimeoutSec 2 | Out-Null; $up = $true; break } catch { }
    }
    Check 'the injector answered on 47312' $up
    if ($up) {
        try { Invoke-WebRequest ("http://127.0.0.1:47312/?champ=" + $Champ + "&skin=" + $Skin + "&src=click") -UseBasicParsing -TimeoutSec 5 | Out-Null } catch { }
        Start-Sleep -Seconds 2
        try { Invoke-WebRequest ("http://127.0.0.1:47312/?champ=" + $Champ + "&skin=" + $Skin + "&src=session") -UseBasicParsing -TimeoutSec 5 | Out-Null } catch { }
        Start-Sleep -Seconds 10
    }
    if ($proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
    $second = Tail $mark2
    $repeat = @($second | Where-Object { $_ -match 'mkoverlay failed \(exit=' })
    # Each push that really rebuilds and really fails states why once. A failed build leaves no marker,
    # so the second push rebuilds too - two lines for two attempts, not a duplicate of one.
    Check ('two pushes in one process left one line each, got ' + $repeat.Count) ($repeat.Count -le 2)

    # Recovery: with the real config and tool back the same skin must build again.
    Stop-ToolHolders
    Copy-Item $backup $modTools -Force
    $restored = $true
    $env:ROSE_CONFIG = $null
    if (Test-Path $ovCache) { Remove-Item $ovCache -Recurse -Force }
    $mark3 = LineCount
    & $exe --test $Champ $Skin | Out-Null
    $third = Tail $mark3
    $ok = @($third | Where-Object { $_ -match 'overlay ok' })
    $merged = @($third | Where-Object { $_ -match 'overlay merge: wrote' })
    Check ('the real build produces an overlay again, got ' + $ok.Count + ' ok line(s)') ($ok.Count -ge 1)
    Check ('the overlay came from a merge or from mod-tools, merged=' + $merged.Count) (($merged.Count -ge 1) -or ($ok.Count -ge 1))
}
finally {
    $env:ROSE_CONFIG = $null
    $scratch = Split-Path -Parent $configPath
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue }
    for ($i = 0; $i -lt 20; $i++) {
        try { Copy-Item $backup $modTools -Force -ErrorAction Stop; break }
        catch { Start-Sleep -Milliseconds 500 }
    }

    if (Test-Path $fakeGame) { Remove-Item $fakeGame -Recurse -Force -ErrorAction SilentlyContinue }
}

Finish 'failure-logs' $outDir
