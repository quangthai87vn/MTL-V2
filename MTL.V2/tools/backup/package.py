"""MTL offline verifier and isolated backup writer. No keys are stored in a bundle."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

CHUNK = 1024 * 1024
MAGIC = b"MTL-BACKUP-1"
PHOTO = re.compile(r"repair-photos/[a-f0-9]{32}/[a-f0-9]{32}/[a-f0-9]{32}/[0-5]\.bin")


def key():
    raw = Path(os.environ["BACKUP_KEY_FILE"]).read_bytes()
    if len(raw) != 32:
        raise ValueError("KEY")
    return raw


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def transform(src, dst, decrypt=False):
    with src.open("rb") as reader, dst.open("xb") as writer:
        total = src.stat().st_size
        if decrypt:
            if reader.read(len(MAGIC)) != MAGIC:
                raise ValueError("MAGIC")
            nonce = reader.read(12)
            reader.seek(-16, 2)
            tag = reader.read(16)
            reader.seek(len(MAGIC)+12)
            total -= len(MAGIC)+28
            ctx = Cipher(algorithms.AES(key()), modes.GCM(nonce, tag)).decryptor()
        else:
            nonce = os.urandom(12)
            writer.write(MAGIC+nonce)
            ctx = Cipher(algorithms.AES(key()), modes.GCM(nonce)).encryptor()
        ctx.authenticate_additional_data(MAGIC)
        while total > 0:
            chunk = reader.read(min(CHUNK, total))
            if not chunk:
                raise EOFError()
            writer.write(ctx.update(chunk))
            total -= len(chunk)
        writer.write(ctx.finalize())
        if not decrypt:
            writer.write(ctx.tag)
        writer.flush()
        os.fsync(writer.fileno())


def verify(package, temp, destination=None):
    plain = temp/"verified.zip"
    transform(package, plain, True)
    with zipfile.ZipFile(plain) as z:
        manifest = json.loads(z.read("manifest.json"))
        files = manifest["files"]
        if sorted(z.namelist()) != sorted([*files, "manifest.json"]) or "database.dump" not in files:
            raise ValueError("MANIFEST")
        for name, expected in files.items():
            if name != "database.dump" and not PHOTO.fullmatch(name):
                raise ValueError("SCOPE")
            with z.open(name) as f:
                if hashlib.file_digest(f, "sha256").hexdigest() != expected["sha256"] or z.getinfo(name).file_size != expected["bytes"]:
                    raise ValueError("CHECKSUM")
        if destination:
            destination.mkdir(mode=0o700)
            z.extractall(destination)
        return manifest


def inventory(root):
    if not root.is_dir():
        raise FileNotFoundError("PHOTOS")
    result = {}
    def fail(error):
        raise error
    for current, folders, files in os.walk(root, onerror=fail):
        for item in folders+files:
            if (Path(current)/item).is_symlink():
                raise ValueError("LINK")
        for item in files:
            path = Path(current)/item
            if path.suffix == ".tmp":
                continue
            name = "repair-photos/"+path.relative_to(root).as_posix()
            if not PHOTO.fullmatch(name) or not path.is_file() or path.stat().st_size == 0:
                raise ValueError("PHOTOS")
            result[name] = path
    return result


def create(temp, previous, stage):
    import psycopg
    photos = Path(os.environ["PHOTO_ROOT"])
    stage("SNAPSHOT")
    with psycopg.connect("", connect_timeout=10) as db:
        db.execute("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY")
        snap, stamp, version, size = db.execute(
            "select pg_export_snapshot(),now(),current_setting('server_version_num'),pg_database_size(current_database())").fetchone()
        if int(version)//10000 != 18 or " 18." not in subprocess.check_output(["pg_dump", "--version"], text=True):
            raise ValueError("VERSION")
        schema = db.execute('select max("MigrationId") from "__EFMigrationsHistory"').fetchone()[0]
        stage("PHOTOS")
        images = inventory(photos)
        refs = {"/".join(v.hex for v in row) for row in db.execute(
            'select "CompanyId","SalesInvoiceId","Id" from "RepairOrders"')}
        if any("/".join(n.split("/")[1:4]) not in refs for n in images) or not set(previous).issubset(images):
            raise ValueError("PHOTOS")
        stage("SPACE")
        needed = 4*(size+sum(p.stat().st_size for p in images.values()))+int(os.getenv("RESERVE_BYTES", 256*CHUNK))
        if shutil.disk_usage(temp).free < needed:
            raise OSError("SPACE")
        stage("DUMP")
        dump = temp/"database.dump"
        subprocess.run(["pg_dump","-w","-Fc","--no-owner","--no-privileges","--snapshot="+snap,"-f",str(dump)],
                       check=True, timeout=int(os.getenv("DUMP_TIMEOUT", "1500")), stderr=subprocess.DEVNULL)
        subprocess.run(["pg_restore","--list",str(dump)], check=True, timeout=90, stdout=subprocess.DEVNULL)
    stage("PACKAGE")
    manifest = dict(version=os.environ["APP_VERSION"], schema=schema, timestamp=stamp.isoformat(),
                    scope=["PostgreSQL 18", "CCCD (trong DB)", "Ảnh tiếp nhận"], files={})
    with zipfile.ZipFile(temp/"plain.zip","x",allowZip64=True) as z:
        for name,path in {"database.dump":dump, **images}.items():
            digest = sha(path)
            if name in previous and digest != previous[name]:
                raise ValueError("PHOTOS")
            manifest["files"][name] = dict(bytes=path.stat().st_size, sha256=digest)
            z.write(path, name)
        z.writestr("manifest.json",json.dumps(manifest, ensure_ascii=False))
    if inventory(photos).keys() != images.keys():
        raise ValueError("PHOTOS")
    stage("ENCRYPT")
    encrypted = temp/"sealed"
    transform(temp/"plain.zip", encrypted)
    (temp/"plain.zip").unlink()
    stage("VERIFY")
    verify(encrypted,temp)
    return {name:manifest["files"][name]["sha256"] for name in images}


if __name__ == "__main__":
    os.umask(0o077)
    package, checksum, target = sys.argv[1:]
    if sha(Path(package)) != checksum:
        sys.exit("CHECKSUM")
    with tempfile.TemporaryDirectory(dir=Path(target).parent) as scratch:
        data = verify(Path(package),Path(scratch),Path(target))
        print("Verified", data["timestamp"], data["schema"], len(data["files"]))
