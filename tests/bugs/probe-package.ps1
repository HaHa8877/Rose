<#
003 T056: SC-005 and SC-006 need a witness that runs the shipped installer, not a manual
README check. This probe installs the setup.exe into a throwaway folder, asserts the client
plugin travels with the package (the bridge is what makes champ select reach the injector),
that no development file leaked into the payload, that the 233 MB hash list is hard-linked
rather than duplicated, and finally that uninstalling removes the program while leaving the
player's %LOCALAPPDATA%\Rose\skins untouched.
#>
param(
    [string]$Root,
    [string]$Setup = 'D:\cslol\_pack\Rose换肤版-1.5.10-setup.exe',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_common.ps1')

Write-Host 'probe: package'

$dir = Join-Path $env:TEMP 'rose-probe-pkg'
if (Test-Path $dir) { & cmd /c ('rd /s /q "{0}"' -f $dir) 2>$null }

Check -Name 'setup.exe exists' -Ok (Test-Path $Setup) -Detail $Setup
if (-not (Test-Path $Setup)) { Finish -Probe 'package' -OutDir $OutDir }

$args = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', '/NOICONS', ('/DIR="{0}"' -f $dir))
$install = Start-Process -FilePath $Setup -ArgumentList $args -Wait -PassThru
Check -Name 'silent install exits 0' -Ok ($install.ExitCode -eq 0) -Detail ("exit={0}" -f $install.ExitCode)

$plugin = Join-Path $dir '_internal\Pengu Loader\plugins\rose-skin-bridge\index.js'
$hasPlugin = Test-Path $plugin
Check -Name 'the champ-select bridge ships with the package' -Ok $hasPlugin -Detail $plugin
if ($hasPlugin) {
    $body = [IO.File]::ReadAllText($plugin, [Text.Encoding]::UTF8)
    Check -Name 'the bridge announces itself' -Ok ($body.Contains('[RoseSkinBridge]')) -Detail 'TAG'
    Check -Name 'the bridge reports readiness' -Ok ($body.Contains('ready')) -Detail 'ready log line'
}

$injector = Join-Path $dir '_internal\rose-cslol\RoseCslol.exe'
Check -Name 'the injector ships' -Ok (Test-Path $injector) -Detail ("{0} B" -f $(if (Test-Path $injector) { (Get-Item $injector).Length } else { 0 }))

$leaks = @(Get-ChildItem $dir -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '\.(py|pyc|cs|pdb|log)$' -or $_.Name -match 'test|selftest|RoseCslolInjector' })
Check -Name 'no development file leaked into the payload' -Ok ($leaks.Count -eq 0) -Detail (($leaks | Select-Object -First 3 | ForEach-Object { $_.Name }) -join ', ')

$hashA = Join-Path $dir '_internal\injection\tools\hashes.game.txt'
$hashB = Join-Path $dir '_internal\rose-cslol\hashes.game.txt'
# 006 replaced the 223 MB text table with a 6 MB index, so there is no hard link to check any more.
# What must hold now: neither copy of the table ships, and the index does.
Check -Name 'the 233 MB hash list does not ship' -Ok ((-not (Test-Path $hashA)) -and (-not (Test-Path $hashB))) -Detail ("copies={0}" -f ([int](Test-Path $hashA) + [int](Test-Path $hashB)))
$idx = Join-Path $dir '_internal\rose-cslol\hashes.sfx.idx'
$idxMb = if (Test-Path $idx) { [math]::Round((Get-Item $idx).Length / 1MB, 2) } else { 0 }
Check -Name 'the sound index ships instead' -Ok ((Test-Path $idx) -and ($idxMb -lt 7)) -Detail ("{0} MB" -f $idxMb)

$probe = Invoke-Probe $injector
Check -Name 'the installed injector answers --probe' -Ok ($probe.Exit -eq 0 -and $probe.Lines.Count -eq 7) -Detail ("exit={0} lines={1}" -f $probe.Exit, $probe.Lines.Count)

$skins = Join-Path $env:LOCALAPPDATA 'Rose\skins'
$skinsBefore = Test-Path $skins

$uninstaller = Join-Path $dir 'unins000.exe'
if (Test-Path $uninstaller) {
    $un = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -Wait -PassThru
    Start-Sleep -Seconds 3
    Check -Name 'uninstall exits 0' -Ok ($un.ExitCode -eq 0) -Detail ("exit={0}" -f $un.ExitCode)
} else {
    Check -Name 'uninstall exits 0' -Ok $false -Detail 'unins000.exe missing'
}

Check -Name 'the install folder is gone after uninstall' -Ok (-not (Test-Path $dir)) -Detail $dir
Check -Name 'the player skins survive uninstall' -Ok ((Test-Path $skins) -eq $skinsBefore) -Detail $skins

Finish -Probe 'package' -OutDir $OutDir
