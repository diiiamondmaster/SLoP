#!/usr/bin/env python3
"""Read-only: scan_runs / api_call_log / listing liveness facts (G-S4, G-S7 evidence).

Usage: python3 -I agent_scan_scans.py
"""
import sqlite3

DB = "file:/home/z/my-project/work/appdata_extract/slop.db?mode=ro"


def main():
    con = sqlite3.connect(DB, uri=True)
    cur = con.cursor()
    cur.execute("PRAGMA query_only = 1")
    try:
        print("scan_runs columns:", [r[1] for r in cur.execute("PRAGMA table_info(scan_runs)")])
        print("rows by (finished, is_partial):")
        q = ("SELECT finished_at IS NOT NULL, COALESCE(is_partial, -1), COUNT(*), SUM(COALESCE(api_calls,0)) "
             "FROM scan_runs GROUP BY 1,2 ORDER BY 1,2")
        for fin, part, n, calls in cur.execute(q):
            print("  finished=%s is_partial=%s count=%s api_calls_sum=%s" % (fin, part, n, calls))
        print("last 12 scans:")
        q = ("SELECT id, started_at, finished_at, trigger_kind, models_ok, models_err, models_empty, api_calls, "
             "is_partial, substr(COALESCE(note,''),1,70) FROM scan_runs ORDER BY id DESC LIMIT 12")
        for row in cur.execute(q):
            print("  ", row)
        q = ("SELECT api_calls FROM scan_runs WHERE finished_at IS NOT NULL AND COALESCE(is_partial,0)=0 "
             "AND api_calls > 0 ORDER BY id DESC LIMIT 40")
        vals = sorted(r[0] for r in cur.execute(q))
        if vals:
            print("api_calls of the newest 40 finished whole scans: n=%d min=%s median=%s max=%s" % (
                len(vals), vals[0], vals[len(vals) // 2], vals[-1]))
        print("api_call_log per day (newest 12):")
        for ts, calls in cur.execute(
                "SELECT substr(ts_utc,1,10), SUM(calls) FROM api_call_log GROUP BY 1 ORDER BY 1 DESC LIMIT 12"):
            print("  ", ts, calls)
        print("snapshots by source:", cur.execute(
            "SELECT source, COUNT(*) FROM listing_snapshots GROUP BY source").fetchall())
        print("snapshots with an end_time:", cur.execute(
            "SELECT COUNT(*) FROM listing_snapshots WHERE end_time IS NOT NULL AND end_time <> ''").fetchone())
        print("price_points by source:", cur.execute(
            "SELECT source, COUNT(*) FROM price_points GROUP BY source").fetchall())
        print("listing_snapshots columns:", [r[1] for r in cur.execute("PRAGMA table_info(listing_snapshots)")])
    except Exception as ex:  # evidence script: report and stop, never guess
        print("query failed:", ex)
    finally:
        con.close()


if __name__ == "__main__":
    main()
