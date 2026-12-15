# Stage only encrypted, completed sets when the server OAuth session is pending.
$ErrorActionPreference='Stop'
$remote = @'
set -euo pipefail
cd ~/MTL-V2/MTL.V2/backups/intake
sets=(20??????-??????)
stamp=${sets[-1]}
[[ "$stamp" =~ ^[0-9]{8}-[0-9]{6}$ ]]
if [[ -f ".drive/$stamp.ok" ]]; then echo "VERIFIED $stamp"; exit; fi
if [[ -s .drive/last-success ]] && grep -qs '^token = ' ~/.config/mtl-v2/google-drive.conf; then
  ~/.local/bin/mtl-intake-drive >&2
  test -f ".drive/$stamp.ok"
  echo "VERIFIED $stamp"; exit
fi
(cd "$stamp"; sha256sum --check --status SHA256SUMS)
(cd ~/.config/mtl-v2; sha256sum --check --status intake-recovery.sha256)
echo "$stamp"
'@
$stamp=ssh.exe -o BatchMode=yes mtl-prod ($remote.Replace("`r",""))
if ($LASTEXITCODE) { throw 'Server backup check failed' }
if ($stamp -match '^VERIFIED [0-9]{8}-[0-9]{6}$') { Write-Output $stamp; exit 0 }
if ($stamp -notmatch '^[0-9]{8}-[0-9]{6}$') { throw 'Unexpected backup name' }
$dir=Join-Path $PSScriptRoot "../artifacts/drive-fallback/$stamp"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$dir=(Resolve-Path $dir).Path
$paths=@()
foreach($name in @('db.dump.gpg','files.tar.gpg','intake-backup.key.oaep')){
  $src=if($name -eq 'intake-backup.key.oaep'){'.config/mtl-v2'}else{"MTL-V2/MTL.V2/backups/intake/$stamp"}
  $file=Join-Path $dir $name
  scp.exe -q -o BatchMode=yes "mtl-prod:$src/$name" "$file"
  if ($LASTEXITCODE) { throw "Transfer failed for $name" }
  $hash=ssh.exe -o BatchMode=yes mtl-prod "sha256sum $src/$name"
  if ($LASTEXITCODE -or ($hash -split ' ')[0] -ne (Get-FileHash $file -Algorithm SHA256).Hash) { throw 'Digest mismatch' }
  if ((Get-Item $file).Length -le 64MB){$paths+=$file; continue}
  $stream=[IO.File]::OpenRead($file)
  $buffer=[byte[]]::new(64MB)
  try {
    $i=1
    while(($n=$stream.ReadAtLeast($buffer,$buffer.Length,$false)) -gt 0){
      $part="$file.part"+$i.ToString('000')
      $out=[IO.File]::Create($part)
      try{$out.Write($buffer,0,$n)}finally{$out.Dispose()}
      $paths+=$part
      $i++
    }
  }finally{$stream.Dispose()}
}
$manifest=Join-Path $dir 'SHA256SUMS'
$lines=foreach($path in $paths){(Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+[IO.Path]::GetFileName($path)}
[IO.File]::WriteAllText($manifest,($lines -join "`n")+"`n")
$paths+=$manifest
$paths | ForEach-Object { Get-Item -LiteralPath $_ | Select-Object FullName,Length }
