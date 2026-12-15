# Run on the operator's Windows computer with OpenSSH and the mtl-prod alias.
$ErrorActionPreference = 'Stop'
$remote = @'
set -euo pipefail
umask 077
cfg="$HOME/.config/mtl-v2/google-drive.conf"
if ! grep -qs '^token = ' "$cfg"; then
  timeout 1200 "$HOME/.local/bin/rclone" --config "$cfg" config create mtlintake drive scope drive.file config_is_local true config_auth_no_browser true 2>&1 |
    grep -Eo --line-buffered 'http://127\.0\.0\.1:53682/auth\?state=[[:alnum:]_~-]+'
fi
chmod 600 "$cfg"
grep -qs '^token = ' "$cfg"
echo 'Google Drive connected. Checking the first backup...'
"$HOME/.local/bin/mtl-intake-drive"
cat "$HOME/MTL-V2/MTL.V2/backups/intake/.drive/last-success"
'@
$remote = $remote.Replace("`r","")
ssh.exe -o ExitOnForwardFailure=yes -o ServerAliveInterval=30 -L 127.0.0.1:53682:127.0.0.1:53682 mtl-prod $remote |
  ForEach-Object {
    if ($_ -match '^http://127\.0\.0\.1:53682/auth\?state=[a-zA-Z0-9_~-]+$') {
      Write-Host "Approve Google Drive in the browser. Keep this window open."
      Write-Host $_
      Start-Process -FilePath $_
    } else { Write-Host $_ }
  }
if ($LASTEXITCODE) { throw 'Drive connection or verification failed. Check the sign-in or the server log.' }
Write-Host 'Verified. The server now runs without Windows.'
