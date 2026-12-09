<#
004 US1: a skin only sounds right when its events bank and its audio bank are a pair -
every media id the events bank asks for must exist in the audio bank next to it. This probe
judges the *built overlay*, not the intention: it unpacks the champion wad the game will
load and asks --pair-check whether the base events/audio files in there form a pair.

The two pairs are the ones that were measured by hand (research R1/R4): Yone 65, where the
mod ships its own rewritten base events bank, and Aatrox 33, where the mod ships an events
bank whose ids live in the skin audio bank it copies into base.
#>
param(
    [string]$Root,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

$exe = Get-Injector
if (-not $exe) { Write-Host 'FAIL: injector not found'; exit 1 }
$tools = Split-Path -Parent $exe
$logPath = Join-Path $BridgeDir 'injector.log'

Write-Host 'probe: sound pairing'

if (-not (Test-Path (Join-Path $BridgeDir 'work'))) {
    Check 'bridge work folder exists' $false $BridgeDir
    Finish 'probe-sound-pairing' $OutDir
}

function Get-ChampBank([string]$champName) {
    $p = Join-Path $BridgeDir ("work\game\{0}\index.json" -f $champName)
    if (-not (Test-Path $p)) { return $null }
    return Get-Content $p -Raw | ConvertFrom-Json
}

function Get-BankSize($index, [string]$rel) {
    if ($null -eq $index -or -not $rel) { return $null }
    $key = $rel.ToLowerInvariant()
    foreach ($prop in $index.files.PSObject.Properties) {
        if ($prop.Name.ToLowerInvariant() -eq $key) { return [int64]$prop.Value }
    }
    return $null
}

$pairs = @(
    @{ Champ = 777; Skin = 777065; Name = 'yone' },
    @{ Champ = 266; Skin = 266033; Name = 'aatrox' }
)

# The bug this feature exists for: dropping the mod's own events bank. Earlier builds wrote
# that line, so only what this run adds is judged - the log is append-only across versions.
$logStart = 0
if (Test-Path $logPath) { $logStart = (Get-Content $logPath).Count }

foreach ($p in $pairs) {
    $champ = $p.Champ
    $skin = $p.Skin
    $tag = '{0}/{1}' -f $champ, $skin

    $rep = $null
    $raw = & $exe --sound-report $champ $skin 2>$null
    try { $rep = $raw | ConvertFrom-Json } catch { }
    if ($null -eq $rep) {
        Check ("{0} report answered" -f $tag) $false ($raw -join ' ')
        continue
    }
    if ($rep.state -ne 'ok') {
        # A skin that ships no audio of its own is legitimately left alone; anything else
        # here means the pair could not be formed and the probe wants to know why.
        $legit = ($rep.state -eq 'untouched') -and ($rep.reason -eq 'NoTargetAudio')
        Check ("{0} pairs or is legitimately left alone" -f $tag) $legit ("state={0} reason={1}" -f $rep.state, $rep.reason)
        continue
    }

    $overlay = Join-Path $BridgeDir ("overlay-cache\{0}\{1}\DATA\FINAL\Champions\{2}.wad.client" -f $champ, $skin, (Get-Culture).TextInfo.ToTitleCase($p.Name))
    # Lines are matched by timestamp, not by line count: the running injector appends to the same
    # file, so a count taken before the run can land in the middle of our own output.
    $t0 = (Get-Date).AddSeconds(-2)
    & $exe --test $champ $skin | Out-Null
    # The injector writes its log from its own process, so the last line can land a moment after
    # --test returns. Poll for the line that proves the build instead of reading once.
    $tail = @()
    for ($i = 0; $i -lt 20; $i++) {
        if (Test-Path $logPath) {
            $tail = @(Get-Content $logPath -Tail 200 | Where-Object {
                if ($_ -match '^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)') {
                    [datetime]::ParseExact($Matches[1], 'yyyy-MM-dd HH:mm:ss', $null) -ge $t0
                } else { $false }
            })
        }
        if (($tail -join "`n") -match 'soundfix: (paired|base audio is already|cached)|overlay cache hit|overlay merge failed') { break }
        Start-Sleep -Milliseconds 250
    }
    $tailText = $tail -join [Environment]::NewLine

    if (-not (Test-Path $overlay)) {
        Check ("{0} built an overlay" -f $tag) $false $overlay
        continue
    }

    # Both entries are asked for by path. wad-extract names entries by hash once the hash
    # table is gone, so unpacking cannot answer whether the base slot holds the skin's bank.
    $low = $p.Name.ToLower()
    $sfxRoot = 'assets/sounds/wwise2016/sfx/characters/' + $low + '/skins/base/'
    $evRel = $sfxRoot + $low + '_base_sfx_events.bnk'
    $auRel = $sfxRoot + $low + '_base_sfx_audio.bnk'

    $evJ = (& $exe --wad-read $overlay $evRel 2>$null) | Select-Object -Last 1
    $auJ = (& $exe --wad-read $overlay $auRel 2>$null) | Select-Object -Last 1
    $evO = if ($evJ) { $evJ | ConvertFrom-Json } else { $null }
    $auO = if ($auJ) { $auJ | ConvertFrom-Json } else { $null }
    $evOk = ($null -ne $evO) -and $evO.ok
    $auOk = ($null -ne $auO) -and $auO.ok
    if (-not ($evOk -and $auOk)) {
        Check ("{0} overlay carries one base events and one base audio bank" -f $tag) $false ("events ok={0} audio ok={1}" -f $evOk, $auOk)
        continue
    }

    $check = (& $exe --pair-check-wad $overlay $evRel $auRel 2>$null) | Select-Object -Last 1 | ConvertFrom-Json
    $okPair = ($null -ne $check) -and ($check.state -eq 'ok') -and ($check.mediaTotal -gt 0)
    Check ("{0} overlay base pair is complete" -f $tag) $okPair ("{0}/{1} media ids" -f $check.refsHit, $check.mediaTotal)

    # The base audio slot must hold the skin's bank now, not the game's original one.
    # The authority for a bank's unpacked size is the game wad's own table, so ask the
    # reader instead of the old work\game index.
    $wantSize = $null
    $jr = (& $exe --wad-read $p.Name $rep.audioSrcRel 2>$null) | Select-Object -Last 1
    if ($jr) {
        $o = $jr | ConvertFrom-Json
        if ($o.ok) { $wantSize = [int64]$o.raw }
    }
    $sizeOk = ($null -ne $wantSize) -and ([int64]$auO.raw -eq $wantSize)
    Check ("{0} base audio is the skin bank ({1} B)" -f $tag, $wantSize) $sizeOk ("found {0} B" -f $auO.raw)

    # A cached overlay prints "overlay cache hit" instead of "paired", and that is fine: the
    # marker is what proves the pair behind the cache, and it is checked below.
    # Only lines that name this pair count: other runs land in the same second, and a blanket
    # match would pass on a neighbour's work.
    $mine = $tail | Where-Object { $_ -match ("{0}/{1}|champ={0} skin={1}|skin {2}\b" -f $champ, $skin, [int]($skin % 1000)) }
    $saidPair = (($mine -join "`n") -match 'soundfix: (paired|base audio is already|cached)|overlay cache hit')
    $detail = if ($tailText.Length -gt 160) { $tailText.Substring(0, 160) } else { $tailText }
    Check ("{0} logged what it did" -f $tag) $saidPair $detail

    $marker = Join-Path $BridgeDir ("overlay-cache\{0}\{1}\.ok" -f $champ, $skin)
    $mtext = ''
    if (Test-Path $marker) { $mtext = Get-Content $marker -Raw }
    $schema3 = ($mtext -match '"schema":3') -and ($mtext -match '"pairState":"(ok|same|untouched)"') -and ($mtext -match '"gameWad":"[0-9]+:[0-9]+"')
    Check ("{0} marker records the pair (schema 3)" -f $tag) $schema3 $mtext
}

# The bug this feature exists for: dropping the mod's own events bank. It must be gone from
# the code's vocabulary, not merely rare in the log.
$added = @()
if (Test-Path $logPath) { $added = @(Get-Content $logPath | Select-Object -Skip $logStart) }
$dropped = @($added | Where-Object { $_ -like '*dropped the mod''s own sfx events bank*' })
Check 'no build strips the mod events bank any more' ($dropped.Count -eq 0) ("{0} line(s) in {1} new" -f $dropped.Count, $added.Count)

Finish 'probe-sound-pairing' $OutDir
