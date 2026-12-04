#!/usr/bin/env python3
"""Build /tmp/passmark.json (multi + single maps) from scraped PassMark pages.

Sources (scraped to /tmp):
  cpu_list.html         - PassMark "CPU List" table: name | CPU Mark | single | ... (Intel)
  high_end_cpus.html    - chart <li> rows: prdname + count(=CPU Mark)
  common_cpus.html      - mid-range chart (AMD + Intel multi)
  low_end_cpus.html     - low-end chart (multi)
  single.html           - single-thread ratings list (all brands)

Intel names get multi+single from cpu_list; AMD names get multi from the chart
pages and single from single.html. Output keyed by exact PassMark name; the
catalog generator's norm() strips "@ x.xGHz" suffixes at lookup time.
"""
import re
import json

multi = {}
single = {}

# 1) cpu_list.php table: <tr><td><a ...>NAME</a></td><td>MULTI</td><td>SINGLE</td>...
html = open('/tmp/cpu_list.html', encoding='utf-8', errors='replace').read()
n_rows = 0
for m in re.finditer(
        r'<td><a href="/cpu_lookup\.php\?cpu=[^"]*">([^<]+)</a></td>'
        r'<td>([\d,]+)</td><td>([\d,]+)</td>', html):
    name, mult, sing = m.group(1).strip(), int(m.group(2).replace(',', '')), int(m.group(3).replace(',', ''))
    if mult > 0 and sing > 0:
        multi[name] = mult
        single[name] = sing
        n_rows += 1
print(f'cpu_list.php: {n_rows} rows (multi+single)')

# 2) chart pages (AMD multi + anything missing)
for p in ('/tmp/high_end_cpus.html', '/tmp/common_cpus.html', '/tmp/low_end_cpus.html'):
    h = open(p, encoding='utf-8', errors='replace').read()
    got = 0
    for m in re.finditer(r'<span class="prdname">([^<]+)</span>.*?<span class="count">([\d,]+)</span>', h):
        name, score = m.group(1).strip(), int(m.group(2).replace(',', ''))
        if score > 0 and name not in multi:
            multi[name] = score
            got += 1
    print(f'{p}: +{got} multi rows')

# 3) single.html - single-thread ratings
h = open('/tmp/single.html', encoding='utf-8', errors='replace').read()
got = 0
for m in re.finditer(
        r'<td><a href="/cpu_lookup\.php\?cpu=[^"]*">([^<]+)</a></td><td>([\d,]+)</td>', h):
    name, score = m.group(1).strip(), int(m.group(2).replace(',', ''))
    if score > 0 and name not in single:
        single[name] = score
        got += 1
print(f'single.html: +{got} single rows (total {len(single)})')

json.dump({"multi": multi, "single": single}, open('/tmp/passmark.json', 'w'))
print(f'passmark.json written: {len(multi)} multi, {len(single)} single')
