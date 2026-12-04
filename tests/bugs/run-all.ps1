<#
Run every probe (002 regressions plus the 003 sound, layout and timing ones).
Exit 1 when any probe fails.
#>
param([string]$Root)
if (-not $Root) { $Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$probes = @(
    'probe-paths.ps1',
    'probe-loading-name.ps1',
    'probe-overlay-reuse.ps1',
    'probe-sound-paths.ps1',
    'probe-sound-cache.ps1',
    'probe-sound-matrix.ps1',
    'probe-layouts.ps1',
    'probe-inject-timing.ps1',
    'probe-failure-logs.ps1',
    'probe-package.ps1'
)
$pass = 0; $fail = 0
foreach ($p in $probes) {
    $path = Join-Path $PSScriptRoot $p
    if (-not (Test-Path $path)) { Write-Host "skip $p (missing)"; continue }
    & powershell -NoProfile -ExecutionPolicy Bypass -File $path -Root $Root | Out-Null
    if ($LASTEXITCODE -eq 0) { $pass++ } else { $fail++ }
}
Write-Host ("probes: {0} passed, {1} failed" -f $pass, $fail)
if ($fail -gt 0) { exit 1 } else { exit 0 }