$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot '../../data/video-studio'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$env:PATH = "$HOME\scoop\shims;" + $env:PATH
$env:PYTHONUTF8='1'
$proc=Start-Process -FilePath (Get-Command python.exe).Source -ArgumentList 'worker.py' -WorkingDirectory $PSScriptRoot -WindowStyle Hidden -PassThru -RedirectStandardError (Join-Path $dir "worker-$PID.log")
Start-Sleep 2
if ($proc.HasExited) {throw "Worker stopped or already running. Check worker-$PID.log"}
$proc.Id | Set-Content (Join-Path $dir 'worker.pid')
Write-Output "Studio worker PID $($proc.Id)"
