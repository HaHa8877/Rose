param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

# 跟版日最容易犯的错，是只改了一个地方就以为改完了：config.ini 说 1.6.3、手册标题还写 1.6.2、
# 安装包叫 1.6.1。这个探针确认三处都会被逐一列出来，读不到的**标记跳过而不是算失败**
# （Rose.exe 是 PyInstaller 打的，没有版本资源，它永远不会匹配）。

. (Join-Path $PSScriptRoot '_common.ps1')

function Invoke-RoseUpdate {
    param([string[]]$Arguments)
    $errFile = Join-Path $env:TEMP ('rose-update-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.err')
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

$probe = 'update version'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
$env:PYTHONWARNINGS = 'ignore'

# 当前装的是什么版本，从 config.ini 读——探针不假设，也不硬编码。
$cfg = Join-Path $env:LOCALAPPDATA 'Rose\config.ini'
$installed = ''
if (Test-Path $cfg) {
    $text = Get-Content $cfg -Raw -Encoding Default
    if ($text -match 'installed_version\s*=\s*([0-9][0-9.]*)') { $installed = $Matches[1] }
}
Check 'the installed version is readable' ($installed -match '^\d+\.\d+') $installed

$good = Invoke-RoseUpdate @('version-check', '--expect', $installed)
$lines = @($good.Out) + @($good.Err)
$sites = @($lines | Where-Object { $_ -match '^version: site=' } | ForEach-Object {
    $site = if ($_ -match 'site=(.+?) value=') { $Matches[1] } else { '' }
    $state = if ($_ -match 'state=(\w+)') { $Matches[1] } else { '' }
    [pscustomobject]@{ Site = $site; State = $state; Line = $_ }
})
Check 'every version site is listed' ($sites.Count -ge 3) "$($sites.Count) site(s)"
Check 'the config file is one of them' (@($sites | Where-Object { $_.Site -eq 'config.ini' }).Count -eq 1) ($sites.Site -join ', ')
Check 'the config file matches the installed version' (@($sites | Where-Object { $_.Site -eq 'config.ini' -and $_.State -eq 'match' }).Count -eq 1) $installed

$exe = $sites | Where-Object { $_.Site -eq 'Rose.exe' } | Select-Object -First 1
Check 'the exe is listed' ($null -ne $exe) $(if ($exe) { $exe.Line } else { 'absent' })
Check 'the exe is skipped, not failed' ($exe -and $exe.State -eq 'skipped') $(if ($exe) { $exe.State } else { '' })

$anyFailed = @($sites | Where-Object { $_.State -eq 'mismatch' })
Check 'nothing is reported as a mismatch when the version is right' ($anyFailed.Count -eq 0) ($anyFailed.Line -join ' | ')
Check 'the matching run exits clean' ($good.Code -eq 0) "exit=$($good.Code)"

# 故意给一个不可能的版本：必须退 3，并且指出是哪个来源不同意。
$bad = Invoke-RoseUpdate @('version-check', '--expect', '9.9.9')
$badLines = @($bad.Out) + @($bad.Err)
$mismatch = @($badLines | Where-Object { $_ -match 'state=mismatch' })
Check 'a wrong expectation is a mismatch' ($bad.Code -eq 3) "exit=$($bad.Code)"
Check 'the disagreeing source is named' ($mismatch.Count -ge 1) ($mismatch -join ' | ')
Check 'it is the config file that disagrees' (@($mismatch | Where-Object { $_ -match 'site=config\.ini' }).Count -ge 1) ($mismatch -join ' | ')

[IO.File]::WriteAllText((Join-Path $OutDir 'update-version.log'), (($lines + $badLines) -join "`n"),
    (New-Object System.Text.UTF8Encoding($false)))
Finish $probe $OutDir
