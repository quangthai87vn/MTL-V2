"""Create a private, recipient-encrypted copy of the MTL Data Protection ring."""
import base64
import fcntl
import hashlib
import io
import json
import os
from pathlib import Path
import re
import subprocess
import tarfile
import tempfile
import xml.etree.ElementTree as ET

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa
from cryptography.hazmat.primitives.ciphers.aead import AESGCM


def encode(data):
    return base64.urlsafe_b64encode(data).rstrip(b"=")


def encrypt(data, recipient):
    # Compact JWE, RFC 7516. The private recovery key stays off the server.
    header = encode(b'{"alg":"RSA-OAEP-256","enc":"A256GCM"}')
    key = AESGCM.generate_key(bit_length=256)
    wrapped = recipient.encrypt(key, padding.OAEP(
        mgf=padding.MGF1(hashes.SHA256()), algorithm=hashes.SHA256(), label=None))
    nonce = os.urandom(12)
    sealed = AESGCM(key).encrypt(nonce, data, header)
    return b".".join([header, encode(wrapped), encode(nonce),
                      encode(sealed[:-16]), encode(sealed[-16:])])


def snapshot():
    command = ["docker", "compose", "-f", "compose.prod.yml", "exec", "-T", "api",
               "sh", "-ec", 'test "$DataProtection__KeysPath" = /keys && cd /keys && tar -cf - ./*.xml']
    archive = subprocess.check_output(command, timeout=60)
    files = {}
    with tarfile.open(fileobj=io.BytesIO(archive), mode="r:") as source:
        for item in source:
            name = item.name.removeprefix("./")
            if not item.isfile() or not re.fullmatch(r"[\w.-]+\.xml", name) or name in files:
                raise ValueError("Unexpected key entry")
            raw = source.extractfile(item).read()
            if ET.fromstring(raw).tag not in ("key", "revocation"):
                raise ValueError("Unexpected key format")
            files[name] = base64.b64encode(raw).decode("ascii")
    if not any(name.startswith("key-") for name in files):
        raise ValueError("Missing keys")
    return json.dumps(files, sort_keys=True, separators=(",", ":")).encode("ascii")


def main():
    os.umask(0o077)
    os.chdir(Path(__file__).resolve().parents[1])
    cfg = Path.home() / ".config/mtl-v2"
    subprocess.run(["sha256sum", "--check", "--status", "intake-recovery.sha256"],
                   cwd=cfg, check=True)
    recipient = serialization.load_pem_public_key((cfg / "intake-recovery.pub.pem").read_bytes())
    if not isinstance(recipient, rsa.RSAPublicKey) or recipient.key_size < 2048:
        raise ValueError("Invalid recovery recipient")
    root = Path("backups/keyring")
    root.mkdir(parents=True, exist_ok=True)
    with (root / ".lock").open("a") as guard:
        fcntl.flock(guard, fcntl.LOCK_EX)
        data = snapshot()
        digest = hashlib.sha256(data).hexdigest()
        dest = root / (digest + ".jwe")
        checksum = root / (digest + ".sha256")
        if dest.exists():
            if hashlib.sha256(dest.read_bytes()).hexdigest() != checksum.read_text().strip():
                raise ValueError("Invalid existing backup, check storage")
        else:
            blob = encrypt(data, recipient)
            with tempfile.NamedTemporaryFile(dir=root, delete=False) as temp:
                temp.write(blob)
                temp.flush()
                os.fsync(temp.fileno())
            checksum.write_text(hashlib.sha256(blob).hexdigest() + "\n")
            os.replace(temp.name, dest)
        print(dest.name)


if __name__ == "__main__":
    main()
