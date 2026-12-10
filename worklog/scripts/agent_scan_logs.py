#!/usr/bin/env python3
"""Summarise the owner's SLoP logs (read-only).

Usage:  python3 -I agent_scan_logs.py [--logs DIR] [--top N] [--examples N] [--quiet-shapes]

Prints:
  1. one line per log file (lines, first/last timestamp);
  2. the most common message shapes (numbers, titles, paths and ids replaced by
     placeholders) with their count per day;
  3. every line mentioning error / fail / warn / 429 / timeout / denied /
     exception (plus every ERROR / WARN line) with its count per day;
  4. scheduler / quota lines per day (the "daily budget spent" line and its
     repetition gap) and the web-store CAPTCHA / pause lines;
  5. AI review lines and the reason texts the model gave.

Nothing is written except to stdout. Values that look like credentials are
replaced by <redacted> before an example is printed.
"""
import argparse
import collections
import datetime as dt
import os
import re
import sys

HEADER = re.compile(r"^(\d{4}-\d{2}-\d{2}) (\d{2}:\d{2}:\d{2}) \[(\w+)\s*\] (.*)$")
NUM = re.compile(r"\d+(?:[.,]\d+)*")
FAULT_WORDS = re.compile(
    r"error|fail|warn|429|timeout|timed out|denied|exception", re.IGNORECASE)
SECRET = re.compile(
    r"(?i)\b(app\s?id|cert\s?id|client\s?id|client\s?secret|secret|token|bearer|"
    r"password|api\s?key|authorization)\b\s*[:=]?\s*[A-Za-z0-9\-_.+/=]{4,}")
LONG_ID = re.compile(r"\b[A-Za-z0-9\-_]{40,}\b")


def redact(text):
    text = SECRET.sub(lambda m: m.group(0).split("=")[0].split(":")[0] + "=<redacted>", text)
    return LONG_ID.sub("<id>", text)


def strip_trigger(text):
    """'quota-paced 14:00' -> 'quota-paced'; 'scheduled 08:00' -> 'scheduled'."""
    return re.sub(r"\s*\d{1,2}:\d{2}(\s*[AaPp][Mm])?$", "", text).strip()


def shape(msg):
    """Replace the variable parts of a message so equal shapes can be counted."""
    s = msg
    s = re.sub(r"%APPDATA%[^\s\"()]*", "<path>", s)
    s = re.sub(r"https?://\S+", "<url>", s)
    s = re.sub(r"[A-Za-z]:\\[^\s\"()]+", "<path>", s)

    # Per-target result lines start with two spaces: "  <target>: <result>".
    m = re.match(r"^(\s{2,})(.+?): (.*)$", s)
    if m and not s.lstrip().startswith(("AI ", "eBay ")):
        s = m.group(1) + "<target>: " + m.group(3)
        s = re.sub(r"\([^()]*\)\s*$", "(<listing>)", s)

    # "<target>: avg(lowest N) ... (listing title)" and its siblings.
    m = re.match(r"^(\s*)(.+?): (avg\(lowest \d+\)|no valid listings found\.|"
                 r"\d+ clean listings but none|0 clean, \d+ flagged)", s)
    if m:
        s = m.group(1) + "<target>: " + m.group(3) + s[m.end():]
        s = re.sub(r"\([^()]*\)\s*$", "(<listing>)", s)

    m = re.match(r"^(Scan started) \((.*)\)", s)
    if m:
        s = m.group(1) + " (" + strip_trigger(m.group(2)) + ")"
    m = re.match(r"^(Priority partial scan skipped: another scan is still running) \((.*)\)", s)
    if m:
        s = m.group(1) + " (" + strip_trigger(m.group(2)) + ")"

    # AI lines: the title and the model's reason vary; count the reason apart.
    m = re.match(r"^(AI promote|AI demote|AI recheck demoted|AI recheck promoted):?\s+(.*) \((.*)\)\s*$", s)
    if m:
        s = m.group(1) + ": <listing>"
    m = re.match(r"^((?:deep-verified|variation-listing|local-pickup-only) reject: )(.*?)( \((.*)\))?\s*$", s)
    if m:
        s = m.group(1) + "<listing>" + (" (<reason>)" if m.group(4) else "")

    # Web-store summaries: "(9 case searches, 0 listings, 2 mobo searches, ...)".
    s = re.sub(r"\((?:\d+ [a-z0-9\-]+ searches?, \d+ listings?,? ?)+\)",
               "(<per-search counts>)", s)
    s = re.sub(r'^(Web stores: \w+ a CAPTCHA on the search )"[^"]*"(.*)$', r"\1\"<query>\"\2", s)
    s = re.sub(r"\b\d{1,2}:\d{2}\s?[AaPp][Mm]\b", "<time>", s)
    if s.startswith("Local checker this scan: "):
        s = "Local checker this scan: <tally>"
    if " was not solved; it rests until" in s:
        s = re.sub(r"rests until .*? and then continues", "rests until <time> and then continues", s)
    return NUM.sub("<n>", s)


def parse_file(path):
    """Yield (date, time, level, message, continuation_lines) records."""
    records = []
    cur = None
    with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
        for raw in f:
            line = raw.rstrip("\r\n")
            m = HEADER.match(line)
            if m:
                cur = {"date": m.group(1), "time": m.group(2), "level": m.group(3),
                       "msg": m.group(4), "cont": 0}
                records.append(cur)
            elif cur is not None and line.strip():
                cur["cont"] += 1
    return records


def fmt_counter(counter, limit=60):
    """'a=3, b=1' - zero entries are dropped to keep the report short."""
    return ", ".join(f"{k}={v}" for k, v in sorted(counter.items()) if v)[:900]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--logs", default="/home/z/my-project/work/appdata_extract/logs")
    ap.add_argument("--top", type=int, default=45)
    ap.add_argument("--examples", type=int, default=1)
    ap.add_argument("--fault-top", type=int, default=80)
    ap.add_argument("--quiet-shapes", action="store_true",
                    help="skip section 2 (the common shapes)")
    args = ap.parse_args()

    files = sorted(f for f in os.listdir(args.logs) if f.lower().endswith(".log"))
    if not files:
        print("no .log files in", args.logs)
        return 1

    all_recs = []          # (file, record)
    print("######## 1. FILES")
    for name in files:
        recs = parse_file(os.path.join(args.logs, name))
        unparsed = 0
        for r in recs:
            all_recs.append((name, r))
        first = f"{recs[0]['date']} {recs[0]['time']}" if recs else "-"
        last = f"{recs[-1]['date']} {recs[-1]['time']}" if recs else "-"
        levels = collections.Counter(r["level"] for r in recs)
        print(f"{name}: {len(recs)} records, {first} .. {last}, levels {dict(levels)}")
    print(f"total records: {len(all_recs)}")

    def day_of(name, rec):
        m = re.search(r"(\d{8})", name)
        if m:
            d = m.group(1)
            return f"{d[0:4]}-{d[4:6]}-{d[6:8]}"
        return rec["date"]

    # ---- 2. shapes -------------------------------------------------------
    shapes = collections.defaultdict(lambda: {"n": 0, "days": collections.Counter(),
                                              "levels": collections.Counter(),
                                              "raw": collections.Counter(), "example": None})
    for name, r in all_recs:
        sh = shapes[shape(r["msg"])]
        sh["n"] += 1
        sh["days"][day_of(name, r)] += 1
        sh["levels"][r["level"]] += 1
        sh["raw"][r["msg"]] += 1
        if sh["example"] is None:
            sh["example"] = r["msg"]
    all_days = sorted({d for sh in shapes.values() for d in sh["days"]})

    if not args.quiet_shapes:
        print("\n######## 2. MOST COMMON MESSAGE SHAPES (count, distinct raw messages, per day)")
        print("days:", ", ".join(all_days))
        for i, (k, sh) in enumerate(sorted(shapes.items(), key=lambda kv: -kv[1]["n"])[:args.top], 1):
            print(f"{i:3d}. n={sh['n']:6d} raw={len(sh['raw']):5d} levels={dict(sh['levels'])} | {k}")
            print("       days: " + fmt_counter(collections.Counter(
                {d: sh["days"].get(d, 0) for d in all_days})))
    distinct = len(shapes)
    print(f"\ndistinct shapes: {distinct}")

    # ---- 3. faults -------------------------------------------------------
    print("\n######## 3. FAULT LINES (ERROR/WARN level or error|fail|warn|429|timeout|denied|exception)")
    faults = collections.defaultdict(lambda: {"n": 0, "days": collections.Counter(),
                                              "levels": collections.Counter(),
                                              "examples": [], "raw": collections.Counter()})
    for name, r in all_recs:
        if r["level"] in ("ERROR", "WARN") or FAULT_WORDS.search(r["msg"]):
            f = faults[shape(r["msg"])]
            f["n"] += 1
            f["days"][day_of(name, r)] += 1
            f["levels"][r["level"]] += 1
            f["raw"][r["msg"]] += 1
            if len(f["examples"]) < args.examples:
                f["examples"].append(f"{name} {r['date']} {r['time']} [{r['level']}] {redact(r['msg'])}")
    total_faults = sum(f["n"] for f in faults.values())
    print(f"fault records: {total_faults} in {len(faults)} shapes")
    for k, f in sorted(faults.items(), key=lambda kv: -kv[1]["n"])[:args.fault_top]:
        print(f"n={f['n']:6d} raw={len(f['raw']):4d} levels={dict(f['levels'])} | {k}")
        print("     days: " + fmt_counter(collections.Counter(
            {d: f["days"].get(d, 0) for d in all_days})))
        for ex in f["examples"]:
            print("     e.g. " + ex)

    # ---- 4. scheduler / quota lines --------------------------------------
    print("\n######## 4. SCHEDULER / QUOTA LINES PER DAY")
    sched = collections.OrderedDict([
        ("budget_spent", re.compile(r"Quota pacing: daily budget spent")),
        ("learning_wait", re.compile(r"Priority partials stay OFF until")),
        ("switch_to_partials", re.compile(r"Switching to priority-ranked partial scans")),
        ("partial_triggered", re.compile(r"Priority partial scan triggered")),
        ("partial_skipped", re.compile(r"Priority partial scan skipped")),
        ("quota_scan_triggered", re.compile(r"Quota-paced scan triggered")),
        ("scheduled_scan_skipped", re.compile(r"Scheduled scan skipped")),
        ("budget_exhausted_stop", re.compile(r"Scan stopped early: eBay API day budget is exhausted")),
        ("rate_limited_stop", re.compile(r"consecutive targets rate-limited")),
        ("scan_started", re.compile(r"Scan started \(")),
        ("scan_finished", re.compile(r"Scan finished: \d+ ok")),
        ("api_usage_today", re.compile(r"API usage today:")),
    ])
    for key, rx in sched.items():
        per_day = collections.Counter()
        stamps = collections.defaultdict(list)
        for name, r in all_recs:
            if rx.search(r["msg"]):
                d = day_of(name, r)
                per_day[d] += 1
                stamps[d].append(dt.datetime.fromisoformat(f"{r['date']}T{r['time']}"))
        line = "  ".join(f"{d}:{per_day.get(d, 0)}" for d in all_days) or "(none)"
        print(f"{key:24s} {line}")
        if key == "budget_spent":
            for d in all_days:
                ts = stamps.get(d, [])
                if not ts:
                    continue
                gaps = [(b - a).total_seconds() for a, b in zip(ts, ts[1:])]
                med = sorted(gaps)[len(gaps) // 2] if gaps else None
                print(f"    {d}: {len(ts)} lines, first {ts[0].time()} last {ts[-1].time()}, "
                      f"median gap {med}s, min {min(gaps) if gaps else None}s, max {max(gaps) if gaps else None}s")
    # how often the token of the "budget spent" line is the learning variant
    kinds = collections.Counter()
    for name, r in all_recs:
        if "Quota pacing: daily budget spent" in r["msg"]:
            kinds["learning (partials stay OFF)" if "stay OFF" in r["msg"] else
                  "final (no more scheduled scans)"] += 1
    print("budget_spent variants: " + fmt_counter(kinds))

    print("\n######## 4b. WEB-STORE LINES (CAPTCHA / rest / pass summaries)")
    web = collections.Counter()
    web_days = collections.defaultdict(collections.Counter)
    for name, r in all_recs:
        m = r["msg"]
        if m.startswith("Web stores:"):
            key = shape(m)
            if "CAPTCHA" in m or "rest" in m or "was not solved" in m:
                key = re.sub(r"^Web stores: (\w+) ", r"Web stores: \1 ", key)
            web[key] += 1
            web_days[key][day_of(name, r)] += 1
    for k, n in web.most_common(30):
        print(f"n={n:6d} | {k}")
        print("     days: " + fmt_counter(collections.Counter(
            {d: web_days[k].get(d, 0) for d in all_days})))

    # ---- 5. AI lines -----------------------------------------------------
    print("\n######## 5. AI REVIEW LINES")
    ai = collections.Counter()
    reasons = collections.Counter()
    for name, r in all_recs:
        m = re.match(r"^(AI promote|AI demote|AI recheck demoted|AI recheck promoted):?\s+(.*) \((.*)\)\s*$", r["msg"])
        if m:
            ai[m.group(1)] += 1
            reasons[(m.group(1), shape(m.group(3)))] += 1
        elif r["msg"].startswith(("Background AI re-check", "Built-in AI", "AI ", "AI model")):
            ai[shape(r["msg"])] += 1
    for k, n in ai.most_common(40):
        print(f"n={n:6d} | {k}")
    print("AI reasons (kind, reason shape):")
    for (kind, reason), n in reasons.most_common(25):
        print(f"  n={n:5d} | {kind} | {reason}")

    # ---- 6. scan trigger kinds -------------------------------------------
    print("\n######## 6. SCAN START LINES BY TRIGGER KIND")
    triggers = collections.Counter()
    trig_days = collections.defaultdict(collections.Counter)
    for name, r in all_recs:
        m = re.match(r"^Scan started \((.*?)\)", r["msg"])
        if m:
            t = strip_trigger(m.group(1))
            triggers[t] += 1
            trig_days[t][day_of(name, r)] += 1
    for k, n in triggers.most_common():
        print(f"n={n:6d} | {k} | " + fmt_counter(collections.Counter(
            {d: trig_days[k].get(d, 0) for d in all_days})))
    return 0


if __name__ == "__main__":
    sys.exit(main())
