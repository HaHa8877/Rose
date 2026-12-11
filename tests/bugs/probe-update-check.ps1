param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$Game = 'D:\wegameapps\英雄联盟\Game',
    [string]$Skins = (Join-Path $env:LOCALAPPDATA 'Rose\skins'),
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

# 补丁日第二件事：`check` 必须能用**真实的皮肤包**在内存里构建出补丁，并且证明自己没写盘。
# 判据不是"命令说了 false"，而是构建前后游戏 wad 的 size 与 mtime 一个都没变。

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

$probe = 'update check'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

function Get-WadStamps([string]$Dir) {
    $map = @{}
    if (-not (Test-Path $Dir)) { return $map }
    Get-ChildItem $Dir -Filter '*.wad.client' -File -ErrorAction SilentlyContinue | ForEach-Object {
        $map[$_.Name] = "$($_.Length):$($_.LastWriteTimeUtc.Ticks)"
    }
    return $map
}

$final = Join-Path $Game 'DATA\FINAL'
$package = Get-ChildItem $Skins -Recurse -Filter '*.fantome' -File -ErrorAction SilentlyContinue |
    Sort-Object Length -Descending | Select-Object -First 1

if ($null -eq $package) {
    Skip-Probe $probe $OutDir 'no downloaded package to check against'
    Finish $probe $OutDir
    return
}

$before = Get-WadStamps $final
Check 'the game folder has wads to protect' ($before.Count -gt 0) "$($before.Count) wad(s)"

$env:PYTHONWARNINGS = 'ignore'
$run = Invoke-RoseUpdate @('check', '--package', $package.FullName, '--locale', 'zh_CN')
$raw = @($run.Out) + @($run.Err)
$code = $run.Code
$text = ($raw -join "`n")
$after = Get-WadStamps $final

$planLine = ($raw | Where-Object { $_ -match '^check: wads=' } | Select-Object -First 1)
$wads = if ($planLine -match 'wads=(\d+)') { [int]$Matches[1] } else { 0 }
$slots = if ($planLine -match 'slots=(\d+)') { [int]$Matches[1] } else { 0 }
$bytes = if ($planLine -match 'patch_bytes=(\d+)') { [long]$Matches[1] } else { 0 }
$ms = if ($planLine -match 'build_ms=(\d+)') { [int]$Matches[1] } else { 0 }
Check 'a patch was planned' ($null -ne $planLine) $planLine
Check 'it touches at least one wad' ($wads -ge 1) "wads=$wads"
Check 'it fills at least one slot' ($slots -ge 1) "slots=$slots"
Check 'the patch has a plausible size' ($bytes -gt 1000) "$bytes B"
Check 'the build finished in a sane time' ($ms -gt 0 -and $ms -lt 60000) "$ms ms"

$selfLine = ($raw | Where-Object { $_ -match '^check: wrote_game=' } | Select-Object -First 1)
Check 'the self check states what it wrote' ($null -ne $selfLine) $selfLine
Check 'it says it wrote nothing' ($selfLine -match 'wrote_game=false') $selfLine
Check 'it says the game is unchanged' ($selfLine -match 'game_unchanged=true') $selfLine

$same = $true
$changed = @()
foreach ($name in $before.Keys) {
    if (-not $after.ContainsKey($name) -or $after[$name] -ne $before[$name]) { $same = $false; $changed += $name }
}
if ($after.Count -ne $before.Count) { $same = $false }
Check 'not one game wad changed on disk' $same ("changed: " + ($changed -join ', '))
Check 'the command exited clean' ($code -eq 0) "exit=$code"

# 失败路径：游戏在跑时必须拒绝。这条只有在游戏没跑的时候才有意义，
# 否则我们只能断言"它拒绝了"，而那本来就是预期。
$gameUp = Get-Process 'League of Legends' -ErrorAction SilentlyContinue
if ($gameUp) {
    $run2 = Invoke-RoseUpdate @('check', '--package', $package.FullName)
    $code2 = $run2.Code
    Check 'the game is running, so the check refuses' ($code2 -eq 8) "exit=$code2"
} else {
    Check 'the game is not running (refusal path untested)' $true 'no League of Legends.exe'
}

[IO.File]::WriteAllText((Join-Path $OutDir 'update-check.log'), $text, (New-Object System.Text.UTF8Encoding($false)))
Finish $probe $OutDir
