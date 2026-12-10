"""Read-only evidence #3 for the filters engineer: stored titles per series.

Run:  python3 -I /home/z/my-project/scripts/agent_filters_evidence3.py [model_id ...]
Prints every distinct title stored for a series with its source, price range,
clean count and flag - to see what a series really contains before a rule change.
"""
import sqlite3
import sys

DB = "file:/home/z/my-project/work/appdata_extract/slop.db?mode=ro"


def main():
    models = sys.argv[1:] or ["mobo-lga-2011"]
    con = sqlite3.connect(DB, uri=True)
    cur = con.cursor()
    for model in models:
        rows = cur.execute(
            """SELECT source, MIN(total), MAX(total), COUNT(*), SUM(flag = ''),
                      MIN(title), MIN(flag), MIN(attrs), MIN(url)
               FROM listing_snapshots WHERE model_id = ?
               GROUP BY source, title ORDER BY MIN(total)""",
            (model,),
        ).fetchall()
        print("=" * 100)
        print("MODEL:", model, "distinct titles:", len(rows))
        for source, lo, hi, n, clean, title, flag, attrs, url in rows:
            print(f"  [{source}] ${lo}-{hi} n={n} clean={clean} :: {title[:140]}")
            if flag:
                print(f"        flag: {flag[:150]}")
            if attrs:
                print(f"        attrs: {attrs[:160]}")
            if url:
                print(f"        url: {url[:120]}")
    con.close()


if __name__ == "__main__":
    main()
