#Requires -Version 5.1
param(
    [string]$Python = 'D:\cslol\_build\venv312\Scripts\python.exe',
    [string]$OutDir = 'D:\cslol\_pack'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $work = Join-Path $root 'build\assistant'
    $flags = @('--onefile', '--noconsole', '--noupx', '--noconfirm',
        '--name', 'RoseUpdate', '--paths', $root, '--specpath', $work, '--workpath', $work,
        '--distpath', $OutDir, '--icon', "$root\assets\icon.ico",
        '--add-data', "$root\assets\icon.ico;assets", "$root\tools\rose_data\assistant.py")
    & $Python -X utf8 -m PyInstaller @flags
    if ($LASTEXITCODE -ne 0) { throw 'PyInstaller failed' }
    $exe = (Get-Item -LiteralPath (Join-Path $OutDir 'RoseUpdate.exe')).FullName
    $child = Start-Process -FilePath $exe -ArgumentList '--self-test' -WindowStyle Hidden -PassThru
    if (!$child.WaitForExit(30000) -or $child.ExitCode -ne 0) { throw 'Packaged GUI self-test failed' }
    Get-FileHash -LiteralPath $exe -Algorithm SHA256
} finally {
    Pop-Location
}
