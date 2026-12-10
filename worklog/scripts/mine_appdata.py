"""Mine the owner's real SLoP database for evidence (read-only).

Usage: python3 -I scripts/mine_appdata.py <path-to-slop.db> <path-to-kicked.db>
Prints only listing titles, series ids, prices and flags - never settings or keys.
"""
import sqlite3
import sys
from collections import Counter, defaultdict

db = sqlite3.connect(f"file:{sys.argv[1]}?mode=ro", uri=True)
db.row_factory = sqlite3.Row
kicked_path = sys.argv[2] if len(sys.argv) > 2 else None


def cols(table):
    return [r[1] for r in db.execute(f"pragma table_info('{table}')")]


def section(title):
    print("\n" + "=" * 8 + " " + title + " " + "=" * 8)


for t in [r[0] for r in db.execute("select name from sqlite_master where type='table' order by name")]:
    print(t, cols(t))

section("PRICE POINTS PER KIND")
pp_cols = cols("price_points")
print("price_points columns:", pp_cols)
series_col = "series_id" if "series_col" in [] else ("series_id" if "series_id" in pp_cols else pp_cols[0])


def is_part(sid):
    return isinstance(sid, str) and sid.split("-")[0] in (
        "ram", "drv", "psu", "mobo", "cooler", "case", "charger", "mon", "laptopgrp", "acc", "paste", "wifi", "fan",
        "argb", "zip", "cable", "heatsink")


rows = db.execute(f"select * from price_points").fetchall()
kinds = Counter()
for r in rows:
    sid = r[series_col]
    kinds[sid.split("-")[0] if isinstance(sid, str) else "?"] += 1
print(kinds.most_common())

section("LOWEST PRICE POINTS (parts): id, avg-low-3, low1 total, low1 title")
want = [c for c in ["series_id", "model_id", "avg_low3", "low1_total", "low1_title", "low1_item_id", "source", "updated_at", "trend_usd"] if c in pp_cols]
low_title = "low1_title" if "low1_title" in pp_cols else None
for r in rows:
    sid = r[series_col]
    if not is_part(sid):
        continue
    d = {c: r[c] for c in want}
    print(d)

section("SNAPSHOT VERDICTS")
sn_cols = cols("listing_snapshots")
print("listing_snapshots columns:", sn_cols)
verdict_col = next((c for c in sn_cols if c in ("verdict", "is_clean", "clean", "status")), None)
print("verdict col:", verdict_col)
if verdict_col:
    print(Counter(r[0] for r in db.execute(f"select {verdict_col} from listing_snapshots")).most_common())

section("CLEAN SNAPSHOTS PER SERIES (parts) - lowest 3 titles each")
if "listing_snapshots" in [r[0] for r in db.execute("select name from sqlite_master where type='table'")]:
    clean_expr = f"{verdict_col} in ('clean','CLEAN',1)" if verdict_col else "1=1"
    per = defaultdict(list)
    q = f"select * from listing_snapshots where {clean_expr}"
    for r in db.execute(q):
        d = dict(r)
        sid = d.get("series_id") or d.get("model_id") or ""
        if is_part(sid):
            per[sid].append(d)
    print("series with clean snapshots:", len(per))
    for sid in sorted(per):
        lst = sorted(per[sid], key=lambda d: d.get("total") or d.get("total_usd") or 1e9)
        print(f"\n{sid}: {len(lst)} clean")
        for d in lst[:3]:
            keep = {k: d.get(k) for k in ("title", "total", "total_usd", "price", "shipping", "attrs", "specs", "source", "flag_reason", "reject_reason") if d.get(k) not in (None, "")}
            print("   ", keep)

section("FLAG REASONS (parts)")
flag_col = next((c for c in sn_cols if c in ("flag_reason", "flags")), None)
if flag_col:
    c1 = Counter()
    for r in db.execute(f"select series_id, {flag_col} from listing_snapshots where {flag_col} is not null and {flag_col}<>''"):
        if is_part(r[0]):
            c1[r[1]] += 1
    for k, v in c1.most_common(40):
        print(v, "|", k)

section("REJECT REASONS (parts)")
rej_col = next((c for c in sn_cols if c in ("reject_reason",)), None)
if rej_col:
    c2 = Counter()
    for r in db.execute(f"select series_id, {rej_col} from listing_snapshots where {rej_col} is not null and {rej_col}<>''"):
        if is_part(r[0]):
            c2[r[1]] += 1
    for k, v in c2.most_common(40):
        print(v, "|", k)
    print("(empty reject reasons:", sum(1 for r in db.execute(f"select series_id, {rej_col} from listing_snapshots") if is_part(r[0]) and not r[1]), ")")

section("GPU FLAGS / REJECTS")
if flag_col:
    g1 = Counter(r[0] for r in db.execute(f"select {flag_col} from listing_snapshots where {flag_col} is not null and {flag_col}<>''"))
    print("GPU+all flag reasons:", g1.most_common(25))
if rej_col:
    g2 = Counter(r[0] for r in db.execute(f"select {rej_col} from listing_snapshots where {rej_col} is not null and {rej_col}<>''"))
    print("all reject reasons:", g2.most_common(25))

section("KICKED LIST")
if kicked_path:
    try:
        k = sqlite3.connect(f"file:{kicked_path}?mode=ro", uri=True)
        k.row_factory = sqlite3.Row
        for (n,) in k.execute("select name from sqlite_master where type='table'"):
            print(n, [r[1] for r in k.execute(f"pragma table_info('{n}')")], k.execute(f"select count(*) from '{n}'").fetchone()[0])
            for r in k.execute(f"select * from '{n}' limit 400"):
                d = dict(r)
                keep = {kk: d[kk] for kk in d if kk.lower() in ("item_id", "title", "reason", "model_id", "series_id", "kicked_at", "price", "total", "source")}
                print("  ", keep)
    except Exception as e:  # noqa: BLE001
        print("kicked db:", e)
