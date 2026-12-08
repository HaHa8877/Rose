# T058 (FR-009) and T059 (FR-017's proxy clause).
#
# FR-009 says an imported package is left byte-identical and derived data lives outside it. There is a
# unit test for the storing step; nothing checks the real path - use a package to build a skin, then
# look at the package.
#
# FR-017 also says the launcher must not alter system proxy settings. The only registry access in the
# tree is a read of HKCU\Software\LTKBridge\ApiPort (injection/tools/bridge.py:37-38, :161-167), but a
# clean reading is not a test.

param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [int]$Champion = 266,
    [int]$Skin = 266033,
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

. (Join-Path $PSScriptRoot '_common.ps1')

function Get-Sha256Of([string]$path) {
    # Get-FileHash throws a NativeCommandError under $ErrorActionPreference = 'Stop' when the file is
    # momentarily held, and the message then blames the cmdlet instead of the file. Open it explicitly.
    $sha = [Security.Cryptography.SHA256]::Create()
    $fs = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
    try { return [BitConverter]::ToString($sha.ComputeHash($fs)).Replace('-', '').ToUpperInvariant() }
    finally { $fs.Dispose(); $sha.Dispose() }
}
Write-Host 'probe: the library and the system are left alone'

$exe = Get-Injector
Check 'the injector is installed' ([bool]$exe) $exe
if (-not $exe) { Finish 'library-safety' $OutDir; exit 1 }

# --- FR-009: the package on disk is not touched by using it -------------------------------------
$fantome = Get-ChildItem (Join-Path $env:LOCALAPPDATA "Rose\skins\$Champion") -Recurse -Filter '*.fantome' -File -ErrorAction SilentlyContinue |
    Where-Object { $_.BaseName -eq [string]$Skin -and $_.Length -gt 0 } | Select-Object -First 1
if (-not $fantome) {
    $fantome = Get-ChildItem (Join-Path $env:LOCALAPPDATA "Rose\skins\$Champion") -Recurse -Filter '*.fantome' -File -ErrorAction SilentlyContinue | Select-Object -First 1
}
Check 'a local package exists to test with' ([bool]$fantome) ([string]$fantome)
if (-not $fantome) { Finish 'library-safety' $OutDir; exit 1 }

$beforeHash = Get-Sha256Of $fantome.FullName
$beforeSize = $fantome.Length
$beforeTicks = $fantome.LastWriteTimeUtc.Ticks

& $exe --test $Champion $Skin 2>&1 | Out-Null
Check 'the build ran' ($LASTEXITCODE -eq 0) ("exit={0}" -f $LASTEXITCODE)

$after = Get-Item -LiteralPath $fantome.FullName
$afterHash = Get-Sha256Of $fantome.FullName
Check 'the package is byte-identical after a build' ($afterHash -eq $beforeHash) ("{0} vs {1}" -f $beforeHash.Substring(0, 12), $afterHash.Substring(0, 12))
Check 'the package size did not move' ($after.Length -eq $beforeSize) ("{0} vs {1} bytes" -f $beforeSize, $after.Length)
Check 'the package mtime did not move' ($after.LastWriteTimeUtc.Ticks -eq $beforeTicks) 'unchanged'

# Derived data has to live outside the package, or the next check is meaningless.
$derived = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'
Check 'derived data lives outside the library' ($derived -notlike "$($fantome.Directory.FullName)*") $derived

# --- FR-017: the system proxy setting is not touched -------------------------------------------
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
$proxyBefore = $null
$enabledBefore = $null
try {
    $proxyBefore = (Get-ItemProperty -Path $key -Name ProxyServer -ErrorAction SilentlyContinue).ProxyServer
    $enabledBefore = (Get-ItemProperty -Path $key -Name ProxyEnable -ErrorAction SilentlyContinue).ProxyEnable
    Check 'the proxy setting could be read' $true ("enable={0} server={1}" -f $enabledBefore, $proxyBefore)
}
catch { Check 'the proxy setting could be read' $false $_.Exception.Message }

& $exe --test $Champion $Skin 2>&1 | Out-Null
$proxyAfter = (Get-ItemProperty -Path $key -Name ProxyServer -ErrorAction SilentlyContinue).ProxyServer
$enabledAfter = (Get-ItemProperty -Path $key -Name ProxyEnable -ErrorAction SilentlyContinue).ProxyEnable
Check 'the proxy server is unchanged' ($proxyAfter -eq $proxyBefore) ("{0} vs {1}" -f $proxyBefore, $proxyAfter)
Check 'the proxy enable flag is unchanged' ($enabledAfter -eq $enabledBefore) ("{0} vs {1}" -f $enabledBefore, $enabledAfter)

Finish 'library-safety' $OutDir
