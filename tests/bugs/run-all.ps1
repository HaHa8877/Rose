<#
Run every probe (002 regressions plus the 003 sound, layout and timing ones).
Each probe's output is kept in out\<probe>.txt so a red run is diagnosable
without re-running it. Exit 1 when any probe fails.
#>
param([string]$Root)
if (-not $Root) { $Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$probes = @(
    'probe-wad-reader.ps1',
    'probe-paths.ps1',
    'probe-loading-name.ps1',
    'probe-overlay-reuse.ps1',
    'probe-sound-paths.ps1',
    'probe-sound-cache.ps1',
    'probe-sound-pairing.ps1',
    'probe-sound-matrix.ps1',
    'probe-live-fingerprint.ps1',
    'probe-layouts.ps1',
    'probe-inject-timing.ps1',
    'probe-failure-logs.ps1',
    'probe-footprint.ps1',
    'probe-suspend.ps1',
    # probe-loading-art.ps1 stays out of this list on purpose: it has to hand a Chinese game path to
    # mod-tools, and Windows PowerShell 5 passes native arguments in the ANSI code page, so it fails
    # here and passes under PowerShell 7. Run it directly; validation.md records its result.
    'probe-status-hint.ps1',
    'probe-no-touch.ps1',
    'probe-stop-injection.ps1',
    'probe-library-safety.ps1',
    # The remote library: the catalogue replaces the local mirror, so these three cover what the
    # 4 GB folder used to do — it answers, a package arrives on demand, and the folder stays small.
    'probe-catalog.ps1',
    'probe-catalog-ui.ps1',
    'probe-no-scan.ps1',
    'probe-download.ps1',
    'probe-cache-budget.ps1',
    'probe-package.ps1',
    # last on purpose: it starts and stops the app to watch its sockets
    'probe-no-egress.ps1'
)
$outDir = Join-Path $PSScriptRoot 'out'
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }
$pass = 0; $fail = 0
foreach ($p in $probes) {
    $path = Join-Path $PSScriptRoot $p
    if (-not (Test-Path $path)) { Write-Host "skip $p (missing)"; continue }
    $log = Join-Path $outDir ($p -replace '\.ps1$', '.txt')
    & powershell -NoProfile -ExecutionPolicy Bypass -File $path -Root $Root *> $log
    if ($LASTEXITCODE -eq 0) {
        $pass++
        $tail = (Get-Content $log | Select-Object -Last 1)
        Write-Host ("ok   {0,-30} {1}" -f $p, $tail)
    } else {
        $fail++
        Write-Host ("FAIL {0}" -f $p)
        Get-Content $log | Select-String -Pattern 'FAIL|Error|Exception' |
            Select-Object -First 6 | ForEach-Object { Write-Host ("     " + $_.Line) }
    }
}
Write-Host ("probes: {0} passed, {1} failed" -f $pass, $fail)
if ($fail -gt 0) { exit 1 } else { exit 0 }
