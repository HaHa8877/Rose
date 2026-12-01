# Rose 换肤版 —— 打成 setup.exe（Burn 引导程序 + 内嵌 MSI）
#
# 用法：
#   powershell -NoProfile -ExecutionPolicy Bypass -File build-setup.ps1 `
#       -RoseRoot "D:\cslol\Rose" -WixBin "D:\cslol\_wix\bin" [-Version 1.5.10.0] [-OutFile ...]
#
# 干的事：
#   1. 把发行目录复制成暂存目录，按白名单排除所有测试/开发残留（见 $SkipDirs / $SkipFiles）
#   2. 校验暂存目录里确实没有测试文件
#   3. 用 WiX 打 MSI（heat + candle + light）
#   4. 用 WiX Burn 把 MSI 包成单文件 setup.exe
param(
    [Parameter(Mandatory = $true)][string]$RoseRoot,
    [Parameter(Mandatory = $true)][string]$WixBin,
    [string]$Version = '1.5.10.0',
    [string]$OutFile
)

$ErrorActionPreference = 'Stop'
$Here    = Split-Path -Parent $MyInvocation.MyCommand.Path
$Bridge  = Split-Path -Parent $Here
$MsiDir  = Join-Path $Bridge 'msi'
$Work    = Join-Path $env:TEMP ('rose-setup-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$Stage   = Join-Path $Work 'stage\Rose'
$MsiOut  = Join-Path $Work 'RoseCore.msi'

if (-not $OutFile) { $OutFile = Join-Path (Get-Location) ("Rose换肤版-{0}-setup.exe" -f $Version) }

foreach ($t in @('heat.exe', 'candle.exe', 'light.exe')) {
    if (-not (Test-Path (Join-Path $WixBin $t))) { throw "缺少 $t：$WixBin" }
}

# 图标：PyInstaller 产物把它放在 _internal\assets 下，旧包放在根目录
$IconFile = @(
    (Join-Path $RoseRoot 'icon.ico'),
    (Join-Path $RoseRoot '_internal\assets\icon.ico')
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $IconFile) { throw "找不到 icon.ico（在 $RoseRoot 下）" }

# ---------------------------------------------------------------- 生产/测试分离
# 目录：这些目录从不属于发行内容
$SkipDirs = @(
    '__pycache__', '.git', '.github', '.idea', '.vscode', '.mypy_cache', '.pytest_cache',
    'test', 'tests', 'node_modules',
    'config', 'datastore',          # Pengu Loader 的用户数据（本机状态）
    'logs', 'overlay', 'ltf_staging' # 运行期产物
)
# 文件：测试脚本、源码、备份、日志、调试符号、旧卸载器
$SkipFiles = @(
    '*.bak', '*.bak-*', '*.orig', '*.orig.exe', '*.rej',
    '*.log', '*.log.old', '*.dmp',
    '*.py', '*.pyc', '*.pyo', '*.pdb', '*.ilk', '*.lib', '*.obj',
    '*.cs', '*.csproj', '*.sln',                 # 注入器源码不随包发布
    'selftest.ps1', 'selftest.cmd',              # 本机自测脚本
    'unins000.exe', 'unins000.dat',
    '*test*.tm',                                 # Tcl 自带的测试模块
    'hashes.game.txt'                            # 去重后单独放一份，安装时建硬链接
)

Write-Host '==> 暂存发行文件' -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $Stage | Out-Null

$roboArgs = @($RoseRoot, $Stage, '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
$roboArgs += '/XD'
$roboArgs += $SkipDirs
$roboArgs += '/XF'
$roboArgs += $SkipFiles
& robocopy @roboArgs | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy 失败 ($LASTEXITCODE)" }

$hashSrc = Join-Path $RoseRoot '_internal\rose-cslol\hashes.game.txt'
if (-not (Test-Path $hashSrc)) { throw "找不到哈希字典: $hashSrc" }
Copy-Item $hashSrc (Join-Path $Stage '_internal\rose-cslol\hashes.game.txt') -Force

# ---------------------------------------------------------------- 暂存目录自检
Write-Host '==> 检查暂存目录（确保没有测试/开发文件）' -ForegroundColor Cyan
$violations = Get-ChildItem $Stage -Recurse -File | Where-Object {
    $_.Extension -in @('.py', '.pyc', '.cs', '.log', '.pdb', '.bak', '.orig') -or
    $_.Name -like '*test*' -or
    $_.Name -eq 'selftest.ps1'
}
if ($violations) {
    $violations | ForEach-Object { Write-Host ("  [残留] " + $_.FullName.Replace($Stage, '')) -ForegroundColor Red }
    throw '暂存目录里仍有测试/开发文件，已中止打包'
}
$staged = Get-ChildItem $Stage -Recurse -File
$stagedBytes = ($staged | Measure-Object Length -Sum).Sum
Write-Host ("    文件 {0} 个，{1:N1} MB" -f $staged.Count, ($stagedBytes / 1MB)) -ForegroundColor DarkGray

# ---------------------------------------------------------------- MSI
Write-Host '==> heat 收集组件' -ForegroundColor Cyan
$components = Join-Path $Work 'Components.wxs'
& (Join-Path $WixBin 'heat.exe') dir $Stage -cg RoseFiles -dr INSTALLDIR -gg -g1 -sfrag -srd -sreg -scom -arch x64 `
    -var var.StageDir -out $components | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'heat 失败' }

Write-Host '==> candle / light 生成 MSI' -ForegroundColor Cyan
Push-Location $Work
try {
    & (Join-Path $WixBin 'candle.exe') -nologo -ext WixUIExtension -arch x64 `
        -dStageDir="$Stage" -dProductVersion="$Version" `
        -dIconFile="$IconFile" `
        -dLicenseRtf="$MsiDir\license.rtf" `
        -dBannerBmp="$MsiDir\banner.bmp" `
        -dDialogBmp="$MsiDir\dialog.bmp" `
        (Join-Path $MsiDir 'Product.wxs') $components
    if ($LASTEXITCODE -ne 0) { throw 'candle 失败（MSI）' }

    & (Join-Path $WixBin 'light.exe') -nologo -ext WixUIExtension -cultures:zh-CN `
        -out $MsiOut 'Product.wixobj' 'Components.wixobj'
    if ($LASTEXITCODE -ne 0) { throw 'light 失败（MSI）' }

    # ------------------------------------------------------------ Burn 引导程序
    Write-Host '==> 生成 setup.exe（Burn）' -ForegroundColor Cyan
    & (Join-Path $WixBin 'candle.exe') -nologo -ext WixBalExtension `
        -dMsiFile="$MsiOut" `
        -dLicenseRtf="$MsiDir\license.rtf" `
        -dLogoBmp="$MsiDir\banner.bmp" `
        -dIconFile="$IconFile" `
        -dProductVersion="$Version" `
        (Join-Path $Here 'Bundle.wxs')
    if ($LASTEXITCODE -ne 0) { throw 'candle 失败（Bundle）' }

    & (Join-Path $WixBin 'light.exe') -nologo -ext WixBalExtension -cultures:en-us `
        -out $OutFile 'Bundle.wixobj'
    if ($LASTEXITCODE -ne 0) { throw 'light 失败（Bundle）' }
}
finally { Pop-Location }

Copy-Item $MsiOut (Join-Path (Split-Path -Parent $OutFile) 'RoseCore.msi') -Force -ErrorAction SilentlyContinue

$exe = Get-Item $OutFile
$msi = Get-Item $MsiOut
Write-Host ''
Write-Host ("setup.exe : {0}  {1:N1} MB" -f $exe.FullName, ($exe.Length / 1MB)) -ForegroundColor Green
Write-Host ("内嵌 MSI  : {0:N1} MB" -f ($msi.Length / 1MB)) -ForegroundColor DarkGray
Write-Host ('验证安装 : "' + $OutFile + '" /quiet /norestart   （或直接双击）') -ForegroundColor DarkGray
Write-Host ('工作目录 : ' + $Work) -ForegroundColor DarkGray
