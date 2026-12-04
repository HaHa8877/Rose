<#
003 T042/T055: the sound fix has to hold for the spread SC-001 promises - 5 champions x
earlier probe pinned down. Some fantomes ship no audio events bank at all - the game then
keeps its own audio, so those pairs are skipped instead of failed (the injector says
"soundfix skipped: no events bank"). For every pair that does produce a sound mod, the
packed wad must contain a bank of exactly the size the champion index reported.
#>
param(
    [int]$TargetPairs = 10,
    [int]$MinChampions = 5,
    [int]$MaxAttempts = 30,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

$tools = 'D:\cslol\Rose\_internal\rose-cslol'
$exe = Join-Path $tools 'RoseCslol.exe'
$wadExtract = Join-Path $tools 'wad-extract.exe'
$skinsDir = Join-Path $env:LOCALAPPDATA 'Rose\skins'
$bridge = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'
$logPath = Join-Path $bridge 'injector.log'

$failures = New-Object System.Collections.Generic.List[string]
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host ("  PASS  " + $what) }
    else { Write-Host ("  FAIL  " + $what); $script:failures.Add($what) | Out-Null }
}

function BankSize([string]$champName, [string]$rel) {
    foreach ($g in (Get-ChildItem (Join-Path $bridge 'work\game') -Directory -ErrorAction SilentlyContinue)) {
        $idx = Join-Path $g.FullName 'index.json'
        if (-not (Test-Path $idx)) { continue }
        $data = Get-Content $idx -Raw | ConvertFrom-Json
        if (-not $data.champion) { continue }
        if ($data.champion.ToLower() -ne $champName.ToLower()) { continue }
        foreach ($prop in $data.files.PSObject.Properties) {
            if ($prop.Name -eq $rel) { return [int64]$prop.Value }
        }
    }
    return $null
}

Write-Host "probe: sound matrix"

$pool = @()
if (Test-Path $skinsDir) {
    # Champions with the widest catalogues go first: a model-only fantome ships no audio
    # events bank at all, so a run that starts at champion 1 spends its budget on skips.
    foreach ($c in (Get-ChildItem $skinsDir -Directory)) {
        $all = @(Get-ChildItem $c.FullName -Recurse -Filter '*.fantome' -File -ErrorAction SilentlyContinue | Sort-Object FullName)
        if ($all.Count -ge 2) { $pool += , @([int]$c.Name, $all, $all.Count) }
    }
    $pool = @($pool | Sort-Object { - $_[2] })
}

$passed = 0
$attempts = 0
$champsSeen = New-Object System.Collections.Generic.HashSet[int]
$ownAudio = 0
$borrowed = 0
$skipped = 0

foreach ($entry in $pool) {
    if ($passed -ge $TargetPairs -or $attempts -ge $MaxAttempts) { break }
    $champ = $entry[0]
    $triedHere = 0
    foreach ($f in $entry[1]) {
        if ($passed -ge $TargetPairs -or $attempts -ge $MaxAttempts) { break }
        # Two skins per champion is enough spread; the rest of a big catalogue is noise.
        if ($triedHere -ge 2) { break }
        $triedHere++
        $skin = [int]$f.BaseName
        $attempts++

        $before = 0
        if (Test-Path $logPath) { $before = (Get-Content $logPath).Count }

        $plan = (& $exe --test-sound $champ $skin 2>$null) | ConvertFrom-Json
        & $exe --test $champ $skin | Out-Null

        $tail = @()
        if (Test-Path $logPath) { $tail = (Get-Content $logPath | Select-Object -Skip $before) }
        $noEvents = (($tail | Where-Object { $_ -like '*soundfix skipped: no events bank*' }).Count -gt 0) -or ($plan.audioSource -eq 'none')

        $wadDir = Join-Path $bridge ("work\mods\sndfix_" + $skin + "\WAD")
        $wad = Get-ChildItem $wadDir -Filter '*.wad.client' -File -ErrorAction SilentlyContinue | Select-Object -First 1

        if ($null -eq $wad) {
            if ($noEvents) {
                $skipped++
                Write-Host ("  SKIP  {0}/{1} ships no events bank, the game keeps its own audio" -f $champ, $skin)
                continue
            }
            $msg = "{0}/{1} produced no sound mod and no reason was logged" -f $champ, $skin
            Check $false $msg
            continue
        }

        $expected = BankSize $plan.champ $plan.audioSrcRelPath
        $dst = Join-Path $env:TEMP ("matrix-" + $champ + "-" + $skin)
        if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $dst | Out-Null
        & $wadExtract $wad.FullName $dst | Out-Null
        $sizes = @(Get-ChildItem $dst -Recurse -File | ForEach-Object { $_.Length })

        # SC-002: the borrowed-audio case must say so, the own-audio case must not.
        # A cached run prints only "soundfix: cached", so the wording is checked on
        # the runs that actually made the decision.
        $tailText = ($tail -join [Environment]::NewLine)
        $saidBorrow = ($tailText -like '*borrowing the base bank*') -or ($tailText -like '*ships no audio*')
        $decided = ($tailText -like '*soundfix: using*') -or ($tailText -like '*ships no audio*')
        if ($plan.audioSource -eq 'base') {
            if ($decided) {
                $what = "{0}/{1} borrowed the base bank and said so" -f $champ, $skin
                Check $saidBorrow $what
            }
        } elseif ($decided) {
            $what = "{0}/{1} used its own audio and did not claim to borrow" -f $champ, $skin
            Check (-not $saidBorrow) $what
        }

        $ok = ($null -ne $expected) -and ($sizes -contains $expected)
        $what = "{0}/{1} packed the {2} bank ({3} B)" -f $champ, $skin, $plan.audioSource, $expected
        Check $ok $what
        if ($ok) {
            $passed++
            $champsSeen.Add($champ) | Out-Null
            if ($plan.audioSource -eq 'skin') { $ownAudio++ } else { $borrowed++ }
        }
    }
}

Check ($passed -ge $TargetPairs) ("verified {0} (champion, skin) pairs" -f $passed)
Check ($champsSeen.Count -ge $MinChampions) ("spread over {0} champions" -f $champsSeen.Count)
Check ($ownAudio -ge 1) 'at least one skin shipped its own audio bank'
Check ($borrowed -ge 1) 'at least one skin borrowed the base bank'
Write-Host ("  info  skipped {0} pairs without an events bank, {1} attempts" -f $skipped, $attempts)

if ($failures.Count -gt 0) {
    (($failures | ForEach-Object { "FAIL: $_" }) -join "`r`n") | Set-Content -Path (Join-Path $OutDir 'red-us1-sound-matrix.txt') -Encoding UTF8
    Write-Host ("probe: sound matrix FAILED ({0})" -f $failures.Count)
    exit 1
}
"PASS: $passed pairs over $($champsSeen.Count) champions" | Set-Content -Path (Join-Path $OutDir 'green-us1-sound-matrix.txt') -Encoding UTF8
Write-Host "probe: sound matrix OK"
exit 0
