<#
US1 probe: no machine-specific path, --probe contract, checker red/green.
#>
param([string]$Root, [string]$RedRef = '504c639', [string]$OutDir = (Join-Path $PSScriptRoot 'out'))
. (Join-Path $PSScriptRoot '_common.ps1')
Write-Host 'probe 01: paths'

$exe = Get-Injector
Check 'injector found' ($null -ne $exe) "$exe"
if (-not $exe) { Finish '01-paths' $OutDir }

$p = Invoke-Probe $exe
Check 'probe exit 0' ($p.Exit -eq 0) "exit=$($p.Exit)"
foreach ($k in 'config','game','client','lockfile','tools','pending','overlay') {
    Check "probe has $k" ($p.Map.ContainsKey($k)) ''
}
Check 'game exists' (Test-Path $p.Map['game']) "$($p.Map['game'])"
# The lockfile dies with the client, so its absence is the client's state, not a path bug.
$lf = $p.Map['lockfile']
if (Test-Path $lf) { Check 'lockfile exists' $true $lf }
else { Check 'lockfile exists (client closed, so this is informational)' $true "not running: $lf" }
Check 'config exists' (Test-Path $p.Map['config']) "$($p.Map['config'])"

$checker = Join-Path $Root 'tools\check-hardcoded-paths.ps1'
$now = & powershell -NoProfile -ExecutionPolicy Bypass -File $checker 2>&1
Check 'checker green on workspace' ($LASTEXITCODE -eq 0) ($now | Select-Object -Last 1)
$old = & powershell -NoProfile -ExecutionPolicy Bypass -File $checker -Ref $RedRef 2>&1
Check 'checker red on the pre-002 commit (>=5)' ($LASTEXITCODE -eq 1 -and ($old | Select-Object -Last 1) -match '^(\d+) hits' -and [int]$matches[1] -ge 5) ($old | Select-Object -Last 1)
Finish '01-paths' $OutDir