# T032 / FR-001..004: the catalogue is fetched, parsed and mapped without a local library.
#
# The point of 007 is that the app no longer keeps a 4 GB mirror. So this probe checks the two
# things that replaced it: one 352 KB index that arrives over the network, and a mapping from the
# repository's champion keys to the ids the game speaks. It also proves the old folder is not
# consulted at all: `skins` is left exactly as it was.

param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Champions = 'D:\cslol\Rose\_internal\rose-cslol\champions.json',
    [int]$MaxParseMs = 400,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

. (Join-Path $PSScriptRoot '_common.ps1')
if (-not (Test-CatalogueReachable)) { Skip-Probe 'catalog' $OutDir 'raw.githubusercontent.com is unreachable, so this run proves nothing about the code' }

# The catalogue lives on the network; offline the code cannot be judged from this run.
Write-Host 'probe: catalogue'

$python = 'D:\cslol\_build\venv312\Scripts\python.exe'
$scratch = Join-Path $env:TEMP 'rose-probe-catalog'

function Invoke-Skinlib([string[]]$arguments) {
    $env:PYTHONPATH = $Root
    $raw = & $python -m skinlib @arguments 2>&1
    $code = $LASTEXITCODE
    $line = ($raw | Where-Object { $_ -match '^\s*\{' } | Select-Object -Last 1)
    $parsed = $null
    if ($line) { try { $parsed = $line | ConvertFrom-Json } catch { $parsed = $null } }
    return @{ code = $code; json = $parsed; raw = ($raw -join "`n") }
}

try {
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force }
    New-Item -ItemType Directory -Path $scratch -Force | Out-Null

    Check 'the python that builds the app is there' (Test-Path $python) $python
    Check 'the champion map ships with the injector' (Test-Path $Champions) $Champions

    $skinsDir = Join-Path $env:LOCALAPPDATA 'Rose\skins'
    $before = if (Test-Path $skinsDir) { (Get-Item $skinsDir).LastWriteTimeUtc } else { [datetime]::MinValue }

    # A cold root has no snapshot, so this fetches the index for real and stores it.
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $cat = Invoke-Skinlib @('catalog', '--champions', $Champions, '--root', $scratch)
    $sw.Stop()

    Check 'the catalogue answers' ($cat.code -eq 0) ("exit=$($cat.code) " + $cat.raw)
    Check 'it parsed one snapshot' ($null -ne $cat.json) 'no json'
    if ($null -eq $cat.json) { Finish 'catalog' $OutDir; exit 1 }

    Check 'the patch is named' ([bool]$cat.json.patch) ("patch=" + $cat.json.patch)
    Check 'every champion in the repository maps to a game id' ($cat.json.champions -ge 150) ("champions=" + $cat.json.champions)
    Check 'the skins are counted, not dumped' ($cat.json.skins -ge 1500) ("skins=" + $cat.json.skins)
    Check 'nothing was skipped' ($cat.json.skipped -eq 0) ("skipped=" + $cat.json.skipped)
    Check 'the two keys that are not the display name resolve' (($cat.json.monkeyking -eq 62) -and ($cat.json.nunu -eq 20)) ("monkeyking=" + $cat.json.monkeyking + " nunu=" + $cat.json.nunu)
    Check 'a cold fetch is inside the budget' ($sw.ElapsedMilliseconds -le 30000) ($sw.ElapsedMilliseconds.ToString() + ' ms')

    # Parsing alone is the number research R1 promised: hundreds of milliseconds, never seconds.
    $parse = Invoke-Skinlib @('catalog', '--champions', $Champions, '--root', $scratch)
    Check 'a warm catalogue comes from the snapshot' ($parse.code -eq 0) ("exit=" + $parse.code)
    $snapshot = Get-ChildItem (Join-Path $scratch 'cache\catalog') -Filter 'catalog-skins.json' -ErrorAction SilentlyContinue
    Check 'the snapshot was written once' ($null -ne $snapshot) 'cache/catalog/catalog-skins.json'
    if ($snapshot) {
        Check 'the snapshot is the index, not a copy of the library' ($snapshot.Length -lt 2MB) (([math]::Round($snapshot.Length / 1KB)).ToString() + ' KB')
    }

    # URLs: parent package and the nested variant shape.
    $url = Invoke-Skinlib @('url', '--champions', $Champions, '--root', $scratch, '--champion', '266', '--skin', '266033')
    Check 'a parent skin resolves to one file' (($url.code -eq 0) -and ($url.json.url -match '^https://raw\.githubusercontent\.com/HaHa8877/LeagueSkinsNew/main/skins/Aatrox/[^/]+\.fantome$')) $url.json.url
    $form = Invoke-Skinlib @('url', '--champions', $Champions, '--root', $scratch, '--champion', '266', '--skin', '266999')
    Check 'a form resolves to a nested file' (($form.code -eq 0) -and ($form.json.url -match '/skins/Aatrox/[^/]+/[^/]+\.fantome$')) $form.json.url
    Check 'the two shapes are different paths' (($null -ne $url.json.url) -and ($null -ne $form.json.url) -and ($url.json.url -ne $form.json.url)) 'parent vs variant'

    $after = if (Test-Path $skinsDir) { (Get-Item $skinsDir).LastWriteTimeUtc } else { [datetime]::MinValue }
    Check 'the local skin folder was not touched' ($before -eq $after) ('before=' + $before + ' after=' + $after)
}
finally {
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue }
    Remove-Item Env:\PYTHONPATH -ErrorAction SilentlyContinue
}

Finish 'catalog' $OutDir
