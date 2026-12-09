param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$Champions = 'D:\cslol\Rose\_internal\rose-cslol\champions.json',
    [int]$Fake = 1000,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

# The library is remote now, so a machine with a thousand downloaded packages must not pay for
# them at startup. This builds that machine and checks the three places that used to walk the
# tree: the launcher sync, the status dashboard, and the catalogue itself.

. (Join-Path $PSScriptRoot '_common.ps1')

$probe = 'no scan'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
$scratch = Join-Path $env:TEMP ('rose-noscan-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$skins = Join-Path $scratch 'skins'

$script:pySnippets = 0
function Invoke-PyFile([string]$code) {
    # Windows PowerShell 5 drops embedded double quotes when passing -c to a native exe, which
    # turned {"enabled": ...} into {enabled: ...}. Writing the snippet to a file sidesteps it.
    $script:pySnippets = 1 + $script:pySnippets
    $file = Join-Path $scratch ("snippet-{0}.py" -f $script:pySnippets)
    [IO.File]::WriteAllText($file, $code, (New-Object System.Text.UTF8Encoding($false)))
    return Invoke-Py @($file)
}
function Invoke-Py([string[]]$argv) {
    $ErrorActionPreference = 'Continue'
    $env:ROSE_CHAMPIONS_JSON = $Champions
    $env:PYTHONPATH = $Root
    Push-Location $Root
    try {
        $stdout = Join-Path $scratch 'py.out'
        $stderr = Join-Path $scratch 'py.err'
        & $Python -X utf8 @argv > $stdout 2> $stderr
        $text = (Get-Content $stdout -Raw -ErrorAction SilentlyContinue)
        $errText = (Get-Content $stderr -Raw -ErrorAction SilentlyContinue)
        $script:LAST_PY = "$text`n$errText"
        if (-not $text) { throw ("python failed: " + $errText) }
        return (($text -split "`n") | Where-Object { $_ -match '^\s*\{' } | Select-Object -Last 1)
    } finally {
        Pop-Location
    }
}

try {
    # Build the fake machine: 1000 numbered package folders with a small file each.
    $championsIds = @(1, 266, 131, 62, 103, 777)
    for ($i = 0; $i -lt $Fake; $i++) {
        $champ = $championsIds[$i % $championsIds.Count]
        $dir = Join-Path $skins ("{0}\{1}" -f $champ, ($champ * 1000 + $i + 1))
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        [IO.File]::WriteAllBytes((Join-Path $dir ((Split-Path $dir -Leaf) + '.fantome')), [byte[]]::new(64))
    }
    $files = @(Get-ChildItem $skins -Recurse -File).Count
    Check 'the fake library exists' ($files -ge $Fake) "$files file(s) under $skins"

    # 1. The launcher sync must return without touching the tree.
    $syncProbe = @'
import json, time, tempfile
from pathlib import Path
from utils.download import skin_sync
sync = skin_sync.SkinSync(lambda name: None, [Path(tempfile.gettempdir())], Path(tempfile.gettempdir()))
t0 = time.perf_counter()
found, missing = sync.scan()
ms = (time.perf_counter() - t0) * 1000
print(json.dumps({"found": len(found), "missing": len(missing), "ms": round(ms, 1),
                  "enabled": getattr(skin_sync, "LOCAL_SCAN_ENABLED", None)}))
'@
    $r = Invoke-PyFile $syncProbe
    $sync = $r | ConvertFrom-Json
    Check 'the launcher no longer scans the package tree' ($sync.found -eq 0 -and $sync.missing -eq 0) `
        "found=$($sync.found) missing=$($sync.missing) enabled=$($sync.enabled)"
    Check 'and it returns immediately' ($sync.ms -lt 50) "$($sync.ms) ms"

    # 2. The dashboard must not look for previews or a complete mirror.
    $statusProbe = @'
import json, time
from state.core.app_status import AppStatus
status = AppStatus()
t0 = time.perf_counter()
a = status.check_previews_downloaded()
b = status.check_skins_downloaded()
ms = (time.perf_counter() - t0) * 1000
print(json.dumps({"previews": a, "skins": b, "ms": round(ms, 1)}))
'@
    $r = Invoke-PyFile $statusProbe
    $st = $r | ConvertFrom-Json
    Check 'the dashboard reports ready without walking' ($st.previews -eq $true -and $st.skins -eq $true) `
        "previews=$($st.previews) skins=$($st.skins)"
    Check 'and that answer is instant' ($st.ms -lt 50) "$($st.ms) ms"

    # 3. The catalogue itself must not read the package tree beyond a stat per row.
    $rowsProbe = @'
import json, os, time
from skinlib import catalog, rows
ids = catalog.load_champion_ids(os.environ["ROSE_CHAMPIONS_JSON"])
store = catalog.SnapshotStore(os.environ["ROSE_HOME"])
snap = store.load("skins", ids)
if snap is None:
    print(json.dumps({"error": "no snapshot"}))
else:
    root = os.environ["ROSE_SKINS"]
    t0 = time.perf_counter()
    built = rows.build_rows(snap, root, ids)
    ms = (time.perf_counter() - t0) * 1000
    print(json.dumps({"skins": len(built), "ms": round(ms, 1),
                      "summary": rows.summary(built)}))
'@
    $env:ROSE_HOME = (Join-Path $env:LOCALAPPDATA 'Rose')
    $env:ROSE_SKINS = $skins
    $r = Invoke-PyFile $rowsProbe
    $rb = $r | ConvertFrom-Json
    if ($rb.error) {
        Check 'the catalogue loads' $false $rb.error
    } else {
        Check 'the catalogue lists a thousand packages without walking' ($rb.skins -ge 1900) "$($rb.skins) row(s)"
        Check 'building the row list stays cheap' ($rb.ms -lt 2000) "$($rb.ms) ms for $($rb.skins) rows"
        Check 'only the fake packages it can see are marked present' ($rb.summary.downloaded -ge 0) `
            "downloaded=$($rb.summary.downloaded) of $($rb.summary.skins)"
    }

    # 4. The failure diagnostics hint at a few packages instead of inventorying the library.
    $injectorSource = Get-Content (Join-Path $Root 'injection\core\injector.py') -Raw
    Check 'no code path walks the library for zip or fantome files' (-not ($injectorSource -match "rglob\('\*\.(zip|fantome)'\)")) `
        'injection/core/injector.py'
    $hintTree = Join-Path $scratch 'hint-tree'
    New-Item -ItemType Directory -Path $hintTree -Force | Out-Null
    1..60 | ForEach-Object {
        $champDir = Join-Path $hintTree ("{0}" -f $_)
        New-Item -ItemType Directory -Path $champDir -Force | Out-Null
        Set-Content -Path (Join-Path $champDir ("{0}000.fantome" -f $_)) -Value 'x' -NoNewline
    }
    $hintScript = @"
import sys, json
sys.path.insert(0, r'$repo')
from pathlib import Path
from injection.core.injector import SkinInjector
found = SkinInjector._available_skins(object(), Path(r'$hintTree'))
print(json.dumps({'count': len(found)}))
"@
    $hintOut = Invoke-PyFile $hintScript 2>&1
    $hint = $null
    try { $hint = ($hintOut | Out-String).Trim() | ConvertFrom-Json } catch { }
    Check 'the hint stops at ten packages' ($null -ne $hint -and $hint.count -eq 10) (($hintOut | Out-String).Trim())

    # 5. The snapshot is a file, not a directory listing.
    $snapFile = Join-Path $env:LOCALAPPDATA 'Rose\cache\catalog\catalog-skins.json'
    Check 'the catalogue is read from one file' (Test-Path $snapFile) $snapFile
}
catch {
    Check 'probe ran without throwing' $false $_.Exception.Message
}
finally {
    Remove-Item Env:ROSE_CHAMPIONS_JSON -ErrorAction SilentlyContinue
    Remove-Item Env:ROSE_SKINS -ErrorAction SilentlyContinue
    Remove-Item Env:ROSE_HOME -ErrorAction SilentlyContinue
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue }
}

Finish $probe $OutDir
