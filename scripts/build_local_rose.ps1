#Requires -Version 5.1
# Local integration preview only. Production release continues to require the
# private party-mode configuration through scripts/build_pyinstaller.py.
param(
    [string]$Python = "$PSScriptRoot\..\build\venv010\Scripts\python.exe",
    [string]$Output = "$PSScriptRoot\..\dist\local-010"
)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
$previousMode = $env:ROSE_UI_TEST_BUILD
$oldAppData = $env:LOCALAPPDATA
try {
    if (Test-Path -LiteralPath (Join-Path $Output 'Rose')) {
        throw 'Output already exists. Use a separate, new output directory.'
    }
    if (-not (Test-Path -LiteralPath 'party\network\relay_config.py')) {
        Write-Warning 'Local preview without bundled party configuration. Do not publish.'
    }
    $env:ROSE_UI_TEST_BUILD = '1'
    & $Python -X utf8 -m PyInstaller --noconfirm --distpath build\check010 --workpath build\pinned010 Rose.spec
    if ($LASTEXITCODE -ne 0) {throw 'UI diagnostic build failed'}
    try {
        $env:LOCALAPPDATA = "$PWD\build\test010-user"
        & .\build\check010\Rose\Rose.exe --maintenance-self-test
        if ($LASTEXITCODE -ne 0) {throw "UI self-test failed ($LASTEXITCODE)"}
    } finally { $env:LOCALAPPDATA = $oldAppData }
    $env:ROSE_UI_TEST_BUILD = '0'
    & $Python -X utf8 -m PyInstaller --distpath $Output --workpath build\pinned010 Rose.spec
    if ($LASTEXITCODE -ne 0) {throw 'Local preview build failed'}
    $result = Join-Path $Output 'Rose\Rose.exe'
    if (!(Test-Path -LiteralPath $result)) { throw "Missing $result" }
    Get-FileHash -LiteralPath $result -Algorithm SHA256
} finally {
    $env:ROSE_UI_TEST_BUILD = $previousMode
    Pop-Location
}
