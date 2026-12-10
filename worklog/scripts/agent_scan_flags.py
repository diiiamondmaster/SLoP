#!/usr/bin/env python3
"""Read-only: the distinct flag clauses the owner's database holds (G-S1 evidence).

Usage: python3 -I agent_scan_flags.py

listing_snapshots.flag is a '; '-joined list. Every clause is printed with its
row count so the price-safety / wording split in ScanService can be checked
against real data (a missing clause would let the AI clear a price flag).
"""
import collections
import re
import sqlite3

DB = "file:/home/z/my-project/work/appdata_extract/slop.db?mode=ro"


def main():
    con = sqlite3.connect(DB, uri=True)
    cur = con.cursor()
    cur.execute("PRAGMA query_only = 1")
    rows = cur.execute("SELECT flag, COUNT(*) FROM listing_snapshots WHERE flag <> '' GROUP BY flag").fetchall()
    clauses = collections.Counter()
    joined = collections.Counter()
    for flag, n in rows:
        parts = [p.strip() for p in flag.split(";") if p.strip()]
        joined[len(parts)] += n
        for p in parts:
            # numbers vary per listing: keep the wording, replace the digits
            clauses[re.sub(r"\d+(?:[.,]\d+)*", "<n>", p)] += n
    print(f"distinct flag strings: {len(rows)}; rows with a flag: {sum(n for _, n in rows)}")
    print("clauses per flagged row:", dict(sorted(joined.items())))
    print(f"distinct clause shapes: {len(clauses)}")
    for c, n in clauses.most_common(120):
        print(f"{n:6d}  {c[:150]}")

    print("\n-- ai_verdicts: models, verdict shapes")
    for model, n in cur.execute("SELECT model, COUNT(*) FROM ai_verdicts GROUP BY model ORDER BY 2 DESC"):
        print(f"{n:6d}  {model}")
    import json
    shapes = collections.Counter()
    for (v,) in cur.execute("SELECT verdict FROM ai_verdicts"):
        try:
            d = json.loads(v)
            shapes[(d.get("IsThePart"), d.get("Confidence"))] += 1
        except Exception:
            shapes[("unparsable", v[:40])] += 1
    for k, n in shapes.most_common(12):
        print(f"{n:6d}  IsThePart={k[0]} Confidence={k[1]}")
    con.close()


if __name__ == "__main__":
    main()
