from qa import *
from decimal import Decimal
from datetime import datetime, timezone, timedelta
import traceback

second = client(email="second@example.test")
other = client(email="other@example.test")
limited = client(email="limited@example.test")
legacy = client(55834)
assert sql("select current_database()") == "quotes_web_test"


def counts():
    return [
        sql('select count(*) from "' + x + '"')
        for x in (
            "Customers",
            "SalesInvoices",
            "Payments",
            "FinancialLedgerEntries",
            "StockMovements",
            "SalesInventoryReservations",
            "RevenueEvents",
            "BotMessages",
        )
    ] + [sql('select sum("UsedCount") from "Vouchers"')]


def conv(v, call=api, key=None, want=200, **kw):
    return call(route(v) + "/convert", close(v, **kw), key, want=want)


def linked(v):
    return sql(
        'select count(*) from "QuoteConversions" where "QuoteId"=\'' + v["id"] + "'"
    )


def moneytest(inv):
    return sql(
        'select sum("Amount") from "PaymentSalesAllocations" where "SalesInvoiceId"=\''
        + inv
        + "'"
    )


def rev(inv):
    return sql(
        'select count(*),coalesce(sum("Amount"),0) from "RevenueEvents" where "SalesInvoiceId"=\''
        + inv
        + "'"
    )


def rewind(v):
    return api(route(v))


def simple(**kw):
    return save(dict(form, lines=[line()], discount=0) | kw)


def pdfpath(v):
    return "print/" + route(v) + "/revisions/" + v["revisionId"] + "/a4.pdf"


def race(f, g):
    with concurrent.futures.ThreadPoolExecutor(2) as pool:
        a, b = pool.submit(f), pool.submit(g)
        return a.result(), b.result()


def deliver(inv, paid, wrong=False, nextday=False):
    path = "sales/" + inv
    o = api(path + "/delivery-options")
    r = o["rows"][0]
    serials = r["available"][:2]
    if wrong:
        serials[1] = serials[0]
    at = (datetime.now(timezone.utc) + timedelta(days=int(nextday))).isoformat()
    return api(
        path + "/deliver",
        dict(
            lines=[dict(salesInvoiceLineId=r["lineId"], serialNumbers=serials)],
            concurrencyToken=o["concurrencyToken"],
            deliveredAtUtc=at,
            payments=[dict(method="Cash", amount=paid, paidAtUtc=at)] if paid else [],
        ),
        want=[400, 409] if wrong else 200,
    )


def t01():
    sql("""update "Vouchers" set "UsedCount"=0 where "Code"='QA1'""")
    before = counts()
    v = simple(
        customerId=None, customer="Chưa có hồ sơ", phone="0900000999", voucher="QA1"
    )
    assert pdf(v)[:4] == b"%PDF"
    step(v, "Issued")
    assert counts() == before


def t02():
    v = save()
    a = step(v, "Issued")
    x = pdf(v)
    for price in [200000, 240000]:
        vv = api(
            route(v) + "/revisions",
            dict(form, token=a["token"], discount=price, reason="Cập nhật số lượng"),
        )
        a = step(vv, "Issued")
    assert pdf(v) == x and len(rewind(v)["versions"]) == 3
    conv(v, want=409)
    a = step(dict(vv, token=a["token"]), "Accepted")
    conv(dict(vv, token=a["token"]), accepted=False)
    assert linked(v) == "1"


def t03():
    v = simple()
    api(route(v) + "/conversion-preview", v)
    sql(
        'update "QuoteVersions" set "Until"=current_date-1 where "Id"=\''
        + v["revisionId"]
        + "'"
    )
    conv(v, want=409)
    assert rewind(v)["status"] == "Expired" and linked(v) == "0"
    api(route(v) + "/revisions", dict(form, token=v["token"], reason="Gia hạn"))


def product(col, value):
    sql('update "Products" set "' + col + '"=' + value + " where \"Sku\"='BAG'")


def t04():
    v = simple()
    try:
        product("SalePrice", "181000")
        assert api(route(v) + "/conversion-preview", v)["changed"]
        conv(v, want=409)
        quote = simple()
        review = api(route(quote) + "/conversion-preview", quote)
        conv(quote, priceReview=review["priceReview"], priceReason="Giữ giá đã báo")
        product("Name", "'Khác'")
        conv(v, want=409, priceReason="test")
        assert linked(v) == "0"
    finally:
        product("Name", "'Túi chống sốc 14 inch'")
        product("SalePrice", "180000")


def t05():
    v = simple(lines=[line("BAG", 2), line("BAG", 2)])
    try:
        product("Sku", "'BAG2'")
        conv(v, want=409)
    finally:
        sql("""update "Products" set "Sku"='BAG' where "Sku"='BAG2'""")
    n = sql("""select "StockQuantity" from "Products" where "Sku"='BAG'""")
    base = simple()
    inv = conv(base)["invoiceId"]
    try:
        product("StockQuantity", "5")
        sql(f"""insert into "SalesInventoryReservations" ("CompanyId","Id","SalesInvoiceId","SalesInvoiceLineId","ProductId","Quantity","Status","ReservedAtUtc","CreatedAtUtc","UpdatedAtUtc","IsDeleted")
   select "CompanyId",gen_random_uuid(),"SalesInvoiceId","Id","ProductId",2,'Active',now(),now(),now(),false from "SalesInvoiceLines" where "SalesInvoiceId"='{inv}'""")
        conv(v, want=409)
        assert linked(v) == "0"
    finally:
        sql(
            f"""update "SalesInventoryReservations" set "Status"='Released' where "SalesInvoiceId"='{inv}'"""
        )
        product("StockQuantity", n)


def t06():
    v = simple()
    key = uid()
    before = counts()
    a, b = race(
        lambda: conv(v, key=key, want=[200, 409]),
        lambda: conv(v, call=second, want=[200, 409]),
    )
    assert (a == 409) != (b == 409) and linked(v) == "1"
    assert int(counts()[1]) == int(before[1]) + 1
    v = simple()
    key = uid()
    a = conv(v, key=key)
    assert a["invoiceId"] == conv(v, key=key)["invoiceId"]
    conv(v, key=key, want=409, paid=2)
    conv(v, want=409)
    assert linked(v) == "1"


def t07():
    v = simple(customerId=None)
    for code in ["MTL", "QOTHER"]:
        cid = sql(
            f"""select c."Id" from "Customers" c join "Companies" co on co."Id"=c."CompanyId" where co."Code"='{code}' and c."Code"='TEST-B'"""
        )
        if code == "QOTHER":
            conv(v, customerId=cid, want=409)
    conv(v, customerId=uid(), want=409)
    conv(v)
    assert linked(v) == "1"


def direct(voucher=None):
    return dict(
        type="Sale",
        customerId=c["id"],
        customerName=c["fullName"],
        customerPhone=c["phone"],
        lines=[
            dict(
                productId=line()["productId"],
                quantity=2,
                unitPrice=180000,
                warrantyPeriod="Đổi lỗi 7 ngày",
            )
        ],
        voucherCode=voucher,
        payments=[],
        salesOrderStatus="Confirmed",
        settlementMode="PayLater",
        saleWizard=True,
    )


def t08():
    sql("""update "Vouchers" set "UsedCount"=0 where "Code"='QA1'""")
    v = simple(voucher="QA1")
    pdf(v)

    def used():
        return sql("""select "UsedCount" from "Vouchers" where "Code"='QA1'""")

    assert used() == "0"
    a, b = race(
        lambda: conv(v, want=[200, 400, 409]),
        lambda: second("sales", direct("QA1"), want=[201, 400, 409]),
    )
    assert int(isinstance(a, dict)) + int(isinstance(b, dict)) == 1 and used() == "1", (
        a,
        b,
    )


def t09():
    def stock():
        return Decimal(
            sql("""select "StockQuantity" from "Products" where "Sku"='HP245'""")
        )

    n = stock()
    v = save()
    conv(v, deliver=True, paid=v["total"], received=True, method="Cash", want=409)
    inv = conv(v)["invoiceId"]
    assert stock() == n
    deliver(inv, 20000000, True)
    assert stock() == n
    deliver(inv, 20000000)
    assert stock() == n - 2


def t10():
    assert not legacy("quotes/options")["later"]
    lp = legacy("products?pageSize=10")["items"]
    lc = legacy("customers?pageSize=10")["items"][0]
    l = line("HP245")
    l["productId"] = next(p["id"] for p in lp if p["sku"] == "HP245")
    v = legacy("quotes", dict(form, lines=[l], customerId=lc["id"]))
    for now in [False, True]:
        conv(
            v,
            call=legacy,
            customerId=lc["id"],
            deliver=now,
            paid=v["total"],
            received=True,
            method="Cash",
            want=409,
        )
    assert not legacy(route(v)).get("invoiceId")
    l = line()
    l["productId"] = next(p["id"] for p in lp if p["sku"] == "BAG")
    v = legacy("quotes", dict(form, lines=[l], customerId=lc["id"]))
    key = uid()
    args = dict(
        call=legacy,
        customerId=lc["id"],
        deliver=True,
        paid=v["total"],
        received=True,
        method="Cash",
        key=key,
    )
    assert conv(v, **args)["invoiceId"] == conv(v, **args)["invoiceId"]


def t11():
    v = save()
    v = api(route(v) + "/revisions", dict(form, token=v["token"], reason="Chốt giá"))
    inv = conv(v, paid=2000000, method="Cash", received=True)["invoiceId"]
    assert Decimal(moneytest(inv)) == 2000000 and rev(inv) == "0|0"
    deliver(inv, 18000000, nextday=True)
    days = sql(
        f"""select ("EffectiveAtUtc" at time zone 'Asia/Ho_Chi_Minh')::date,sum("Amount") from "PaymentSalesAllocations" where "SalesInvoiceId"='{inv}' group by 1 order by 1"""
    )
    print("days", days, rev(inv))
    assert (
        len(days.splitlines()) == 2
        and Decimal(moneytest(inv)) == 20000000
        and rev(inv) == "1|20000000.00"
    )


def t12():
    v = simple()
    conv(v, deliver=True, want=400)
    conv(
        v,
        deliver=True,
        due=(datetime.now(timezone.utc) + timedelta(days=3)).isoformat(),
        debtReason="Kiểm thử",
        call=limited,
        want=403,
    )
    inv = conv(
        v,
        deliver=True,
        due=(datetime.now(timezone.utc) + timedelta(days=3)).isoformat(),
        debtReason="Khách hẹn thanh toán",
    )["invoiceId"]
    assert not moneytest(inv) and rev(inv) == "1|360000.00"


def t13():
    sql("""update "Vouchers" set "UsedCount"=0 where "Code"='QA1'""")
    v = simple(voucher="QA1")
    before = counts()
    sql(
        f"""alter table "QuoteConversions" add constraint test_fault check ("QuoteId"<>'{v["id"]}')"""
    )
    try:
        conv(
            v,
            paid=v["total"],
            received=True,
            method="Cash",
            deliver=True,
            want=[400, 409, 500],
        )
    finally:
        sql('alter table "QuoteConversions" drop constraint test_fault')
    assert linked(v) == "0" and counts() == before and rewind(v)["status"] == "Draft"
    conv(v, paid=v["total"], received=True, method="Cash", deliver=True)


def t14():
    v = simple()
    key = uid()
    inv = conv(v, key=key)["invoiceId"]
    before = counts()
    for i in range(2):
        data = api("print/sales/" + inv + "/a4.pdf")
        assert data.startswith(b"%PDF")
        if i == 0:
            try:
                raise IOError("printer offline")
            except IOError:
                pass
    assert counts() == before and conv(v, key=key)["invoiceId"] == inv


def t15():
    v = simple()
    inv = conv(v)["invoiceId"]
    api("sales/" + inv + "/cancel", dict(reason="Hủy thử"))
    assert rewind(v)["invoiceId"] == inv
    conv(v, want=409)


def t16():
    for n in [1, 10, 30]:
        v = simple(
            lines=[
                dict(
                    line(),
                    configuration=f"Dòng {i + 1:02} · Máy tính văn phòng, thiết kế đồ họa và lập trình, cấu hình tiếng Việt đầy đủ, ổ cứng 512 GB và RAM 16 GB",
                )
                for i in range(n)
            ]
        )
        step(v, "Issued")
        Path(f"test{n}.pdf").write_bytes(pdf(v))


def t17():
    v = simple()
    other(route(v), want=404)
    other(pdfpath(v), want=404)
    other(route(v) + "/conversion-preview", v, want=404)
    assert not other("quotes")["items"]


def t18():
    v = simple()
    a, b = race(lambda: conv(v), lambda: second("sales", direct(), want=201))
    assert a["number"] != b["number"]


def t19():
    v = simple()
    before = counts()
    api(route(v) + "/conversion-preview", v)
    limited(route(v) + "/conversion-preview", v, want=403)
    conv(v, call=limited, want=403)
    conv(v, accepted=False, want=409)
    assert before == counts() and rewind(v)["status"] == "Draft"


def t20():
    v = save()
    inv = conv(v, paid=v["total"], method="Cash", received=True)["invoiceId"]
    assert rev(inv) == "0|0"
    deliver(inv, 0)
    assert Decimal(moneytest(inv)) == 20000000 and rev(inv) == "1|20000000.00"


def t21():
    v = simple()
    Path("draft.pdf").write_bytes(pdf(v))
    a = step(v, "Issued")
    orig = pdf(v)
    Path("issued.pdf").write_bytes(orig)
    assert not any(e["action"] == "Sent" for e in rewind(v)["history"])
    step(dict(v, token=a["token"]), "Sent")
    try:
        product("SalePrice", "200000")
        assert (
            pdf(v) == orig
            and sum(e["action"] == "Sent" for e in rewind(v)["history"]) == 1
        )
    finally:
        product("SalePrice", "180000")


failed = []
for i in sys.argv[1:] or range(1, 22):
    try:
        globals()[f"t{int(i):02}"]()
        print(i, "OK", flush=True)
    except Exception:
        failed.append(i)
        print(i, "FAIL", flush=True)
        traceback.print_exc()


if failed:
    raise SystemExit(1)
