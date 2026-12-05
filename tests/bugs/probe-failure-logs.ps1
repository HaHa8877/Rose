<#
003 T054: FR-012 says every failure branch leaves exactly one actionable log line.
Until now nothing checked that - the wording was verified by reading the code only.

This probe breaks `mkoverlay` on purpose (a stub `mod-tools.exe` that produces no wad),
builds one skin, and asserts:

  * exactly one `mkoverlay failed (exit=...)` line - no bare `mkoverlay exit=` line and
    no second `overlay not produced` line;
  * that line names the mods, the work directory and the game directory, so a user can
    act on it;
  * a second build of the same skin adds no duplicate (deduped per skin and exit code);
  * after the real tool is put back, the same skin builds and logs `overlay ok`.

The stub is restored in a finally block.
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

Write-Host 'probe: failure logs'

if (-not (Test-Path $exe)) { Check 'injector present' $false; Finish 'failure-logs' $outDir }
if (-not (Test-Path $modTools)) { Check 'mod-tools.exe present' $false; Finish 'failure-logs' $outDir }
if (Test-Path $backup) { Remove-Item $backup -Force }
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

$restored = $false
try {
    Copy-Item $modTools $backup -Force
    # A stub that cannot produce an overlay, and that exits on its own: wad-extract.exe
    # rejects cslol's arguments, so the build fails without leaving a process behind.
    Stop-ToolHolders
    Copy-Item (Join-Path $tools 'wad-extract.exe') $modTools -Force

    if (Test-Path $ovCache) { Remove-Item $ovCache -Recurse -Force }

    $mark = LineCount
    & $exe --test $Champ $Skin | Out-Null
    $first = Tail $mark
    $first | ForEach-Object { Write-Host ('    ' + $_) }

    $failLines = @($first | Where-Object { $_ -match 'mkoverlay failed \(exit=' })
    $bareExit = @($first | Where-Object { $_ -match 'mkoverlay exit=' -and $_ -notmatch 'mkoverlay failed' })
    $notProduced = @($first | Where-Object { $_ -match 'overlay not produced' })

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
    Check ('two pushes in one process left one line, got ' + $repeat.Count) ($repeat.Count -le 1)

    # Recovery: with the real tool back the same skin must build again.
    Stop-ToolHolders
    Copy-Item $backup $modTools -Force
    $restored = $true
    if (Test-Path $ovCache) { Remove-Item $ovCache -Recurse -Force }
    $mark3 = LineCount
    & $exe --test $Champ $Skin | Out-Null
    $third = Tail $mark3
    $ok = @($third | Where-Object { $_ -match 'overlay ok' })
    Check ('the real tool builds the skin again, got ' + $ok.Count + ' ok line(s)') ($ok.Count -ge 1)
}
finally {
    for ($i = 0; $i -lt 20; $i++) {
        try { Copy-Item $backup $modTools -Force -ErrorAction Stop; break }
        catch { Start-Sleep -Milliseconds 500 }
    }
    if (Test-Path $backup) { Remove-Item $backup -Force -ErrorAction SilentlyContinue }
}

Finish 'failure-logs' $outDir
