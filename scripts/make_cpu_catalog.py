#!/usr/bin/env python3
"""Builds cpu_catalog.json from PassMark's CPU mega list (live scrape).

Only sockets the user asked for are tracked; the oldest sockets (LGA 1155/1150)
are capped to the models that still matter. CPUs with a PassMark multi score
under 1000 are never tracked (user spec). Scores are stored per user request:
multi-core and single-core, PassMark-calibrated, easy to swap for a better
metric later.
"""
import json
import re
import sys

# ---- curated socket list: (socket, brand, name, match-token used for PassMark lookup) ----
# Old sockets capped per user spec; modern sockets get the full deal-hunting range.
CPUS = {
    "LGA 1155": [
        ("Intel Core i5-2400", "Intel Core i5-2400"),
        ("Intel Core i5-2500K", "Intel Core i5-2500K"),
        ("Intel Core i5-3570", "Intel Core i5-3570"),
        ("Intel Core i5-3570K", "Intel Core i5-3570K"),
        ("Intel Core i7-2600", "Intel Core i7-2600"),
        ("Intel Core i7-2600K", "Intel Core i7-2600K"),
        ("Intel Core i7-2700K", "Intel Core i7-2700K"),
        ("Intel Core i7-3770", "Intel Core i7-3770"),
        ("Intel Core i7-3770K", "Intel Core i7-3770K"),
        ("Intel Xeon E3-1230", "Intel Xeon E3-1230"),
        ("Intel Xeon E3-1230 v2", "Intel Xeon E3-1230 v2"),
    ],
    # v3.2: LGA 1151 - the owner-requested new socket (6th-9th gen consumer + Xeon E3 v5/v6;
    # 8th/9th gen ride LGA 1151 v2 but the market, the listings and the search query all
    # say "1151" - one bucket). Every entry is far above the 1000-score floor.
    "LGA 1151": [
        ("Intel Core i3-8100", "Intel Core i3-8100"),
        ("Intel Core i5-6500", "Intel Core i5-6500"),
        ("Intel Core i5-6600K", "Intel Core i5-6600K"),
        ("Intel Core i5-7400", "Intel Core i5-7400"),
        ("Intel Core i5-7500", "Intel Core i5-7500"),
        ("Intel Core i5-7600K", "Intel Core i5-7600K"),
        ("Intel Core i5-8400", "Intel Core i5-8400"),
        ("Intel Core i5-8600K", "Intel Core i5-8600K"),
        ("Intel Core i5-9400F", "Intel Core i5-9400F"),
        ("Intel Core i5-9600K", "Intel Core i5-9600K"),
        ("Intel Core i7-6700", "Intel Core i7-6700"),
        ("Intel Core i7-6700K", "Intel Core i7-6700K"),
        ("Intel Core i7-7700", "Intel Core i7-7700"),
        ("Intel Core i7-7700K", "Intel Core i7-7700K"),
        ("Intel Core i7-8700", "Intel Core i7-8700"),
        ("Intel Core i7-8700K", "Intel Core i7-8700K"),
        ("Intel Core i7-9700", "Intel Core i7-9700"),
        ("Intel Core i7-9700K", "Intel Core i7-9700K"),
        ("Intel Core i9-9900K", "Intel Core i9-9900K"),
        ("Intel Xeon E3-1230 v5", "Intel Xeon E3-1230 v5"),
        ("Intel Xeon E3-1230 v6", "Intel Xeon E3-1230 v6"),
    ],
    "LGA 1150": [
        ("Intel Core i5-4460", "Intel Core i5-4460"),
        ("Intel Core i5-4590", "Intel Core i5-4590"),
        ("Intel Core i5-4690K", "Intel Core i5-4690K"),
        ("Intel Core i7-4770", "Intel Core i7-4770"),
        ("Intel Core i7-4770K", "Intel Core i7-4770K"),
        ("Intel Core i7-4790", "Intel Core i7-4790"),
        ("Intel Core i7-4790K", "Intel Core i7-4790K"),
        ("Intel Xeon E3-1231 v3", "Intel Xeon E3-1231 v3"),
    ],
    "LGA 1200": [
        ("Intel Core i3-10100", "Intel Core i3-10100"),
        ("Intel Core i3-10100F", "Intel Core i3-10100F"),
        ("Intel Core i5-10400", "Intel Core i5-10400"),
        ("Intel Core i5-10400F", "Intel Core i5-10400F"),
        ("Intel Core i5-10600K", "Intel Core i5-10600K"),
        # v3.2: the 11th-gen Rocket Lake half of the socket (same LGA 1200).
        ("Intel Core i5-11400", "Intel Core i5-11400"),
        ("Intel Core i5-11400F", "Intel Core i5-11400F"),
        ("Intel Core i7-11700K", "Intel Core i7-11700K"),
        ("Intel Core i9-11900K", "Intel Core i9-11900K"),
        ("Intel Core i7-10700", "Intel Core i7-10700"),
        ("Intel Core i7-10700K", "Intel Core i7-10700K"),
        ("Intel Core i9-10850K", "Intel Core i9-10850K"),
        ("Intel Core i9-10900", "Intel Core i9-10900"),
        ("Intel Core i9-10900K", "Intel Core i9-10900K"),
    ],
    "LGA 1700": [
        ("Intel Core i3-12100", "Intel Core i3-12100"),
        ("Intel Core i3-12100F", "Intel Core i3-12100F"),
        ("Intel Core i5-12400", "Intel Core i5-12400"),
        ("Intel Core i5-12400F", "Intel Core i5-12400F"),
        ("Intel Core i5-12600K", "Intel Core i5-12600K"),
        ("Intel Core i5-13400", "Intel Core i5-13400"),
        ("Intel Core i5-13400F", "Intel Core i5-13400F"),
        ("Intel Core i5-13600K", "Intel Core i5-13600K"),
        ("Intel Core i5-14600K", "Intel Core i5-14600K"),
        ("Intel Core i7-12700", "Intel Core i7-12700"),
        ("Intel Core i7-12700K", "Intel Core i7-12700K"),
        ("Intel Core i7-13700K", "Intel Core i7-13700K"),
        ("Intel Core i7-14700K", "Intel Core i7-14700K"),
        ("Intel Core i9-12900", "Intel Core i9-12900"),
        ("Intel Core i9-12900K", "Intel Core i9-12900K"),
        ("Intel Core i9-13900K", "Intel Core i9-13900K"),
        ("Intel Core i9-14900K", "Intel Core i9-14900K"),
    ],
    "LGA 1851": [
        ("Intel Core Ultra 5 245K", "Intel Core Ultra 5 245K"),
        ("Intel Core Ultra 7 265K", "Intel Core Ultra 7 265K"),
        ("Intel Core Ultra 9 285K", "Intel Core Ultra 9 285K"),
    ],
    "LGA 2011 (X79)": [
        ("Intel Core i7-3820", "Intel Core i7-3820"),
        ("Intel Core i7-3930K", "Intel Core i7-3930K"),
        ("Intel Core i7-3960X", "Intel Core i7-3960X"),
        ("Intel Core i7-4820K", "Intel Core i7-4820K"),
        ("Intel Core i7-4930K", "Intel Core i7-4930K"),
        # v3.2: the Ivy Bridge-E flagship was missing entirely.
        ("Intel Core i7-4960X", "Intel Core i7-4960X"),
        # v3.2: the v1 six-core workhorses and high-frequency SKUs.
        ("Intel Xeon E5-1620", "Intel Xeon E5-1620"),
        ("Intel Xeon E5-1650", "Intel Xeon E5-1650"),
        ("Intel Xeon E5-2620", "Intel Xeon E5-2620"),
        ("Intel Xeon E5-2630", "Intel Xeon E5-2630"),
        ("Intel Xeon E5-2640", "Intel Xeon E5-2640"),
        ("Intel Xeon E5-2650", "Intel Xeon E5-2650"),
        ("Intel Xeon E5-2660", "Intel Xeon E5-2660"),
        ("Intel Xeon E5-2667", "Intel Xeon E5-2667"),
        ("Intel Xeon E5-2670", "Intel Xeon E5-2670"),
        ("Intel Xeon E5-2680", "Intel Xeon E5-2680"),
        ("Intel Xeon E5-2687W", "Intel Xeon E5-2687W"),
        ("Intel Xeon E5-2690", "Intel Xeon E5-2690"),
        # v3.2: the ENTIRE Ivy Bridge-E v2 line was missing - the budget-x79
        # mainstays on the Chinese boards (every E5-26xx v2).
        ("Intel Xeon E5-1620 v2", "Intel Xeon E5-1620 v2"),
        ("Intel Xeon E5-1650 v2", "Intel Xeon E5-1650 v2"),
        ("Intel Xeon E5-2620 v2", "Intel Xeon E5-2620 v2"),
        ("Intel Xeon E5-2650 v2", "Intel Xeon E5-2650 v2"),
        ("Intel Xeon E5-2660 v2", "Intel Xeon E5-2660 v2"),
        ("Intel Xeon E5-2667 v2", "Intel Xeon E5-2667 v2"),
        ("Intel Xeon E5-2670 v2", "Intel Xeon E5-2670 v2"),
        ("Intel Xeon E5-2680 v2", "Intel Xeon E5-2680 v2"),
        ("Intel Xeon E5-2687W v2", "Intel Xeon E5-2687W v2"),
        ("Intel Xeon E5-2690 v2", "Intel Xeon E5-2690 v2"),
        ("Intel Xeon E5-2695 v2", "Intel Xeon E5-2695 v2"),
        ("Intel Xeon E5-2697 v2", "Intel Xeon E5-2697 v2"),
    ],
    "LGA 2011-3 (X99)": [
        ("Intel Core i7-5820K", "Intel Core i7-5820K"),
        ("Intel Core i7-5930K", "Intel Core i7-5930K"),
        ("Intel Core i7-6800K", "Intel Core i7-6800K"),
        ("Intel Core i7-6850K", "Intel Core i7-6850K"),
        ("Intel Core i7-6900K", "Intel Core i7-6900K"),
        ("Intel Xeon E5-1620 v3", "Intel Xeon E5-1620 v3"),
        ("Intel Xeon E5-1650 v3", "Intel Xeon E5-1650 v3"),
        ("Intel Xeon E5-2620 v3", "Intel Xeon E5-2620 v3"),
        ("Intel Xeon E5-2650 v3", "Intel Xeon E5-2650 v3"),
        ("Intel Xeon E5-2666 v3", "Intel Xeon E5-2666 v3"),
        ("Intel Xeon E5-2678 v3", "Intel Xeon E5-2678 v3"),
        ("Intel Xeon E5-2680 v3", "Intel Xeon E5-2680 v3"),
        ("Intel Xeon E5-2690 v3", "Intel Xeon E5-2690 v3"),
        ("Intel Xeon E5-2697 v3", "Intel Xeon E5-2697 v3"),
        ("Intel Xeon E5-2698 v3", "Intel Xeon E5-2698 v3"),
        ("Intel Xeon E5-2699 v3", "Intel Xeon E5-2699 v3"),
        ("Intel Xeon E5-2680 v4", "Intel Xeon E5-2680 v4"),
        ("Intel Xeon E5-2690 v4", "Intel Xeon E5-2690 v4"),
        ("Intel Xeon E5-2697 v4", "Intel Xeon E5-2697 v4"),
        ("Intel Xeon E5-2699 v4", "Intel Xeon E5-2699 v4"),
    ],
    "LGA 3647": [
        ("Intel Xeon Silver 4110", "Intel Xeon Silver 4110"),
        ("Intel Xeon Silver 4116", "Intel Xeon Silver 4116"),
        ("Intel Xeon Gold 5118", "Intel Xeon Gold 5118"),
        ("Intel Xeon Gold 5122", "Intel Xeon Gold 5122"),
        ("Intel Xeon Gold 6138", "Intel Xeon Gold 6138"),
        ("Intel Xeon Gold 6142", "Intel Xeon Gold 6142"),
        ("Intel Xeon Gold 6148", "Intel Xeon Gold 6148"),
        ("Intel Xeon Platinum 8160", "Intel Xeon Platinum 8160"),
    ],
    "AM4": [
        ("AMD Ryzen 3 1200", "AMD Ryzen 3 1200"),
        ("AMD Ryzen 3 1300X", "AMD Ryzen 3 1300X"),
        ("AMD Ryzen 5 1600", "AMD Ryzen 5 1600"),
        ("AMD Ryzen 5 2600", "AMD Ryzen 5 2600"),
        ("AMD Ryzen 5 3600", "AMD Ryzen 5 3600"),
        # v3.2: the two classic X SKUs the bucket was missing.
        ("AMD Ryzen 5 3600X", "AMD Ryzen 5 3600X"),
        ("AMD Ryzen 5 5500", "AMD Ryzen 5 5500"),
        ("AMD Ryzen 5 5600", "AMD Ryzen 5 5600"),
        ("AMD Ryzen 5 5600X", "AMD Ryzen 5 5600X"),
        ("AMD Ryzen 7 1700", "AMD Ryzen 7 1700"),
        ("AMD Ryzen 7 2700", "AMD Ryzen 7 2700"),
        ("AMD Ryzen 7 2700X", "AMD Ryzen 7 2700X"),
        ("AMD Ryzen 7 3700X", "AMD Ryzen 7 3700X"),
        ("AMD Ryzen 7 3800X", "AMD Ryzen 7 3800X"),
        ("AMD Ryzen 7 5700X", "AMD Ryzen 7 5700X"),
        ("AMD Ryzen 7 5800X", "AMD Ryzen 7 5800X"),
        ("AMD Ryzen 7 5800X3D", "AMD Ryzen 7 5800X3D"),
        ("AMD Ryzen 9 3900X", "AMD Ryzen 9 3900X"),
        ("AMD Ryzen 9 5900X", "AMD Ryzen 9 5900X"),
        ("AMD Ryzen 9 5950X", "AMD Ryzen 9 5950X"),
    ],
    "AM5": [
        ("AMD Ryzen 5 7500F", "AMD Ryzen 5 7500F"),
        ("AMD Ryzen 5 7600", "AMD Ryzen 5 7600"),
        ("AMD Ryzen 5 7600X", "AMD Ryzen 5 7600X"),
        ("AMD Ryzen 7 7700", "AMD Ryzen 7 7700"),
        ("AMD Ryzen 7 7700X", "AMD Ryzen 7 7700X"),
        ("AMD Ryzen 7 7800X3D", "AMD Ryzen 7 7800X3D"),
        ("AMD Ryzen 9 7900X", "AMD Ryzen 9 7900X"),
        ("AMD Ryzen 9 7950X", "AMD Ryzen 9 7950X"),
        ("AMD Ryzen 5 9600X", "AMD Ryzen 5 9600X"),
        ("AMD Ryzen 7 9700X", "AMD Ryzen 7 9700X"),
        ("AMD Ryzen 7 9800X3D", "AMD Ryzen 7 9800X3D"),
        ("AMD Ryzen 9 9950X", "AMD Ryzen 9 9950X"),
        ("AMD Ryzen 9 9950X3D", "AMD Ryzen 9 9950X3D"),
    ],
    "sTR4 (X399)": [
        ("AMD Threadripper 1900X", "AMD Ryzen Threadripper 1900X"),
        ("AMD Threadripper 1920", "AMD Ryzen Threadripper 1920"),
        ("AMD Threadripper 1920X", "AMD Ryzen Threadripper 1920X"),
        ("AMD Threadripper 1950X", "AMD Ryzen Threadripper 1950X"),
        ("AMD Threadripper 2920X", "AMD Ryzen Threadripper 2920X"),
        ("AMD Threadripper 2950X", "AMD Ryzen Threadripper 2950X"),
        ("AMD Threadripper 2970WX", "AMD Ryzen Threadripper 2970WX"),
        ("AMD Threadripper 2990WX", "AMD Ryzen Threadripper 2990WX"),
    ],
}


def norm(s):
    # PassMark names carry "@ 3.40GHz" suffixes on Intel entries; our lookups don't.
    s = re.sub(r"\s*@\s*[\d.]+\s*GHz$", "", s, flags=re.I)
    return re.sub(r"\s+", " ", s).strip().lower()


def main():
    # Scores scraped from the PassMark multithread + single-thread chart pages
    # (the old single mega-list page only carries Intel rows now).
    import json as _json
    data = _json.load(open(sys.argv[1] if len(sys.argv) > 1 else "/tmp/passmark.json"))
    multi, single = data["multi"], data["single"]
    bench = {}
    for name, m in multi.items():
        if name in single:
            bench[norm(name)] = (name, m, single[name])

    models = []
    missing = []
    for socket, entries in CPUS.items():
        for (name, lookup) in entries:
            key = norm(lookup)
            if key not in bench:
                missing.append(name)
                continue
            _, multi, single = bench[key]
            if multi < 1000:
                missing.append(f"{name} (multi {multi} < 1000)")
                continue
            brand = "Intel" if "Intel" in name or "Xeon" in name else "AMD"
            models.append({
                "id": None,  # filled below
                "brand": brand,
                "name": name,
                "socket": socket,
                "passmarkMulti": multi,
                "passmarkSingle": single,
                "searchQuery": name.replace("Intel ", "").replace("AMD ", "")
                                  .replace("Core ", "").strip(),
            })

    # stable ids from the name
    def make_id(name):
        s = name.replace("Intel ", "").replace("AMD ", "").replace("Core ", "").replace("Xeon ", "").strip()
        s = re.sub(r"[^A-Za-z0-9]+", "-", s).strip("-").lower()
        return f"cpu-{s}"

    for m in models:
        m["id"] = make_id(m["name"])

    ids = [m["id"] for m in models]
    assert len(ids) == len(set(ids)), "duplicate ids"

    out = {"schemaVersion": 1, "models": models}
    with open(sys.argv[2] if len(sys.argv) > 2 else "cpu_catalog.json", "w") as f:
        json.dump(out, f, indent=1)
    print(f"catalog: {len(models)} CPUs across {len(CPUS)} sockets")
    if missing:
        print("MISSING/BELOW-FLOOR:")
        for m in missing:
            print("  -", m)


if __name__ == "__main__":
    main()
