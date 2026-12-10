"""Read-only sanity check of the GPU and CPU catalogs (G-F5).

Run:  python3 -I /home/z/my-project/scripts/agent_filters_g5check.py
Prints duplicate ids / names, empty fields and zero or negative numeric fields.
"""
import collections
import json

BASE = "/home/z/my-project/work/wt-filters/src/SLoP/Core/Data/"

for name in ("gpu_catalog.json", "cpu_catalog.json"):
    with open(BASE + name, encoding="utf-8") as f:
        data = json.load(f)
    print("==", name, "top-level keys:", list(data.keys()))
    for key, val in data.items():
        if not isinstance(val, list) or not val or not isinstance(val[0], dict):
            continue
        ids = collections.Counter(str(m.get("id")) for m in val)
        print(" list", key, "rows", len(val), "duplicate ids:", [i for i, c in ids.items() if c > 1])
        keys = collections.Counter(k for m in val for k in m.keys())
        print(" keys:", dict(keys))
        for m in val:
            for k, v in m.items():
                if v is None or v == "" or v == [] or v == {}:
                    print("  EMPTY", m.get("id"), k)
                elif isinstance(v, (int, float)) and not isinstance(v, bool) and v <= 0:
                    print("  ZERO/NEG", m.get("id"), k, v)
        names = collections.Counter(str(m.get("name", "")).lower() for m in val)
        print(" duplicate names:", [n for n, c in names.items() if c > 1][:10])
        queries = collections.Counter(str(m.get("searchQuery", "")).lower() for m in val)
        print(" duplicate search queries:", [n for n, c in queries.items() if c > 1][:10])
