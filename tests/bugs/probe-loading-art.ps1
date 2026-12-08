# probe: loading art
#
# FR-014 asks for the loading-screen splash and its `_le` border. This probe answers the only
# question that matters before writing code for it: does the toolchain already carry a mod's
# textures into the overlay? If it does, the feature is a contract with mod authors, not new code.
#
# It plants the base splash at a skin path and checks the merged archive byte for byte. Everything
# happens in %TEMP%. The game root comes from the injector (`--game-dir`) rather than being parsed
# here, because PowerShell's default decoder turns the league path into mojibake and every path
# test then fails for a reason that has nothing to do with the code under test.

param(
  [string]$Champion = 'Aatrox',
  [string]$Skin = '33',
  [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

$exe = Get-Injector
$tools = Split-Path $exe -Parent
$mt = Join-Path $tools 'mod-tools.exe'
$wadMake = Join-Path $tools 'wad-make.exe'
$low = $Champion.ToLower()

$game = ''
try {
  $g = (& $exe --game-dir | Select-Object -Last 1) | ConvertFrom-Json
  if ($g -and $g.exists) { $game = $g.game }
} catch { }
Check 'the injector can name the game root' ([bool]$game) $game

$root = Join-Path $env:TEMP ('rose-art-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$mods = Join-Path $root 'mods'
$out = Join-Path $root 'out'
$art = Join-Path $mods 'zz_art'

try {
  New-Item -ItemType Directory -Force -Path (Join-Path $art 'META'), (Join-Path $art 'WAD'), $out | Out-Null
  '{"Author":"probe","Description":"loading art probe","Name":"Art Probe","Version":"1"}' |
    Set-Content (Join-Path $art 'META\info.json') -Encoding UTF8

  # the base splash exists for every champion; numbered ones are per skin and not guaranteed
  $donor = "assets/characters/$low/skins/base/${low}loadscreen.tex"
  $d = (& $exe --wad-read $Champion $donor | Select-Object -Last 1) | ConvertFrom-Json
  Check 'the champion has a splash to donate' ([bool]$d.ok) ("{0} {1}" -f $donor, $d.error)

  if ($d.ok) {
    $donorFile = Join-Path $root 'donor.tex'
    & $exe --wad-dump $Champion $donor $donorFile | Out-Null

    # plant it at the skin's splash and border paths, which is what a skin mod would ship
    $targets = @(
      ("assets/characters/$low/skins/skin$Skin/" + $low + "loadscreen_$Skin.tex"),
      ("assets/characters/$low/skins/skin$Skin/" + $low + "loadscreen_${Skin}_le.tex")
    )
    $stage = Join-Path $root 'stage'
    foreach ($t in $targets) {
      $dir = Join-Path $stage (Split-Path $t -Parent)
      New-Item -ItemType Directory -Force -Path $dir | Out-Null
      Copy-Item $donorFile (Join-Path $stage ($t -replace '/', '\')) -Force
    }
    $modWad = Join-Path $art ('WAD\' + $Champion + '.wad.client')
    & $wadMake $stage $modWad 2>&1 | Out-Null
    Check 'the test mod packs a wad' (Test-Path $modWad) ("{0:N0} B" -f (Get-Item $modWad -ErrorAction SilentlyContinue).Length)

    if ($game -and (Test-Path $game)) {
      $prev = $ErrorActionPreference
      $ErrorActionPreference = 'Continue'
      # The game root has Chinese in it, and Windows PowerShell 5 hands command-line arguments to a
      # native exe in the ANSI code page; mod-tools then reads them as UTF-8 and decides the folder is
      # not a game. The 8.3 short path is pure ASCII, so the two agree. PowerShell 7 masks this, which
      # is why the probe passed alone and failed in the suite.
      $gameArg = $game
      try {
        $fso = New-Object -ComObject Scripting.FileSystemObject
        $short = $fso.GetFolder($game).ShortPath
        if ($short) { $gameArg = $short }
      } catch { }
      $mtOut = & $mt mkoverlay $mods $out --game:$gameArg --mods:zz_art --noTFT --ignoreConflict 2>&1
      $mtCode = $LASTEXITCODE      # mkoverlay refuses to run while the injector is merging into the same cache, which happens when
      # this probe follows the matrix probe in a suite run. One retry, then it is a real failure.
      if ($mtCode -ne 0) {
        Start-Sleep -Seconds 3
        $mtOut = & $mt mkoverlay $mods $out --game:$gameArg --mods:zz_art --noTFT --ignoreConflict 2>&1
        $mtCode = $LASTEXITCODE
      }
      $ErrorActionPreference = $prev

      $merged = Join-Path $out ('DATA\FINAL\Champions\' + $Champion + '.wad.client')
      # Say why it failed, not just that it did: the same call passes on its own, so when it fails in
      # the suite the interesting part is the exit code and the tool's own last line.
      $why = if (Test-Path $merged) { "{0:N0} B" -f (Get-Item $merged).Length } else { "0 B (exit={0} game=[{1}] tail={2})" -f $mtCode, $game, (($mtOut | Select-Object -Last 1) -as [string]) }
      Check 'mkoverlay produces the champion wad' (Test-Path $merged) $why

      if (Test-Path $merged) {
        foreach ($t in $targets) {
          $r = (& $exe --wad-read $merged $t | Select-Object -Last 1) | ConvertFrom-Json
          $name = Split-Path $t -Leaf
          Check ("the overlay carries {0}" -f $name) ([bool]$r.ok) ("{0} B" -f $r.bytes)
          Check ("{0} is the mod's bytes, not the game's" -f $name) ($r.sha256 -eq $d.sha256) ("{0} vs {1}" -f $r.sha256.Substring(0, 12), $d.sha256.Substring(0, 12))
        }
      }
    }
  }
} finally {
  if (Test-Path $root) { Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue }
}

Finish 'loading-art' $OutDir
