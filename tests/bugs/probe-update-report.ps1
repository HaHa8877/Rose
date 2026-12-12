param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

# 一页报告只有在"出事了"的时候才有用。所以这个探针故意让一次构建失败，
# 再确认报告里写清了：为什么失败、保留了哪个旧值、重试哪条命令（SC-004）。
# 同时确认 JSON 与 Markdown 是同一份数据渲染出来的（D6），不是各写一遍。

. (Join-Path $PSScriptRoot '_common.ps1')

function Invoke-RoseUpdate {
    param([string[]]$Arguments)
    $errFile = Join-Path $env:TEMP ('rose-report-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.err')
    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    Push-Location $Root
    try {
        $out = & $Python -X utf8 -m tools.rose_update @Arguments 2>$errFile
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

function Get-NewestReport {
    param([string]$DataDir, [string]$Extension)
    $logs = Join-Path $DataDir 'logs'
    if (-not (Test-Path $logs)) { return $null }
    $files = @(Get-ChildItem $logs -Filter "update-*.$Extension" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime)
    if ($files.Count -eq 0) { return $null }
    return $files[-1].FullName
}

$probe = 'update report'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
$env:PYTHONWARNINGS = 'ignore'

$dataDir = Join-Path $env:TEMP ('rose-report-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $dataDir -Force | Out-Null
$collected = @()

try {
    # 一次成功的只读运行：报告必须落盘，且两节齐全。
    $ok = Invoke-RoseUpdate @('status', '--data', $dataDir, '--save')
    $collected += @($ok.Out) + @($ok.Err)
    Check 'a clean run still writes a report' ($ok.Code -eq 0) "exit=$($ok.Code)"

    $jsonPath = Get-NewestReport -DataDir $dataDir -Extension 'json'
    $mdPath = Get-NewestReport -DataDir $dataDir -Extension 'markdown'
    if ($null -eq $mdPath) { $mdPath = Get-NewestReport -DataDir $dataDir -Extension 'md' }
    Check 'the JSON report is on disk' ($null -ne $jsonPath) $(if ($jsonPath) { Split-Path $jsonPath -Leaf } else { 'absent' })
    Check 'the Markdown report is on disk' ($null -ne $mdPath) $(if ($mdPath) { Split-Path $mdPath -Leaf } else { 'absent' })

    $json = $null
    if ($jsonPath) { $json = Get-Content $jsonPath -Raw -Encoding UTF8 | ConvertFrom-Json }
    $md = ''
    if ($mdPath) { $md = Get-Content $mdPath -Raw -Encoding UTF8 }

    Check 'the report names the command it came from' ($json -and $json.command -eq 'status') $(if ($json) { $json.command } else { '' })
    Check 'the report carries a schema version' ($json -and $json.schema) $(if ($json) { "$($json.schema)" } else { '' })
    Check 'the Markdown is a readable page' ($md -match '# Rose 更新报告') 'heading'
    Check 'it has the table header' ($md -match '\| 项目 \| 状态 \| 之前 \| 之后 \| 耗时 \| 说明 \|') 'table'
    Check 'it has the decisions section' ($md -match '## 需要你决定的') 'section'
    $okItems = if ($json) { @($json.items).Count } else { 0 }
    Check 'the clean run records what it looked at' ($okItems -gt 0) "$okItems item(s)"

    # 一次故意失败的构建：不存在的包必须变成"被卡住的"，并写清三要素。
    $missing = Join-Path $dataDir 'does-not-exist.fantome'
    $bad = Invoke-RoseUpdate @('check', '--package', $missing, '--data', $dataDir, '--save')
    $collected += @($bad.Out) + @($bad.Err)
    Check 'a build that cannot run fails loudly' ($bad.Code -ne 0) "exit=$($bad.Code)"

    $badJsonPath = Get-NewestReport -DataDir $dataDir -Extension 'json'
    $badMdPath = Get-NewestReport -DataDir $dataDir -Extension 'md'
    Check 'the failing run still writes a report' ($null -ne $badJsonPath -and $null -ne $badMdPath) $(if ($badMdPath) { Split-Path $badMdPath -Leaf } else { 'absent' })

    $badJson = $null
    if ($badJsonPath) { $badJson = Get-Content $badJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json }
    $badMd = ''
    if ($badMdPath) { $badMd = Get-Content $badMdPath -Raw -Encoding UTF8 }

    # 主动拒绝（refused）与崩掉（failed）都算"这一项没做成"，报告都得写清三要素。
    $failed = @()
    if ($badJson) { $failed = @($badJson.items | Where-Object { $_.status -eq 'failed' -or $_.status -eq 'refused' }) }
    Check 'the refusal is recorded, not hidden' ($failed.Count -ge 1) "$($failed.Count) stopped item(s)"
    $blockedRows = @()
    if ($badJson) { $blockedRows = @($badJson.blocked) }
    Check 'the failure is carried into the blocked list' ($blockedRows.Count -ge 1) "$($blockedRows.Count) blocked"

    $three = @($failed | Where-Object { $_.detail -and $_.retry })
    Check 'every stopped item explains itself and offers a retry' ($three.Count -eq $failed.Count -and $failed.Count -ge 1) "$($three.Count) of $($failed.Count)"

    Check 'the blocked section appears in the page' ($badMd -match '## 被卡住的') 'section'
    Check 'the page says what was kept' ($badMd -match '保留了') 'kept'
    Check 'the page spells the retry out' ($badMd -match '重试 `') 'retry'
    $reason = if ($failed.Count -ge 1) { $failed[0].detail } else { 'no detail' }
    Check 'the page repeats the reason verbatim' ($reason.Length -gt 0 -and $badMd.Contains($reason)) $reason

    # 同源：两边描述的是同一批项。
    $jsonCount = if ($badJson) { @($badJson.items).Count } else { 0 }
    $tableRows = @(($badMd -split "`n") | Where-Object { $_ -match '^\| ' -and $_ -notmatch '^\| 项目 ' -and $_ -notmatch '^\|---' })
    Check 'the page and the JSON describe the same items' ($tableRows.Count -eq $jsonCount) "$($tableRows.Count) row(s) vs $jsonCount item(s)"

    [IO.File]::WriteAllText((Join-Path $OutDir 'update-report-md.txt'), $badMd, (New-Object System.Text.UTF8Encoding($false)))
} finally {
    Remove-Item $dataDir -Recurse -Force -ErrorAction SilentlyContinue
}

[IO.File]::WriteAllText((Join-Path $OutDir 'update-report.log'), ($collected -join "`n"),
    (New-Object System.Text.UTF8Encoding($false)))
Finish $probe $OutDir
