<#
    The catalogue has to be visible, not just downloadable.

    Until this existed the remote library was a downloader with no window: 9,831 packages you
    could not click. These checks cover the row builder the window draws from, the window module
    itself, and the tray entry that opens it. No display is required, so it runs on a build box.
#>
param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$Champions = 'D:\cslol\Rose\_internal\rose-cslol\champions.json',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

. (Join-Path $PSScriptRoot '_common.ps1')

$Probe = 'catalog-ui'
Write-Host "== $Probe ==" -ForegroundColor Cyan

if (-not (Test-Path $Python)) { $Python = 'python' }
$env:ROSE_CHAMPIONS_JSON = $Champions
$env:PYTHONPATH = $Root
Push-Location $Root

function Invoke-Py([string]$code) {
    $out = & $Python -X utf8 -c $code 2>&1
    $text = ($out | Out-String).Trim()
    return $text
}

$summary = Invoke-Py @"
import json, os
from skinlib import rows, catalog, catalog_paths
ids = catalog.load_champion_ids(catalog_paths.find_champions_json())
data = open(os.path.join(os.environ['LOCALAPPDATA'], 'Rose', 'cache', 'catalog', 'catalog-skins.json'), 'rb').read()
snap = catalog.parse_index(data, champion_ids=ids)
r = rows.build_rows(snap, str(catalog_paths.find_skins_root()), ids)
print(json.dumps({'summary': rows.summary(r), 'champions': rows.champions(r)[:2], 'patch': snap.patch}))
"@

$report = $null
try { $report = $summary | ConvertFrom-Json } catch { }
Check 'the row builder ran' ($null -ne $report) $summary
if ($null -eq $report) { Pop-Location
Finish $Probe $OutDir; exit 1 }

Check 'the whole catalogue is listed' ($report.summary.skins -ge 1900) ("{0} skins" -f $report.summary.skins)
Check 'every champion in it can be picked' ($report.summary.champions -ge 170) ("{0} champions" -f $report.summary.champions)
Check 'the catalogue carries its patch' ([bool]$report.patch) ([string]$report.patch)
Check 'champions are sorted for the left-hand list' ($report.champions[0].champion -le $report.champions[1].champion) ("{0} then {1}" -f $report.champions[0].champion, $report.champions[1].champion)

$search = Invoke-Py @"
import json, os
from skinlib import rows, catalog, catalog_paths
ids = catalog.load_champion_ids(catalog_paths.find_champions_json())
data = open(os.path.join(os.environ['LOCALAPPDATA'], 'Rose', 'cache', 'catalog', 'catalog-skins.json'), 'rb').read()
snap = catalog.parse_index(data, champion_ids=ids)
r = rows.build_rows(snap, str(catalog_paths.find_skins_root()), ids)
print(json.dumps([x.to_json() for x in rows.search(r, 'wukong')]))
"@
$hits = $null
try { $hits = $search | ConvertFrom-Json } catch { }
Check 'searching the catalogue works' ($null -ne $hits) $search
if ($null -ne $hits) {
    $general = $hits | Where-Object { $_.name -eq 'General Wukong' } | Select-Object -First 1
    Check 'search finds a skin by name' ($null -ne $general) ("{0} hit(s)" -f @($hits).Count)
    if ($null -ne $general) {
        Check 'a downloaded package is marked as downloaded' ($general.downloaded -eq $true) ("General Wukong downloaded={0}" -f $general.downloaded)
        Check 'the game id comes from the champion table' ($general.championId -eq 62) ([string]$general.championId)
    }
}

$window = Invoke-Py "import ui.catalog_window as w; print('ok', w.CatalogWindow.__name__)"
Check 'the window module imports without a display' ($window -match '^ok CatalogWindow') $window

$tray = Get-Content (Join-Path $Root 'utils\integration\tray_manager.py') -Raw
Check 'the tray offers the Skin Library entry' ($tray -match 'MenuItem\("Skin Library"') 'tray_manager.py'
Check 'the tray opens it on a thread, not on the menu thread' ($tray -match 'threading\.Thread\(target=self\._show_catalog_window') 'tray_manager.py'

$resolved = Invoke-Py "from skinlib.catalog_paths import find_champions_json; print(find_champions_json() or 'none')"
Check 'the window can find the champion table' ($resolved -ne 'none' -and (Test-Path $resolved)) $resolved

Pop-Location
Finish $Probe $OutDir