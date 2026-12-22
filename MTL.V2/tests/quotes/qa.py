import urllib.request as u, urllib.error, json, uuid, os, sys, http.cookiejar as jar, subprocess, datetime, concurrent.futures
from pathlib import Path

# Only run via run.ps1 in a newly initialised loopback cluster.
os.chdir(os.environ["QUOTE_TEST_OUTPUT"])
if not Path("cluster/PG_VERSION").is_file() or not Path("pw").is_file():
    raise RuntimeError("Test cluster required")


def sql(stmt):
    return (
        subprocess.check_output(
            [
                os.environ["QUOTE_PSQL"],
                "-At",
                "-v",
                "ON_ERROR_STOP=1",
                "-U",
                "mtlqa",
                "-d",
                "quotes_web_test",
                "-h",
                "127.0.0.1",
                "-p",
                "55832",
            ],
            input=stmt.encode(),
            env=dict(
                os.environ,
                PGPASSWORD=Path("pw").read_text().strip(),
                PGCLIENTENCODING="UTF8",
            ),
        )
        .decode()
        .strip()
    )


def uid():
    return str(uuid.uuid4())


def client(port=55833, email="quote@example.test"):
    op = u.build_opener(u.ProxyHandler({}), u.HTTPCookieProcessor(jar.CookieJar()))
    csrf = ""

    def call(path="", body=None, key=None, method=None, want=200):
        req = u.Request(
            "http://127.0.0.1:" + str(port) + "/api/" + path,
            (json.dumps(body).encode() if body != None else None),
            {
                "Content-Type": "application/json",
                "X-CSRF-TOKEN": csrf,
                "Idempotency-Key": key or uid(),
            },
            method=method,
        )
        try:
            r = op.open(req, timeout=25)
        except urllib.error.HTTPError as e:
            r = e
        raw = r.read()
        if r.status not in (want if isinstance(want, list) else [want]):
            raise Exception((path, r.status, raw[:520].decode(errors="replace")))
        if want != 200 and r.status >= 400:
            return r.status
        return raw if raw.startswith(b"%PDF") else json.loads(raw) if raw else {}

    csrf = call("auth/csrf")["token"]
    session = call(
        "auth/login",
        dict(
            email=email,
            password="Qa!1" + Path("pw").read_text().strip(),
            rememberMe=False,
        ),
    )
    csrf = call("auth/csrf")["token"]
    return call


api = client()
opt = api("quotes/options")
c = api("customers?search=An&pageSize=10")["items"][0]
products = {p["sku"]: p for p in api("products?pageSize=20")["items"]}


def line(sku="BAG", qty=2):
    p = products[sku]
    return dict(
        name=p["name"],
        sku=sku,
        productId=p["id"],
        unit=p.get("unit") or "cái",
        price=p["salePrice"],
        quantity=qty,
        discount=0,
        warranty={"HP245": "12 tháng", "MOUSE": "6 tháng", "BAG": "Đổi lỗi 7 ngày"}[
            sku
        ],
        configuration={
            "HP245": "Ryzen 3 3250U · RAM 8 GB · SSD 256 GB · 14 inch FHD",
            "MOUSE": "Kết nối USB · màu đen",
            "BAG": "Ngăn chính có khóa kéo",
        }[sku],
    )


form = dict(
    customerId=c["id"],
    customer=c["fullName"],
    phone=c["phone"],
    contact="Phòng mua hàng",
    until=opt["until"],
    lines=[line(sku) for sku in ["HP245", "MOUSE", "BAG"]],
    discount=240000,
)


def save(f=form):
    return api("quotes", f)


def route(v):
    return "quotes/" + v["id"]


def pdf(v):
    return api("print/" + route(v) + "/revisions/" + v["revisionId"] + "/a4.pdf")


def step(v, target):
    return api(route(v) + "/status/" + target, dict(**v, reason="Tại quầy"))


def close(v, **kw):
    return dict(v, customerId=c["id"], accepted=True, deliver=False, paid=0) | kw
