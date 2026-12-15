param([string]$Published, [securestring]$PairingKey)
$ErrorActionPreference = 'Stop'
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'Install .NET 10 Desktop Runtime for Windows from https://dotnet.microsoft.com/download/dotnet/10.0 and reopen PowerShell.'
}
if (-not $Published -and (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'MTL.PrintAgent.runtimeconfig.json'))) {
    $Published = $PSScriptRoot
}
if (-not $Published) {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'MTL.PrintAgent.csproj'))) {
        throw 'Extract the complete MTL Print Agent ZIP before running Install.ps1.'
    }
    $Published = Join-Path $PSScriptRoot 'bin/publish'
    dotnet publish (Join-Path $PSScriptRoot 'MTL.PrintAgent.csproj') -c Release -o $Published
    if ($LASTEXITCODE) { throw 'Agent build failed' }
}
if (-not (dotnet --list-runtimes | Select-String '^Microsoft\.WindowsDesktop\.App 10\.0\.')) {
    throw 'Install .NET 10 Desktop Runtime for Windows from https://dotnet.microsoft.com/download/dotnet/10.0 and reopen PowerShell.'
}
$suffixes = 'exe','dll','deps.json','runtimeconfig.json'
foreach ($suffix in $suffixes) {
    if (-not (Test-Path -LiteralPath (Join-Path $Published "MTL.PrintAgent.$suffix") -PathType Leaf)) {
        throw "Missing MTL.PrintAgent.$suffix. Extract the complete ZIP."
    }
}
$root = Join-Path $env:LOCALAPPDATA 'MTL.PrintAgent'
$exe = Join-Path $root 'MTL.PrintAgent.exe'
New-Item -ItemType Directory -Path $root -Force | Out-Null
if (Get-Process -Name MTL.PrintAgent -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) {
    throw 'Exit MTL.PrintAgent from Task Manager after pending jobs finish, then run the installer again.'
}
foreach ($suffix in $suffixes) {
    Copy-Item -LiteralPath (Join-Path $Published "MTL.PrintAgent.$suffix") -Destination $root -Force
}
if (!$PairingKey -and !(Test-Path (Join-Path $root 'device.bin'))) {
    Write-Output 'Open https://admin.mtl.vn/settings?tab=print to pair this PC. A new key disconnects the previous PC.'
    $PairingKey = Read-Host 'MTL Print Agent pairing key' -AsSecureString
}
if ($PairingKey) {
    $token = [System.Net.NetworkCredential]::new('', $PairingKey).Password
    try {
        $token | dotnet (Join-Path $root 'MTL.PrintAgent.dll') --pair
        if ($LASTEXITCODE) { throw 'Invalid pairing key' }
    } finally { $token = $null }
}
$startup = [Environment]::GetFolderPath('Startup')
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut((Join-Path $startup 'MTL Print Agent.lnk'))
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $root
$shortcut.Save()
Start-Process -FilePath $exe -WorkingDirectory $root -WindowStyle Hidden
Write-Output 'MTL Print Agent installed for the current user.'
