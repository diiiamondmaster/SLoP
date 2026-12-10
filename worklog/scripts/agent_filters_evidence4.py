"""Read-only evidence #4 for the filters engineer: stored specs of store listings.

Run:  python3 -I /home/z/my-project/scripts/agent_filters_evidence4.py [item needle ...]
"""
import sqlite3
import sys

DB = "file:/home/z/my-project/work/appdata_extract/slop.db?mode=ro"


def main():
    needles = sys.argv[1:] or ["3256811729780067", "3256813302585803", "3256811969992325"]
    con = sqlite3.connect(DB, uri=True)
    cur = con.cursor()
    print("scrape_specs rows:", cur.execute("SELECT COUNT(*) FROM scrape_specs").fetchone())
    print("snapshots with specs col non-empty:",
          cur.execute("SELECT COUNT(*) FROM listing_snapshots WHERE COALESCE(specs, '') <> ''").fetchone())
    cols = [r[1] for r in cur.execute("PRAGMA table_info(listing_snapshots)")]
    print("snapshot columns:", cols)
    for needle in needles:
        print("=" * 80)
        print(needle)
        for (src, item, specs, ts) in cur.execute(
                "SELECT source, item_id, specs, fetched_utc FROM scrape_specs WHERE item_id LIKE ?", ("%" + needle + "%",)):
            print("  scrape_specs:", src, item, ts)
            print("     ", specs[:1500])
        for row in cur.execute(
                "SELECT model_id, source, item_id, price, ship, total, flag, attrs, specs, condition FROM listing_snapshots WHERE item_id LIKE ? LIMIT 4",
                ("%" + needle + "%",)):
            print("  snapshot:", row)
    con.close()


if __name__ == "__main__":
    main()
