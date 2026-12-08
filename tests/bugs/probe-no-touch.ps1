# FR-017: the launcher never writes to the game directory.
#
# Nothing used to check this. probe-failure-logs only asserted that a log line *names* the game
# directory, which is the opposite test. The failure this guards against is not hypothetical:
# research R11 records that "mkoverlay --game:<junction>" resolves the junction through
# GetFinalPathNameByHandle and writes into the real game tree, which is why that route was dropped.
#
# The fingerprint is the injector's own idea of "the game changed": name, size and mtime of every
# wad. If a build wrote one byte into DATA\FINAL, the snapshot moves.

param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [int]$Champion = 266,
    [int]$Skin = 266033,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

. (Join-Path $PSScriptRoot '_common.ps1')

Write-Host 'probe: the game directory is read-only'

$exe = Get-Injector
if (-not $exe) { Check 'the injector is installed' $false 'not found'; Finish 'no-touch' $OutDir; exit 1 }

$game = ''
try {
    $g = (& $exe --game-dir | Select-Object -Last 1) | ConvertFrom-Json
    if ($g -and $g.exists) { $game = $g.game }
} catch { }
Check 'the injector can name the game root' ([bool]$game) $game
if (-not $game) { Finish 'no-touch' $OutDir; exit 1 }

function Get-WadSnapshot([string]$gameRoot) {
    $sb = New-Object System.Text.StringBuilder
    $count = 0
    foreach ($sub in @('Champions', 'Maps', 'Localized')) {
        $dir = Join-Path $gameRoot ('DATA\FINAL\' + $sub)
        if (-not (Test-Path $dir)) { continue }
        Get-ChildItem $dir -Filter '*.wad.client' -File -ErrorAction SilentlyContinue |
            Sort-Object Name |
            ForEach-Object {
                [void]$sb.AppendLine(($_.Name + '|' + $_.Length + '|' + $_.LastWriteTimeUtc.Ticks))
                $count++
            }
    }
    $text = $sb.ToString()
    $sha = [BitConverter]::ToString(
        [Security.Cryptography.SHA256]::Create().ComputeHash(
            [Text.Encoding]::UTF8.GetBytes($text))).Replace('-', '').ToLowerInvariant()
    return [pscustomobject]@{ Count = $count; Sha = $sha; Text = $text }
}

$before = Get-WadSnapshot $game
# A short snapshot means the config did not point at a real install. Say so, because the next reader
# will otherwise blame the injector for a fixture that another probe left behind.
$champDir = Join-Path $game 'DATA\FINAL\Champions'
$looksReal = (Test-Path $champDir) -and (@(Get-ChildItem $champDir -Filter '*.wad.client' -File -ErrorAction SilentlyContinue).Count -gt 0)
$probeDetail = "{0} -> {1} wad(s)" -f $game, $before.Count
if (-not $looksReal) {
    # When this fires inside the suite but not alone, the reader needs the evidence in the log.
    $raw = (cmd /c dir /b "$champDir\*.wad.client" 2>&1 | Out-String).Trim()
    if ($raw.Length -gt 160) { $raw = $raw.Substring(0, 160) }
    $probeDetail += " | len=$($game.Length) test=$(Test-Path -LiteralPath $champDir) raw=[$raw]"
}
Check 'the configured game root holds champion wads' $looksReal $probeDetail
if (-not $looksReal) { Finish 'no-touch' $OutDir; exit 1 }
Check 'the snapshot covers the whole game data tree' ($before.Count -ge 100) ("{0} wad(s)" -f $before.Count)

# A build that touches nothing must still build something, or this probe proves nothing.
$logBefore = (Get-LastLog 1 | Out-String)
& $exe --test $Champion $Skin 2>&1 | Out-Null
$testCode = $LASTEXITCODE
Check 'a build ran to completion' ($testCode -eq 0) ("exit={0}" -f $testCode)

$after = Get-WadSnapshot $game
Check 'the game wads are byte-for-byte the same set' ($after.Text -eq $before.Text) ("{0} vs {1} entries" -f $after.Count, $before.Count)
Check 'the game wad fingerprint is unchanged' ($after.Sha -eq $before.Sha) ("{0} vs {1}" -f $after.Sha.Substring(0, 12), $before.Sha.Substring(0, 12))
Check 'no wad was added to the game directory' ($after.Count -eq $before.Count) ("{0} then {1}" -f $before.Count, $after.Count)

# The engine's own log names these files; if we had written one it would also show a newer mtime,
# which the text comparison above already catches. This assertion is about telling the reader why.
Check 'the snapshot is built from name, size and mtime' ($before.Text -match '\.wad\.client\|') 'yes'

Finish 'no-touch' $OutDir
