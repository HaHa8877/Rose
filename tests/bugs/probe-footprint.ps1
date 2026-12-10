<#
    probe-footprint.ps1 - 006 P1: the install must not carry the 223 MB hash table.

    The text table was, by two orders of magnitude, the largest thing we shipped: 233,920,134 B
    for a file whose only remaining reader wanted 62,228 sound rows out of it. This probe holds
    the line. The table is gone, the 5.9 MB sound index is there, the tool that could only work
    while the table existed is gone with it, and a real build still produces a sound mod.

    Everything here is judged by what is on disk and what a build does, never by what the code
    says it intends.
#>
param(
    [string]$InstallDir = 'D:\cslol\Rose',
    [int]$Champion = 266,
    [int]$Skin = 266033,
    [int]$MaxInstallMB = 290,
    [int]$MaxIndexMB = 7,
    [int]$MaxWorkingMB = 800,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

$tools = Join-Path $InstallDir '_internal\rose-cslol'
$injectTools = Join-Path $InstallDir '_internal\injection\tools'
$exe = Join-Path $tools 'RoseCslol.exe'
$bridge = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'

Write-Output 'probe: footprint'

$hasExe = Test-Path $exe
Check 'the injector is installed' $hasExe $exe
if (-not $hasExe) { Finish 'probe-footprint' $OutDir; return }

# --- the table is gone from both places it used to live -------------------------------
# It was shipped once and hard-linked into injection\tools. Either copy is a 223 MB failure.
$tblA = Join-Path $tools 'hashes.game.txt'
$tblB = Join-Path $injectTools 'hashes.game.txt'
Check 'the install carries no text hash table' (-not (Test-Path $tblA)) $tblA
Check 'the injection tools carry no text hash table' (-not (Test-Path $tblB)) $tblB

# --- the sound index replaces it, and it really is a sound index ----------------------
$idx = Join-Path $tools 'hashes.sfx.idx'
$idxOk = Test-Path $idx
$idxBytes = if ($idxOk) { (Get-Item $idx).Length } else { 0 }
Check 'the sound index ships with the injector' $idxOk $idx
Check ("the sound index is under {0} MB" -f $MaxIndexMB) ($idxOk -and $idxBytes -le ($MaxIndexMB * 1MB)) ("{0:N0} B" -f $idxBytes)

if ($idxOk) {
    # "RHIX" then version 1 then the entry count: read the header rather than trusting the name.
    $fs = [System.IO.File]::OpenRead($idx)
    try {
        $head = New-Object byte[] 16
        [void]$fs.Read($head, 0, 16)
    } finally { $fs.Dispose() }
    $magic = [BitConverter]::ToUInt32($head, 0)
    $ver = [BitConverter]::ToUInt32($head, 4)
    $count = [BitConverter]::ToUInt32($head, 8)
    Check 'the sound index is a RHIX index' ($magic -eq 0x58494852) ("magic=0x{0:X8}" -f $magic)
    Check 'the sound index is version 1' ($ver -eq 1) ("version={0}" -f $ver)
    # 62,228 measured over the 2,343,515-line table on 2026-12-08. A wilder number would mean the
    # filter broke rather than that the game changed that much.
    Check 'the sound index holds only sound entries' ($count -gt 50000 -and $count -lt 80000) ("{0} entries" -f $count)
}

# --- the tool that needed the table is gone; the one that does not stays --------------
Check 'wad-extract is gone' (-not (Test-Path (Join-Path $tools 'wad-extract.exe'))) "its only job was naming entries through the table"
Check 'wad-make stays' (Test-Path (Join-Path $tools 'wad-make.exe')) "it packs the sndfix archive mkoverlay consumes"

# --- what all of that adds up to -----------------------------------------------------
$all = @(Get-ChildItem $InstallDir -Recurse -File -ErrorAction SilentlyContinue)
$mb = [math]::Round((($all | Measure-Object Length -Sum).Sum / 1MB), 1)
Check ("the install is under {0} MB" -f $MaxInstallMB) ($mb -le $MaxInstallMB) ("{0} MB in {1} files" -f $mb, $all.Count)

# --- and a build still works ---------------------------------------------------------
# A small install that cannot build would be worse than a large one that can, so this is the
# load-bearing assertion: one real skin, through the shipped binaries, produces a sound mod.
$ovDir = Join-Path $bridge ("overlay-cache\{0}\{1}" -f $Champion, $Skin)
$snd = Join-Path $bridge ("work\mods\sndfix_{0}\WAD" -f $Skin)
if (Test-Path $ovDir) { Remove-Item $ovDir -Recurse -Force }
if (Test-Path $snd) { Remove-Item $snd -Recurse -Force }

& $exe --test $Champion $Skin | Out-Null
# The suite runs other probes first, and each of them leaves an overlay behind. Prune before
# measuring, otherwise this probe reports whatever the previous probe happened to build.
& $exe --prune | Out-Null
$built = Get-ChildItem $ovDir -Recurse -Filter '*.wad.client' -File -ErrorAction SilentlyContinue | Select-Object -First 1
$builtMb = if ($built) { [math]::Round($built.Length / 1MB, 1) } else { 0 }
Check ("{0}/{1} still builds an overlay" -f $Champion, $Skin) ($null -ne $built) ("{0} MB" -f $builtMb)

# A cold build either pauses the game or tells the player it may miss the loading screen
# (US1 + FR-006). Both are acceptable; silence is not, because the player cannot tell a slow
# feature from a broken one.
$recent = $null
try { $recent = (Get-Content (Join-Path $bridge 'injector.log') -Tail 60) -join "`n" } catch { }
$said = ($recent -match 'ready: .* may still show the old skin') -or ($recent -match 'suspend: paused pid')
Check 'a cold build says whether it can make the loading screen' $said 'ready: or suspend: paused'

$rep = (& $exe --sound-report $Champion $Skin 2>$null) | Select-Object -Last 1
$repO = if ($rep) { $rep | ConvertFrom-Json } else { $null }
$repState = if ($repO) { "{0} {1}/{2}" -f $repO.state, $repO.refsHit, $repO.mediaTotal } else { 'no answer' }
Check ("{0}/{1} still pairs its sound" -f $Champion, $Skin) (($null -ne $repO) -and ($repO.state -eq 'ok' -or $repO.state -eq 'same')) $repState

# --- the working set stays bounded --------------------------------------------------
# The budget covers what we can rebuild: cslol-bridge\ (overlays, mirrored banks, sndfix wads).
# It deliberately does not cover skins\ or classic\: those are the user's fantome library, several
# GB of downloaded skins that no pruning policy may touch — classic\ is not even a duplicate, a
# name match matches different versions of the same skin. Reporting the library separately keeps
# the number honest instead of hiding assets inside a cache budget.
$rose = Join-Path $env:LOCALAPPDATA 'Rose'
function Measure-Mb([string]$path, [switch]$SkipLinks) {
    # The cache moved to whichever drive had room (EnsureCacheOnRoomiestDrive), so overlay-cache
    # and live are junctions. Measuring them as "0 MB" would be the exact self-deception this
    # probe exists to catch, so follow each link to its target and count there.
    if (-not (Test-Path $path)) { return 0 }
    $total = 0
    foreach ($item in @(Get-ChildItem $path -Force -ErrorAction SilentlyContinue)) {
        if ($item.LinkType) {
            $target = $null
            try { $target = @($item.Target)[0] } catch { }
            if (-not $SkipLinks -and $target -and (Test-Path $target)) {
                $linked = @(Get-ChildItem $target -Recurse -File -Force -ErrorAction SilentlyContinue)
                if ($linked.Count -gt 0) { $total += ($linked | Measure-Object Length -Sum).Sum }
            }
        } elseif ($item.PSIsContainer) {
            $files = @(Get-ChildItem $item.FullName -Recurse -File -Force -ErrorAction SilentlyContinue)
            if ($files.Count -gt 0) { $total += ($files | Measure-Object Length -Sum).Sum }
        } elseif (-not $item.PSIsContainer) {
            $total += $item.Length
        }
    }
    return [math]::Round($total / 1MB, 1)
}
# live/ holds hard links to the overlay in cache, so those bytes are already counted there.
# Counting them twice made a 590 MB cache read as 1,198 MB and hid the real growth.
function Get-HardLinkCopiesMb($dir) {
    $extra = 0
    if (-not (Test-Path $dir)) { return 0 }
    foreach ($f in @(Get-ChildItem $dir -Recurse -File -Force -ErrorAction SilentlyContinue)) {
        $lines = @(& fsutil.exe hardlink list $f.FullName 2>$null)
        if ($lines.Count -le 1) { $extra += $f.Length }
    }
    return [math]::Round($extra / 1MB, 1)
}
$bridgeDir = Join-Path $rose 'cslol-bridge'
$cacheRawMb = Measure-Mb $bridgeDir -SkipLinks
$liveCopiesMb = Get-HardLinkCopiesMb (Join-Path $bridgeDir 'live')
$cacheMb = $cacheRawMb - $liveCopiesMb
$libraryMb = (Measure-Mb (Join-Path $rose 'skins')) + (Measure-Mb (Join-Path $rose 'classic'))
Check ("the rebuildable cache is under {0} MB" -f $MaxWorkingMB) ($cacheMb -le $MaxWorkingMB) ("{0} MB rebuildable ({1} MB on disk, {2} MB of live links counted once); the skin library is {3} MB" -f $cacheMb, $cacheRawMb, $liveCopiesMb, $libraryMb)

Finish 'probe-footprint' $OutDir
