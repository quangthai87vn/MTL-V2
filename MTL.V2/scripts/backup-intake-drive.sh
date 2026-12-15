#!/usr/bin/env bash
# Off-site copy of verified sets produced by backup-intake.sh. No service credentials in this script.
set -euo pipefail
umask 077
root="$HOME/MTL-V2/MTL.V2/backups/intake"
cfg="$HOME/.config/mtl-v2"
state="$root/.drive"
remote='mtlintake:MTL.V2 - Sao luu tu dong'
mkdir -p "$state"
exec 8>"$state/upload.lock"
flock -n 8 || exit 0
echo "$(date -Is) Drive check"
if ! grep -qs '^token = ' "$cfg/google-drive.conf"; then
  echo 'Google Drive authorization pending.' >&2
  exit 3
fi
(cd "$cfg"; sha256sum --check --status intake-recovery.sha256)
drive() {
  "$HOME/.local/bin/rclone" --config "$cfg/google-drive.conf" --retries 3 --low-level-retries 6 --contimeout 30s --timeout 5m "$@"
}
drive mkdir "$remote"
newest_verified=0
shopt -s nullglob
dirs=("$root"/20??????-??????)
(( ${#dirs[@]} > 0 )) || { echo 'No completed intake set' >&2; exit 1; }
work=$(mktemp -d "$state/.transfer.XXXXXXXX")
clean() {
  rm -f -- "$work/db.dump.gpg" "$work/files.tar.gpg" "$work/intake-backup.key.oaep" "$work/SHA256SUMS"
}
trap 'clean; rmdir -- "$work"' EXIT
files=(db.dump.gpg files.tar.gpg intake-backup.key.oaep)
for ((i=${#dirs[@]}-1; i>=0; i--)); do
  src=${dirs[i]}
  stamp=${src##*/}
  [[ -d "$src" && ! -L "$src" && "$stamp" =~ ^[0-9]{8}-[0-9]{6}$ ]] || exit 1
  marker="$state/$stamp.ok"
  if [[ -s "$marker" && "${1:-}" != --audit ]]; then continue; fi
  exec 9>"$root/.lock"
  flock -w 600 9
  (cd "$src"; sha256sum --check --status SHA256SUMS)
  # Pin the immutable files using hard links. Release the database backup lock before network I/O.
  ln "$src/db.dump.gpg" "$src/files.tar.gpg" "$work/"
  cp "$cfg/intake-backup.key.oaep" "$work/"
  flock -u 9
  (cd "$work"; sha256sum "${files[@]}" >SHA256SUMS)
  dst="$remote/$stamp"
  drive copy "$work" "$dst" --immutable --checksum --exclude '/SHA256SUMS' --transfers 2
  drive check "$work" "$dst" --one-way --exclude '/SHA256SUMS'
  drive copyto "$work/SHA256SUMS" "$dst/SHA256SUMS" --immutable --checksum
  drive check "$work" "$dst" --one-way
  if [[ ! -s "$marker" || "${1:-}" == --audit ]]; then
    for name in "${files[@]}" SHA256SUMS; do
      expected=$(sha256sum <"$work/$name")
      actual=$(drive cat "$dst/$name" | sha256sum)
      [[ "$expected" = "$actual" ]] || { echo "Drive SHA256 mismatch $stamp/$name" >&2; exit 1; }
    done
  fi
  cp "$work/SHA256SUMS" "$marker.tmp"
  mv "$marker.tmp" "$marker"
  echo "$(date -Is) Verified Drive $stamp"
  if (( i == ${#dirs[@]} - 1 )); then newest_verified=1; fi
  clean
done
latest=${dirs[-1]##*/}
[[ -s "$state/$latest.ok" ]]
[[ $(date -r "${dirs[-1]}/SHA256SUMS" +%s) -gt $(($(date +%s)-30*3600)) ]] || { echo 'Local backup older than 30h' >&2; exit 1; }
printf '%s\n' "$latest" > "$state/last-success"

# Only retire sets this uploader successfully verified. Never purge Drive or unrelated files.
if (( newest_verified )) && [[ "${1:-}" != --audit ]]; then
  while IFS= read -r -d '' marker; do
    old=${marker##*/}
    stamp=${old%.ok}
    [[ "$stamp" =~ ^[0-9]{8}-[0-9]{6}$ && "$stamp" < "$latest" ]] || continue
    [[ ! -d "$root/$stamp" ]] || continue
    dst="$remote/$stamp"
    drive cat "$dst/SHA256SUMS" | cmp -s "$marker" - || continue
    # Drive trash only. Empty directory removal fails harmlessly if the user added files.
    for name in "${files[@]}" SHA256SUMS; do
      drive deletefile "$dst/$name" --drive-use-trash=true
    done
    drive rmdir "$dst" --drive-use-trash=true || true
    mv "$marker" "$marker.retired"
  done < <(find "$state" -maxdepth 1 -type f -name '*.ok' -mtime +13 -print0)
fi
