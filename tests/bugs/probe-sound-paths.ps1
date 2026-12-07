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
    # 004: only the base slot is written; the skin's own bank already lives in the game
    # wad untouched, so rewriting it would be wasted bytes.
    $base = $audio | Where-Object { $_ -like "*/skins/base/*_base_sfx_audio.bnk" }
    Check ($null -ne $base) 'the base audio slot is the one that gets the skin bank'

    # Every audio entry must live under a skins/<slot>/ directory, never a made-up one.
    $bad = $audio | Where-Object { $_ -notmatch '/skins/(base|skin[0-9]+)/' }
    Check ($null -eq $bad) "no audio entry outside a skins/ slot"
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
        $entries = Get-WadEntries $sndfix2 ('case2-' + $SkinWithoutAudio)
        $base = $entries | Where-Object { $_ -like "*/skins/base/*_base_sfx_audio.bnk" }
        Check ($null -ne $base) "the ok verdict fills the base audio slot for $SkinWithoutAudio"
    }
    $marker = Join-Path $bridge ("overlay-cache\{0}\{1}\.ok" -f $ChampWithoutAudio, $SkinWithoutAudio)
    $mtext = ''
    if (Test-Path $marker) { $mtext = Get-Content $marker -Raw }
    Check (($mtext -match '"schema":3') -and ($mtext -match '"pairState":"ok"')) "the marker records the ok pair (schema 3)"
}

# The oracle must reject a bank from another champion: ids never line up, so a wrong
# provider can never be mistaken for a pair.
if ($null -ne $sndfix2) {
    $evBank = Get-ChildItem (Join-Path $bridge 'work\modscan-mod') -Recurse -Filter '*_sfx_events.bnk' -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -like ('*' + $SkinWithoutAudio + '*') } | Select-Object -First 1
    $wrong = Get-ChildItem (Join-Path $bridge 'work\game\aatrox') -Recurse -Filter '*skin33_sfx_audio.bnk' -File -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $evBank -and $null -ne $wrong) {
        $neg = (& $exe --pair-check $evBank.FullName $wrong.FullName | Out-String).Trim() | ConvertFrom-Json
        Check ($neg.state -ne 'ok') "a bank from another champion is rejected ($($neg.reason))"
    }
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
