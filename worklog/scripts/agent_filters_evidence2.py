"""Read-only evidence #2 for the filters engineer: timestamps + per-model context.

Run:  python3 -I /home/z/my-project/scripts/agent_filters_evidence2.py
"""
import sqlite3
import sys

DB = "file:/home/z/my-project/work/appdata_extract/slop.db?mode=ro"


def q(cur, sql, args=()):
    return cur.execute(sql, args).fetchall()


def main():
    con = sqlite3.connect(DB, uri=True)
    cur = con.cursor()
    print("runs:", q(cur, "SELECT MIN(ts), MAX(ts) FROM listing_snapshots"))
    for needle in ["X11SSW-4TF", "Cisco UCS B200 M5", "LM270WQ4", "24 inch 144hz monitor 27",
                   "Eluktronics RP-15 G2", "Complete WorkingAMD RYZEN5 2600", "7265NGW"]:
        rows = q(cur, """SELECT model_id, source, DATE(ts), COUNT(*), SUM(flag = '')
                         FROM listing_snapshots WHERE title LIKE ?
                         GROUP BY model_id, source, DATE(ts) ORDER BY ts""", ("%" + needle + "%",))
        print("=" * 80)
        print(needle)
        for r in rows:
            print("   ", r)
    con.close()


if __name__ == "__main__":
    main()
