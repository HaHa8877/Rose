<#
004 US1 (SC-001/SC-002): the sound fix has to hold across the catalogue, not just for the two
pairs that were measured by hand. For every skin this probe asks --sound-report what the
injector decided, builds the overlay, and then judges the product:

  ok        -> a sndfix mod exists and carries a bank of exactly the size the champion index
               reported for the skin's own audio; a game-skin pair also carries the events bank
  untouched -> only ever accepted with reason NoTargetAudio (the skin ships no bank of its
               own, so the game's own sound is correct); any other reason is a failure
  same      -> accepted, the base audio already is the skin's bank

A skin whose overlay marker does not record the pair (schema 3) is a failure even when the
bytes are right, because the next run would trust an unverified cache entry.
#>
param(
    [int]$TargetPairs = 24,
    [int]$MinChampions = 5,
    [int]$MaxAttempts = 60,
    [string]$Root,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

if (-not $Root) { $Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$exe = Get-Injector
if (-not $exe) { Write-Host 'FAIL: injector not found'; exit 1 }
$tools = Split-Path -Parent $exe
$skinsDir = Join-Path $env:LOCALAPPDATA 'Rose\skins'
$logPath = Join-Path $BridgeDir 'injector.log'

$failures = New-Object System.Collections.Generic.List[string]
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host ("  PASS  " + $what) }
    else { Write-Host ("  FAIL  " + $what); $script:failures.Add($what) | Out-Null }
}

function BankSize([string]$champName, [string]$rel) {
    if (-not $rel) { return $null }
    $idx = Join-Path $BridgeDir ("work\game\{0}\index.json" -f $champName)
    if (-not (Test-Path $idx)) { return $null }
    $data = Get-Content $idx -Raw | ConvertFrom-Json
    $key = $rel.ToLowerInvariant()
    foreach ($prop in $data.files.PSObject.Properties) {
        if ($prop.Name.ToLowerInvariant() -eq $key) { return [int64]$prop.Value }
    }
    return $null
}

Write-Host 'probe: sound matrix'

$logStart = 0
if (Test-Path $logPath) { $logStart = (Get-Content $logPath).Count }

$pool = @()
if (Test-Path $skinsDir) {
    # Champions with the widest catalogues go first: a model-only fantome ships no audio
    # bank at all, so a run that starts at champion 1 spends its budget on skips.
    foreach ($c in (Get-ChildItem $skinsDir -Directory)) {
        $all = @(Get-ChildItem $c.FullName -Recurse -Filter '*.fantome' -File -ErrorAction SilentlyContinue | Sort-Object FullName)
        if ($all.Count -ge 2) { $pool += , @([int]$c.Name, $all, $all.Count) }
    }
    $pool = @($pool | Sort-Object { - $_[2] })
}

$passed = 0
$attempts = 0
$champsSeen = New-Object System.Collections.Generic.HashSet[int]
$modEvents = 0
$gameEvents = 0
$alreadySame = 0
$skipped = 0
$noFix = 0
$markersOk = 0

foreach ($entry in $pool) {
    if ($passed -ge $TargetPairs -or $attempts -ge $MaxAttempts) { break }
    $champ = $entry[0]
    $triedHere = 0
    foreach ($f in $entry[1]) {
        if ($passed -ge $TargetPairs -or $attempts -ge $MaxAttempts) { break }
        # Four skins per champion: the first two are often chromas whose bank is byte identical to the base one, and those never exercise the pairing path.
        if ($triedHere -ge 4) { break }
        $triedHere++
        $skin = [int]$f.BaseName
        $attempts++

        $rep = $null
        $raw = & $exe --sound-report $champ $skin 2>$null
        try { $rep = $raw | ConvertFrom-Json } catch { }
        if ($null -eq $rep -or $rep.error) {
            Check $false ("{0}/{1} report answered ({2})" -f $champ, $skin, ($raw -join ' '))
            continue
        }

        $before = 0
        if (Test-Path $logPath) { $before = (Get-Content $logPath).Count }
        & $exe --test $champ $skin | Out-Null
        $tail = @()
        if (Test-Path $logPath) { $tail = @(Get-Content $logPath | Select-Object -Skip $before) }

        if ($rep.state -eq 'ok') {
            $wadDir = Join-Path $BridgeDir ('work\mods\sndfix_' + $skin + '\WAD')
            $wad = Get-ChildItem $wadDir -Filter '*.wad.client' -File -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($null -eq $wad) {
                Check $false ("{0}/{1} reported ok but produced no sound mod" -f $champ, $skin)
                continue
            }
            # The sndfix wad must carry the skin's bank under the base slot. Asked for by path,
            # because wad-extract cannot name entries now that the hash table is gone.
            $low = ([string]$rep.champ).ToLower()
            $auRel = 'assets/sounds/wwise2016/sfx/characters/' + $low + '/skins/base/' + $low + '_base_sfx_audio.bnk'
            $auJ = (& $exe --wad-read $wad.FullName $auRel 2>$null) | Select-Object -Last 1
            $auO = if ($auJ) { $auJ | ConvertFrom-Json } else { $null }
            $expected = BankSize $rep.champ $rep.audioSrcRel
            $ok = ($null -ne $auO) -and $auO.ok -and ($null -ne $expected) -and ([int64]$auO.raw -eq $expected)
            Check $ok ("{0}/{1} packed the {2} bank ({3} B)" -f $champ, $skin, $rep.source, $expected)
            if (-not $ok) { continue }
            $infoM = (& $exe --wad-info $wad.FullName | Out-String).Trim() | ConvertFrom-Json
            $entryCount = [int]$infoM.entries

            # Who carries the events bank is part of the contract (research R3: each bank
            # file is supplied by exactly one mod, so mkoverlay's conflict order never
            # matters). A mod pair keeps them in the skin mod; a game-skin pair has to
            # write them next to the audio.
            $markerPath = Join-Path $BridgeDir ("overlay-cache\{0}\{1}\.ok" -f $champ, $skin)
            $mtext = ''
            if (Test-Path $markerPath) { $mtext = Get-Content $markerPath -Raw }
            $eventsSha = ''
            if ($mtext -match '"eventsSha":"([0-9A-Fa-f]*)') { $eventsSha = $matches[1].ToUpperInvariant() }

            if ($rep.source -eq 'game-skin') {
                Check ($entryCount -ge 2) ("{0}/{1} wrote the events bank next to the audio" -f $champ, $skin)
            }
            elseif ($rep.source -eq 'mod') {
                Check ($entryCount -eq 1) ("{0}/{1} did not duplicate the mod's events bank" -f $champ, $skin)
                $modWad = Get-ChildItem (Join-Path $BridgeDir ('work\mods\rose_' + $skin + '\WAD')) -Filter '*.wad.client' -File -ErrorAction SilentlyContinue | Select-Object -First 1
                if ($null -eq $modWad) {
                    Check $false ("{0}/{1} skin mod is missing but the pair points at it" -f $champ, $skin)
                } else {
                    # Read the events bank out of the mod by path and compare its digest with what
                    # the marker recorded: that proves the shipped bank is the one being used.
                    $evJ = (& $exe --wad-read $modWad.FullName $rep.eventsRel 2>$null) | Select-Object -Last 1
                    $evO = if ($evJ) { $evJ | ConvertFrom-Json } else { $null }
                    $got = ''
                    if (($null -ne $evO) -and $evO.ok) { $got = ([string]$evO.sha256).ToUpperInvariant() }
                    Check (($eventsSha.Length -gt 0) -and ($got -eq $eventsSha)) ("{0}/{1} the mod holds the events bank the marker recorded" -f $champ, $skin)
                }
            }

            $marker = Join-Path $BridgeDir ("overlay-cache\{0}\{1}\.ok" -f $champ, $skin)
            $mtext = ''
            if (Test-Path $marker) { $mtext = Get-Content $marker -Raw }
            if ($mtext -match '"schema":3' -and $mtext -match '"pairState":"ok"') { $markersOk++ }

            $passed++
            $champsSeen.Add($champ) | Out-Null
            if ($rep.source -eq 'mod') { $modEvents++ } else { $gameEvents++ }
            continue
        }

        if ($rep.state -eq 'same') {
            $alreadySame++
            $passed++
            $champsSeen.Add($champ) | Out-Null
            $marker = Join-Path $BridgeDir ("overlay-cache\{0}\{1}\.ok" -f $champ, $skin)
            $mtext = ''
            if (Test-Path $marker) { $mtext = Get-Content $marker -Raw }
            if ($mtext -match '"schema":3' -and $mtext -match '"pairState":"same"') { $markersOk++ }
            Write-Host ("  INFO  {0}/{1} base audio already is the skin bank" -f $champ, $skin)
            continue
        }

        if ($rep.reason -eq 'NoTargetAudio') {
            # Correct by construction: the skin ships no bank of its own, so the game's own
            # sound is already right and writing a copy would be 2 MB of nothing. Verified,
            # not skipped - but it must really have written nothing.
            $wadDir = Join-Path $BridgeDir ('work\mods\sndfix_' + $skin + '\WAD')
            $snd = Get-ChildItem $wadDir -Filter '*.wad.client' -File -ErrorAction SilentlyContinue
            if ($null -ne $snd) {
                Check $false ("{0}/{1} has no bank of its own but a sound mod was left behind" -f $champ, $skin)
                continue
            }
            $marker = Join-Path $BridgeDir ("overlay-cache\{0}\{1}\.ok" -f $champ, $skin)
            $mtext = ''
            if (Test-Path $marker) { $mtext = Get-Content $marker -Raw }
            $okMarker = ($mtext -match '"schema":3') -and ($mtext -match '"pairState":"untouched"') -and ($mtext -match 'NoTargetAudio')
            Check $okMarker ("{0}/{1} left alone and recorded as such" -f $champ, $skin)
            if ($okMarker) { $markersOk++ }
            $noFix++
            $champsSeen.Add($champ) | Out-Null
            continue
        }

        Check $false ("{0}/{1} left the skin untouched: {2}" -f $champ, $skin, $rep.reason)
    }
}

$examined = $passed + $noFix
Check ($examined -ge $TargetPairs) ("examined {0} (champion, skin) pairs" -f $examined)
Check ($passed -ge 1) ("verified {0} real sound pairs" -f $passed)
Check (($modEvents + $gameEvents + $alreadySame) -ge 1) 'at least one skin was paired with an events bank'
Check ($champsSeen.Count -ge $MinChampions) ("spread over {0} champions" -f $champsSeen.Count)
Check ($markersOk -ge $examined) ("every overlay recorded its pair ({0}/{1})" -f $markersOk, $examined)
Write-Host ("  info  {0} from the mod's own events, {1} from the game's, {2} already identical, {3} with no bank of their own, {4} attempts" -f $modEvents, $gameEvents, $alreadySame, $noFix, $attempts)

$added = @()
if (Test-Path $logPath) { $added = @(Get-Content $logPath | Select-Object -Skip $logStart) }
Check (@($added | Where-Object { $_ -like '*dropped the mod''s own sfx events bank*' }).Count -eq 0) 'no build strips the mod events bank'

if ($failures.Count -gt 0) {
    (($failures | ForEach-Object { "FAIL: $_" }) -join "`r`n") | Set-Content -Path (Join-Path $OutDir 'red-us1-sound-matrix.txt') -Encoding UTF8
    Write-Host ("probe: sound matrix FAILED ({0})" -f $failures.Count)
    exit 1
}
"PASS: $passed pairs over $($champsSeen.Count) champions" | Set-Content -Path (Join-Path $OutDir 'green-us1-sound-matrix.txt') -Encoding UTF8
Write-Host 'probe: sound matrix OK'
exit 0
