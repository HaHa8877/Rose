param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

# 槽位池是"借谁的槽把皮肤塞进游戏"的名单。它会随补丁过期，但重建成 234 MB 哈希 +
# 全量扫描，不能每轮全套都跑。这个探针守的是两头：只读时一个字都不许改；想重建
# 而没明确点头时，必须拒绝并把人话命令交回去。
#
# 重建真路径（下载九分片 + 生成 + 自检 + 落盘）由 quickstart 场景 C 人工验证，
# validation.md 里记了为什么它不在自动套件里。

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

$probe = 'data slots'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

$fake = Join-Path $env:TEMP ('rose-data-slots-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$roseHome = Join-Path $fake 'home'
$poolDir = Join-Path $roseHome '_internal\injection\wadalign'
New-Item -ItemType Directory -Force -Path $poolDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $fake 'resources\zh') | Out-Null

# 用本机真实的池当 fixture：3,185 条、在 16.24 上 valid=1.000，前面的 status 探针已经证过。
$realPool = 'D:\cslol\Rose\_internal\injection\wadalign\host_slots.json'
$pool = Join-Path $poolDir 'host_slots.json'
if (Test-Path $realPool) {
    Copy-Item $realPool $pool -Force
} else {
    [IO.File]::WriteAllText($pool, '{"slots":["assets/ux/tft/outofgame/raritygems/tft_standardgem_shortmobile_bot.tex"],"generated":"2026-12-09"}', (New-Object Text.UTF8Encoding($false)))
}
[IO.File]::WriteAllText((Join-Path $fake 'resources\zh\skin_ids.json'), '{"1000":"黑暗之女"}', (New-Object Text.UTF8Encoding($false)))
[IO.File]::WriteAllText((Join-Path $fake 'config.ini'),
    "[General]`ninstalled_version = 1.6.3`nleaguepath = D:\wegameapps\英雄联盟\Game`n",
    [Text.Encoding]::GetEncoding(936))

$poolHash = (Get-FileHash $pool -Algorithm SHA256).Hash
$global = 'D:\wegameapps\英雄联盟\Game\DATA\FINAL\Global.wad.client'
$globalBefore = $null
if (Test-Path $global) {
    $g = Get-Item $global
    $globalBefore = '{0}|{1}' -f $g.Length, $g.LastWriteTimeUtc.Ticks
}

$oldData = $env:ROSE_DATA
$oldHome = $env:ROSE_HOME
$env:ROSE_DATA = $fake
$env:ROSE_HOME = $roseHome

try {
    $read = Invoke-RoseData @('slots')
    $readLines = @($read.Out) + @($read.Err)
    Check 'a read-only run exits 0 when the pool is fine' ($read.Code -eq 0) ("exit=$($read.Code)")
    Check 'a read-only run reports the pool it found' (
        ($readLines -join "`n") -match 'pool=fine count=\d+') (($readLines | Where-Object { $_ -match 'pool=' }) -join ' / ')
    Check 'a read-only run does not touch the pool file' (
        (Get-FileHash $pool -Algorithm SHA256).Hash -eq $poolHash) 'sha256 unchanged'
    $globalNow = $null
    $globalDetail = 'Global.wad.client not present'
    if ($globalBefore -ne $null) {
        $g2 = Get-Item $global
        $globalNow = '{0}|{1}' -f $g2.Length, $g2.LastWriteTimeUtc.Ticks
        $globalDetail = $globalNow
    }
    Check 'a read-only run does not touch the game wad' (
        ($globalBefore -eq $null) -or ($globalNow -eq $globalBefore)) $globalDetail

    $bare = Invoke-RoseData @('slots', '--rebuild')
    $bareLines = @($bare.Out) + @($bare.Err)
    Check 'a rebuild without --allow-install-dir is refused' ($bare.Code -eq 5) ("exit=$($bare.Code)")
    Check 'the refusal names what it would write into' (
        ($bareLines -join "`n") -match 'writes inside the Rose installation') 'reason present'
    Check 'the refusal hands back a runnable command' (
        ($bareLines -join "`n") -match 'slots --rebuild --allow-install-dir') 'retry present'
    Check 'a refused rebuild leaves the pool alone' (
        (Get-FileHash $pool -Algorithm SHA256).Hash -eq $poolHash) 'sha256 unchanged'

    $json = Invoke-RoseData @('slots', '--rebuild', '--json')
    $doc = $null
    try { $doc = ($json.Out -join "`n") | ConvertFrom-Json } catch { $doc = $null }
    Check 'the JSON report is a single parseable document' ($doc -ne $null) ("lines=$($json.Out.Count)")
    Check 'the JSON report carries the refusal as an item' (
        ($doc -ne $null) -and (@($doc.items | Where-Object { $_.name -eq 'slot pool' }).Count -eq 1)) (
        "items=$(@($doc.items).Count)")
    Check 'the refused item explains itself and how to retry' (
        ($doc -ne $null) -and ($doc.items[0].detail -ne $null) -and ($doc.items[0].retry -ne $null)) (
        "detail=$($doc.items[0].detail)")
}
finally {
    $env:ROSE_DATA = $oldData
    $env:ROSE_HOME = $oldHome
    Remove-Item $fake -Recurse -Force -ErrorAction SilentlyContinue
}

Finish $probe $OutDir
