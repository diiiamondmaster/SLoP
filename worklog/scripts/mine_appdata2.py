"""Mine the owner's real SLoP database, pass 2 (read-only).

Usage: python3 -I scripts/mine_appdata2.py <slop.db> <kicked.db> <logs dir>
Prints listing titles, series ids, prices, flags and log message shapes - never settings or keys.
"""
import collections
import glob
import os
import re
import sqlite3
import sys

db = sqlite3.connect(f"file:{sys.argv[1]}?mode=ro", uri=True)
kicked_path = sys.argv[2]
logs_dir = sys.argv[3]
SINCE = "2026-12-03"


def sec(t):
    print("\n######## " + t)


def kind(mid):
    return mid.split("-")[0] if mid else "?"


sec("MODEL COUNTS BY PREFIX (price_points, all time)")
c = collections.Counter(kind(r[0]) for r in db.execute("select distinct model_id from price_points"))
print(c.most_common())

sec("LATEST PRICE POINT PER PART SERIES: series | avgLow3 | low1 total | found/valid | low1 title")
latest = {}
for r in db.execute("select model_id, ts, avg_low3_total, low1_total, listings_found, listings_valid, low1_title, low1_condition, source from price_points order by ts"):
    latest[r[0]] = r
parts = [r for r in latest.values() if kind(r[0]) not in ("gpu", "cpu", "?", "rtx", "gtx", "rx")]
print("part series with a price point:", len(parts))
for r in sorted(parts, key=lambda r: r[0]):
    print(f"{r[0]} | avg {r[2]} | low {r[3]} | {r[4]}/{r[5]} | {r[8]} | {str(r[7])[:12]} | {str(r[6])[:110]}")

sec("PART SERIES WITH NO VALID LISTING EVER")
never = collections.defaultdict(lambda: [0, 0])
for r in db.execute("select model_id, listings_found, listings_valid from price_points"):
    never[r[0]][0] += 1
    never[r[0]][1] += (r[2] or 0)
dead = sorted(m for m, (n, v) in never.items() if v == 0)
print(len(dead), "of", len(never), "series never recorded a valid listing:", dead[:120])

sec("CHEAPEST 2 CLEAN SNAPSHOTS PER PART SERIES SINCE " + SINCE + " (likely junk)")
clean = collections.defaultdict(list)
for r in db.execute(f"select model_id, total, title, source, condition, seller from listing_snapshots where ts >= ? and (flag is null or flag = '') order by total", (SINCE,)):
    if kind(r[0]) in ("gpu", "cpu", "rtx", "gtx", "rx"):
        continue
    if len(clean[r[0]]) < 2:
        clean[r[0]].append(r)
for m in sorted(clean):
    for r in clean[m]:
        print(f"{m} | {r[1]} | {r[3]} | {str(r[4])[:14]} | {str(r[2])[:120]}")

sec("CHEAPEST 2 CLEAN SNAPSHOTS PER GPU/CPU MODEL SINCE " + SINCE)
gc = collections.defaultdict(list)
for r in db.execute(f"select model_id, total, title, source, condition from listing_snapshots where ts >= ? and (flag is null or flag = '') order by total", (SINCE,)):
    if len(gc[r[0]]) < 2:
        gc[r[0]].append(r)
for m in sorted(gc):
    for r in gc[m]:
        print(f"{m} | {r[1]} | {r[3]} | {str(r[4])[:14]} | {str(r[2])[:120]}")

sec("FLAG REASON COUNTS (all snapshots)")
fl = collections.Counter(r[0] for r in db.execute("select flag from listing_snapshots where flag is not null and flag <> ''"))
for k, v in fl.most_common(45):
    print(v, "|", k)

sec("SNAPSHOT TOTALS BY SOURCE / FLAGGED SHARE")
for r in db.execute("select source, sum(case when flag is null or flag='' then 1 else 0 end), sum(case when flag is not null and flag<>'' then 1 else 0 end), count(distinct model_id) from listing_snapshots group by source"):
    print(r)

sec("SCAN RUNS: trigger, count, avg api calls, avg models_ok, avg models_err, avg models_empty, avg minutes, partial")
rows = db.execute("select trigger_kind, count(*), avg(api_calls), avg(models_ok), avg(models_err), avg(models_empty), avg((julianday(finished_at)-julianday(started_at))*1440), sum(is_partial) from scan_runs group by trigger_kind").fetchall()
for r in rows:
    print(r)
print("--- last 12 runs")
for r in db.execute("select started_at, finished_at, trigger_kind, models_ok, models_err, models_empty, api_calls, is_partial, substr(note,1,120) from scan_runs order by id desc limit 12"):
    print(r)
print("--- runs with errors (note / counts), newest 25")
for r in db.execute("select started_at, trigger_kind, models_err, models_empty, api_calls, substr(note,1,160) from scan_runs where models_err > 0 order by id desc limit 25"):
    print(r)

sec("API CALL LOG: per day and kind")
for r in db.execute("select substr(ts_utc,1,10), kind, sum(calls), count(*) from api_call_log group by 1,2 order by 1,2"):
    print(r)

sec("DEAL ALERTS (35)")
for r in db.execute("select model_id, total, baseline, pct_below, substr(title,1,110) from deal_alerts order by id"):
    print(r)

sec("AI VERDICTS")
print(collections.Counter((r[0], r[3]) for r in db.execute("select verdict, title_hash, verdict, model from ai_verdicts")).most_common(12))
print(collections.Counter(r[0] for r in db.execute("select action from ai_recheck_log")).most_common(10) if db.execute("select count(*) from ai_recheck_log").fetchone()[0] else "no recheck rows")

sec("VERIFICATION TABLES: ok / reason")
for t in ("item_verifications", "part_verifications", "cpu_verifications"):
    print(t, collections.Counter((r[0], str(r[1])[:70]) for r in db.execute(f"select ok, reason from {t}")).most_common(14))

sec("TARGET STATS: never changed / never scanned")
print(collections.Counter(r[0] for r in db.execute("select kind from target_stats")).most_common())
print("scans==0:", db.execute("select count(*) from target_stats where scans = 0").fetchone()[0], " changes==0:", db.execute("select count(*) from target_stats where changes = 0").fetchone()[0])
print([r[0] for r in db.execute("select target_id from target_stats where changes = 0 limit 80")])

sec("KICKED LIST (what the owner removed by hand)")
k = sqlite3.connect(f"file:{kicked_path}?mode=ro", uri=True)
for r in k.execute("select * from kicked_listings"):
    d = dict(zip([c[1] for c in k.execute("pragma table_info('kicked_listings')")], r))
    keep = {kk: d.get(kk) for kk in ("model_id", "category", "total", "title", "reason", "kick_reason", "note", "kicked_at") if kk in d}
    print(keep)

sec("LOG MESSAGE SHAPES (numbers -> N), top 70, all files")
shapes = collections.Counter()
for f in sorted(glob.glob(os.path.join(logs_dir, "*.log"))):
    with open(f, "r", errors="replace") as fh:
        for line in fh:
            m = re.match(r"^\[?[0-9\-: .T+Z]{8,25}\]?\s*", line)
            body = line[m.end():] if m else line
            body = re.sub(r"\d+(\.\d+)?", "N", body.strip())
            body = re.sub(r"[0-9a-f]{8,}", "H", body)
            shapes[body[:150]] += 1
for s, n in shapes.most_common(70):
    print(n, "|", s)

sec("LOG LINES WITH error / fail / warn / 429 / denied / timeout (shapes)")
err = {s: n for s, n in shapes.items() if re.search(r"error|fail|warn|429|denied|timeout|exception|retry|abort", s, re.I)}
for s, n in sorted(err.items(), key=lambda kv: -kv[1])[:60]:
    print(n, "|", s)
