# 静态检查：仓库里不允许出现"某一台机器"的绝对路径。
#
# 用法：
#   tools/check-hardcoded-paths.ps1                       # 扫工作区（期望 0 hits, exit 0）
#   tools/check-hardcoded-paths.ps1 -Ref 504c639          # 扫某个提交（用于证明检查器有效）
#
# 退出码：0 = 干净；1 = 有命中；2 = 用法/环境错误。

[CmdletBinding()]
param(
    [string]$Root,
    [string]$Ref
)

$ErrorActionPreference = 'Stop'

# $PSScriptRoot is empty while parameters bind, so resolve it after the block.
if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }
if (-not $Root) { Write-Host "cannot resolve the repository root"; exit 2 }

$include = @('*.py', '*.cs', '*.js')
$excludeDirPattern = '(^|\\|/)(tests?|node_modules|\.git|__pycache__|dist|build|vendor)(\\|/)'
$excludePathPattern = 'ROSE-I18n'
# A drive path ("D:\..." / "D:/...") but not a URL scheme; plus the two install
# directory names that used to be hardcoded.
$pattern = '(?<![A-Za-z%])[A-Za-z]:[\\/][A-Za-z0-9_.\-]{2,}|英雄联盟|wegameapps'
# A drive path that is only a Windows default (SystemRoot fallback) is not an
# install guess, so it is allowed.
$allowPattern = 'SystemRoot'

function Scan-Text {
    param([string]$Path, [string]$Text)
    $found = @()
    $lineNo = 0
    foreach ($line in ($Text -split "`r?`n")) {
        $lineNo++
        if ($line -match $pattern -and $line -notmatch $allowPattern) {
            $found += [pscustomobject]@{ File = $Path; Line = $lineNo; Text = $line.Trim() }
        }
    }
    return $found
}

$all = New-Object System.Collections.ArrayList

if ($Ref) {
    Push-Location $Root
    try {
        $files = & git ls-tree -r --name-only $Ref
        if ($LASTEXITCODE -ne 0) { throw "git ls-tree failed for $Ref" }
        foreach ($rel in $files) {
            if ($rel -match $excludeDirPattern) { continue }
            if ($rel -match $excludePathPattern) { continue }
            $isSource = $false
            foreach ($ext in $include) { if ($rel -like $ext) { $isSource = $true; break } }
            if (-not $isSource) { continue }
            $text = (& git show "${Ref}:${rel}" 2>$null) -join "`n"
            if ([string]::IsNullOrEmpty($text)) { continue }
            foreach ($h in (Scan-Text -Path "$Ref`:$rel" -Text $text)) { [void]$all.Add($h) }
        }
    } finally { Pop-Location }
} else {
    foreach ($ext in $include) {
        foreach ($file in (Get-ChildItem -Path $Root -Recurse -Filter $ext -File -ErrorAction SilentlyContinue)) {
            $rel = $file.FullName.Substring($Root.Length).TrimStart('\', '/')
            if ($rel -match $excludeDirPattern) { continue }
            if ($rel -match $excludePathPattern) { continue }
            $text = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8
            if ($null -eq $text) { continue }
            foreach ($h in (Scan-Text -Path $rel -Text $text)) { [void]$all.Add($h) }
        }
    }
}

if ($all.Count -eq 0) {
    Write-Host "0 hits - no machine-specific path in shipped sources"
    exit 0
}

foreach ($h in $all) { Write-Host ("{0}:{1}: {2}" -f $h.File, $h.Line, $h.Text) }
Write-Host ("{0} hits" -f $all.Count) -ForegroundColor Yellow
exit 1
