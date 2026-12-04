# Sound fix probe 1 (003 T011): the audio entry must keep the game's real path.
#
# Red on the pre-003 injector: it flattened the champion wad into one folder and then
# wrote every bank under a literal assets/sounds/.../skins/base/ path, so a skin that
# ships its own audio (aatrox skin33) ended up at the wrong path hash and the game
# never loaded it.
param(
    [int]$ChampWithOwnAudio = 266,
    [int]$SkinWithOwnAudio = 266033,
    [int]$ChampWithoutAudio = 84,
    [int]$SkinWithoutAudio = 84106
)

$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force -Path $out | Out-Null

$tools = 'D:\cslol\Rose\_internal\rose-cslol'
$exe = Join-Path $tools 'RoseCslol.exe'
$wadExtract = Join-Path $tools 'wad-extract.exe'
$bridge = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'
$mods = Join-Path $bridge 'work\mods'

function Get-WadEntries([string]$wadPath, [string]$tag) {
    $dst = Join-Path $env:TEMP ("probe-wad-" + $tag)
    if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dst | Out-Null
    & $wadExtract $wadPath $dst | Out-Null
    Get-ChildItem $dst -Recurse -File |
        ForEach-Object { $_.FullName.Substring($dst.Length).TrimStart('\', '/').Replace('\', '/') }
}

function Get-SoundWad([int]$skinId) {
    # cslol only merges a mod wad named after an existing game wad, so the audio banks
    # ship as work\mods\sndfix_<skin>\WAD\<Champion>.wad.client.
    $dir = Join-Path $mods ("sndfix_" + $skinId + "\WAD")
    if (-not (Test-Path $dir)) { return $null }
    $wad = Get-ChildItem $dir -Filter '*.wad.client' -File | Select-Object -First 1
    if ($null -eq $wad) { return $null }
    return $wad.FullName
}

$failures = New-Object System.Collections.Generic.List[string]
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host ("  PASS  " + $what) }
    else { Write-Host ("  FAIL  " + $what); $script:failures.Add($what) | Out-Null }
}

Write-Host "probe: sound paths"

# --- case 1: skin that ships its own audio ---------------------------------------
& $exe --test $ChampWithOwnAudio $SkinWithOwnAudio | Out-Null
$sndfix = Get-SoundWad $SkinWithOwnAudio
Check (Test-Path $sndfix) "sound wad built for $SkinWithOwnAudio"

if (Test-Path $sndfix) {
    $entries = Get-WadEntries $sndfix 'own'
    $audio = $entries | Where-Object { $_ -like '*_sfx_audio.bnk' }
    $num = $SkinWithOwnAudio % 1000
    $original = $audio | Where-Object { $_ -like ("*/skins/skin" + $num + "/*") }
    Check ($null -ne $original) ("audio kept at the game's own path (skins/skin$num)")

    # Every audio entry must live under a skins/<slot>/ directory, never a made-up one.
    $bad = $audio | Where-Object { $_ -notmatch '/skins/(base|skin[0-9]+)/' }
    Check ($null -eq $bad) "no audio entry outside a skins/ slot"
}

$indexFile = Join-Path $bridge 'work\game\aatrox\index.json'
Check (Test-Path $indexFile) "champion bank index.json exists (paths are not flattened)"

# --- case 2: skin without audio borrows base, stays audible ----------------------
& $exe --test $ChampWithoutAudio $SkinWithoutAudio | Out-Null
$sndfix2 = Get-SoundWad $SkinWithoutAudio
Check (Test-Path $sndfix2) "sound wad built for $SkinWithoutAudio"

if (Test-Path $sndfix2) {
    # The borrowed bank keeps the base slot's path hash; wad-make does not always carry a
    # path list, so the entry can come back under its hashed name. Compare sizes instead.
    $index = Get-Content (Join-Path $bridge 'work\game\akali\index.json') -Raw | ConvertFrom-Json
    $baseRel = 'assets/sounds/wwise2016/sfx/characters/akali/skins/base/akali_base_sfx_audio.bnk'
    $expected = $null
    foreach ($p in $index.files.PSObject.Properties) {
        if ($p.Name -like '*akali_base_sfx_audio.bnk') { $expected = [int64]$p.Value }
    }
    $dst = Join-Path $env:TEMP 'probe-wad-borrow'
    if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dst | Out-Null
    & $wadExtract $sndfix2 $dst | Out-Null
    $files = Get-ChildItem $dst -Recurse -File
    Check ($files.Count -eq 1) "borrowed wad carries exactly one bank"
    Check ($null -ne $expected -and $files[0].Length -eq $expected) "borrowed base audio present (size matches the base slot)"
}

$report = Join-Path $out 'red-us1-sound-paths.txt'
if ($failures.Count -gt 0) {
    Write-Host ("probe: sound paths FAILED (" + $failures.Count + ")")
    $failures | ForEach-Object { "FAIL: $_" } | Set-Content -Path $report -Encoding UTF8
    exit 1
}

Write-Host "probe: sound paths OK"
"PASS" | Set-Content -Path (Join-Path $out 'green-us1-sound-paths.txt') -Encoding UTF8
exit 0
