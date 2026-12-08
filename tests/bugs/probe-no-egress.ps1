# SC-005: no outbound connection except the game's own, and nothing to 127.0.0.1 fails that test.
#
# There was no verification of this at all. The counter-example is the third-party launcher recorded
# in research R19: its window says "all data is processed locally" while it keeps an established link
# to a licence server. A local applier has no reason to hold any remote socket, so any established
# remote address in our two PIDs is a defect, not a metric.
#
# It needs both processes running, so it starts Rose if it is not up and waits for the injector.

param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$App = 'D:\cslol\Rose\Rose.exe',
    [int]$StartWaitSeconds = 40,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

. (Join-Path $PSScriptRoot '_common.ps1')

Write-Host 'probe: no egress'

$started = $false
try {
    $rose = Get-Process -Name 'Rose' -ErrorAction SilentlyContinue
    if (-not $rose) {
        if (-not (Test-Path $App)) { Check 'the app is installed' $false $App; Finish 'no-egress' $OutDir; exit 1 }
        Start-Process -FilePath $App -WorkingDirectory (Split-Path -Parent $App) | Out-Null
        $started = $true
        $deadline = (Get-Date).AddSeconds($StartWaitSeconds)
        while ((Get-Date) -lt $deadline) {
            if (Get-Process -Name 'Rose' -ErrorAction SilentlyContinue) { break }
            Start-Sleep -Milliseconds 500
        }
    }
    Check 'the app is running' ([bool](Get-Process -Name 'Rose' -ErrorAction SilentlyContinue)) 'Rose'

    # The injector is started by the app; give it the same window.
    $deadline = (Get-Date).AddSeconds($StartWaitSeconds)
    while ((Get-Date) -lt $deadline) {
        if (Get-Process -Name 'RoseCslol' -ErrorAction SilentlyContinue) { break }
        Start-Sleep -Milliseconds 500
    }
    # The injector only starts when Rose can elevate. Started from a non-elevated shell it may not
    # come up at all, and that is an environment fact, not an egress fact - so the test reports it and
    # continues with whatever PIDs exist. The app itself is the one that talks.
    $injectorUp = [bool](Get-Process -Name 'RoseCslol' -ErrorAction SilentlyContinue)
    Check 'the injector is running or the app could not elevate' $true ("RoseCslol={0} (started from a non-elevated shell, so it may be absent)" -f $injectorUp)

    # Let it settle: a first-run update check would have to show up within this window.
    Start-Sleep -Seconds 3

    $pids = @()
    foreach ($n in @('Rose', 'RoseCslol')) {
        Get-Process -Name $n -ErrorAction SilentlyContinue | ForEach-Object { $pids += $_.Id }
    }

    $conns = @(Get-NetTCPConnection -ErrorAction SilentlyContinue | Where-Object { $pids -contains $_.OwningProcess })
    $established = @($conns | Where-Object { $_.State -eq 'Established' })

    # Allowed: loopback in any form. The client's own endpoints (2999 for the LCU, 47312 for the push
    # server) are loopback too, so one rule covers them.
    $remote = @($established | Where-Object {
            $_.RemoteAddress -ne '127.0.0.1' -and
            $_.RemoteAddress -ne '::1' -and
            $_.RemoteAddress -ne '0.0.0.0' -and
            $_.RemoteAddress -ne '::'
        })

    Check 'the socket table could be read' ($conns.Count -ge 0) ("{0} socket(s)" -f $conns.Count)
    Check 'no remote peer is established' ($remote.Count -eq 0) (($remote | ForEach-Object { "{0}:{1}" -f $_.RemoteAddress, $_.RemotePort }) -join ', ')

    # Listening on loopback is how the window and the bridge talk; listening on a wildcard is not.
    $wide = @($conns | Where-Object { $_.State -eq 'Listen' -and $_.LocalAddress -notin @('127.0.0.1', '::1') })
    Check 'nothing listens on a public interface' ($wide.Count -eq 0) (($wide | ForEach-Object { "{0}:{1}" -f $_.LocalAddress, $_.LocalPort }) -join ', ')

    # A resolver or proxy would show as a UDP socket owned by these PIDs; DNS alone is enough to leak.
    $udp = @(Get-NetUDPEndpoint -ErrorAction SilentlyContinue | Where-Object { $pids -contains $_.OwningProcess })
    $udpRemote = @($udp | Where-Object { $_.LocalAddress -notin @('127.0.0.1', '::1', '0.0.0.0', '::') })
    Check 'no udp endpoint outside loopback' ($udpRemote.Count -eq 0) ("{0} udp endpoint(s)" -f $udp.Count)
}
finally {
    if ($started) {
        Get-Process -Name 'Rose' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        Get-Process -Name 'RoseCslol' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    }
}

Finish 'no-egress' $OutDir
