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
if (-not (Test-CatalogueReachable)) { Skip-Probe 'catalog-ui' $OutDir 'raw.githubusercontent.com is unreachable, so this run proves nothing about the code' }

# The catalogue lives on the network; offline the code cannot be judged from this run.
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

# T023: the header must also say which patch the player's own client runs, read from the install
# so the client can stay closed, and it must flag a difference without blocking the pick.
$version = Invoke-Py @"
import json
from skinlib import patch
league = r'D:\wegameapps\英雄联盟\LeagueClient'
local = patch.client_patch(league)
same = patch.describe(local[0] if local else '16.23', league)
diff = patch.describe('99.99', league)
unknown = patch.describe('16.23', r'Z:\no\such\install')
print(json.dumps({'local': local[0] if local else None, 'same': same, 'diff': diff, 'unknown': unknown}))
"@
$pv = $null
try { $pv = $version | ConvertFrom-Json } catch { }
Check 'the client patch can be read from the install' ($null -ne $pv) $version
if ($null -ne $pv) {
    Check 'the install answers with a patch number' ($pv.local -match '^\d+\.\d+$') ([string]$pv.local)
    Check 'an equal patch is shown without a warning' (($pv.same[1] -eq $false) -and ($pv.same[0] -match '客户端')) ($pv.same -join ' | ')
    Check 'a different patch is flagged' (($pv.diff[1] -eq $true) -and ($pv.diff[0] -match '版本不同')) ($pv.diff -join ' | ')
    Check 'an unreadable install says so instead of guessing' (($pv.unknown[1] -eq $false) -and ($pv.unknown[0] -match '未知')) ($pv.unknown -join ' | ')
}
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

# A chroma is its own package with its own full id (131066), not a decoration of 131064.
$variants = Invoke-Py @"
import json, os
from skinlib import rows, catalog, catalog_paths
ids = catalog.load_champion_ids(catalog_paths.find_champions_json())
data = open(os.path.join(os.environ['LOCALAPPDATA'], 'Rose', 'cache', 'catalog', 'catalog-skins.json'), 'rb').read()
snap = catalog.parse_index(data, champion_ids=ids)
r = rows.build_rows(snap, str(catalog_paths.find_skins_root()), ids)
d = [x for x in r if x.champion_key == 'Diana' and x.skin_id == 64][0]
print(json.dumps({'variants': d.variants, 'items': [list(i) for i in d.variant_items][:3],
                  'full_chroma': rows.full_skin_id(131, 66), 'full_skin': rows.full_skin_id(131, 64)}))
"@
$v = $null
try { $v = $variants | ConvertFrom-Json } catch { }
Check 'a skin lists its chromas' ($null -ne $v -and $v.variants -ge 1) ("{0} variant(s)" -f $v.variants)
Check 'the chroma rows carry an id and a name' ($null -ne $v -and $v.items[0][1] -eq 'Ruby') ("{0}" -f ($v.items[0] -join '/'))
Check 'the game id of a chroma is champ*1000+chroma' ($v.full_chroma -eq 131066) ([string]$v.full_chroma)

# The downloaded check has to look where the injector looks: the full id, not the short one.
$scratch = Join-Path $env:TEMP ('catalog-ui-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path (Join-Path $scratch '131\131066') | Out-Null
Set-Content -Path (Join-Path $scratch '131\131066\131066.fantome') -Value 'x' -NoNewline
$look = Invoke-Py @"
import json
from skinlib import rows
root = r'$scratch'
print(json.dumps({'chroma': rows.is_downloaded(root, 131, 66), 'parent': rows.is_downloaded(root, 131, 64)}))
"@
$l = $null
try { $l = $look | ConvertFrom-Json } catch { }
Check 'a package is looked for under its full id' ($null -ne $l -and $l.chroma -eq $true) $look
Check 'a chroma is not mistaken for its parent skin' ($null -ne $l -and $l.parent -eq $false) ("parent={0}" -f $l.parent)
Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue

# T024: a machine with no library at all. Empty folder, empty cache, catalogue fetched fresh: the
# list must still show every skin and mark none as downloaded, so the first launch has something to
# click instead of an empty window.
# T022: the client's own names. The client is not running in this probe, so what is proven here is
# the half that must not depend on it: an empty cache, a cache keyed by patch, and rows that take a
# localised name where the map has one while every other row keeps the catalogue's English name.
$nameScratch = Join-Path $env:TEMP ('catalog-names-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$names = Invoke-Py @"
import json, os
from skinlib import catalog, catalog_paths, names, rows
root = r'$nameScratch'
ids = catalog.load_champion_ids(catalog_paths.find_champions_json())
data = open(os.path.join(os.environ['LOCALAPPDATA'], 'Rose', 'cache', 'catalog', 'catalog-skins.json'), 'rb').read()
snap = catalog.parse_index(data, champion_ids=ids)
skins = str(catalog_paths.find_skins_root())
empty = names.load(root, '16.23')
m = {266033: 'LOCALISED_AATROX', 1001: 'LOCALISED_ANNIE'}
saved = names.save(root, '16.23', m)
after = names.load(root, '16.23')
other = names.load(root, '16.24')
plain = rows.build_rows(snap, skins, ids)
named = rows.build_rows(snap, skins, ids, names=m)
def pick(rs, cid, sid):
    return [r for r in rs if r.champion_id == cid and r.skin_id == sid][0].name
print(json.dumps({'empty': len(empty), 'saved': saved, 'after': len(after), 'other': len(other),
                  'aatrox': pick(named, 266, 33), 'annie': pick(named, 1, 1),
                  'kept': pick(named, 266, 31) == pick(plain, 266, 31),
                  'rows': len(plain) == len(named)}))
"@
$nm = $null
try { $nm = $names | ConvertFrom-Json } catch { }
Check 'a machine with no cached names starts empty' ($null -ne $nm -and $nm.empty -eq 0) $names
if ($null -ne $nm) {
    Check 'names round-trip through the cache' ($nm.saved -eq $true -and $nm.after -eq 2) ("saved={0} after={1}" -f $nm.saved, $nm.after)
    Check 'the cache is keyed by patch' ($nm.other -eq 0) ("16.24 -> {0}" -f $nm.other)
    Check 'a localised name lands on the right skin' ($nm.aatrox -eq 'LOCALISED_AATROX') $nm.aatrox
    Check 'a localised name is not shifted to another champion' ($nm.annie -eq 'LOCALISED_ANNIE') $nm.annie
    Check 'a skin the client does not know keeps its English name' ($nm.kept -eq $true) ("kept={0}" -f $nm.kept)
    Check 'localised names change no rows' ($nm.rows -eq $true) ("rows equal={0}" -f $nm.rows)
}
$namesCli = & $Python -X utf8 -m skinlib names --user-data $nameScratch --patch 16.23 2>$null
$namesCliText = ($namesCli | Out-String).Trim()
Check 'the CLI reports the cache it has' ($namesCliText -match '"count": 2') $namesCliText
$namesLive = & $Python -X utf8 -m skinlib names --user-data (Join-Path $nameScratch 'live') --patch 16.23 --fetch 2>$null
$namesLiveText = ($namesLive | Out-String).Trim()
Check 'asking a closed client is reported, not raised' ($namesLiveText -match '"state": "unavailable"') $namesLiveText
Remove-Item $nameScratch -Recurse -Force -ErrorAction SilentlyContinue

$cold = Join-Path $env:TEMP ('catalog-cold-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path (Join-Path $cold 'skins') | Out-Null
$coldOut = Invoke-Py @"
import json, os
from skinlib import client, catalog, catalog_paths, rows, source
status, body, etag = client.http_get(source.DEFAULT.catalog_url('skins'))
ids = catalog.load_champion_ids(catalog_paths.find_champions_json())
snap = catalog.parse_index(body, champion_ids=ids)
root = os.path.join(r'$cold', 'skins')
r = rows.build_rows(snap, root, ids)
print(json.dumps({'status': status, 'summary': rows.summary(r), 'patch': snap.patch,
                  'files_on_disk': sum(len(f) for _, _, f in os.walk(root))}))
"@
$cv = $null
try { $cv = $coldOut | ConvertFrom-Json } catch { }
Check 'a cold machine still gets a catalogue' ($null -ne $cv -and $cv.status -eq 200) $coldOut
if ($null -ne $cv) {
    Check 'a cold machine lists every skin' ($cv.summary.skins -ge 1900) ("{0} skins" -f $cv.summary.skins)
    Check 'a cold machine marks nothing as downloaded' ($cv.summary.downloaded -eq 0) ("downloaded={0}" -f $cv.summary.downloaded)
    Check 'a cold machine starts from an empty folder' ($cv.files_on_disk -eq 0) ("{0} file(s)" -f $cv.files_on_disk)
}
Remove-Item $cold -Recurse -Force -ErrorAction SilentlyContinue

Pop-Location
Finish $Probe $OutDir