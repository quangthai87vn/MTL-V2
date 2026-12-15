#!/usr/bin/env bash
# Run as the Compose operator on the host. Never copy the passphrase into the archive.
set -euo pipefail
umask 077
cd "$(dirname "$0")/.."
root="$PWD/backups/intake"
key="$HOME/.config/mtl-v2/intake-backup.key"
compose=(docker compose --env-file .env -f compose.prod.yml)
[[ -s "$key" && -O "$key" && $(stat -c %a "$key") == 600 ]] || {
  echo 'Missing or insecure backup passphrase file.' >&2
  exit 1
}
mkdir -p "$root"
exec 9>"$root/.lock"
flock -n 9 || { echo 'Backup already running.' >&2; exit 1; }
gpg_args=(--batch --quiet --no-symkey-cache --pinentry-mode loopback --passphrase-file "$key")
encrypt() { gpg "${gpg_args[@]}" --compress-algo none --cipher-algo AES256 --symmetric --output "$1"; }
decrypt() { gpg "${gpg_args[@]}" --decrypt "$1"; }

verify() (
  cd "$1"
  sha256sum --check --status SHA256SUMS
  decrypt db.dump.gpg | docker exec -i "$pg" pg_restore --exit-on-error --file=/dev/null
  decrypt files.tar.gpg | tar -tf - | awk '
    /^keys\/key-[^/]+\.xml$/ { keys++ }
    /^app\/repair-photos\/$/ { volume++ }
    /^app\/repair-photos\/.*\.bin$/ { photos++ }
    END {
      if (!keys || (!volume && !initial)) exit 1
      printf "Verified database and archive (%d keys, %d photos)\n", keys, photos
    }' initial="$initial"
)

pg=$("${compose[@]}" ps --status running -q postgres)
[[ -n "$pg" ]]
initial=0
case "${1:-}" in
  --verify) [[ "$2" =~ ^[0-9]{8}-[0-9]{6}$ ]]; verify "$root/$2"; exit 0 ;;
  --before-first-deploy) initial=1 ;;
  "") ;;
  *) exit 2 ;;
esac
api=$("${compose[@]}" ps --status running -q api)
mounts=$(docker inspect --format '{{range .Mounts}}{{println .Destination}}{{end}}' "$api")
grep -qx /keys <<<"$mounts"
folders=(keys)
if grep -qx /app/repair-photos <<<"$mounts"; then
  folders=(app/repair-photos keys)
  initial=0
elif (( !initial )); then
  echo 'No persistent repair photo mount. Aborting backup.' >&2
  exit 1
fi

stamp=$(date -u +%Y%m%d-%H%M%S)
dest="$root/$stamp"
if (( initial )); then dest="$root/pre-$stamp"; fi
work=$(mktemp -d "$root/.pending.XXXXXXXX")
trap 'rm -f -- "$work/db.dump.gpg" "$work/files.tar.gpg" "$work/SHA256SUMS"; rmdir -- "$work"' EXIT
docker exec "$pg" sh -c 'pg_dump --format=custom --no-owner --no-privileges --username="$POSTGRES_USER" "$POSTGRES_DB"' |
  encrypt "$work/db.dump.gpg"
# Only published slots are immutable. Capture keys after data, including any rotated keys.
docker exec "$api" tar --exclude='*.tmp' -C / -cf - "${folders[@]}" | encrypt "$work/files.tar.gpg"
(cd "$work" && sha256sum db.dump.gpg files.tar.gpg > SHA256SUMS)
verify "$work"
mv -T -- "$work" "$dest"
trap - EXIT
echo "Backup ready: $dest"

# Only retire completed daily sets, after publishing a verified replacement.
if (( !initial )); then
  find "$root" -mindepth 1 -maxdepth 1 -regextype posix-extended -type d \
    -regex '.*/[0-9]{8}-[0-9]{6}' -mtime +13 -print0 |
  while IFS= read -r -d '' old; do
    [[ -f "$old/SHA256SUMS" ]] || continue
    rm -f -- "$old/db.dump.gpg" "$old/files.tar.gpg" "$old/SHA256SUMS"
    rmdir -- "$old"
  done
fi
