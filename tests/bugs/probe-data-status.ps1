param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

# 补丁日第一条命令：`status` 必须在不改任何东西的前提下，说清"现在是哪个补丁、
# 哪张表过期了、槽位池还能不能用"。探针自己也不能改被测的东西——它比对前后签名。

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

function Get-Field {
    param([string[]]$Lines, [string]$Name)
    foreach ($line in $Lines) {
        if ($line -match ('^\s*data:\s+.*\b' + [regex]::Escape($Name) + '=(\S+)')) { return $matches[1] }
    }
    return $null
}

function Get-Signature([string]$Path) {
    if (-not (Test-Path $Path)) { return '' }
    $parts = @(Get-ChildItem $Path -File -Recurse -ErrorAction SilentlyContinue |
        Sort-Object FullName |
        ForEach-Object { '{0}|{1}|{2}' -f $_.FullName, $_.Length, $_.LastWriteTimeUtc.Ticks })
    return ($parts -join "`n")
}

$probe = 'data status'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

# 一个能代表"装好但只同步了两张表"的最小数据目录。用它而不是真目录，是为了让
# tables/fresh/missing 三个数有确定的期望值；槽位池仍从真安装里读，因为那是被测的既成事实。
$fake = Join-Path $env:TEMP ('rose-data-probe-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$zhTable = Join-Path $fake 'resources\zh\skin_ids.json'
$enTable = Join-Path $fake 'resources\en\skin_ids.json'
New-Item -ItemType Directory -Force -Path (Split-Path $zhTable), (Split-Path $enTable) | Out-Null
[IO.File]::WriteAllText($zhTable, '{"1000":"黑暗之女","1001":"哥特萝莉 安妮"}', (New-Object Text.UTF8Encoding($false)))
[IO.File]::WriteAllText($enTable, '{"1000":"Annie"}', (New-Object Text.UTF8Encoding($false)))
$configText = @"
[General]
installed_version = 1.6.3
disabled =0
leaguepath = D:\wegameapps\英雄联盟\Game
"@
[IO.File]::WriteAllText((Join-Path $fake 'config.ini'), $configText, [Text.Encoding]::GetEncoding(936))
$oldData = $env:ROSE_DATA
$env:ROSE_DATA = $fake

$gameFinal = 'D:\wegameapps\英雄联盟\Game\DATA\FINAL'
$gameBefore = Get-Signature $gameFinal
$tableBefore = (Get-FileHash $zhTable -Algorithm SHA256).Hash
# SC-006: is the program itself still byte-identical after we ran? Only the read paths run
# here, so any change would mean we wrote to the installation by accident.
$exeBefore = Get-ExecutableDigest

$human = Invoke-RoseData @('status')
$all = @($human.Out) + @($human.Err)
$code = $human.Code

try {
    Check 'status exits 4 when tables are missing from a half-synced folder' ($code -eq 4) ("exit=$code")

    $verdict = Get-Field $all 'verdict'
    Check 'the patch verdict is one of the four documented values' (
        $verdict -in @('same', 'client_ahead', 'data_ahead', 'unknown')) ("verdict=$verdict")

    $client = Get-Field $all 'client'
    Check 'the client version is read from the executable' (
        $client -match '^\d+\.\d+\.\d+\.\d+$') ("client=$client")

    $locale = Get-Field $all 'locale'
    $source = Get-Field $all 'locale_source'
    Check 'the locale comes from the system and says so' (
        ($locale -eq 'zh_CN') -and ($source -eq 'system-ui')) ("locale=$locale source=$source")

    $dir = Get-Field $all 'dir'
    Check 'zh_CN maps to the zh resource folder' ($dir -eq 'zh') ("dir=$dir")

    $tables = Get-Field $all 'tables'
    $fresh = Get-Field $all 'fresh'
    $missing = Get-Field $all 'missing'
    Check 'all 21 client locales are accounted for' ($tables -eq '21') ("tables=$tables")
    Check 'the two tables on disk are fresh and the other 19 are not' (
        ($fresh -eq '2') -and ($missing -eq '19')) ("fresh=$fresh missing=$missing")

    $poolCount = Get-Field $all 'count'
    $poolVerdict = Get-Field $all 'pool'
    Check 'the slot pool is read from the installed game wad' (
        ($poolCount -eq '3185') -and ($poolVerdict -ne 'unknown')) ("count=$poolCount pool=$poolVerdict")

    $disk = Get-Field $all 'disk'
    Check 'free disk space is reported' ($disk -ne $null) ("disk=$disk")

    Check 'status changes nothing in the game folder' (
        (Get-Signature $gameFinal) -eq $gameBefore) 'size and mtime of DATA\FINAL are unchanged'

    Check 'status does not rewrite the skin table it read' (
        (Get-FileHash $zhTable -Algorithm SHA256).Hash -eq $tableBefore) 'sha256 unchanged'

    Check 'status leaves the program itself untouched' (
        (Get-ExecutableDigest) -eq $exeBefore) $exeBefore

    $json = Invoke-RoseData @('status', '--json')
    $parsed = $null
    try { $parsed = ($json.Out -join "`n") | ConvertFrom-Json } catch { $parsed = $null }
    Check '--json puts one parseable document on stdout' ($parsed -ne $null) ("lines=$($json.Out.Count)")
    if ($parsed) {
        Check 'the document carries the documented schema and command' (
            ($parsed.schema -eq 'rose-data/1') -and ($parsed.command -eq 'status')) ("schema=$($parsed.schema) command=$($parsed.command)")
        Check 'the document carries the patch verdict and the table counts' (
            ($parsed.patch.verdict -ne $null) -and ($parsed.tables.Count -eq 21)) (
            "verdict=$($parsed.patch.verdict) tables=$(@($parsed.tables).Count)")
    }
}
finally {
    $env:ROSE_DATA = $oldData
    Remove-Item $fake -Recurse -Force -ErrorAction SilentlyContinue
}

Finish $probe $OutDir
