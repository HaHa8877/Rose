param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

# 补丁日第一件事：`status` 要在不写任何文件的情况下说清"现在是哪个补丁、槽位池还行不行、
# 有没有半个补丁留在游戏里"。这个探针只看输出与退出码——它自己也不许改任何东西。

. (Join-Path $PSScriptRoot '_common.ps1')

function Invoke-RoseUpdate {
    # 原生命令的 stderr 在 PS 5.1 + ErrorActionPreference=Stop 下会被当成终止错误；
    # 所以 stderr 写文件再读回来，stdout 与退出码分开拿。
    param([string[]]$Arguments)
    $errFile = Join-Path $env:TEMP ('rose-update-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.err')
    # _common.ps1 把 ErrorActionPreference 设为 Stop，而原生命令只要往 stderr 写东西
    # 就会生出一条 NativeCommandError（哪怕已重定向）。这里临时降级，退出码照旧拿。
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
    if (Test-Path $errFile) { $err = @(Get-Content $errFile -Encoding UTF8 -ErrorAction SilentlyContinue); Remove-Item $errFile -Force -ErrorAction SilentlyContinue }
    return [pscustomobject]@{ Out = @($out | ForEach-Object { "$_" }); Err = @($err); Code = $code }
}

$probe = 'update status'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

$env:PYTHONWARNINGS = 'ignore'
$human = Invoke-RoseUpdate @('status', '--locale', 'zh_CN')
$lines = @($human.Out) + @($human.Err)
$code = $human.Code
$asJson = Invoke-RoseUpdate @('status', '--locale', 'zh_CN', '--json')
$json = @($asJson.Out)
$jsonCode = $asJson.Code

$text = ($lines -join "`n")
$report = $null
try { $report = ($json -join "`n") | ConvertFrom-Json } catch { }

$patchLine = ($lines | Where-Object { $_ -match '^update: patch=' } | Select-Object -First 1)
$patchValue = if ($patchLine -match 'patch=(\S+)') { $Matches[1] } else { '' }
Check 'status prints a patch line' ($null -ne $patchLine) $patchLine
Check 'the patch is two dotted numbers' ($patchValue -match '^\d+\.\d+$') $patchValue

$poolLine = ($lines | Where-Object { $_ -match '^update: slot_pool=' } | Select-Object -First 1)
$countValue = if ($poolLine -match 'count=(\d+)') { [int]$Matches[1] } else { -1 }
$verdict = if ($poolLine -match 'slot_pool=(\w+)') { $Matches[1] } else { '' }
Check 'the slot pool is counted' ($countValue -gt 0) "count=$countValue"
Check 'the slot pool has a verdict' ($verdict -in 'fine', 'thin', 'rebuild') $verdict

$dirtyLine = ($lines | Where-Object { $_ -match '^update: dirty=' } | Select-Object -First 1)
$dirtyValue = if ($dirtyLine -match 'dirty=(\w+)') { $Matches[1] } else { '' }
Check 'the applied patch is classified' ($dirtyValue -in 'clean', 'applied', 'orphaned') $dirtyValue

$manualLine = ($lines | Where-Object { $_ -match '^update: manual=' } | Select-Object -First 1)
Check 'what is left for a person is named' ($null -ne $manualLine) $manualLine

Check 'the JSON report parses' ($null -ne $report) $(if ($report) { 'ok' } else { 'no JSON' })
if ($report) {
    Check 'the report carries the same patch' ($report.patch -eq $patchValue) "$($report.patch)"
    Check 'the report carries the slot pool' ($report.slot_pool.count -eq $countValue) "$($report.slot_pool.count)"
    Check 'the report carries the disk reading' ($report.disk.free_gb -gt 0) "$($report.disk.free_gb) GB"
    Check 'the report says whether the game is running' ($null -ne $report.game) "$($report.game.running)"
    Check 'manual items are a list' ($report.manual_todo -is [array]) "$($report.manual_todo.Count) item(s)"
}

# 只有在机器本身是干净的时候，退出码才必须是 0；否则接受 3（数据过期）与 5（需要先还原）。
$expected = 0
if ($dirtyValue -eq 'orphaned') { $expected = 5 } elseif ($verdict -eq 'rebuild') { $expected = 3 }
Check 'the exit code matches the state' ($code -eq $expected) "exit=$code expected=$expected"
Check 'the JSON run agrees on the exit code' ($jsonCode -eq $code) "json=$jsonCode lines=$code"

Finish $probe $OutDir
