param(
    [string]$Root = 'D:\cslol\_repo\Rose',
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$OutDir = (Join-Path $PSScriptRoot 'out')
)

# 跟版日最贵的错，是把上游的改动**整片**抄进来。这个探针确认三件事：
#   1. 只在白名单里挑文件（`injection/wadalign/` 与 `scripts/build_host_slots.py`）；
#   2. 上游删掉、而我们还在用的模块会被点名（`missing`）；
#   3. 默认只预演——预演前后工作树必须一模一样；真写要 `--apply`，并在临时仓库里验证过。

. (Join-Path $PSScriptRoot '_common.ps1')

function Invoke-RoseUpdate {
    param([string[]]$Arguments)
    $errFile = Join-Path $env:TEMP ('rose-vendor-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.err')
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

function Get-WorktreeState {
    Push-Location $Root
    try {
        $lines = @(& git status --porcelain 2>&1 | ForEach-Object { "$_" })
    } finally {
        Pop-Location
    }
    return ($lines -join "`n")
}

$probe = 'update vendordiff'
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
$env:PYTHONWARNINGS = 'ignore'

$whitelist = @('injection/wadalign/', 'scripts/build_host_slots.py')
$before = Get-WorktreeState

$diff = Invoke-RoseUpdate @('vendor-diff')
$lines = @($diff.Out) + @($diff.Err)
$head = @($lines | Where-Object { $_ -match '^\s*vendor: \d+ commits, \d+ files' } | Select-Object -First 1)
Check 'the upstream ref is readable' ($head.Count -eq 1) ($head -join ' | ')

$commits = 0
$fileCount = 0
if ($head.Count -eq 1 -and $head[0] -match '(\d+) commits, (\d+) files, vendored=(\d+) paths') {
    $commits = [int]$Matches[1]
    $fileCount = [int]$Matches[2]
    $vendoredCount = [int]$Matches[3]
}
Check 'it counts commits and files' ($commits -gt 0 -and $fileCount -gt 0) "$commits commits / $fileCount files"

$vendored = @($lines | Where-Object { $_ -match '^\s*vendor: (would write |wrote )?injection/wadalign/' -or
                                       $_ -match '^\s*vendor: (would write |wrote )?scripts/build_host_slots\.py' })
# 明细行只在 --vendor 时才打；这里先拿 summary 行里的数字，再逐条核对白名单要看下一段。
$summary = @($lines | Where-Object { $_ -match 'updated=\d+' } | Select-Object -First 1)
$updated = -1
$outside = -1
$missingCount = -1
if ($summary.Count -eq 1 -and $summary[0] -match 'updated=(\d+) outside_whitelist=(\d+) missing=(\d+)') {
    $updated = [int]$Matches[1]
    $outside = [int]$Matches[2]
    $missingCount = [int]$Matches[3]
}
Check 'the summary separates vendored from the rest' ($updated -ge 0 -and $outside -ge 0) ($summary -join '')
Check 'vendored is a subset of everything that changed' ($updated -le $fileCount) "$updated of $fileCount"

$missing = @($lines | Where-Object { $_ -match '^\s*vendor: missing ([A-Za-z_][\w.]*)' } | ForEach-Object {
    if ($_ -match 'missing ([A-Za-z_][\w.]*)') { $Matches[1] }
})
Check 'the missing count matches the lines' ($missing.Count -eq $missingCount) "$($missing.Count) line(s), summary said $missingCount"

$removed = @($lines | Where-Object { $_ -match '^\s*vendor: removed (.+)$' } | ForEach-Object {
    if ($_ -match 'removed (.+)$') { $Matches[1].Trim() }
})
$unexplained = @()
foreach ($name in $missing) {
    $stem = $name.Replace('.', '/')
    $hit = @($removed | Where-Object { $_ -eq "$stem.py" -or $_ -eq "$stem/__init__.py" })
    if ($hit.Count -eq 0) { $unexplained += $name }
}
Check 'every missing module was actually deleted upstream' ($unexplained.Count -eq 0) ($unexplained -join ', ')

# 上游把 `utils/system/windows_account.py` 删了，我们刚在这个文件里补过一个常量——
# 这是"必须被点名"的那一类，硬断言它出现在 missing 里。
$mustWarn = 'utils.system.windows_account'
Check 'a module we still use is named when upstream drops it' (@($missing | Where-Object { $_ -eq $mustWarn }).Count -eq 1) ($missing -join ', ')

# 预演：打回退标记 + 只列出将要写的文件，一个字节都不写。
$dry = Invoke-RoseUpdate @('vendor-diff', '--vendor', '--from-version', 'probe', '--to-version', 'probe')
$dryLines = @($dry.Out) + @($dry.Err)
$tagLine = @($dryLines | Where-Object { $_ -match 'rollback_tag=' } | Select-Object -First 1)
Check 'a rollback point is named' ($tagLine.Count -eq 1) ($tagLine -join '')
$undoLine = @($dryLines | Where-Object { $_ -match '^\s*vendor: undo: ' } | Select-Object -First 1)
Check 'the way back is spelled out' ($undoLine.Count -eq 1) ($undoLine -join '')

$planned = @($dryLines | Where-Object { $_ -match '^\s*vendor: would write (\S+)$' } | ForEach-Object {
    if ($_ -match 'would write (\S+)$') { $Matches[1] }
})
Check 'the dry run lists what it would write' ($planned.Count -gt 0) "$($planned.Count) file(s)"
$strays = @($planned | Where-Object { $p = $_; -not (@($whitelist | Where-Object { $p.StartsWith($_) }).Count -ge 1) })
Check 'nothing outside the whitelist is proposed' ($strays.Count -eq 0) ($strays -join ', ')

$after = Get-WorktreeState
$delta = @()
if ($after -ne $before) {
    $delta = @(Compare-Object ($before -split "`n") ($after -split "`n") | ForEach-Object {
        "$($_.SideIndicator) $($_.InputObject)"
    })
}
Check 'the dry run leaves the worktree exactly as it was' ($after -eq $before) $(if ($after -eq $before) { 'unchanged' } else { $delta -join ' | ' })

# 真写路径：在一个临时仓库里自证（把当前文件标成 OLD，ref 上是 NEW，写完必须读到 NEW）。
$tmpRepo = Join-Path $env:TEMP ('rose-vendor-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $tmpRepo -Force | Out-Null
$applied = ''
try {
    Push-Location $tmpRepo
    try {
        & git init -q . 2>&1 | Out-Null
        $dir = Join-Path $tmpRepo 'injection\wadalign'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $target = Join-Path $dir 'build.py'
        [IO.File]::WriteAllText($target, "OLD`n")
        & git add -A 2>&1 | Out-Null
        & git -c user.name=probe -c user.email=probe@local commit -q -m old 2>&1 | Out-Null
        [IO.File]::WriteAllText($target, "NEW`n")
        & git add -A 2>&1 | Out-Null
        & git -c user.name=probe -c user.email=probe@local commit -q -m new 2>&1 | Out-Null
        & git update-ref refs/remotes/uptmp/main HEAD 2>&1 | Out-Null
        & git reset -q --hard HEAD~1 2>&1 | Out-Null
    } finally {
        Pop-Location
    }

    $pyFile = Join-Path $env:TEMP ('rose-vendor-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.py')
    $pyBody = @"
import sys, types
from pathlib import Path
sys.path.insert(0, r'$Root')
from tools.rose_update import vendor
ctx = types.SimpleNamespace(repo_root=Path(r'$tmpRepo'))
written, skipped = vendor.apply(ctx, 'uptmp/main', ['injection/wadalign/build.py'], dry_run=False)
print('written=%s skipped=%s' % (written, skipped))
"@
    [IO.File]::WriteAllText($pyFile, $pyBody, (New-Object System.Text.UTF8Encoding($false)))
    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $report = @(& $Python -X utf8 $pyFile 2>&1 | ForEach-Object { "$_" })
        $pyCode = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previousEap
        Remove-Item $pyFile -Force -ErrorAction SilentlyContinue
    }
    $applied = [IO.File]::ReadAllText((Join-Path $tmpRepo 'injection\wadalign\build.py'))
    Check 'the write path runs without error' ($pyCode -eq 0) "exit=$pyCode $($report -join ' | ')"
    Check 'it reports the file it wrote' (@($report | Where-Object { $_ -match 'written=\[''injection/wadalign/build\.py''\]' }).Count -ge 1) ($report -join ' | ')
    Check 'the file on disk is the ref version' ($applied.Trim() -eq 'NEW') "content=$($applied.Trim())"
} finally {
    Remove-Item $tmpRepo -Recurse -Force -ErrorAction SilentlyContinue
}

# 有未提交改动时必须拒绝覆盖，而不是悄悄盖掉。
$dirtyPy = Join-Path $env:TEMP ('rose-vendor-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.py')
$dirtyRepo = Join-Path $env:TEMP ('rose-vendor-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $dirtyRepo -Force | Out-Null
$refusal = ''
try {
    Push-Location $dirtyRepo
    try {
        & git init -q . 2>&1 | Out-Null
        $d2 = Join-Path $dirtyRepo 'injection\wadalign'
        New-Item -ItemType Directory -Path $d2 -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $d2 'build.py'), "REF`n")
        & git add -A 2>&1 | Out-Null
        & git -c user.name=probe -c user.email=probe@local commit -q -m ref 2>&1 | Out-Null
        & git update-ref refs/remotes/uptmp/main HEAD 2>&1 | Out-Null
        [IO.File]::WriteAllText((Join-Path $d2 'build.py'), "MINE`n")
    } finally {
        Pop-Location
    }
    $pyBody2 = @"
import sys, types
from pathlib import Path
sys.path.insert(0, r'$Root')
from tools.rose_update import vendor
ctx = types.SimpleNamespace(repo_root=Path(r'$dirtyRepo'))
try:
    vendor.apply(ctx, 'uptmp/main', ['injection/wadalign/build.py'], dry_run=False)
    print('no exception')
except Exception as exc:
    print('refused: %s' % exc)
"@
    [IO.File]::WriteAllText($dirtyPy, $pyBody2, (New-Object System.Text.UTF8Encoding($false)))
    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $refusal = @(& $Python -X utf8 $dirtyPy 2>&1 | ForEach-Object { "$_" }) -join ' | '
    } finally {
        $ErrorActionPreference = $previousEap
    }
    Check 'uncommitted work is refused, not overwritten' ($refusal -match 'refused') $refusal
    $kept = [IO.File]::ReadAllText((Join-Path $dirtyRepo 'injection\wadalign\build.py')).Trim()
    Check 'the uncommitted content survives the refusal' ($kept -eq 'MINE') "content=$kept"
} finally {
    Remove-Item $dirtyPy -Force -ErrorAction SilentlyContinue
    Remove-Item $dirtyRepo -Recurse -Force -ErrorAction SilentlyContinue
}

[IO.File]::WriteAllText((Join-Path $OutDir 'update-vendordiff.log'), (($lines + $dryLines) -join "`n"),
    (New-Object System.Text.UTF8Encoding($false)))
Finish $probe $OutDir
