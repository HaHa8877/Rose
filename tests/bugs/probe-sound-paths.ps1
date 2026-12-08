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
$bridge = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'
$mods = Join-Path $bridge 'work\mods'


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
    # The sndfix wad holds the skin's bank under the base slot. Ask for it by path: wad-extract
    # names entries by hash once the hash table is gone, so unpacking cannot answer this.
    $repOwn = (& $exe --sound-report $ChampWithOwnAudio $SkinWithOwnAudio | Out-String).Trim() | ConvertFrom-Json
    $lowOwn = ([string]$repOwn.champ).ToLower()
    $auOwn = 'assets/sounds/wwise2016/sfx/characters/' + $lowOwn + '/skins/base/' + $lowOwn + '_base_sfx_audio.bnk'
    $infoOwn = (& $exe --wad-info $sndfix | Out-String).Trim() | ConvertFrom-Json
    $readOwn = (& $exe --wad-read $sndfix $auOwn 2>$null) | Select-Object -Last 1
    $ownO = if ($readOwn) { $readOwn | ConvertFrom-Json } else { $null }
    Check (($null -ne $ownO) -and $ownO.ok) 'the base audio slot is the one that gets the skin bank' ("entries={0}" -f $infoOwn.entries)

    # 004: only the base slot is written; the skin's own bank already lives in the game wad
    # untouched, so rewriting it would be wasted bytes. One entry, then, for a mod-provided pair.
    $few = ($infoOwn.entries -eq 1)
    Check $few "the sndfix wad carries only the base slot" ("{0} entr{1}" -f $infoOwn.entries, $(if ($infoOwn.entries -eq 1) { 'y' } else { 'ies' }))
}

# The champion's banks now come straight out of the wad (work\entries\<champ>), with the
# wad-extract tree (work\game\<champ>\index.json) kept only as the fallback. Either way a
# bank must keep the path it has inside the wad: a flattened name is what made earlier
# builds write the wrong slot.
$entryRoot = Join-Path $bridge 'work\entries\aatrox'
$legacyRoot = Join-Path $bridge 'work\game\aatrox'
$nested = @()
foreach ($root in @($entryRoot, $legacyRoot)) {
    if (Test-Path $root) {
        $nested += @(Get-ChildItem $root -Recurse -File -Filter '*_sfx_audio.bnk' -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName.Substring($root.Length) -match '\\assets\\sounds\\wwise2016\\' })
    }
}
Check ($nested.Count -ge 1) "champion banks keep their wad path (not flattened)" ("{0} nested bank(s)" -f $nested.Count)

# --- case 2: the disk never disagrees with the verdict -----------------------------
# 004 used to answer "the skin ships no bank, so leave it alone". That heuristic was
# wrong for renumbered custom skins: Akali 84106 ships a rewritten base events bank and
# asks for skin103's 126 media ids, so it is a real pair. What must always hold is the
# invariant: an untouched verdict writes nothing, an ok verdict writes a bank that
# actually completes the pair.
$logPath = Join-Path $bridge 'injector.log'
$before = 0
if (Test-Path $logPath) { $before = (Get-Content $logPath).Count }
& $exe --test $ChampWithoutAudio $SkinWithoutAudio | Out-Null
$tail = @()
if (Test-Path $logPath) { $tail = @(Get-Content $logPath | Select-Object -Skip $before) }
$report2 = (& $exe --sound-report $ChampWithoutAudio $SkinWithoutAudio | Out-String).Trim() | ConvertFrom-Json
$sndfix2 = Get-SoundWad $SkinWithoutAudio

if ($report2.state -eq 'untouched') {
    Check ($null -eq $sndfix2) "an untouched verdict builds no sound mod for $SkinWithoutAudio"
    $said = @($tail | Where-Object { $_ -like '*soundfix:*' })
    Check ($said.Count -ge 1) ("the verdict is logged, not guessed ({0} line(s))" -f $said.Count)
    $marker = Join-Path $bridge ("overlay-cache\{0}\{1}\.ok" -f $ChampWithoutAudio, $SkinWithoutAudio)
    $mtext = ''
    if (Test-Path $marker) { $mtext = Get-Content $marker -Raw }
    Check (($mtext -match '"schema":3') -and ($mtext -match '"pairState":"untouched"') -and ($mtext -match [regex]::Escape($report2.reason))) "the marker records the untouched pair (schema 3, reason $($report2.reason))"
} else {
    Check ($null -ne $sndfix2) "an ok verdict builds a sound mod for $SkinWithoutAudio"
    if ($null -ne $sndfix2) {
        $low2 = ([string]$report2.champ).ToLower()
        $auRel2 = 'assets/sounds/wwise2016/sfx/characters/' + $low2 + '/skins/base/' + $low2 + '_base_sfx_audio.bnk'
        $r2 = (& $exe --wad-read $sndfix2 $auRel2 2>$null) | Select-Object -Last 1
        $o2 = if ($r2) { $r2 | ConvertFrom-Json } else { $null }
        Check (($null -ne $o2) -and $o2.ok) "the ok verdict fills the base audio slot for $SkinWithoutAudio"
    }
    $marker = Join-Path $bridge ("overlay-cache\{0}\{1}\.ok" -f $ChampWithoutAudio, $SkinWithoutAudio)
    $mtext = ''
    if (Test-Path $marker) { $mtext = Get-Content $marker -Raw }
    Check (($mtext -match '"schema":3') -and ($mtext -match '"pairState":"ok"')) "the marker records the ok pair (schema 3)"
}

# The oracle must reject a bank from another champion: ids never line up, so a wrong
# provider can never be mistaken for a pair.
# The oracle must reject a pair that does not line up: aatrox's base events bank does not
# address skin33's audio bank, so that question must not come back "ok". Asked inside one
# wad, so it needs neither the hash table nor an unpacked tree.
$neg = (& $exe --pair-check-wad 'Aatrox' `
    'assets/sounds/wwise2016/sfx/characters/aatrox/skins/base/aatrox_base_sfx_events.bnk' `
    'assets/sounds/wwise2016/sfx/characters/aatrox/skins/skin33/aatrox_skin33_sfx_audio.bnk' 2>$null) | Select-Object -Last 1
if ($neg) {
    $negO = $neg | ConvertFrom-Json
    Check ($negO.state -ne 'ok') "a mismatched pair is rejected ($($negO.reason), $($negO.refsHit)/$($negO.mediaTotal))"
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
