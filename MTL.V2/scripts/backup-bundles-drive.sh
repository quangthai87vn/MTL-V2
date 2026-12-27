#!/usr/bin/env bash
# Run as the Compose operator. Only encrypted, verified bundles leave the host.
set -euo pipefail
umask 077
cd "$(dirname "$0")/.."
export PATH="$HOME/.local/bin:/usr/local/bin:/usr/bin:/bin"
cfg="$HOME/.config/mtl-v2"
base='mtlintake:MTL.V2 - Sao luu tu dong/Bundles'
mkdir -p backups/intake/.drive
exec 8>backups/intake/.drive/upload.lock
flock -n 8 || exit 0
worker() { docker compose -f compose.prod.yml -f compose.backup.yml exec -T backup "$@" </dev/null; }
queue() { worker python3 -B drive.py "$@"; }
drive() {
  rclone --config "$cfg/google-drive.conf" --retries 3 --low-level-retries 5 --contimeout 30s --timeout 5m "$@"
}
pending=$(queue pending)
[[ -n "$pending" ]] || exit 0
if ! grep -qs '^token = ' "$cfg/google-drive.conf"; then
  echo "$(date -Is) Google Drive authorization pending" >&2
  exit 3
fi
(cd "$cfg"; sha256sum --check --status intake-recovery.sha256; sha256sum --check --status bundle-key.sha256)
work=$(mktemp -d "$PWD/backups/intake/.drive/.bundle.XXXXXXXX")
cleanup() {
  rm -f -- "$work/data.mtlb" "$work/bundle.key.oaep" "$work/SHA256SUMS"
  if [[ "${ring:-}" =~ ^[a-f0-9]{64}\.jwe$ ]]; then rm -f -- "$work/$ring"; fi
  rmdir -- "$work"
}
trap cleanup EXIT
cp "$cfg/bundle.key.oaep" "$work/"
while read -r job digest; do
  [[ "$job" =~ ^[a-f0-9]{32}$ && "$digest" =~ ^[a-f0-9]{64}$ ]]
  dest="$base/$job"
  echo "$(date -Is) Drive check $job"
  worker cat "/store/$job.mtlb" > "$work/data.mtlb"
  [[ "$(sha256sum < "$work/data.mtlb" | cut -c1-64)" == "$digest" ]]
  ring=$(python3 scripts/backup-keyring.py)
  [[ "$ring" =~ ^[a-f0-9]{64}\.jwe$ ]]
  cp "backups/keyring/$ring" "$work/$ring"
  (cd "$work"; sha256sum data.mtlb "$ring" bundle.key.oaep > SHA256SUMS)
  for name in data.mtlb "$ring" bundle.key.oaep SHA256SUMS; do
    drive copyto "$work/$name" "$dest/$name" --immutable --checksum
    expected=$(sha256sum < "$work/$name")
    check=$(drive cat "$dest/$name" | sha256sum)
    [[ "$expected" == "$check" ]] || { echo "SHA-256 mismatch for $job/$name" >&2; exit 1; }
  done
  queue verified "$job" "$digest"
  rm -f -- "$work/$ring"
  echo "$(date -Is) Drive verified $job"
done <<<"$pending"
