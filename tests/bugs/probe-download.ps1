# T033 / FR-005..009: a package arrives on demand, lands where the injector already looks, and
# a second request costs nothing.
#
# The layout assertion matters most: the C# side resolves `skins\<champ>\<skin>\<skin>.fantome`
# (and one nested shape for chromas). If this probe ever fails on the path, the downloader is
# correct and the product is broken, because nothing rewrites it afterwards.

param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Champions = 'D:\cslol\Rose\_internal\rose-cslol\champions.json',
    [int]$Champion = 62,
    [int]$Skin = 62002,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

. (Join-Path $PSScriptRoot '_common.ps1')
if (-not (Test-CatalogueReachable)) { Skip-Probe 'download' $OutDir 'raw.githubusercontent.com is unreachable, so this run proves nothing about the code' }

# The catalogue lives on the network; offline the code cannot be judged from this run.
Write-Host 'probe: download'

$python = 'D:\cslol\_build\venv312\Scripts\python.exe'
$scratch = Join-Path $env:TEMP 'rose-probe-download'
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

try {
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force }
    New-Item -ItemType Directory -Path $library -Force | Out-Null

    $first = Invoke-Skinlib @('ensure', '--champions', $Champions, '--root', $scratch, '--skins-root', $library,
                              '--champion', $Champion, '--skin', $Skin)
    Check 'a package is fetched when the player picks a skin' ($first.code -eq 0) ("exit=" + $first.code + ' ' + $first.raw)
    Check 'the fetch reports what it did' ($null -ne $first.json) $first.raw
    if ($null -eq $first.json) { Finish 'download' $OutDir; exit 1 }
    Check 'the first call downloaded it' ($first.json.state -eq 'downloaded') ("state=" + $first.json.state)
    # (the package shape is checked below, once the file is on disk)

    $dest = Join-Path $library ("{0}\{1}\{1}.fantome" -f $Champion, $Skin)
    Check 'it landed on the path the injector reads' (Test-Path $dest) $dest
    Check 'the reported path is that path' ($first.json.path -eq $dest) $first.json.path
    # The source repository has been regenerated with much smaller packages (a Wukong skin is
    # 6.8 KB now: a stub wad plus META), so size alone is no longer evidence. What matters is
    # that it is a whole package the injector can open.
    $zipOk = $false
    $zipDetail = 'not opened'
    try {
        Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction Stop | Out-Null
        $zip = [IO.Compression.ZipFile]::OpenRead($dest)
        try {
            $names = @($zip.Entries | ForEach-Object { $_.FullName })
            $wads = @($names | Where-Object { $_ -like 'WAD/*.wad.client' })
            $meta = @($names | Where-Object { $_ -eq 'META/info.json' })
            $zipOk = ($wads.Count -ge 1 -and $meta.Count -eq 1 -and [int]$first.json.bytes -gt 2KB)
            $zipDetail = ('{0} B, {1} entr(ies), wads={2}, info={3}' -f $first.json.bytes, $names.Count, $wads.Count, $meta.Count)
        } finally { $zip.Dispose() }
    } catch { $zipDetail = $_.Exception.Message }
    Check 'it is a whole package (a wad and META/info.json)' $zipOk $zipDetail

    $bytes = [IO.File]::ReadAllBytes($dest)
    Check 'it is a zip, not an error page' ($bytes.Length -ge 4 -and $bytes[0] -eq 0x50 -and $bytes[1] -eq 0x4B) ('magic=' + [BitConverter]::ToString($bytes[0..3]))
    $verify = Invoke-Skinlib @('verify', '--path', $dest)
    Check 'the package passes the same check the downloader applies' ($verify.code -eq 0) ("exit=" + $verify.code + ' ' + $verify.raw)

    $stamp = (Get-Item $dest).LastWriteTimeUtc
    Start-Sleep -Milliseconds 200
    $again = Invoke-Skinlib @('ensure', '--champions', $Champions, '--root', $scratch, '--skins-root', $library,
                              '--champion', $Champion, '--skin', $Skin)
    Check 'a second request is served from the disk' ($again.json.state -eq 'cached') ("state=" + $again.json.state)
    Check 'the cached file is not rewritten' ((Get-Item $dest).LastWriteTimeUtc -eq $stamp) 'mtime unchanged'

    $missing = Invoke-Skinlib @('ensure', '--champions', $Champions, '--root', $scratch, '--skins-root', $library,
                                '--champion', 999, '--skin', 999999)
    Check 'an id that is not in the catalogue is reported, not guessed' (($missing.code -eq 3) -and ($missing.json.state -eq 'missing')) ("exit=" + $missing.code + ' ' + $missing.json.detail)
    Check 'nothing was written for it' (-not (Test-Path (Join-Path $library '999'))) 'no 999 folder'

    $junk = Join-Path $scratch 'junk.fantome'
    [IO.File]::WriteAllBytes($junk, (New-Object byte[] 4096))
    $bad = Invoke-Skinlib @('verify', '--path', $junk)
    Check 'a file that is not a package is rejected' ($bad.code -eq 4) ("exit=" + $bad.code + ' kind=' + $bad.json.kind)

    $parts = @(Get-ChildItem $library -Recurse -Filter '*.part' -ErrorAction SilentlyContinue)
    Check 'no partial files are left behind' ($parts.Count -eq 0) ($parts.Count.ToString() + ' left')
    $packages = @(Get-ChildItem $library -Recurse -Filter '*.fantome' -File -ErrorAction SilentlyContinue)
    Check 'the folder holds exactly one package' ($packages.Count -eq 1) ($packages.Count.ToString() + ' package(s)')

    # T047: the preview source is retired (every path under it answers 404), so asking for a picture
    # must not cost a round trip. The check replaces http_get with a recorder: if the preview path
    # reaches the network at all, the recorder fires and the probe fails.
    $preview = Join-Path $scratch 'preview_probe.py'
    $body = @'
import sys
sys.path.insert(0, r"__ROOT__")
from skinlib import client, ensure
calls = []
def no_network(url, *a, **k):
    calls.append(url)
    raise AssertionError("the preview path reached the network: " + url)
client.http_get = no_network
lines = []
ok = ensure._fetch_preview(266, 266033, r"__LIB__", log=lambda m: lines.append(m))
print("fetch_enabled=%s ok=%s calls=%d lines=%d" % (ensure.PREVIEW_FETCH_ENABLED, ok, len(calls), len(lines)))
'@
    $body = $body.Replace('__ROOT__', $Root).Replace('__LIB__', $library)
    [IO.File]::WriteAllText($preview, $body, (New-Object System.Text.UTF8Encoding($false)))
    $env:PYTHONPATH = $Root
    $previewOut = (& $python -X utf8 $preview 2>&1) -join ' '
    Check 'a missing preview does not reach the network' ($previewOut -match 'calls=0') $previewOut
    Check 'a missing preview is still not a failure' ($previewOut -match 'ok=False') $previewOut
    Check 'the player is told once, not once per skin' ($previewOut -match 'lines=1') $previewOut

    # A short id is what the window shows; the catalogue keys the full one. Saying so is the fix.
    $env:PYTHONPATH = $Root
    $shortOut = (& $python -X utf8 -m skinlib ensure --champions $Champions --skins-root (Join-Path $scratch 'empty') --champion 236 --skin 9 2>&1) -join ' '
    $shortOut = $shortOut.Replace((Join-Path $Root '_internal\rose-cslol\champions.json'), 'champions.json')
    Check 'a short skin id is answered with the full one' ($shortOut -match 'try 236009') $shortOut

    # A skin the library does not have must say so, not "not found on your PC".
    $report = Join-Path $scratch 'report.py'
    $body = @'
import sys
sys.path.insert(0, r"__ROOT__")
from injection.core.injector import SkinInjector
inj = SkinInjector.__new__(SkinInjector)
inj._library_note = None
print("full=%r" % (inj._library_ids("skin_106038", None, 106),))
print("base=%r" % (inj._library_ids("skin_106", None, 106),))
inj._library_note = "not in the catalogue"
print("msg=%s" % inj._missing_message("skin_106038", False))
'@
    $body = $body.Replace('__ROOT__', $Root)
    [IO.File]::WriteAllText($report, $body, (New-Object System.Text.UTF8Encoding($false)))
    $env:PYTHONPATH = $Root
    $reportOut = (& $python -X utf8 $report 2>&1) -join ' '
    Check 'the library id is read off the skin name' ($reportOut -match 'full=\(106, 106038\)') $reportOut
    Check 'a base skin is not asked of the library' ($reportOut -match 'base=None') $reportOut
    Check 'a skin the library lacks is named as such' ($reportOut -match 'not in the skin library') $reportOut
}
finally {
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue }
    Remove-Item Env:\PYTHONPATH -ErrorAction SilentlyContinue
}

Finish 'download' $OutDir
