<#
004 R9: the live folder is what runoverlay reads, and it is only ever added to. After a game
patch the leftover wads silently shadow the new data - wrong textures, missing sound - and
nothing in the log says so. The fingerprint of the game's own champion wads has to be what
decides whether that folder still belongs to this patch.

Checks: a fingerprint is written and well formed; a repeat run does not reset the folder
(switching champion is not a patch); a corrupted fingerprint does trigger exactly one reset
and is then rewritten.
#>
param(
    [string]$Root,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

$exe = Get-Injector
if (-not $exe) { Write-Host 'FAIL: injector not found'; exit 1 }
$logPath = Join-Path $BridgeDir 'injector.log'
$live = Join-Path $BridgeDir 'live'
$fpPath = Join-Path $live '.fingerprint'
$hex = '^[0-9a-f]{64}$'

Write-Host 'probe: live fingerprint'

if (-not (Test-Path (Join-Path $BridgeDir 'work'))) {
    Check 'bridge work folder exists' $false $BridgeDir
    Finish 'probe-live-fingerprint' $OutDir
}

function Invoke-Build([int]$champ, [int]$skin) {
    $before = 0
    if (Test-Path $logPath) { $before = (Get-Content $logPath).Count }
    & $exe --test $champ $skin | Out-Null
    if (Test-Path $logPath) { return @(Get-Content $logPath | Select-Object -Skip $before) }
    return @()
}

# The first build writes the fingerprint for the current patch.
$null = Invoke-Build 777 777065
$fp = ''
if (Test-Path $fpPath) { $fp = (Get-Content $fpPath -Raw).Trim() }
Check 'fingerprint written' ($fp -match $hex) $fp

# A different champion is not a patch: the folder must survive untouched.
$tail = Invoke-Build 266 266033
$resetOnSwitch = @($tail | Where-Object { $_ -like '*live reset: game data changed*' })
Check 'switching champion does not reset the live folder' ($resetOnSwitch.Count -eq 0) ("{0} reset line(s)" -f $resetOnSwitch.Count)

$liveWads = @(Get-ChildItem $live -Filter '*.wad.client' -File -Recurse -ErrorAction SilentlyContinue)
Check 'live folder still carries wads' ($liveWads.Count -ge 1) ("{0} file(s)" -f $liveWads.Count)

# A stale fingerprint (a patch happened under an old build) must cost exactly one reset.
$bogus = ('a' * 64)
[System.IO.File]::WriteAllText($fpPath, $bogus, (New-Object System.Text.UTF8Encoding($false)))
$tail = Invoke-Build 777 777065
$resets = @($tail | Where-Object { $_ -like '*live reset: game data changed (fingerprint mismatch)*' })
Check 'a changed fingerprint resets the live folder once' ($resets.Count -eq 1) ("{0} reset line(s)" -f $resets.Count)

$fp2 = ''
if (Test-Path $fpPath) { $fp2 = (Get-Content $fpPath -Raw).Trim() }
Check 'fingerprint rewritten after the reset' (($fp2 -match $hex) -and ($fp2 -ne $bogus)) $fp2
Check 'the new fingerprint matches the old one' ($fp2 -eq $fp) ("{0} vs {1}" -f $fp2, $fp)

$liveWads = @(Get-ChildItem $live -Filter '*.wad.client' -File -Recurse -ErrorAction SilentlyContinue)
Check 'live folder repopulated after the reset' ($liveWads.Count -ge 1) ("{0} file(s)" -f $liveWads.Count)

Finish 'probe-live-fingerprint' $OutDir

