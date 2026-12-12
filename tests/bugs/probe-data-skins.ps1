param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

# 新皮肤上线当天要能选中，靠的是"把源里多出来的条目补进本地表，而且不删本地多出来的"。
# 这个探针用一张只有两条的小表证三件事：预演不写、真写真备份、客户端自己的条目一条不少。

. (Join-Path $PSScriptRoot '_common.ps1')

function Invoke-RoseData {
    param([string[]]$Arguments)
    $errFile = Join-Path $env:TEMP ('rose-data-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.err')
    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    Push-Location $Root
    try {
        $out = & $Python -X utf8 -m tools.rose_data @Arguments 2>$errFile
        $code = $LASTEXITCODE
    } finally {
        Pop-Location
        $ErrorActionPreference = $previousEap
    }
    $err = @()
    if (Test-Path $errFile) {
        $err = @(Get-Content $errFile -Encoding UTF8 -ErrorAction SilentlyContinue)
        Remove-Item $errFile -Force -ErrorAction SilentlyContinue
    }
    return [pscustomobject]@{ Out = @($out | ForEach-Object { "$_" }); Err = @($err); Code = $code }
}

function Get-Added {
    param([string[]]$Lines)
    foreach ($line in $Lines) {
        if ($line -match 'added=(\d+)') { return [int]$matches[1] }
    }
    return -1
}

$probe = 'data skins'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

# 没网就没有"源"，也就没有可比的东西。离线跑出一个红只会让人以为代码坏了。
$ping = $null
try {
    $req = [Net.HttpWebRequest]::Create('https://raw.communitydragon.org/latest/content-metadata.json')
    $req.Timeout = 8000
    $req.Method = 'HEAD'
    $req.Proxy = [Net.WebRequest]::DefaultWebProxy
    $resp = $req.GetResponse()
    $ping = [int]$resp.StatusCode
    $resp.Close()
} catch {
    $ping = $null
}
if (-not (($ping -ne $null) -and ($ping -ge 200) -and ($ping -lt 400))) {
    Skip-Probe $probe $OutDir 'CommunityDragon is not reachable, so there is no source to compare against'
}

$fake = Join-Path $env:TEMP ('rose-data-skins-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$tableDir = Join-Path $fake 'resources\zh'
$table = Join-Path $tableDir 'skin_ids.json'
New-Item -ItemType Directory -Force -Path $tableDir | Out-Null
# 999999 是"客户端自己有、源里永远不会有"的条目（FR-010 的活体样本）。
$seed = '{"1000":"黑暗之女","999999":"自制条目","1001":"哥特萝莉 安妮"}'
[IO.File]::WriteAllText($table, $seed, (New-Object Text.UTF8Encoding($false)))
[IO.File]::WriteAllText((Join-Path $fake 'config.ini'),
    "[General]`ninstalled_version = 1.6.3`nleaguepath = D:\wegameapps\英雄联盟\Game`n",
    [Text.Encoding]::GetEncoding(936))
$seedHash = (Get-FileHash $table -Algorithm SHA256).Hash
$seedBytes = (Get-Item $table).Length
$oldData = $env:ROSE_DATA
$env:ROSE_DATA = $fake
# SC-006: this probe is the one that actually writes, so it is the one that has to prove
# the write landed in the data folder and nowhere near Rose.exe or _internal.
$exeBefore = Get-ExecutableDigest

try {
    $dry = Invoke-RoseData @('refresh', '--locale', 'zh_CN', '--dry-run', '--allow-running')
    $dryLines = @($dry.Out) + @($dry.Err)
    Check 'a dry run exits 0' ($dry.Code -eq 0) ("exit=$($dry.Code)")
    Check 'a dry run finds entries the local table lacks' ((Get-Added $dryLines) -gt 0) ("added=$(Get-Added $dryLines)")
    Check 'a dry run says what it would add but does not write' (
        (($dryLines -join "`n") -match 'would add \d+') -and
        ((Get-FileHash $table -Algorithm SHA256).Hash -eq $seedHash)) 'table sha256 unchanged'
    Check 'a dry run leaves no backup behind' (-not (Test-Path (Join-Path $fake 'data-backup'))) 'no backup folder'

    $real = Invoke-RoseData @('refresh', '--locale', 'zh_CN', '--force', '--allow-running')
    $realLines = @($real.Out) + @($real.Err)
    Check 'a real run exits 0' ($real.Code -eq 0) ("exit=$($real.Code)")
    Check 'a real run writes the table' ((Get-Item $table).Length -gt $seedBytes) (
        "bytes $seedBytes -> $((Get-Item $table).Length)")

    $written = $null
    try { $written = [IO.File]::ReadAllText($table, [Text.Encoding]::UTF8) | ConvertFrom-Json } catch { $written = $null }
    Check 'the written table is valid JSON with more entries than before' (
        ($written -ne $null) -and (@($written.PSObject.Properties).Count -gt 3)) (
        "entries=$(@($written.PSObject.Properties).Count)")
    $kept = $null
    if ($written) { $kept = $written.'999999' }
    Check 'an entry only the client had survives the refresh' ($kept -eq '自制条目') ("999999=$kept")

    $batch = Get-ChildItem (Join-Path $fake 'data-backup') -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name | Select-Object -Last 1
    Check 'the original table was backed up before it was replaced' (
        ($batch -ne $null) -and ($batch.Name -match '^\d{8}-\d{6}$')) ("batch=$($batch.Name)")
    $saved = $null
    if ($batch) {
        $saved = Get-ChildItem $batch.FullName -File -Recurse -Filter 'skin_ids.json' -ErrorAction SilentlyContinue |
            Select-Object -First 1
    }
    Check 'the backup holds the exact bytes that were there before' (
        ($saved -ne $null) -and ((Get-FileHash $saved.FullName -Algorithm SHA256).Hash -eq $seedHash)) (
        "sha256=$($seedHash.Substring(0, 12))")

    # 1.6.3 读的是这张表，改完必须还是它能解析的形状：键升序、两空格缩进、UTF-8。
    $text = [IO.File]::ReadAllText($table, [Text.Encoding]::UTF8)
    Check 'the table keeps the shape Rose already reads' (
        $text.StartsWith('{') -and $text -match '(?m)^  "1000": ') 'object with two-space indent'

    Check 'the write leaves the program itself untouched' (
        (Get-ExecutableDigest) -eq $exeBefore) $exeBefore

    $again = Invoke-RoseData @('refresh', '--locale', 'zh_CN', '--allow-running')
    Check 'a second run on unchanged sources writes nothing' (
        ((@($again.Out) + @($again.Err)) -join "`n") -notmatch 'wrote \d+ file') ("exit=$($again.Code)")
}
finally {
    $env:ROSE_DATA = $oldData
    Remove-Item $fake -Recurse -Force -ErrorAction SilentlyContinue
}

Finish $probe $OutDir
