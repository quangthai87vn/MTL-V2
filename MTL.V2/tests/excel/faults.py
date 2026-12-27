"""Local-only worker checks; never connects to a store."""
import os, pathlib, sqlite3, subprocess, sys, tempfile, time, unittest
from unittest.mock import patch
from cryptography.exceptions import InvalidTag
from datetime import datetime
from zoneinfo import ZoneInfo
from types import SimpleNamespace

sys.path.insert(0,str(pathlib.Path("tools/backup").resolve()))
import package


class TestBackup(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root=pathlib.Path(self.tmp.name)
        (self.root/"photos").mkdir()
        k=self.root/"key"
        k.write_bytes(os.urandom(32))
        os.environ.update(BACKUP_KEY_FILE=str(k),BACKUP_SECRET="x"*40,BACKUP_ROOT=str(self.root),
                          PHOTO_ROOT=str(self.root/"photos"),APP_VERSION="test",PGHOST="127.0.0.1",PGPORT="1")
        import worker
        self.worker=worker
        worker.ROOT=self.root
        worker.init()

    def test_drive_queue(self):
        import drive
        w=self.worker
        with patch.dict(os.environ,DRIVE_UPLOAD="1"):
            with w.state() as db:
                job=w.enqueue(db,"qa")
                db.execute("update jobs set status='ready',sha=?,ended=? where id=?",("f"*64,time.time(),job))
                self.assertEqual(len(drive.pending(db)),0)
                db.execute("update config set data=?,last=0",(w.json.dumps(dict(w.DEFAULT,enabled=True)),))
                self.assertEqual(w.enqueue(db,"server",True),job)
                self.assertEqual(len(drive.pending(db)),1)
                with self.assertRaises(ValueError):
                    drive.record(db,job,"a"*64)
            self.assertTrue(w.history()["items"][0]["drivePending"])
            with w.state() as db:
                drive.record(db,job,"f"*64)
                self.assertEqual(len(drive.pending(db)),0)
            self.assertGreater(w.history()["items"][0]["driveVerified"],0)

    def test_gcm(self):
        src=self.root/"plain"
        src.write_bytes(os.urandom(256))
        encrypted=self.root/"encrypted"
        package.transform(src,encrypted)
        raw=bytearray(encrypted.read_bytes())
        raw[34]^=1
        encrypted.write_bytes(raw)
        with self.assertRaises(InvalidTag):
            package.transform(encrypted,self.root/"out",True)

    def test_disk_and_missing(self):
        import psycopg
        with patch.object(psycopg,"connect") as db:
            cursor=db.return_value.__enter__.return_value
            cursor.execute.return_value.fetchone.return_value=("snapshot",datetime.now(),"180003",500)
            with patch.object(package.shutil,"disk_usage",return_value=SimpleNamespace(free=1)):
                with self.assertRaisesRegex(OSError,"SPACE"):
                    package.create(self.root,{},lambda s:None)
                with self.assertRaisesRegex(ValueError,"PHOTOS"):
                    package.create(self.root,{"repair-photos/missing.bin":"old"},lambda s:None)

    def test_lost_connection(self):
        import psycopg
        with self.assertRaises(psycopg.OperationalError):
            package.create(self.root,{},lambda s:None)

    def test_timeout(self):
        w=self.worker
        with w.state() as db:
            w.enqueue(db,"qa")
        with patch.object(subprocess,"run",side_effect=subprocess.TimeoutExpired("qa",1)):
            w.cycle()
        with w.state() as db:
            self.assertEqual(tuple(db.execute("select status,stage from jobs").fetchone()),("failed","TIMEOUT"))

    def test_schedule(self):
        w=self.worker
        with w.state() as db:
            db.execute("update config set data=?,last=0",(w.json.dumps(dict(w.DEFAULT,enabled=True)),))
            self.assertIsNotNone(w.enqueue(db,"server",True))
            self.assertIsNone(w.enqueue(db,"server",True))
            self.assertEqual(db.execute("select count(*) from jobs").fetchone()[0],1)

    def test_retention(self):
        w=self.worker
        with w.state() as db:
            db.execute("update config set data=?",(w.json.dumps(dict(w.DEFAULT,keep=1)),))
            for idx,source in enumerate(["Manual","Auto","Auto"]):
                job=str(idx)*32
                db.execute("insert into jobs values(?,?,?,?,?,?,?,?,?)",
                           (job,idx,source,"test","ready","VERIFIED",idx,100,"x"))
                w.target(job).write_bytes(b"old")
            current="a"*32
            db.execute("insert into jobs values(?,?,?,?,?,?,?,?,?)",
                       (current,4,"Auto","test","running","DUMP",None,None,None))
        def fake(folder,previous,stage):
            (folder/"sealed").write_bytes(b"new")
            return {}
        with patch.object(package,"create",side_effect=OSError):
            with self.assertRaises(OSError):
                w.execute(current)
        self.assertTrue(w.target("2"*32).exists())
        (self.root/("tmp-"+current)).rmdir()
        with patch.object(package,"create",side_effect=fake):
            w.execute(current)
        self.assertTrue(w.target("0"*32).exists())
        self.assertTrue(w.target(current).exists())
        self.assertFalse(w.target("2"*32).exists())
        with w.state() as db:
            self.assertEqual(db.execute("select count(*) from audit where verb='prune'").fetchone()[0],2)

    def test_restart(self):
        w=self.worker
        with w.state() as db:
            job=w.enqueue(db,"qa")
            db.execute("update jobs set status='running'")
        scratch=self.root/("tmp-"+job)
        scratch.mkdir()
        env=dict(os.environ,PORT="0",BIND="127.0.0.1")
        process=subprocess.Popen([sys.executable,w.__file__],env=env)
        try:
            for _ in range(150):
                with w.state() as db:
                    state=db.execute("select status,stage from jobs").fetchone()
                if state[0]=="failed":
                    break
                time.sleep(.15)
            with w.state() as db:
                self.assertEqual(db.execute("select count(*) from audit where verb='restart'").fetchone()[0],1)
                self.assertEqual(db.execute("select count(*) from jobs").fetchone()[0],1)
            self.assertEqual(tuple(state),("failed","SNAPSHOT"))
        finally:
            process.terminate()
            process.wait(timeout=10)


if __name__=="__main__":
    unittest.main(verbosity=2)
