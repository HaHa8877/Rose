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
    # 008: the update playbook — read-only status/check, the version cross-check,
    # what upstream changed (and what it deleted), and the one-page report.
    'probe-update-status.ps1',
    'probe-update-check.ps1',
    'probe-update-version.ps1',
    'probe-update-vendorediff.ps1',
    'probe-update-report.ps1',
    # 009: the data Rose reads goes stale on patch day even when the program is fine.
    # status/refresh/slots/rollback all work against the official 1.6.3 layout, so they
    # run here regardless of whose build is installed.
    'probe-data-status.ps1',
    'probe-data-skins.ps1',
    'probe-data-slots.ps1',
    'probe-data-rollback.ps1',
    # last on purpose: it starts and stops the app to watch its sockets
    'probe-no-egress.ps1'
)
# 这些探针测的是**我们的构建**（C# 桥、皮肤库、注入器）。这台机器装的是作者官方版
# （`_internal` 里没有 rose-cslol）时它们必然全红——那不是回归，是环境不对。
# 假绿不行，假红也不行，所以 skip 并说清原因。
$standalone = @('probe-package.ps1', 'probe-update-status.ps1', 'probe-update-check.ps1', 
                'probe-update-version.ps1', 'probe-update-vendorediff.ps1', 'probe-update-report.ps1', 
                'probe-data-status.ps1', 'probe-data-skins.ps1', 'probe-data-slots.ps1',
                'probe-data-rollback.ps1',
                'probe-no-egress.ps1')
$productOk = Test-Path (Join-Path $Root '_internal\rose-cslol\champions.json')
$skipped = 0
$outDir = Join-Path $PSScriptRoot 'out'
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }
$pass = 0; $fail = 0
foreach ($p in $probes) {
    $path = Join-Path $PSScriptRoot $p
    if (-not (Test-Path $path)) { Write-Host "skip $p (missing)"; continue }
    if (-not $productOk -and ($standalone -notcontains $p)) {
        $skipped++
        Write-Host ("skip {0,-30} our build is not installed here" -f $p)
        continue
    }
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
Write-Host ("probes: {0} passed, {1} failed, {2} skipped" -f $pass, $fail, $skipped)
if ($fail -gt 0) { exit 1 } else { exit 0 }
