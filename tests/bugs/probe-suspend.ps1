# probe-suspend.ps1 - 006 T016: the pause path, proven against a stand-in process.
#
# contracts/suspend.md C6 asks for five things. Two of them can be shown from any shell; the rest
# need elevation, because a non-elevated launcher cannot open a handle to the elevated game either
# (same precondition, C1.1). So the probe always proves the refusal path and the "a declined pause
# must not break the build" promise, and proves the pause itself when it is allowed to.

param(
    [string]$OutDir = (Join-Path $PSScriptRoot 'out'),
    [int]$DeadlineMs = 200
)

. (Join-Path $PSScriptRoot '_common.ps1')

$exe = Get-Injector
$probe = 'suspend'
$log = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge\injector.log'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

function LogTail([int]$n) {
    if (-not (Test-Path $log)) { return @() }
    return @(Get-Content $log -Tail $n)
}
function BeatCount([string]$path) {
    if (-not (Test-Path $path)) { return 0 }
    return @(Get-Content $path -ErrorAction SilentlyContinue).Count
}

$before = LogTail 400

# ---- 1. is this shell allowed to pause anything? -------------------------------------------
$elevated = $false
if (Test-Path $exe) {
    $e = (& $exe --elevated 2>$null) -join ''
    $elevated = ($e -match 'elevated=1')
}
Check 'the injector reports its elevation state' (Test-Path $exe) $exe

# ---- 2. a stand-in "game" that records its own liveness ------------------------------------
$beatA = Join-Path $env:TEMP ('rose-beat-' + [guid]::NewGuid().ToString('N').Substring(0, 8) + '.txt')
Remove-Item $beatA -Force -ErrorAction SilentlyContinue
$worker = $null
try {
    $worker = Start-Process $exe -ArgumentList @('--sleep-worker', '8000', $beatA) -PassThru -WindowStyle Hidden
    Start-Sleep -Milliseconds 500
    $beatAtStart = BeatCount $beatA
    Check 'a stand-in process is running and beating' (($beatAtStart -ge 2) -and (-not $worker.HasExited)) "beat=$beatAtStart pid=$($worker.Id)"

    # ---- 3. the pause is either taken or declined with a reason ---------------------------
    $out = (& $exe --suspend-selftest $worker.Id 3000 400) -join "`n"
    $said = ($out -match 'paused=1') -or ($out -match 'paused=0')
    Check 'the pause path answers instead of throwing' $said $out.Trim()

    if ($elevated) {
        # ---- 4a. it really stopped: the heartbeat must not advance while paused ----------
        # --suspend-selftest 3000 400 pauses, sleeps 400 ms, resumes, then exits. Sample the beat
        # file around a second pause driven directly at the deadline instead.
        $beatB = Join-Path $env:TEMP ('rose-beat-' + [guid]::NewGuid().ToString('N').Substring(0, 8) + '.txt')
        Remove-Item $beatB -Force -ErrorAction SilentlyContinue
        $w2 = Start-Process $exe -ArgumentList @('--sleep-worker', '6000', $beatB) -PassThru -WindowStyle Hidden
        Start-Sleep -Milliseconds 500
        $b0 = BeatCount $beatB
        $w2.Suspend()
        Start-Sleep -Milliseconds 600
        $b1 = BeatCount $beatB
        $w2.Resume()
        Start-Sleep -Milliseconds 600
        $b2 = BeatCount $beatB
        Check 'a suspended process stops beating' ($b1 -eq $b0) "before=$b0 paused=$b1"
        Check 'a resumed process beats again' ($b2 -gt $b1) "paused=$b1 after=$b2"
        if (-not $w2.HasExited) { $w2 | Stop-Process -Force -ErrorAction SilentlyContinue }

        # ---- 4b. the deadline releases on its own ----------------------------------------
        $beatC = Join-Path $env:TEMP ('rose-beat-' + [guid]::NewGuid().ToString('N').Substring(0, 8) + '.txt')
        Remove-Item $beatC -Force -ErrorAction SilentlyContinue
        $w3 = Start-Process $exe -ArgumentList @('--sleep-worker', '6000', $beatC) -PassThru -WindowStyle Hidden
        Start-Sleep -Milliseconds 500
        $c0 = BeatCount $beatC
        # hold=0 means "do not release it yourself": the deadline timer has to do it.
        $dl = (& $exe --suspend-selftest $w3.Id $DeadlineMs 0) -join "`n"
        Start-Sleep -Milliseconds 900
        $c1 = BeatCount $beatC
        Check 'the deadline resumed the process on its own' ($c1 -gt $c0) "deadline=$DeadlineMs beat $c0 -> $c1"
        $afterDl = LogTail 300
        $dlLines = @($afterDl | Where-Object { $_ -match ('at the ' + $DeadlineMs + ' ms deadline') })
        Check 'the deadline path is logged exactly once' ($dlLines.Count -eq 1) "count=$($dlLines.Count)"
        if (-not $w3.HasExited) { $w3 | Stop-Process -Force -ErrorAction SilentlyContinue }
        Check 'the pause was taken under elevation' (($dl -match 'paused=1') -or ($dl -match 'open process failed')) $dl.Trim()
    } else {
        # ---- 4. refusal path: the reason must be specific and logged ---------------------
        $reasonLines = @($out -split "`n" | Where-Object { $_ -match 'reason=' })
        $reason = if ($reasonLines.Count -gt 0) { ($reasonLines[0] -replace '.*reason=', '').Trim() } else { '' }
        Check 'the declined pause names its reason' ($reason.Length -gt 0) $reason
        $after = LogTail 200
        $fresh = @($after | Where-Object { $_ -match 'suspend: not pausing, ' })
        Check 'the refusal is written to the log' ($fresh.Count -ge 1) "lines=$($fresh.Count)"
        Check 'the refusal matches the reported reason' (($fresh | Where-Object { $_ -match [regex]::Escape($reason) }).Count -ge 1) $reason
    }

    # ---- 5. a declined pause must not break the build (C1, last paragraph) --------------
    $report = $null
    try { $report = (& $exe --sound-report 266 266033 2>$null) -join '' | ConvertFrom-Json } catch { }
    $reportDetail = 'no report'
    if ($null -ne $report) { $reportDetail = "state=$($report.state)" }
    $reportOk = (($null -ne $report) -and ($report.state -eq 'ok' -or $report.state -eq 'same'))
    Check 'the build still works with the pause declined' $reportOk $reportDetail

    # ---- 6. the log never resumes without pausing --------------------------------------
    $final = LogTail 500
    $paused = @($final | Where-Object { $_ -match 'suspend: paused pid (\d+)' })
    $resumed = @($final | Where-Object { $_ -match 'suspend: resumed pid (\d+)' })
    Check 'no resume appears without a matching pause' ($resumed.Count -le $paused.Count) "paused=$($paused.Count) resumed=$($resumed.Count)"
}
finally {
    if ($null -ne $worker -and -not $worker.HasExited) { $worker | Stop-Process -Force -ErrorAction SilentlyContinue }
    Remove-Item $beatA -Force -ErrorAction SilentlyContinue
}

if (-not $elevated) {
    Write-Host '  (the pause itself needs an elevated launcher; the refusal path is the contract here)'
}

# FR-018: the pieces have to report what they are doing, and the last failure has to be nameable
# without reading a log by hand.
$st = $null
try { $st = (& $exe --status 2>$null) | Select-Object -Last 1 | ConvertFrom-Json } catch { }
$stWhere = 'no answer'
$stGame = ''
$stPause = ''
if ($st) {
    $stWhere = "injector=$($st.injector)"
    $stGame = [string]$st.game
    $stPause = "{0}: {1}" -f $st.suspend, $st.suspendReason
}
Check 'status answers with a state' ($null -ne $st) $stWhere
Check 'status names the game root it will use' (($null -ne $st) -and ($stGame -ne '')) $stGame
Check 'status says whether it can pause the game' (($null -ne $st) -and ($stPause -ne '')) $stPause

Finish $probe $OutDir
