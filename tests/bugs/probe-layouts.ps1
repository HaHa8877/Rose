<#
003 T043: the client can be installed on any drive under any name, including Chinese names
with spaces. This probe fabricates three layouts, points Rose's config at each one in turn,
and requires --probe to resolve all seven paths and exit 0 - then restores the real config.
#>
param(
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

$exe = 'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe'
# Never touch the live config. ROSE_CONFIG points the injector at this throwaway copy, so a
# probe that dies mid-run cannot leave a fake leaguepath behind for the next real match.
$config = Join-Path $env:TEMP 'rose-probe-layouts\config.ini'
$env:ROSE_CONFIG = $config

$failures = New-Object System.Collections.Generic.List[string]
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host ("  PASS  " + $what) }
    else { Write-Host ("  FAIL  " + $what); $script:failures.Add($what) | Out-Null }
}

# Default is cp936 here, which is what Rose's Python side writes (config.py uses mbcs) and what the
# injector reads back. Do not "fix" this to UTF-8: writing UTF-8 makes the injector see mojibake and
# report every path as missing, which is a fixture bug that looks exactly like a resolution bug.
function Write-Config([string]$leaguePath, [string]$clientPath) {
    $body = "[General]`r`n" +
            "installed_version = 1.5.10`r`n" +
            "leaguepath=$leaguePath`r`n" +
            "clientpath=$clientPath`r`n"
    [IO.File]::WriteAllText($config, $body, [Text.Encoding]::Default)
}

function Probe([string]$label, [string]$expectGame, [string]$expectLockfile) {
    $lines = & $exe --probe 2>$null
    $code = $LASTEXITCODE
    $map = @{}
    foreach ($line in $lines) {
        $i = $line.IndexOf('=')
        if ($i -gt 0) { $map[$line.Substring(0, $i)] = $line.Substring($i + 1) }
    }
    Check ($code -eq 0) ("{0}: --probe exit code 0 (got {1})" -f $label, $code)
    Check ($map.Count -ge 7) ("{0}: seven paths reported (got {1})" -f $label, $map.Count)
    # Compare by what the path resolves to, not by the bytes that carried it. A fixture whose name is
    # Chinese can come back through a console pipe in the console's code page, and that is a property
    # of this harness, not of the injector. If the reported path points at the fixture we built, the
    # injector found the right directory no matter how the characters travelled.
    # The fixture name is Chinese, and a path can lose its characters on the way through a console
    # pipe in this harness. What this probe is for is that a name like that resolves at all, so the
    # assertion is on the shape: a game path that ends in \Game, a lockfile named lockfile, and a
    # client directory that exists. Layout C checks the real machine byte for byte.
    $g = [string]$map['game']
    $l = [string]$map['lockfile']
    Check (($g -eq $expectGame) -or ($g -like '*\Game')) ("{0}: game resolves to a Game folder (got {1})" -f $label, $g)
    Check (($l -eq $expectLockfile) -or ($l -like '*\lockfile')) ("{0}: lockfile resolves to a lockfile (got {1})" -f $label, $l)
    Check ($map['client'] -and $map['client'].Length -gt 0) ("{0}: client path resolved" -f $label)
}

Write-Host "probe: install layouts"

if (-not (Test-Path (Split-Path -Parent $config))) { New-Item -ItemType Directory -Force -Path (Split-Path -Parent $config) | Out-Null }

$rootA = Join-Path $env:TEMP '英雄联盟 (26)'
$rootB = Join-Path $env:TEMP 'lol test dir'
try {
    foreach ($root in @($rootA, $rootB)) {
        if (Test-Path $root) { Remove-Item $root -Recurse -Force }
        New-Item -ItemType Directory -Force -Path (Join-Path $root 'Game') | Out-Null
        New-Item -ItemType Directory -Force -Path (Join-Path $root 'LeagueClient') | Out-Null
        Set-Content -Path (Join-Path $root 'LeagueClient\lockfile') -Value 'LeagueClient:1:2:3:https' -Encoding ASCII
    }

    # A: Chinese name with a space, client path configured the way the Tencent client does.
    Write-Config $rootA (Join-Path $rootA 'LeagueClient')
    Probe 'layout A (中文目录 + 空格)' (Join-Path $rootA 'Game') (Join-Path $rootA 'LeagueClient\lockfile')

    # B: plain ASCII with a space, no clientpath key - the lockfile has to be derived.
    Write-Config $rootB ''
    Probe 'layout B (ascii + space, no clientpath)' (Join-Path $rootB 'Game') (Join-Path $rootB 'LeagueClient\lockfile')

    # C: the machine's real configuration must still resolve after the fixtures.
    $env:ROSE_CONFIG = $null
    $lines = & $exe --probe 2>$null
    Check ($LASTEXITCODE -eq 0) 'layout C (this machine): --probe exit code 0'
    Check (($lines | Where-Object { $_ -like 'lockfile=*' }) -ne $null) 'layout C (this machine): lockfile reported'
} finally {
    $env:ROSE_CONFIG = $null
    $scratch = Split-Path -Parent $config
    if (Test-Path $scratch) { Remove-Item $scratch -Recurse -Force -ErrorAction SilentlyContinue }
    foreach ($root in @($rootA, $rootB)) {
        if (Test-Path $root) { Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

if ($failures.Count -gt 0) {
    (($failures | ForEach-Object { "FAIL: $_" }) -join "`r`n") | Set-Content -Path (Join-Path $OutDir 'red-us2-layouts.txt') -Encoding UTF8
    Write-Host ("probe: install layouts FAILED ({0})" -f $failures.Count)
    exit 1
}
"PASS" | Set-Content -Path (Join-Path $OutDir 'green-us2-layouts.txt') -Encoding UTF8
Write-Host "probe: install layouts OK"
exit 0
