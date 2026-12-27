"""Private outbox for the host uploader. No Google credentials enter the worker."""
import re
import sys

import worker


def pending(db):
    return db.execute("""select id,sha from jobs j where status='ready'
        and (source='Auto' or exists(select 1 from audit where job=j.id and verb='drive-request'))
        and not exists(select 1 from audit where job=j.id and verb='drive-verified')
        order by ended desc""").fetchall()


def record(db, job, digest):
    worker.target(job)
    if not re.fullmatch("[a-f0-9]{64}", digest) or (job, digest) not in map(tuple, pending(db)):
        raise ValueError("Unexpected bundle")
    worker.audit(db, "drive-verified", "rclone", job)


if __name__ == "__main__":
    with worker.state() as db:
        if sys.argv[1:] == ["pending"]:
            for job, digest in pending(db):
                print(job, digest)
        elif len(sys.argv) == 4 and sys.argv[1] == "verified":
            record(db, *sys.argv[2:])
        elif len(sys.argv) == 3 and sys.argv[1] == "request":
            job = sys.argv[2]
            worker.target(job)
            if not db.execute("select 1 from jobs where id=? and status='ready'", (job,)).fetchone():
                raise ValueError("Not ready")
            worker.audit(db, "drive-request", "deployment", job)
        else:
            sys.exit(2)
