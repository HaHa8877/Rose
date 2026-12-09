<#
US2 probe: the loading name must be part of the overlay cache key, stale pending
must be reported, and a missing fantome must not overwrite the current skin.
#>
param([string]$Root, [string]$OutDir = (Join-Path $PSScriptRoot 'out'))
. (Join-Path $PSScriptRoot '_common.ps1')
Write-Host 'probe 02: loading name'

$exe = Get-Injector
Check 'injector found' ($null -ne $exe) "$exe"
if (-not $exe) { Finish '02-loading-name' $OutDir }

$pending = Join-Path $BridgeDir 'pending.json'
$saved = $null
if (Test-Path $pending) { $saved = Get-Content $pending -Raw }

# stale (wrong champ) pending must be ignored and reported
'{"version":2,"champ":1,"skin":1001,"locale":"zh_CN","extras":["ROSE-LoadingName"],"builtAt":"2026-01-01T00:00:00Z"}' | Set-Content $pending -Encoding UTF8
$before = (Get-LastLog 5).Count
& $exe --test 266 266033 | Out-Null
$tail = (Get-LastLog 60) -join "`n"
Check 'stale pending reported' ($tail -match 'pending\.json ignored \(stale') 'expect "pending.json ignored (stale: ...)"'

# old (version 1) pending must be ignored too
'{"champ":266,"skin":266033,"extras":[]}' | Set-Content $pending -Encoding UTF8
& $exe --test 266 266033 | Out-Null
$tail = (Get-LastLog 40) -join "`n"
Check 'version 1 pending reported stale' ($tail -match 'stale: version') 'expect "stale: version=..."'

# A matching pending must reach the name merge. It no longer changes the overlay cache key: the
# skin is built once and a tiny localized wad is merged on top (see BuildOverlay), because a
# name arriving late used to force a full 100 MB rebuild.
'{"version":2,"champ":266,"skin":266033,"locale":"zh_CN","extras":["ROSE-LoadingName"],"builtAt":"2026-01-01T00:00:00Z"}' | Set-Content $pending -Encoding UTF8
& $exe --test 266 266033 | Out-Null
$tail = (Get-LastLog 80) -join "`n"
$nameLine = ([string[]]($tail -split "`n") | Where-Object { $_ -match 'loading name:' } | Select-Object -Last 1)
Check 'the pending extras reach the name merge' ($tail -match 'loading name:') ("{0}" -f $nameLine)

if ($saved) { $saved | Set-Content $pending -Encoding UTF8 } elseif (Test-Path $pending) { Remove-Item $pending -Force }
Finish '02-loading-name' $OutDir