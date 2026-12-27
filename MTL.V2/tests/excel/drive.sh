#!/usr/bin/env bash
# Two synthetic bundles and an interrupted transfer. Never touches a real remote.
set -euo pipefail
umask 077
repo=$(cd "$(dirname "$0")/../.." && pwd)
export HOME
HOME=$(mktemp -d /tmp/mtl-drive-test.XXXXXXXX)
[[ "$HOME" =~ ^/tmp/mtl-drive-test\.[[:alnum:]]{8}$ ]] || exit 1
trap 'rm -rf -- "$HOME"' EXIT
cd "$HOME"
mkdir -p scripts .local/bin .config/mtl-v2 "mtlintake:MTL.V2 - Sao luu tu dong"
cp "$repo/scripts/backup-bundles-drive.sh" scripts/
(
 cd .config/mtl-v2
 echo 'token = dummy' >google-drive.conf
 echo dummy >bundle.key.oaep
 sha256sum bundle.key.oaep >bundle-key.sha256
 cp bundle-key.sha256 intake-recovery.sha256
)
cat >scripts/backup-keyring.py <<'PY'
from pathlib import Path
import hashlib
name = hashlib.sha256(b"fake").hexdigest()+".jwe"
ring = Path("backups/keyring")/name
ring.parent.mkdir(exist_ok=True)
ring.write_bytes(b"fake")
print(name)
PY
cat >.local/bin/docker <<'FAKE'
#!/usr/bin/env bash
set -euo pipefail
case " $* " in
 *" drive.py pending "*) for n in 1 2; do printf '%032d %s\n' "$n" "$(printf fake | sha256sum | cut -c1-64)"; done ;;
 *" drive.py verified "*) echo OK >> "$HOME/published" ;;
 *" cat /store/"*) printf fake ;;
 *) exit 1 ;;
esac
FAKE
cat >.local/bin/rclone <<'FAKE'
#!/usr/bin/env bash
set -euo pipefail
while [[ "$1" != copyto && "$1" != cat ]];do shift;done
if [[ "$1" == copyto ]]; then
 mkdir -p "$(dirname "$3")"
 cp "$2" "$3"
elif [[ -f "$HOME/bad" ]];then printf corrupted
else cat "$2"; fi
FAKE
chmod +x .local/bin/{rclone,docker}
touch bad
if bash scripts/backup-bundles-drive.sh; then exit 1; fi
[[ ! -e published ]]
rm bad
bash scripts/backup-bundles-drive.sh
[[ $(wc -l < published) -eq 2 ]]
for dir in "mtlintake:MTL.V2 - Sao luu tu dong/Bundles"/*; do
 (cd "$dir";sha256sum -c SHA256SUMS;test -f "$(printf fake | sha256sum |cut -c1-64).jwe")
done
