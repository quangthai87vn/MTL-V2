$ErrorActionPreference = 'Stop'
$artifacts = Join-Path $PSScriptRoot '../../artifacts'
$stage = Join-Path $artifacts ('print-service-' + [guid]::NewGuid().ToString('N'))
$bundle = Join-Path $stage 'MTL-Print-Agent-Service'
New-Item -ItemType Directory -Path $bundle -Force | Out-Null
dotnet publish (Join-Path $PSScriptRoot 'MTL.PrintService.csproj') -c Release -r win-x64 -o (Join-Path $stage 'bin')
if ($LASTEXITCODE) { throw 'Build failed.' }
$files = 'MTL.PrintService.exe','libSkiaSharp.dll'
foreach ($file in $files) {
    Copy-Item -LiteralPath (Join-Path $stage "bin/$file") -Destination $bundle
    $hash = (Get-FileHash -LiteralPath (Join-Path $bundle $file)).Hash
    Add-Content -LiteralPath (Join-Path $bundle 'SHA256.txt') -Encoding ASCII -Value "$hash  $file"
}
foreach ($file in 'Setup.ps1','HUONG-DAN.txt') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $bundle
}
$actions = @{ 'Cai-dat'='Install'; 'Kiem-tra'='Check'; 'Trang-thai'='Status'; 'Ghep-noi'='Pair'; 'Go-cai-dat'='Uninstall' }
foreach ($name in $actions.Keys) {
    $lines = '@echo off','chcp 65001 >nul','setlocal',
        ('"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Setup.ps1" -Action ' + $actions[$name]),
        'set "rc=%errorlevel%"','pause','exit /b %rc%'
    [IO.File]::WriteAllText((Join-Path $bundle "$name.cmd"),($lines -join "`r`n") + "`r`n",[Text.Encoding]::ASCII)
}
if ($env:OS -eq 'Windows_NT') {
    & (Join-Path $bundle 'MTL.PrintService.exe') --self-test (Join-Path $stage 'test')
    if ($LASTEXITCODE) { throw 'Offline test failed.' }
}
$zip = Join-Path $artifacts 'MTL-Print-Agent-Service-win-x64.zip'
Compress-Archive -Path $bundle -DestinationPath $zip -Force
Get-FileHash -LiteralPath $zip | Format-List Path,Hash
