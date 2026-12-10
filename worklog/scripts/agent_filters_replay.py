"""Read-only "database replay" for the filters engineer.

Applies a candidate title rule (a Python regex, case-insensitive - the .NET
counterpart uses the same syntax for the patterns used here) to every distinct
title stored in the owner's database and shows which ones it would hit, with
the series they were stored under and whether they were clean. Used to check a
new reject/flag rule against real titles before it is written in C#.

Run:
  python3 -I /home/z/my-project/scripts/agent_filters_replay.py --models mobo- --pattern '\bcombos?\b'
  python3 -I /home/z/my-project/scripts/agent_filters_replay.py --source aliexpress,newegg --models psu- --pattern 'pico'
  (add --all to list every match, not only the first 60)
"""
import argparse
import re
import sqlite3

DB = "file:/home/z/my-project/work/appdata_extract/slop.db?mode=ro"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--models", default="", help="comma list of model_id prefixes ('' = all)")
    ap.add_argument("--exclude-models", default="", help="comma list of model_id prefixes to skip")
    ap.add_argument("--source", default="", help="comma list of sources (default all)")
    ap.add_argument("--pattern", required=True)
    ap.add_argument("--and-not", default="", help="skip titles this regex matches (the OLD rule: shows only the new hits)")
    ap.add_argument("--all", action="store_true")
    ap.add_argument("--limit", type=int, default=60)
    a = ap.parse_args()

    prefixes = [p for p in a.models.split(",") if p]
    excl = [p for p in a.exclude_models.split(",") if p]
    sources = [s for s in a.source.split(",") if s]
    rx = re.compile(a.pattern, re.I)
    old = re.compile(a.and_not, re.I) if a.and_not else None

    con = sqlite3.connect(DB, uri=True)
    cur = con.cursor()
    rows = cur.execute(
        """SELECT model_id, source, MIN(total), MAX(total), COUNT(*), SUM(flag = ''),
                  MIN(title), MIN(flag)
           FROM listing_snapshots
           GROUP BY model_id, source, title""").fetchall()
    con.close()

    hits = []
    scanned = 0
    for model, source, lo, hi, n, clean, title, flag in rows:
        if prefixes and not any(model.startswith(p) for p in prefixes):
            continue
        if any(model.startswith(p) for p in excl):
            continue
        if sources and source not in sources:
            continue
        scanned += 1
        if rx.search(title or "") and not (old and old.search(title or "")):
            hits.append((model, source, lo, hi, n, clean, title, flag))

    print(f"scanned {scanned} distinct (model, source, title) rows; pattern hits {len(hits)}")
    models = {}
    for h in hits:
        models[h[0]] = models.get(h[0], 0) + 1
    print("per model:", ", ".join(f"{m}={c}" for m, c in sorted(models.items())))
    for model, source, lo, hi, n, clean, title, flag in hits[: (len(hits) if a.all else a.limit)]:
        print(f"  [{model} | {source}] ${lo}-{hi} n={n} clean={clean} :: {title[:150]}")
        if flag:
            print(f"        flag: {flag[:120]}")


if __name__ == "__main__":
    main()
