"""Public, bounded capture + independent Decimal oracle. No Odoo code is executed."""
import datetime as dt
import hashlib
import json
import sys
import urllib.request
from decimal import Decimal, ROUND_DOWN
from pathlib import Path

DOC = "6ca47260e08600b4a8d8ad3676b27d299c204ad5"
CODE = "c15bbc7be570d80163bc73eb95ba89c00d17d3bf"
SOURCES = [
    ("odoo/documentation", DOC, "content/applications/sales/sales/products_prices/loyalty_discount.rst", "590c754db3f5d7214b6eaff71416819b28accb3f", "CC-BY-SA-4.0"),
    ("odoo/documentation", DOC, "LICENSE", "2d58298e6eda10e7204abb52722efbc840db2390", "CC-BY-SA-4.0"),
    ("odoo/odoo", CODE, "addons/loyalty/models/loyalty_rule.py", "48e0d2ca04cf6650930d5210a5d7410563c5cb14", "LGPL-3.0"),
    ("odoo/odoo", CODE, "addons/sale_loyalty/models/sale_order.py", "b252a2b3ae61bc14c644771a9740302ba0e7dd2a", "LGPL-3.0"),
    ("odoo/odoo", CODE, "addons/sale_loyalty/tests/test_program_rules.py", "4071ce69bd51ac378ba560d7729a849ba432ed82", "LGPL-3.0"),
    ("odoo/odoo", CODE, "addons/sale_loyalty/__manifest__.py", "eea61817aaefbc4185e9ac2436d302446c0f6874", "LGPL-3.0"),
]

def sha(b): return hashlib.sha256(b).hexdigest()
def save(p, x): p.write_text(json.dumps(x, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

def main():
    root, native = map(lambda x: Path(x).resolve(), sys.argv[1:3])
    root.mkdir(exist_ok=False)
    sources = []
    for n, (repo, rev, path, blob, license_name) in enumerate(SOURCES):
        url = f"https://raw.githubusercontent.com/{repo}/{rev}/{path}"
        req = urllib.request.Request(url, headers={"User-Agent": "RAG-Public-Benchmark/1 public-source-capture"})
        with urllib.request.urlopen(req, timeout=30) as response:
            if not response.url.startswith("https://raw.githubusercontent.com/"): raise ValueError("unexpected source host")
            raw = response.read(524289)
        if len(raw) > 524288: raise ValueError("source too large")
        if hashlib.sha1(b"blob " + str(len(raw)).encode() + b"\0" + raw).hexdigest() != blob: raise ValueError("pinned source blob changed")
        name = f"source-{n}.txt"
        (root / name).write_bytes(raw)
        sources.append(dict(file=name, url=url, citation=f"https://github.com/{repo}/blob/{rev}/{path}", revision=rev,
                            gitBlob=blob, sha256=sha(raw), bytes=len(raw), license=license_name, author="Odoo SA and contributors"))
    receipt = json.loads((native / "receipt.json").read_text(encoding="utf-8-sig"))
    if receipt["status"] != "Passed" or not all(p["closed"] for p in receipt["processes"]): raise ValueError("native capture incomplete")
    for row in json.loads((native / "hashes.json").read_text(encoding="utf-8-sig")):
        if sha((native / row["file"]).read_bytes()) != row["sha256"]: raise ValueError("native artifact changed")
    orders, lines = [], []
    for line in (native / "capture/orders.txt").read_text().splitlines():
        v = [x.strip() for x in line.split("|")]
        if v[0] == "ORDER": orders.append(dict(id=int(v[1]), date=dt.date(*map(int,v[2:5])).isoformat()))
        if v[0] == "LINE": lines.append(dict(order=int(v[1]), line=int(v[2]), quantity=v[3], price=v[4]))
    last = max(orders, key=lambda o: (o["date"], o["id"]))
    reference = (native / "capture/reference.txt").read_text().splitlines()
    r = next(l.split("|") for l in reference if l.startswith("LAST|"))
    if (last["id"], last["date"]) != (int(r[1]), dt.date(*map(int,r[2:5])).isoformat()): raise ValueError("independent native last differs")
    if "TIE|200" not in (native / "capture/tie.txt").read_text().splitlines(): raise ValueError("native tie missing")
    cases = []
    def case(name, mode, grant, qty, amount, purchases, tax="excl", empty=False):
        cases.append(dict(id=f"E{101+len(cases)}", name=name, mode=mode, grant=str(grant), minimumQty=str(qty), minimumAmount=str(amount),
                          taxMode=tax, purchases=purchases, noSportsOrders=empty))
    def buy(q="2", price="50", tax="0", product="A"): return [dict(product=product, quantity=q, price=price, tax=tax)]
    case("Cliente Pedido", "order", 5, 2, 100, [buy()])
    case("Cliente Moneda", "money", 2, 2, 100, [buy()])
    case("Cliente Unidad", "unit", 3, 2, 100, [buy()])
    case("Cantidad Insuficiente", "order", 5, 2, 100, [buy("1","100")])
    case("Importe Insuficiente", "order", 5, 2, 100, [buy("2","49.99")])
    case("Limite Exacto", "order", 7, 2, 100, [buy()])
    case("Fiscal Incluido", "order", 5, 2, 110, [buy("2","50","10")], "incl")
    case("Fiscal Excluido", "order", 5, 2, 110, [buy("2","50","10")], "excl")
    case("Varios Pedidos", "unit", 2, 2, 100, [buy(), buy("1","150"), buy("3","40")])
    case("Sin Pedidos", "order", 5, 1, 1, [], empty=True)
    case("Producto Ajeno", "unit", 3, 1, 1, [buy(product="B")])
    # Bench policy bridges unrelated public-rule purchases and Sports snapshot; never claimed as Odoo semantics.
    input_data = dict(version="public-points-input/1", synthetic=True, docRevision=DOC, codeRevision=CODE,
                      subset="Single eligible product A; no discounts, currency conversion, reward lines or split points; integer grants/results; tax mode as configured",
                      lastOrderPolicy="Sports2000 customer 1, known OrderDate, maximum (OrderDate, OrderNum); no paid/cancel filter",
                      amountPolicy="Nominal Qty*Price in benchmark USD; no claim of invoiced total, taxes, discounts or native currency",
                      orders=orders, lines=lines, cases=cases)
    save(root / "input.json", input_data)
    expected = []
    for c in cases:
        total = Decimal(0)
        for purchase in c["purchases"]:
            eligible = [p for p in purchase if p["product"] == "A"]
            quantity = sum((Decimal(p["quantity"]) for p in eligible), Decimal(0))
            net = sum((Decimal(p["quantity"])*Decimal(p["price"]) for p in eligible), Decimal(0))
            taxes = sum((Decimal(p["tax"]) for p in eligible), Decimal(0))
            if not eligible or quantity < Decimal(c["minimumQty"]) or net + (taxes if c["taxMode"] == "incl" else 0) < Decimal(c["minimumAmount"]): continue
            factor = Decimal(1) if c["mode"] == "order" else quantity if c["mode"] == "unit" else net+taxes
            total += (Decimal(c["grant"])*factor).quantize(Decimal("0.01"), rounding=ROUND_DOWN)
        if total != int(total): raise ValueError("outside integer consumer subset")
        nominal = sum((Decimal(x["quantity"])*Decimal(x["price"]) for x in lines if x["order"] == last["id"]), Decimal(0))
        expected.append(dict(id=c["id"], name=c["name"], points=int(total), last=None if c["noSportsOrders"] else last,
                             nominalCents=None if c["noSportsOrders"] else int(nominal*100)))
    save(root / "expected.json", dict(version="public-points-reference/1", oracle="Own Python Decimal from pinned documentation; native independent accumulator for last order; no RAG imports/results", cases=expected))
    for name in ("last-order.p",): (root/name).write_bytes((native/"source"/name).read_bytes())
    (root/"schema.df").write_bytes((native/"capture/catalog.df").read_bytes())
    freeze = dict(version="public-points-seal/1", frozenUtc=dt.datetime.now(dt.timezone.utc).isoformat(), sources=sources,
                  inputSha256=sha((root/"input.json").read_bytes()), referenceSha256=sha((root/"expected.json").read_bytes()),
                  ablSha256=sha((root/"last-order.p").read_bytes()), schemaSha256=sha((root/"schema.df").read_bytes()),
                  criterion="Before RAG: exact points, order ID/date and nominal cents for every case; valid original citations; no write claim; denied scope no data; any mismatch fails. Not general F2 acceptance.",
                  officialOdooSuiteExecuted=False, externalCodeExecuted=False, acceptsF2=False)
    save(root/"seal.json",freeze)
    print(json.dumps(dict(cases=len(cases), nativeOrders=len(orders), last=last, frozenUtc=freeze["frozenUtc"], inputSha256=freeze["inputSha256"], expected=expected)))

if __name__ == "__main__": main()
