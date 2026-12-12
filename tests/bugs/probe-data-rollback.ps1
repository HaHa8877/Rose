param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

# 回滚是"改坏了的唯一退路"。这个探针造一份备份，然后把目标改坏、删掉、让备份自己
# 坏掉，看它四种情况下各自给出什么。全部在 %TEMP% 里，不碰真实的 Rose 数据。

. (Join-Path $PSScriptRoot '_common.ps1')

$utf8 = New-Object Text.UTF8Encoding($false)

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

$probe = 'data rollback'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

$fake = Join-Path $env:TEMP ('rose-data-rb-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$tableDir = Join-Path $fake 'resources\zh'
$table = Join-Path $tableDir 'skin_ids.json'
New-Item -ItemType Directory -Force -Path $tableDir | Out-Null
[IO.File]::WriteAllText((Join-Path $fake 'config.ini'),
    "[General]`ninstalled_version = 1.6.3`nleaguepath = D:\wegameapps\英雄联盟\Game`n",
    [Text.Encoding]::GetEncoding(936))

$goodText = '{"1000":"黑暗之女","1001":"哥特萝莉 安妮"}'
$goodHash = $null

function Reset-Batch {
    param([string]$Content, [switch]$CorruptManifest)
    Remove-Item (Join-Path $fake 'data-backup') -Recurse -Force -ErrorAction SilentlyContinue
    $batchDir = Join-Path $fake 'data-backup\20260101-000001\files'
    New-Item -ItemType Directory -Force -Path $batchDir | Out-Null
    $backupFile = Join-Path $batchDir 'skin_ids.json'
    [IO.File]::WriteAllText($backupFile, $Content, $utf8)
    $sha = (Get-FileHash $backupFile -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($CorruptManifest) { $sha = 'deadbeef' * 8 }
    $payload = [ordered]@{
        batch      = '20260101-000001'
        created_at = '2026-01-01T00:00:01'
        files      = @(@{
            rel    = 'files/skin_ids.json'
            target = $table
            sha256 = $sha
            bytes  = (Get-Item $backupFile).Length
        })
    }
    [IO.File]::WriteAllText((Join-Path $fake 'data-backup\20260101-000001\manifest.json'),
        ($payload | ConvertTo-Json -Depth 5), $utf8)
    return $sha
}

$oldData = $env:ROSE_DATA
$env:ROSE_DATA = $fake

try {
    # A. 目标被改坏 -> 还原成备份里的字节。
    $goodHash = (Reset-Batch -Content $goodText)
    $expected = (Get-FileHash (Join-Path $fake 'data-backup\20260101-000001\files\skin_ids.json') -Algorithm SHA256).Hash
    [IO.File]::WriteAllText($table, '{"broken":true}', $utf8)
    $a = Invoke-RoseData @('rollback', '--allow-running')
    $aLines = @($a.Out) + @($a.Err)
    Check 'a rollback of a damaged file exits 0' ($a.Code -eq 0) ("exit=$($a.Code)")
    Check 'a rollback says how many files matched' (
        ($aLines -join "`n") -match 'restored 1 file\(s\), 1 match, 0 differ') (($aLines | Where-Object { $_ -match 'restored' }) -join ' / ')
    Check 'the restored bytes are exactly the backed-up bytes' (
        (Get-FileHash $table -Algorithm SHA256).Hash -eq $expected) ("sha256=$((Get-FileHash $table -Algorithm SHA256).Hash.Substring(0, 12))")

    # B. 目标被删掉 -> 从备份重建。
    Remove-Item $table -Force
    $b = Invoke-RoseData @('rollback', '--allow-running')
    Check 'a rollback rebuilds a file that is gone' (
        ($b.Code -eq 0) -and (Test-Path $table)) ("exit=$($b.Code) exists=$(Test-Path $table)")
    Check 'the rebuilt file carries the backed-up bytes' (
        (Get-FileHash $table -Algorithm SHA256).Hash -eq $expected) 'sha256 matches'

    # C. 备份自己的哈希对不上 -> 必须报出来，并且非零退出。
    [void](Reset-Batch -Content $goodText -CorruptManifest)
    $badBatch = Join-Path $fake 'data-backup\20260101-000001\files\skin_ids.json'
    [IO.File]::WriteAllText($badBatch, '{"tampered":true}', $utf8)
    $c = Invoke-RoseData @('rollback', '--allow-running')
    $cLines = @($c.Out) + @($c.Err)
    Check 'a backup that no longer matches its own hash is reported' (
        ($cLines -join "`n") -match 'differs \(expected') (($cLines | Where-Object { $_ -match 'differs' }) -join ' / ')
    Check 'a mismatched backup exits 10, not 0' ($c.Code -eq 10) ("exit=$($c.Code)")

    # D. 指定一个不存在的批次 -> 明确拒绝，并指向 status。
    $d = Invoke-RoseData @('rollback', '--batch', '20990101-000000', '--allow-running')
    $dLines = @($d.Out) + @($d.Err)
    Check 'a named batch that does not exist is refused with exit 3' ($d.Code -eq 3) ("exit=$($d.Code)")
    Check 'the refusal names what to do about it' (
        ($dLines -join "`n") -match 'rollback after the first write') 'reason present'
    $dj = Invoke-RoseData @('rollback', '--batch', '20990101-000000', '--json', '--allow-running')
    $djDoc = $null
    try { $djDoc = ($dj.Out -join "`n") | ConvertFrom-Json } catch { $djDoc = $null }
    Check 'the report points at status instead of guessing' (
        ($djDoc -ne $null) -and ($djDoc.items[0].retry -match 'status')) (
        "retry=$($djDoc.items[0].retry)")

    # E. 一次都没备份过 -> 也是拒绝，而不是把报告写成成功。
    Remove-Item (Join-Path $fake 'data-backup') -Recurse -Force -ErrorAction SilentlyContinue
    $e = Invoke-RoseData @('rollback', '--allow-running')
    Check 'a rollback with no backup at all is refused' ($e.Code -eq 3) ("exit=$($e.Code)")
}
finally {
    $env:ROSE_DATA = $oldData
    Remove-Item $fake -Recurse -Force -ErrorAction SilentlyContinue
}

Finish $probe $OutDir
