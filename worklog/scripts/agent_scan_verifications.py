#!/usr/bin/env python3
"""Read-only look at the owner's part_verifications rows (evidence for G-S3b).

Usage: python3 -I agent_scan_verifications.py

Opens the owner's slop.db read-only (mode=ro) and prints:
  1. part_verifications: rows per (ok, reason) for the category reasons;
  2. for every ok = 0 "verified category" reason: which series (model_id prefix)
     the item was seen under, via listing_snapshots;
  3. the same for cpu_verifications / item_verifications;
  4. how many listings per series kind are stored as snapshots and how many of
     them are clean, to see what the wrong verdicts cost.
"""
import collections
import sqlite3

DB = "file:/home/z/my-project/work/appdata_extract/slop.db?mode=ro"


def q(con, sql, args=()):
    return con.execute(sql, args).fetchall()


def main():
    con = sqlite3.connect(DB, uri=True)
    cur = con.cursor()
    cur.execute("PRAGMA query_only = 1")

    print("== 1. part_verifications: category reasons (ok, reason, rows)")
    rows = q(con, """SELECT ok, reason, COUNT(*) FROM part_verifications
                     WHERE reason LIKE 'verified category:%'
                     GROUP BY ok, reason ORDER BY 3 DESC""")
    for ok, reason, n in rows:
        print(f"  ok={ok} n={n:5d} {reason}")
    print("  total rows:", q(con, "SELECT COUNT(*) FROM part_verifications")[0][0],
          " ok=1:", q(con, "SELECT COUNT(*) FROM part_verifications WHERE ok = 1")[0][0])

    print("\n== 1b. other ok = 0 reasons (top 15)")
    for reason, n in q(con, """SELECT reason, COUNT(*) FROM part_verifications WHERE ok = 0
                               GROUP BY reason ORDER BY 2 DESC LIMIT 15"""):
        print(f"  n={n:5d} {reason[:100]}")

    print("\n== 2. series the wrongly rejected items were seen under (model_id -> rows)")
    for reason in ("verified category: PC Laptops & Netbooks", "verified category: Monitors",
                   "verified category: Laptop Power Adapters/Chargers",
                   "verified category: Motherboards", "verified category: Power Supplies",
                   "verified category: Computer Cases"):
        print(f"  -- {reason}")
        rows = q(con, """SELECT s.model_id, s.source, s.flag, COUNT(DISTINCT s.item_id)
                         FROM part_verifications v
                         JOIN listing_snapshots s ON s.item_id = v.item_id
                         WHERE v.ok = 0 AND v.reason = ?
                         GROUP BY s.model_id, s.source, s.flag
                         ORDER BY 3 DESC LIMIT 12""", (reason,))
        for model_id, source, flag, n in rows:
            print(f"     {n:4d} items  {model_id:40s} {source:10s} flag={flag[:60]!r}")
        orphan = q(con, """SELECT COUNT(*) FROM part_verifications v
                           WHERE v.ok = 0 AND v.reason = ?
                             AND NOT EXISTS (SELECT 1 FROM listing_snapshots s WHERE s.item_id = v.item_id)""",
                      (reason,))[0][0]
        print(f"     (+{orphan} rows whose item is in no stored snapshot - rejected listings are not stored)")

    print("\n== 3. series id prefixes in listing_snapshots (rows, clean rows, distinct items)")
    for prefix, n, clean, items in q(con, """SELECT substr(model_id, 1, instr(model_id, '-') - 1) p,
                                            COUNT(*), SUM(CASE WHEN flag = '' THEN 1 ELSE 0 END),
                                            COUNT(DISTINCT model_id)
                                            FROM listing_snapshots GROUP BY p ORDER BY 2 DESC"""):
        print(f"  {prefix:12s} rows={n:6d} clean={clean:6d} series={items:4d}")

    print("\n== 3b. laptop / monitor / charger series: snapshot rows and clean rows")
    for prefix in ("laptop", "monitor", "charger", "mobo", "psu", "case", "cooler", "ram", "drive"):
        r = q(con, """SELECT COUNT(*), SUM(CASE WHEN flag = '' THEN 1 ELSE 0 END), COUNT(DISTINCT model_id)
                      FROM listing_snapshots WHERE model_id LIKE ?""", (prefix + "-%",))[0]
        print(f"  {prefix:8s} rows={r[0]:6d} clean={r[1] or 0:6d} series={r[2]}")

    print("\n== 4. cpu_verifications / item_verifications category reasons")
    for table in ("cpu_verifications", "item_verifications"):
        try:
            rows = q(con, f"SELECT ok, reason, COUNT(*) FROM {table} GROUP BY ok, reason ORDER BY 3 DESC LIMIT 12")
        except sqlite3.Error as ex:
            print(f"  {table}: {ex}")
            continue
        print(f"  -- {table}")
        for ok, reason, n in rows:
            print(f"     ok={ok} n={n:5d} {(reason or '')[:90]}")

    print("\n== 5. example items (laptops): title, price, series, verified reason")
    for item_id, title, price, total, model_id, reason in q(con, """
            SELECT s.item_id, s.title, s.price, s.total, s.model_id, v.reason
            FROM part_verifications v JOIN listing_snapshots s ON s.item_id = v.item_id
            WHERE v.ok = 0 AND v.reason = 'verified category: PC Laptops & Netbooks'
            ORDER BY s.total LIMIT 8"""):
        print(f"  {item_id} ${total} [{model_id}] {title[:70]} | {reason}")

    print("\n== 6. clean laptop snapshots that are ALSO cached as rejected")
    r = q(con, """SELECT COUNT(*) FROM listing_snapshots s JOIN part_verifications v ON v.item_id = s.item_id
                  WHERE s.flag = '' AND v.ok = 0""")[0][0]
    print("  clean snapshots whose item has an ok=0 verdict:", r)
    con.close()


if __name__ == "__main__":
    main()
