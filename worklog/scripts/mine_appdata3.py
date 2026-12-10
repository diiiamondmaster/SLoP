"""Mine the owner's real SLoP database, pass 3 (read-only): evidence for specific filter defects.

Usage: python3 -I scripts/mine_appdata3.py <slop.db>
"""
import collections
import re
import sqlite3
import sys

db = sqlite3.connect(f"file:{sys.argv[1]}?mode=ro", uri=True)
NOW = "2026-12-10T04"
SINCE = "2026-12-03"


def sec(t):
    print("\n######## " + t)


sec("0. END TIME / TS SAMPLES")
for r in db.execute("select ts, end_time, source, total, flag from listing_snapshots order by id desc limit 3"):
    print(r)

sec("1. SUSPICIOUS TITLES THAT WERE STORED AS CLEAN (since " + SINCE + ")")
PATS = [
    ("bare LCD panel", r"LCD Screen|LM\d{3}[A-Z]{2,}|^Original .*Panel|Replacement Panel"),
    ("E3-1200 in a board title", r"E3-1200"),
    ("pico / DC-DC / NUC power supply", r"Pico|DC-DC|DC Input|\bNUC"),
    ("paste cleaner / remover", r"ArctiClean|Cleaner|Remover|Purifier"),
    ("see pictures", r"SEE PICT|see photos?|see pics|SEEPIC|\*SEE\b"),
    ("no power supply wording", r"\bNo PS\b|no power|No AC\b|no adapter|Power Supply Not|w/o (charger|power|adapter)|without (charger|power|adapter)"),
    ("mini PCIe / M.2 card in wifi-pcie", r"MPCIe|M\.2|NGW|NGFF"),
    ("bundle wording", r"Portable Monitor|\+ Monitor|Bundle|\bplus\b.*\b(cooler|fan|keyboard|mouse)|w/ .*(cooler|keyboard|mouse)|\+ .*(cooler|keyboard|mouse|headset)"),
    ("blade / server appliance board", r"Blade|\bUCS\b|ProLiant|PowerEdge"),
    ("board+CPU combo wording", r"With For\b.*CPU|\+ ?E5-?\d|\bCPU (not|isn't) included|w/ CPU|with CPU|CPU included"),
    ("multi-size paste", r"\d{2,4}\s?g\s?/\s?\d{2,4}\s?g|\d{3,4}\s?(g|gram)"),
    ("splitter / hub in cable-ext", r"Splitter|\bHub\b"),
    ("mining board", r"\bBTC\b|[Mm]ining"),
    ("phone charger wording", r"iPhone|Phone Charger|\bphone\b|Telescopic|Retractable"),
    ("short M.2 stick", r"\b2230\b|\b2242\b"),
    ("unknown-brand SSD", r"Fanxiang|KingSpec|OSCOO|Bestoss|Timetec|GUDGA|Hajaan|Acer N7000"),
    ("mixed brands RAM", r"Mixed Brand|mixed brands|Multi-?Brand|various brands"),
    ("multi-size monitor", r"\d{2}(\.\d)?\s?inch.*\b\d{2}(\.\d)?\b(?!\s?(gb|hz|p|w))"),
    ("GB in wrong place / capacity words", r"\bTested\b"),
]
for label, pat in PATS:
    rows = db.execute(
        f"select model_id, total, source, end_time, title from listing_snapshots where ts >= ? and (flag is null or flag='') and regexp_like(title, ?) order by total limit 8",
        (SINCE, pat)).fetchall() if False else []
    got = []
    for r in db.execute(f"select model_id, total, source, end_time, title from listing_snapshots where ts >= ? and (flag is null or flag='') order by total", (SINCE,)):
        if re.search(pat, r[4], re.I):
            got.append(r)
        if len(got) >= 6:
            break
    print(f"\n--- {label}: first matches")
    for r in got:
        print(f"{r[0]} | {r[1]} | {r[2]} | end {str(r[3])[:16]} | {r[4][:170]}")

sec("2. LATEST PRICE POINT VS CHEAPEST LIVE CLEAN SNAPSHOT (all sources)")
latest = {}
for r in db.execute("select model_id, ts, low1_total, avg_low3_total, source, listings_found, listings_valid from price_points order by ts"):
    latest[r[0]] = r
live = collections.defaultdict(lambda: 1e18)
live_src = {}
for r in db.execute(f"select model_id, total, source from listing_snapshots where (flag is null or flag='') and end_time > ?", (NOW,)):
    if r[1] < live[r[0]]:
        live[r[0]] = r[1]
        live_src[r[0]] = r[2]
worse = []
for m, r in latest.items():
    lt = r[2]
    if lt and live[m] < lt * 0.95 and live_src.get(m) != r[4]:
        worse.append((m, lt, r[4], round(live[m], 2), live_src.get(m), round((lt - live[m]) / lt * 100)))
print("series with a latest point:", len(latest), "| series where a LIVE clean snapshot from another source is >5% cheaper than the latest low:", len(worse))
for w in sorted(worse, key=lambda x: -x[5])[:70]:
    print(w)
print("--- latest point source by kind")
k = collections.Counter((m.split("-")[0], r[4]) for m, r in latest.items())
print(sorted(k.items(), key=lambda kv: (kv[0][0], -kv[1]))[:80])

sec("3. QUOTA BY CATEGORY (target_stats: kind -> targets, scans, calls)")
agg = collections.defaultdict(lambda: [0, 0, 0])
for tid, kind, scans, calls in db.execute("select target_id, kind, scans, calls from target_stats"):
    a = agg[kind]
    a[0] += 1
    a[1] += scans or 0
    a[2] += calls or 0
for kind, a in sorted(agg.items(), key=lambda kv: -kv[1][2]):
    print(kind, a)

sec("4. LAPTOP SEARCH YIELD (latest price points)")
f = v = n = 0
for m, r in latest.items():
    if m.startswith("laptop-"):
        n += 1
        f += r[5] or 0
        v += r[6] or 0
print(f"{n} laptop series: listings found {f}, valid {v} ({(v / f * 100 if f else 0):.1f}%)")
print("--- all series: found vs valid by prefix")
fv = collections.defaultdict(lambda: [0, 0, 0])
for m, r in latest.items():
    a = fv[m.split("-")[0]]
    a[0] += 1
    a[1] += r[5] or 0
    a[2] += r[6] or 0
for p, a in sorted(fv.items(), key=lambda kv: -(kv[1][1] - kv[1][2])):
    print(f"{p}: series {a[0]}, found {a[1]}, valid {a[2]}")

sec("5. EBAY FLAGGED SHARE BY PREFIX")
sh = collections.defaultdict(lambda: [0, 0])
for m, fl in db.execute("select model_id, flag from listing_snapshots where source='ebay'"):
    a = sh[m.split("-")[0]]
    a[1] += 1
    if fl:
        a[0] += 1
for p, a in sorted(sh.items(), key=lambda kv: -(kv[1][0] / kv[1][1] * 100)):
    print(f"{p}: flagged {a[0]} of {a[1]} ({a[0] / a[1] * 100:.0f}%)")

sec("6. PRICE POINTS WITH avg_low3 NONE (fewer than 3 clean) by prefix")
nn = collections.Counter(m.split("-")[0] for m, r in latest.items() if r[3] is None)
print(nn.most_common())
