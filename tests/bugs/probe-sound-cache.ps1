# Sound fix probe 2 (003 T012): the audio wad must be reusable across overlay rebuilds.
#
# Red on the pre-003 injector: sndfix-cache/<skin>.wad.client existed but nothing
# recorded which mod wad produced it, and the champion wad was re-extracted whenever the
# overlay cache missed - which happens every time the champion, the extras signature or
# the cache folder changes. A rebuild must reuse the audio wad, not redo extraction.
param(
    [int]$Champ = 266,
    [int]$Skin = 266033
)

$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force -Path $out | Out-Null

$exe = 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe'
$bridge = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'
$log = Join-Path $bridge 'injector.log'
$sndCache = Join-Path $bridge ("work\sndfix-cache\" + $Champ)
$ovCache = Join-Path $bridge ("overlay-cache\" + $Champ)
$bankCache = Join-Path $bridge ("work\game\aatrox")

function Get-LineCount([string]$p) { if (-not (Test-Path $p)) { return 0 }; (Get-Content $p | Measure-Object -Line).Lines }

$failures = New-Object System.Collections.Generic.List[string]
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host ("  PASS  " + $what) }
    else { Write-Host ("  FAIL  " + $what); $script:failures.Add($what) | Out-Null }
}

function Run-Test {
    $mark = Get-LineCount $log
    $sw = [Diagnostics.Stopwatch]::StartNew()
    & $exe --test $Champ $Skin | Out-Null
    $sw.Stop()
    $tail = Get-Content $log | Select-Object -Skip $mark
    return @{ ms = $sw.ElapsedMilliseconds; tail = $tail }
}

Write-Host "probe: sound cache"

# Cold: no overlay cache, no audio cache, no champion bank cache.
foreach ($d in @($sndCache, $ovCache, $bankCache)) {
    if (Test-Path $d) { Remove-Item $d -Recurse -Force }
    elseif (Test-Path (Split-Path $d -Parent)) {
        # bank cache root is work\game\aatrox itself
        if ($d -eq $bankCache) { Remove-Item $d -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

$cold = Run-Test
Write-Host ("  cold:  {0,6:N0} ms" -f $cold.ms)
$cold.tail | ForEach-Object { Write-Host ("    " + $_) }
Check ([bool]($cold.tail -match 'soundfix')) "cold run produced a sound fix decision"

# Warm overlay rebuild: drop only the overlay cache. The audio wad and the extracted
# champion wad must both be reused.
if (Test-Path $ovCache) { Remove-Item $ovCache -Recurse -Force }
$warm = Run-Test
Write-Host ("  warm:  {0,6:N0} ms" -f $warm.ms)
$warm.tail | ForEach-Object { Write-Host ("    " + $_) }

Check (-not ($warm.tail -match 'extracting')) "rebuild did not re-extract the champion wad"
Check ([bool]($warm.tail -match 'soundfix: cached')) "rebuild reused the audio wad (soundfix: cached)"

# A cache entry must record what produced it, otherwise a mod update silently keeps
# the old audio.
$meta = Join-Path $sndCache ("$Skin.json")
Check (Test-Path $meta) "cache metadata recorded next to the wad"

$report = Join-Path $out 'red-us1-sound-cache.txt'
if ($failures.Count -gt 0) {
    Write-Host ("probe: sound cache FAILED (" + $failures.Count + ")")
    $failures | ForEach-Object { "FAIL: $_" } | Set-Content -Path $report -Encoding UTF8
    exit 1
}

Write-Host "probe: sound cache OK"
"PASS" | Set-Content -Path (Join-Path $out 'green-us1-sound-cache.txt') -Encoding UTF8
exit 0
