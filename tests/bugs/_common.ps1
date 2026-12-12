# Shared helpers for the 002 probes. Dot-source this file.
$ErrorActionPreference = 'Stop'

# The injector writes UTF-8 to stdout. A probe run from a fresh console inherits the OEM code page
# (936 here), which turns "英雄联盟" into mojibake and makes every path it reads look wrong. Fixed here
# once, because every probe parses JSON that can contain a game path.
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }
# Under 'Stop', PowerShell 5.1 turns any stderr line from a child process into a terminating
# error. python writes an urllib3 InsecureRequestWarning whenever it goes through the local
# proxy, which made probe-catalog-ui fail with 36 checks and 0 failures. Silence warnings at
# the source instead of weakening the error setting.
$env:PYTHONWARNINGS = 'ignore'
if (-not $Root) { $Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$BridgeDir = Join-Path $env:LOCALAPPDATA 'Rose\cslol-bridge'
$InjectorCandidates = @(
    (Join-Path $Root 'RoseCslol.exe'),
    'D:\cslol\Rose\_internal\rose-cslol\RoseCslol.exe',
    (Join-Path $env:TEMP 'RoseCslol.exe')
)
function Get-Injector {
    foreach ($c in $InjectorCandidates) { if ($c -and (Test-Path $c)) { return $c } }
    return $null
}
function Invoke-Probe([string]$exe) {
    $out = & $exe --probe 2>&1
    $map = @{}
    foreach ($line in $out) {
        if ($line -match '^([a-z]+)=(.*)$') { $map[$matches[1]] = $matches[2].Trim() }
    }
    return [pscustomobject]@{ Exit = $LASTEXITCODE; Lines = @($out); Map = $map }
}
function Get-LastLog([int]$n = 40) {
    $p = Join-Path $BridgeDir 'injector.log'
    if (-not (Test-Path $p)) { return @() }
    return @(Get-Content $p -Tail $n)
}
$script:Results = New-Object System.Collections.ArrayList

# A probe that rewrites the tool folder needs it to itself. Rose starts the injector
# elevated, and an elevated process cannot be stopped from here, so the honest answer is
# to skip and say why instead of failing on "access is denied".
function Clear-ToolHolders {
    foreach ($p in @(Get-Process RoseCslol, Rose -ErrorAction SilentlyContinue)) {
        try { [void]$p.Kill() } catch { return $false }
    }
    Start-Sleep -Milliseconds 300
    return (@(Get-Process RoseCslol, Rose -ErrorAction SilentlyContinue).Count -eq 0)
}

function Check([string]$Name, [bool]$Ok, [string]$Detail = '') {
    [void]$script:Results.Add([pscustomobject]@{ Name = $Name; Ok = $Ok; Detail = $Detail })
    $tag = if ($Ok) { 'PASS' } else { 'FAIL' }
    Write-Host ("  [{0}] {1}{2}" -f $tag, $Name, $(if ($Detail) { " - $Detail" } else { '' }))
}
function Finish([string]$Probe, [string]$OutDir) {
    $bad = @($script:Results | Where-Object { -not $_.Ok })
    $text = @()
    $text += "probe=$Probe"
    foreach ($r in $script:Results) { $text += ('{0} {1} {2}' -f $(if ($r.Ok) { 'PASS' } else { 'FAIL' }), $r.Name, $r.Detail) }
    $text += "summary: $($script:Results.Count) checks, $($bad.Count) failed"
    if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Force -Path $OutDir | Out-Null }
    $file = Join-Path $OutDir ("{0}-{1}.txt" -f $Probe, $(if ($bad.Count) { 'red' } else { 'green' }))
    $text | Set-Content $file -Encoding UTF8
    Write-Host ("  -> {0}" -f $file)
    if ($bad.Count) { exit 1 } else { exit 0 }
}

# A probe that needs the catalogue must not fail because the internet is down: an offline run
# proves nothing about the code. Report it as a skip so the green count stays honest about what
# was actually exercised.
function Test-CatalogueReachable([int]$TimeoutMs = 5000) {
    $url = 'https://raw.githubusercontent.com/HaHa8877/LeagueSkinsNew/main/index.json'
    try {
        $req = [Net.HttpWebRequest]::Create($url)
        $req.Timeout = $TimeoutMs
        $req.ReadWriteTimeout = $TimeoutMs
        $req.Method = 'HEAD'
        $req.Proxy = [Net.WebRequest]::DefaultWebProxy
        $resp = $req.GetResponse()
        $code = [int]$resp.StatusCode
        $resp.Close()
        return ($code -ge 200 -and $code -lt 400)
    } catch {
        Write-Host ("  (catalogue not reachable: {0})" -f $_.Exception.Message)
        return $false
    }
}
function Skip-Probe([string]$Probe, [string]$OutDir, [string]$Why) {
    Write-Host ("  [SKIP] {0} - {1}" -f $Probe, $Why)
    if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Force -Path $OutDir | Out-Null }
    $file = Join-Path $OutDir ("{0}-skip.txt" -f $Probe)
    @("probe=$Probe", "SKIP $Why", "summary: 0 checks, 0 failed (skipped)") | Set-Content $file -Encoding UTF8
    Write-Host ("  -> {0}" -f $file)
    exit 0
}

# SC-006 / FR-001: every run must leave the program itself alone. Hash the executable and
# every native binary under _internal so a probe can prove "nothing changed" instead of
# asserting it. Only a few dozen files, so calling it twice per probe stays cheap.
function Get-ExecutableDigest([string]$RoseHome = 'D:\cslol\Rose') {
    if (-not (Test-Path $RoseHome)) { return 'absent' }
    $parts = New-Object System.Collections.ArrayList
    $exe = Join-Path $RoseHome 'Rose.exe'
    if (Test-Path $exe) {
        [void]$parts.Add(('Rose.exe|{0}|{1}' -f (Get-Item $exe).Length, (Get-FileHash $exe -Algorithm SHA256).Hash))
    }
    $internal = Join-Path $RoseHome '_internal'
    if (Test-Path $internal) {
        Get-ChildItem $internal -Recurse -File -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in '.exe', '.dll', '.pyd' } |
            Sort-Object FullName |
            ForEach-Object {
                [void]$parts.Add(('{0}|{1}|{2}' -f $_.FullName.Substring($internal.Length), $_.Length,
                                  (Get-FileHash $_.FullName -Algorithm SHA256).Hash))
            }
    }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $hash = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($parts -join [Environment]::NewLine)))
    return ('{0} files, {1}' -f $parts.Count, ([BitConverter]::ToString($hash)).Replace('-', '').ToLowerInvariant())
}
