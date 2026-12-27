"""Private, single-writer MTL backup service. SQLite and bundles share a local persistent volume."""
from contextlib import contextmanager
from datetime import datetime, timedelta
import hashlib
import hmac
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import re
import shutil
import sqlite3
import subprocess
import sys
import threading
import time
import uuid
from zoneinfo import ZoneInfo

import package

ROOT = Path(os.environ["BACKUP_ROOT"]).resolve()
TOKEN = os.environ["BACKUP_SECRET"]
DEFAULT = dict(enabled=False, hour="02:00", frequency="daily", zone="Asia/Ho_Chi_Minh", keep=14)
os.umask(0o077)


@contextmanager
def state():
    db = sqlite3.connect(ROOT/"history.sqlite", timeout=10)
    db.row_factory = sqlite3.Row
    try:
        with db:
            db.execute("begin immediate")
            yield db
    finally:
        db.close()


def audit(db, verb, actor, job=""):
    db.execute("insert into audit values(?,?,?,?)", (time.time(), verb, actor, job))


def init():
    with state() as db:
        db.execute("create table if not exists config(id integer primary key,data text,last real)")
        db.execute("insert or ignore into config values(1,?,?)",(json.dumps(DEFAULT),time.time()))
        db.execute("""create table if not exists jobs(id text primary key,started real,source text,actor text,
                   status text,stage text,ended real,bytes integer,sha text)""")
        db.execute("create unique index if not exists active on jobs((1)) where status in ('queued','running')")
        db.execute("create table if not exists audit(at real,verb text,actor text,job text)")
        db.execute("create table if not exists photos(name text primary key,sha text)")


def config(db):
    data,last = db.execute("select data,last from config").fetchone()
    cfg = json.loads(data)
    zone = ZoneInfo(cfg["zone"])
    hour,minute = map(int,cfg["hour"].split(":"))
    prev = datetime.now(zone).replace(hour=hour,minute=minute,second=0,microsecond=0)
    step = timedelta(days=7 if cfg["frequency"]=="weekly" else 1)
    if step.days==7:
        prev -= timedelta(days=prev.weekday())
    if prev.timestamp()>time.time():
        prev -= step
    return cfg, prev.timestamp()>last, (prev+step).timestamp()


def validate(cfg):
    if not isinstance(cfg,dict) or cfg.keys()!=DEFAULT.keys() or type(cfg["enabled"])!=bool or \
       type(cfg["keep"])!=int or not 1<=cfg["keep"]<=365 or cfg["frequency"] not in ("daily","weekly") or \
       cfg["zone"] not in ("Asia/Ho_Chi_Minh","UTC") or not re.fullmatch(r"([01]\d|2[0-3]):[0-5]\d",cfg["hour"]):
        raise ValueError("CONFIG")


def ready():
    try:
        package.key()
        return Path(os.environ["PHOTO_ROOT"]).is_dir() and bool(os.environ.get("APP_VERSION"))
    except (OSError,ValueError,KeyError):
        return False


def enqueue(db, actor, auto=False):
    cfg,due,_ = config(db)
    if auto and not (cfg["enabled"] and due):
        return
    if due and cfg["enabled"]:
        db.execute("update config set last=?",(time.time(),))
    old = db.execute("""select id from jobs where status in ('queued','running')
        or (started>? and status='ready') order by started desc limit 1""",(time.time()-15,)).fetchone()
    if old:
        if cfg["enabled"] and due:
            audit(db,"drive-request","server",old[0])
        return old[0]
    job = uuid.uuid4().hex
    db.execute("insert into jobs values(?,?,?,?, 'queued','QUEUE',null,null,null)",
               (job,time.time(),"Auto" if auto else "Manual",actor))
    audit(db,"create",actor,job)
    if cfg["enabled"] and due and not auto:
        audit(db,"drive-request","server",job)
    return job


def target(job):
    if not re.fullmatch("[a-f0-9]{32}",job):
        raise ValueError("ID")
    return ROOT/(job+".mtlb")


def execute(job):
    def stage(name):
        with state() as db:
            db.execute("update jobs set stage=? where id=?",(name,job))
    stage("KEY")
    package.key()
    with state() as db:
        previous = dict(db.execute("select name,sha from photos").fetchall())
    work = ROOT/("tmp-"+job)
    work.mkdir(mode=0o700)
    photos = package.create(work, previous, stage)
    sealed = work/"sealed"
    digest = package.sha(sealed)
    with state() as db:
        os.replace(sealed,target(job))
        db.executemany("insert or ignore into photos values(?,?)",photos.items())
        db.execute("update jobs set status='ready',stage='VERIFIED',ended=?,bytes=?,sha=? where id=?",
                   (time.time(),target(job).stat().st_size,digest,job))
        audit(db,"verified","worker",job)
    with state() as db:
        keep = config(db)[0]["keep"]
        rows = db.execute("""select id from jobs where status='ready' and source='Auto'
            order by ended desc""").fetchall()
        if rows and rows[0][0]==job and target(job).is_file():
            for row in rows[keep:]:
                target(row[0]).unlink(missing_ok=True)
                db.execute("update jobs set status='pruned' where id=?",(row[0],))
                audit(db,"prune","worker",row[0])


def cycle():
    with state() as db:
        enqueue(db,"server",True)
        row = db.execute("select id from jobs where status='queued'").fetchone()
        if not row:
            return
        job = row[0]
        db.execute("update jobs set status='running' where id=?",(job,))
    timeout = False
    try:
        subprocess.run([sys.executable,__file__,job],check=True,timeout=int(os.getenv("JOB_TIMEOUT","2100")),
                       stderr=subprocess.DEVNULL)
    except subprocess.TimeoutExpired:
        timeout = True
    except subprocess.CalledProcessError:
        pass
    finally:
        shutil.rmtree(ROOT/("tmp-"+job),ignore_errors=True)
        with state() as db:
            db.execute("""update jobs set status='failed',ended=?,stage=case when ? then 'TIMEOUT' else stage end
                        where id=? and status='running'""",(time.time(),timeout,job))


def loop():
    while True:
        try:
            cycle()
        except Exception as e:
            print("BACKUP_WORKER",type(e).__name__,file=sys.stderr,flush=True)
        time.sleep(2)


def history():
    with state() as db:
        cfg,_,upcoming = config(db)
        items = [dict(row) for row in db.execute("select * from jobs order by started desc limit 500")]
        if os.getenv("DRIVE_UPLOAD")=="1":
            verified = dict(db.execute("select job, max(at) from audit where verb='drive-verified' group by job"))
            requested = {r[0] for r in db.execute("select job from audit where verb='drive-request'")}
            for item in items:
                if item["id"] in verified:
                    item["driveVerified"] = verified[item["id"]]
                elif item["status"]=="ready" and (item["source"]=="Auto" or item["id"] in requested):
                    item["drivePending"] = True
        latest = db.execute("select max(ended) from jobs where status='ready'").fetchone()[0]
    if os.getenv("PRE_UPDATE_ROOT") and Path(os.environ["PRE_UPDATE_ROOT"]).is_dir():
        for item in Path(os.environ["PRE_UPDATE_ROOT"]).rglob("*.dump"):
            if not item.is_symlink() and item.is_file():
                items.append(dict(source="PreUpdate",started=item.stat().st_mtime,status="external",
                                  actor="Deployment",stage="DB_ONLY",bytes=item.stat().st_size))
    return dict(config=cfg,ready=ready(),store="Kho sao lưu MTL",free=shutil.disk_usage(ROOT).free,
                latest=latest,upcoming=upcoming if cfg["enabled"] else None,
                items=sorted(items,key=lambda x:-x["started"]))


class Api(BaseHTTPRequestHandler):
    def log_message(self,*args):
        pass

    def do_POST(self):
        if not hmac.compare_digest(self.headers.get("X-Backup","").encode(),TOKEN.encode()):
            return self.send_error(403)
        try:
            actor = str(uuid.UUID(self.headers["X-Actor"]))
            length = int(self.headers.get("Content-Length","0"))
            if not 0<=length<=2048:
                return self.send_error(400)
            payload = json.loads(self.rfile.read(length) or b"{}")
            if self.path=="/history":
                result = history()
            elif self.path=="/run":
                with state() as db:
                    result = dict(id=enqueue(db,actor))
            elif self.path=="/schedule":
                validate(payload)
                if payload["enabled"] and not ready():
                    return self.send_error(409)
                with state() as db:
                    db.execute("update config set data=?,last=?",(json.dumps(payload),time.time()))
                    audit(db,"schedule",actor)
                result = payload
            elif re.fullmatch("/download/[0-9a-f]{32}",self.path):
                job = self.path.split("/")[-1]
                with state() as db:
                    row = db.execute("select sha,bytes from jobs where id=? and status='ready'",(job,)).fetchone()
                if not row:
                    return self.send_error(404)
                try:
                    with target(job).open("rb") as f:
                        if hashlib.file_digest(f,"sha256").hexdigest()!=row[0]:
                            raise FileNotFoundError()
                        f.seek(0)
                        with state() as db:
                            audit(db,"download",actor,job)
                        self.send_response(200)
                        self.send_header("Content-Length",str(row[1]))
                        self.send_header("Content-Type","application/octet-stream")
                        self.end_headers()
                        shutil.copyfileobj(f,self.wfile,package.CHUNK)
                        return
                except FileNotFoundError:
                    with state() as db:
                        db.execute("update jobs set status='failed',stage='CHECKSUM' where id=?",(job,))
                    return self.send_error(409)
            else:
                return self.send_error(404)
        except (TypeError,ValueError,KeyError):
            return self.send_error(400)
        except Exception:
            return self.send_error(503)
        data = json.dumps(result).encode()
        self.send_response(200)
        self.send_header("Content-Type","application/json")
        self.send_header("Content-Length",str(len(data)))
        self.end_headers()
        self.wfile.write(data)


if __name__=="__main__":
    if len(sys.argv)>1:
        execute(sys.argv[1])
        sys.exit()
    if len(TOKEN)<32 or ROOT==Path(ROOT.anchor):
        sys.exit("CONFIG")
    ROOT.mkdir(exist_ok=True, mode=0o700)
    lock = (ROOT/"worker.lock").open("a+b")
    if os.name=="nt":
        import msvcrt
        msvcrt.locking(lock.fileno(),msvcrt.LK_NBLCK,1)
    else:
        import fcntl
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
    init()
    # Clean scratch left after an interrupted child, including a crash after publishing.
    with state() as db:
        for tmp in ROOT.glob("tmp-*"):
            if re.fullmatch(r"tmp-[0-9a-f]{32}",tmp.name) and db.execute(
                    "select 1 from jobs where id=?",(tmp.name[4:],)).fetchone():
                shutil.rmtree(tmp,ignore_errors=True)
                audit(db,"cleanup","worker",tmp.name[4:])
    with state() as db:
        for row in db.execute("select id from jobs where status='running'"):
            job = row[0]
            shutil.rmtree(ROOT/("tmp-"+job),ignore_errors=True)
            db.execute("update jobs set status='queued',stage='RESTART' where id=?",(job,))
            audit(db,"restart","worker",job)
    threading.Thread(target=loop,daemon=True).start()
    ThreadingHTTPServer((os.getenv("BIND","127.0.0.1"),int(os.getenv("PORT","55835"))),Api).serve_forever()
