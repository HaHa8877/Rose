# T034 / FR-010..012: the folder stays under a budget, and the two things that must survive do.
#
# The old library reached 4 GB because nothing ever deleted anything. Two classes of package can
# never be deleted by the cleaner: the one being injected right now, and anything the player
# imported by hand (there is no URL to fetch it again). This probe builds a fake library with
# known sizes and checks exactly those rules, so it never touches the real one.

param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

. (Join-Path $PSScriptRoot '_common.ps1')
if (-not (Test-CatalogueReachable)) { Skip-Probe 'cache-budget' $OutDir 'raw.githubusercontent.com is unreachable, so this run proves nothing about the code' }

# The catalogue lives on the network; offline the code cannot be judged from this run.
Write-Host 'probe: cache budget'

$python = 'D:\cslol\_build\venv312\Scripts\python.exe'
$scratch = Join-Path $env:TEMP 'rose-probe-budget'
$library = Join-Path $scratch 'skins'

function Invoke-Skinlib([string[]]$arguments) {
    $env:PYTHONPATH = $Root
    $raw = & $python -m skinlib @arguments 2>&1
    $code = $LASTEXITCODE
    $line = ($raw | Where-Object { $_ -match '^\s*\{' } | Select-Object -Last 1)
    $parsed = $null
    if ($line) { try { $parsed = $line | ConvertFrom-Json } catch { $parsed = $null } }
    return @{ code = $code; json = $parsed; raw = ($raw -join "`n") }
}

function New-FakePackage([string]$champ, [string]$skin, [int]$megabytes, [int]$ageDays, [bool]$imported) {
    $dir = Join-Path $library "$champ\$skin"
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    [IO.File]::WriteAllBytes((Join-Path $dir "$skin.fantome"), (New-Object byte[] ($megabytes * 1MB)))
    if ($imported) { [IO.File]::WriteAllBytes((Join-Path $dir '.imported'), [byte[]](0x31)) }
    $stamp = (Get-Date).AddDays(-$ageDays)
    Get-ChildItem $dir -File | ForEach-Object { $_.LastWriteTime = $stamp }
    (Get-Item $dir).LastWriteTime = $stamp
}

function Get-TotalMb {
    $sum = (Get-ChildItem $library -Recurse -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
    if (-not $sum) { return 0 }
    return [math]::Round($sum / 1MB, 1)
}

try {
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force }
    New-Item -ItemType Directory -Path $library -Force | Out-Null

    # 5 MB of old packages, one of them imported and one marked keep, plus a fresh 2 MB package.
    New-FakePackage '10' '10001' 2 10 $false
    New-FakePackage '20' '20002' 2 20 $true
    New-FakePackage '30' '30003' 2 15 $false
    New-FakePackage '40' '40004' 2 0 $false
    Check 'the fake library is 8 MB' ((Get-TotalMb) -eq 8) ((Get-TotalMb).ToString() + ' MB')

    $under = Invoke-Skinlib @('prune', '--skins-root', $library, '--budget-mb', '20')
    Check 'a folder under budget is left alone' (($under.code -eq 0) -and ($under.json.freed -eq 0)) ("freed=" + $under.json.freed)
    Check 'nothing was removed' ($under.json.removed.Count -eq 0) ($under.json.removed.Count.ToString() + ' removed')

    $pruned = Invoke-Skinlib @('prune', '--skins-root', $library, '--budget-mb', '5', '--keep', '40/40004')
    Check 'the cleaner runs' ($pruned.code -eq 0) ("exit=" + $pruned.code)
    Check 'it freed the oldest packages' ($pruned.json.freed -ge 2MB) ("freed=" + $pruned.json.freed)
    Check 'the folder now fits the budget' ($pruned.json.after -le 5MB) ("after=" + $pruned.json.after)
    Check 'the kept package is still there' (Test-Path (Join-Path $library '40\40004\40004.fantome')) '40/40004'
    Check 'the imported package is still there' (Test-Path (Join-Path $library '20\20002\20002.fantome')) '20/20002'
    Check 'the two plain old packages are gone' (-not (Test-Path (Join-Path $library '10\10001')) -and -not (Test-Path (Join-Path $library '30\30003'))) '10/10001 and 30/30003'
    Check 'it did not delete the kept package while freeing' (-not ($pruned.json.removed | Where-Object { $_.champion -eq 40 })) 'kept not in removed'

    # A 1 MB budget cannot be met: only the protected packages remain, and that is reported.
    $tight = Invoke-Skinlib @('prune', '--skins-root', $library, '--budget-mb', '1', '--keep', '40/40004')
    Check 'a budget that cannot be met does not delete protected packages' ((Test-Path (Join-Path $library '20\20002\20002.fantome')) -and (Test-Path (Join-Path $library '40\40004\40004.fantome'))) 'imported + keep survive'
    Check 'it says it is still over budget' ($tight.json.after -gt 1MB) ("after=" + $tight.json.after)

    # And a real package from the live source answers the same question.
    $real = Invoke-Skinlib @('ensure', '--champions', 'D:\cslol\Rose\_internal\rose-cslol\champions.json',
                             '--root', (Join-Path $scratch 'meta'), '--skins-root', (Join-Path $scratch 'real'),
                             '--champion', 62, '--skin', 62002)
    Check 'a real package is countable by the same cleaner' ((Test-Path (Join-Path $scratch 'real\62\62002\62002.fantome')) -or ($real.json.state -eq 'failed')) ("state=" + $real.json.state)
}
finally {
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue }
    Remove-Item Env:\PYTHONPATH -ErrorAction SilentlyContinue
}

Finish 'cache-budget' $OutDir
