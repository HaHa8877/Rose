<#
US3 probe: a second build for the same pick must hit the cache (no rebuild),
the log must not start with a BOM, and no tool call may time out.
#>
param([string]$Root, [string]$OutDir = (Join-Path $PSScriptRoot 'out'))
. (Join-Path $PSScriptRoot '_common.ps1')
Write-Host 'probe 03: overlay reuse'

$exe = Get-Injector
Check 'injector found' ($null -ne $exe) "$exe"
if (-not $exe) { Finish '03-overlay-reuse' $OutDir }

& $exe --test 266 266033 | Out-Null
$first = (Get-LastLog 80) -join "`n"
& $exe --test 266 266033 | Out-Null
$second = (Get-LastLog 80) -join "`n"

Check 'first build produced an overlay' ($first -match 'overlay ok') 'expect overlay ok'
Check 'second build hit the cache' ($second -match 'overlay cache hit') 'expect overlay cache hit'
Check 'no tool timeout' (-not ($second -match 'tool timeout')) 'expect no tool timeout'

$logPath = Join-Path $BridgeDir 'injector.log'
$head = @(Get-Content $logPath -Encoding Byte -TotalCount 3)
$hasBom = ($head.Count -eq 3 -and $head[0] -eq 0xEF -and $head[1] -eq 0xBB -and $head[2] -eq 0xBF)
Check 'log has no BOM' (-not $hasBom) 'expect first bytes not EF BB BF'
Finish '03-overlay-reuse' $OutDir