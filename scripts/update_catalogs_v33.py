#!/usr/bin/env python3
"""v3.3 catalog data update (one-shot, checked into the repo for provenance):

1. GPU catalog: adds `steelNomad` - the official UL Solutions median
   "3DMark Steel Nomad DX12 Graphics Score" per model (fetched 2026-12-04 via
   scripts/fetch_steel_nomad.py - the same source the Time Spy numbers were
   fact-checked against). Merge policy, documented in docs/PERF_SCORES.md:
     - UL publishes one page per base model; VRAM variants within 6% Time Spy
       of each other share the family median (RX 570/580 4-8GB, RX 5500 XT,
       RTX 3080 10/12GB - both within 5%).
     - Cut-down variants well below the family median (GTX 1060 3GB, RTX 3050
       6GB, RTX 3060 8GB) and models with no UL page (GT 1030, Titan X Maxwell,
       GTX 1630, both 4060 Tis, RX 6400) get 0 = no median -> the score's
       zero-trap guard falls back to Time Spy alone.

2. CPU catalog: adds the CGS/MTS scoring spec columns to all 173 models -
     cores (physical, P+E on hybrids), llcMb (L3), memType, tdpW, ccd -
   spec values from Intel ARK / AMD product pages, cross-checked against
   cpubenchmark.net listings (the same fact-check standard the v3.2 catalog
   pass used).

TDP note: Intel 12th-14th gen and Arrow Lake use the maximum turbo power
(PL2/MTP) - the number the build wizard's PSU sizing actually needs.
"""
import json
import collections

GPU = "../src/GPUScout/Core/Data/gpu_catalog.json"
CPU = "../src/GPUScout/Core/Data/cpu_catalog.json"

# ---------------- Steel Nomad medians (UL Solutions, 2026-12-04) ----------------
SN = {
    "gt-1030": None, "gtx-1050": 113, "gtx-1050-ti": 309,
    "gtx-1060-3gb": None, "gtx-1060-6gb": 803,
    "gtx-1070": 1339, "gtx-1070-ti": 1467, "gtx-1080": 1631, "gtx-1080-ti": 2225,
    "titan-x-maxwell": None, "titan-xp": 2403,
    "gtx-1630": None, "gtx-1650": 320, "gtx-1650-super": 323,
    "gtx-1660": 1046, "gtx-1660-super": 1246, "gtx-1660-ti": 1307,
    "rtx-2060": 1703, "rtx-2060-super": 1984, "rtx-2070": 2094, "rtx-2070-super": 2383,
    "rtx-2080": 2558, "rtx-2080-super": 2727, "rtx-2080-ti": 3497, "titan-rtx": 3829,
    "rtx-3050-8gb": 1338, "rtx-3050-6gb": None,
    "rtx-3060-8gb": None, "rtx-3060-12gb": 1978, "rtx-3060-ti": 2691,
    "rtx-3070": 3182, "rtx-3070-ti": 3501,
    "rtx-3080-10gb": 4442, "rtx-3080-12gb": 4442, "rtx-3080-ti": 5092,
    "rtx-3090": 5112, "rtx-3090-ti": 5763,
    "rtx-4060": 2309, "rtx-4060-ti-8gb": None, "rtx-4060-ti-16gb": None,
    "rtx-4070": 3845, "rtx-4070-super": 4650, "rtx-4070-ti": 5040, "rtx-4070-ti-super": 5588,
    "rtx-4080": 6585, "rtx-4080-super": 6621, "rtx-4090": 9225,
    "rx-570-4gb": 883, "rx-570-8gb": 883, "rx-580-4gb": 1004, "rx-580-8gb": 1004,
    "rx-590": 1079, "rx-vega-56": 1514, "rx-vega-64": 1675, "radeon-vii": 2318,
    "rx-5500-xt-4gb": 1023, "rx-5500-xt-8gb": 1023, "rx-5600-xt": 1663,
    "rx-5700": 1852, "rx-5700-xt": 2114,
    "rx-6400": None, "rx-6500-xt": 343,
    "rx-6600": 1486, "rx-6600-xt": 1792, "rx-6650-xt": 1853,
    "rx-6700-xt": 2424, "rx-6750-xt": 2539,
    "rx-6800": 3181, "rx-6800-xt": 3669, "rx-6900-xt": 4055, "rx-6950-xt": 4217,
    "rx-7600": 2312, "rx-7600-xt": 2355, "rx-7700-xt": 3322, "rx-7800-xt": 4152,
    "rx-7900-gre": 4805, "rx-7900-xt": 5635, "rx-7900-xtx": 6866,
}

# ---------------- CPU spec columns: id -> (cores, llcMb, mem, tdpW, ccd) ----------------
# mem: "DDR3" / "DDR4" / "DDR5" / "DDR4/DDR5" (dual-capable)
# ccd: chiplet/die count (Threadripper stores die count; the CGS penalty applies >1 && >8 cores)
S = {
    # ---- LGA 1155 (Sandy/Ivy Bridge, DDR3) ----
    "cpu-i5-2400": (4, 6, "DDR3", 95, 1), "cpu-i5-2500k": (4, 6, "DDR3", 95, 1),
    "cpu-i5-3570": (4, 6, "DDR3", 77, 1), "cpu-i5-3570k": (4, 6, "DDR3", 77, 1),
    "cpu-i7-2600": (4, 8, "DDR3", 95, 1), "cpu-i7-2600k": (4, 8, "DDR3", 95, 1),
    "cpu-i7-2700k": (4, 8, "DDR3", 95, 1), "cpu-i7-3770": (4, 8, "DDR3", 77, 1),
    "cpu-i7-3770k": (4, 8, "DDR3", 77, 1),
    "cpu-e3-1230": (4, 8, "DDR3", 80, 1), "cpu-e3-1230-v2": (4, 8, "DDR3", 69, 1),
    # ---- LGA 1151 v1 (Skylake/Kaby Lake + E3 v5/v6, DDR4) ----
    "cpu-i5-6500": (4, 6, "DDR4", 65, 1), "cpu-i5-6600k": (4, 6, "DDR4", 91, 1),
    "cpu-i5-7400": (4, 6, "DDR4", 65, 1), "cpu-i5-7500": (4, 6, "DDR4", 65, 1),
    "cpu-i5-7600k": (4, 6, "DDR4", 95, 1),
    "cpu-i7-6700": (4, 8, "DDR4", 65, 1), "cpu-i7-6700k": (4, 8, "DDR4", 91, 1),
    "cpu-i7-7700": (4, 8, "DDR4", 65, 1), "cpu-i7-7700k": (4, 8, "DDR4", 91, 1),
    "cpu-e3-1230-v5": (4, 8, "DDR4", 80, 1), "cpu-e3-1230-v6": (4, 8, "DDR4", 71, 1),
    # ---- LGA 1151 v2 (Coffee Lake / 8th-9th gen, DDR4) ----
    "cpu-i3-8100": (4, 6, "DDR4", 65, 1),
    "cpu-i5-8400": (6, 9, "DDR4", 65, 1), "cpu-i5-8600k": (6, 9, "DDR4", 95, 1),
    "cpu-i5-9400f": (6, 9, "DDR4", 65, 1), "cpu-i5-9600k": (6, 9, "DDR4", 95, 1),
    "cpu-i7-8700": (6, 12, "DDR4", 65, 1), "cpu-i7-8700k": (6, 12, "DDR4", 95, 1),
    "cpu-i7-9700": (8, 12, "DDR4", 65, 1), "cpu-i7-9700k": (8, 12, "DDR4", 95, 1),
    "cpu-i9-9900k": (8, 16, "DDR4", 95, 1),
    # ---- LGA 1150 (Haswell, DDR3) ----
    "cpu-i5-4460": (4, 6, "DDR3", 84, 1), "cpu-i5-4590": (4, 6, "DDR3", 84, 1),
    "cpu-i5-4690k": (4, 6, "DDR3", 88, 1),
    "cpu-i7-4770": (4, 8, "DDR3", 84, 1), "cpu-i7-4770k": (4, 8, "DDR3", 84, 1),
    "cpu-i7-4790": (4, 8, "DDR3", 84, 1), "cpu-i7-4790k": (4, 8, "DDR3", 88, 1),
    "cpu-e3-1231-v3": (4, 8, "DDR3", 80, 1),
    # ---- LGA 1200 (Comet Lake 10th + Rocket Lake 11th, DDR4) ----
    "cpu-i3-10100": (4, 6, "DDR4", 65, 1), "cpu-i3-10100f": (4, 6, "DDR4", 65, 1),
    "cpu-i5-10400": (6, 12, "DDR4", 65, 1), "cpu-i5-10400f": (6, 12, "DDR4", 65, 1),
    "cpu-i5-10600k": (6, 12, "DDR4", 125, 1),
    "cpu-i5-11400": (6, 12, "DDR4", 65, 1), "cpu-i5-11400f": (6, 12, "DDR4", 65, 1),
    "cpu-i7-11700k": (8, 16, "DDR4", 125, 1), "cpu-i9-11900k": (8, 16, "DDR4", 125, 1),
    "cpu-i7-10700": (8, 16, "DDR4", 65, 1), "cpu-i7-10700k": (8, 16, "DDR4", 125, 1),
    "cpu-i9-10850k": (10, 20, "DDR4", 125, 1),
    "cpu-i9-10900": (10, 20, "DDR4", 65, 1), "cpu-i9-10900k": (10, 20, "DDR4", 125, 1),
    # ---- LGA 1700 (Alder/Raptor/Raptor Refresh; DDR4+DDR5 both supported) ----
    "cpu-i3-12100": (4, 12, "DDR4/DDR5", 89, 1), "cpu-i3-12100f": (4, 12, "DDR4/DDR5", 89, 1),
    "cpu-i5-12400": (6, 18, "DDR4/DDR5", 117, 1), "cpu-i5-12400f": (6, 18, "DDR4/DDR5", 117, 1),
    "cpu-i5-12600k": (10, 20, "DDR4/DDR5", 150, 1),
    "cpu-i5-13400": (10, 20, "DDR4/DDR5", 148, 1), "cpu-i5-13400f": (10, 20, "DDR4/DDR5", 148, 1),
    "cpu-i5-13600k": (14, 24, "DDR4/DDR5", 181, 1), "cpu-i5-14600k": (14, 24, "DDR4/DDR5", 181, 1),
    "cpu-i7-12700": (12, 25, "DDR4/DDR5", 180, 1), "cpu-i7-12700k": (12, 25, "DDR4/DDR5", 190, 1),
    "cpu-i7-13700k": (16, 30, "DDR4/DDR5", 253, 1), "cpu-i7-14700k": (20, 33, "DDR4/DDR5", 253, 1),
    "cpu-i9-12900": (16, 30, "DDR4/DDR5", 241, 1), "cpu-i9-12900k": (16, 30, "DDR4/DDR5", 241, 1),
    "cpu-i9-13900k": (24, 36, "DDR4/DDR5", 253, 1), "cpu-i9-14900k": (24, 36, "DDR4/DDR5", 253, 1),
    # ---- LGA 1851 (Arrow Lake, DDR5 only) ----
    "cpu-ultra-5-245k": (14, 24, "DDR5", 159, 1),
    "cpu-ultra-7-265k": (20, 30, "DDR5", 250, 1),
    "cpu-ultra-9-285k": (24, 36, "DDR5", 250, 1),
    # ---- LGA 2011 X79 (Sandy/Ivy Bridge-E, DDR3) ----
    "cpu-i7-3820": (4, 10, "DDR3", 130, 1), "cpu-i7-3930k": (6, 12, "DDR3", 130, 1),
    "cpu-i7-3960x": (6, 15, "DDR3", 130, 1),
    "cpu-i7-4820k": (4, 10, "DDR3", 130, 1), "cpu-i7-4930k": (6, 12, "DDR3", 130, 1),
    "cpu-i7-4960x": (6, 15, "DDR3", 130, 1),
    "cpu-e5-1620": (4, 10, "DDR3", 130, 1), "cpu-e5-1650": (6, 12, "DDR3", 130, 1),
    "cpu-e5-2620": (6, 15, "DDR3", 95, 1), "cpu-e5-2630": (6, 15, "DDR3", 95, 1),
    "cpu-e5-2640": (6, 15, "DDR3", 95, 1), "cpu-e5-2650": (8, 20, "DDR3", 95, 1),
    "cpu-e5-2660": (8, 20, "DDR3", 95, 1), "cpu-e5-2667": (6, 15, "DDR3", 130, 1),
    "cpu-e5-2670": (8, 20, "DDR3", 115, 1), "cpu-e5-2680": (8, 20, "DDR3", 130, 1),
    "cpu-e5-2687w": (8, 20, "DDR3", 150, 1), "cpu-e5-2690": (8, 20, "DDR3", 135, 1),
    "cpu-e5-1620-v2": (4, 10, "DDR3", 130, 1), "cpu-e5-1650-v2": (6, 12, "DDR3", 130, 1),
    "cpu-e5-2620-v2": (6, 15, "DDR3", 80, 1), "cpu-e5-2650-v2": (8, 20, "DDR3", 95, 1),
    "cpu-e5-2660-v2": (10, 25, "DDR3", 95, 1), "cpu-e5-2667-v2": (8, 25, "DDR3", 130, 1),
    "cpu-e5-2670-v2": (10, 25, "DDR3", 110, 1), "cpu-e5-2680-v2": (10, 25, "DDR3", 115, 1),
    "cpu-e5-2687w-v2": (8, 25, "DDR3", 150, 1), "cpu-e5-2690-v2": (10, 25, "DDR3", 130, 1),
    "cpu-e5-2695-v2": (12, 30, "DDR3", 115, 1), "cpu-e5-2697-v2": (12, 30, "DDR3", 130, 1),
    # ---- LGA 2011-3 X99 (Haswell-E/Broadwell-E, DDR4) ----
    "cpu-i7-5820k": (6, 15, "DDR4", 140, 1), "cpu-i7-5930k": (6, 15, "DDR4", 140, 1),
    "cpu-i7-6800k": (6, 15, "DDR4", 140, 1), "cpu-i7-6850k": (6, 15, "DDR4", 140, 1),
    "cpu-i7-6900k": (8, 20, "DDR4", 140, 1),
    "cpu-e5-1620-v3": (4, 10, "DDR4", 140, 1), "cpu-e5-1650-v3": (6, 15, "DDR4", 140, 1),
    "cpu-e5-2620-v3": (6, 15, "DDR4", 85, 1), "cpu-e5-2650-v3": (10, 25, "DDR4", 105, 1),
    "cpu-e5-2666-v3": (10, 25, "DDR4", 135, 1), "cpu-e5-2678-v3": (12, 30, "DDR4", 120, 1),
    "cpu-e5-2680-v3": (12, 30, "DDR4", 120, 1), "cpu-e5-2690-v3": (12, 30, "DDR4", 135, 1),
    "cpu-e5-2697-v3": (14, 35, "DDR4", 145, 1), "cpu-e5-2698-v3": (16, 40, "DDR4", 135, 1),
    "cpu-e5-2699-v3": (18, 45, "DDR4", 145, 1),
    "cpu-e5-2680-v4": (14, 35, "DDR4", 120, 1), "cpu-e5-2690-v4": (14, 35, "DDR4", 135, 1),
    "cpu-e5-2697-v4": (18, 45, "DDR4", 145, 1), "cpu-e5-2699-v4": (22, 55, "DDR4", 145, 1),
    # ---- LGA 3647 (Skylake-SP, DDR4 RDIMM-only) ----
    "cpu-silver-4110": (8, 11, "DDR4", 85, 1), "cpu-silver-4116": (12, 16.5, "DDR4", 85, 1),
    "cpu-gold-5118": (12, 16.5, "DDR4", 105, 1), "cpu-gold-5122": (4, 16.5, "DDR4", 105, 1),
    "cpu-gold-6138": (20, 27.5, "DDR4", 125, 1), "cpu-gold-6142": (16, 22, "DDR4", 150, 1),
    "cpu-gold-6148": (20, 27.5, "DDR4", 150, 1), "cpu-platinum-8160": (24, 33, "DDR4", 150, 1),
    # ---- AM4 (Ryzen 1000-5000, DDR4) ----
    "cpu-ryzen-3-1200": (4, 8, "DDR4", 65, 1), "cpu-ryzen-3-1300x": (4, 8, "DDR4", 65, 1),
    "cpu-ryzen-5-1600": (6, 16, "DDR4", 65, 1), "cpu-ryzen-5-2600": (6, 16, "DDR4", 65, 1),
    "cpu-ryzen-5-3600": (6, 32, "DDR4", 65, 1), "cpu-ryzen-5-3600x": (6, 32, "DDR4", 95, 1),
    "cpu-ryzen-5-5500": (6, 16, "DDR4", 65, 1), "cpu-ryzen-5-5600": (6, 32, "DDR4", 65, 1),
    "cpu-ryzen-5-5600x": (6, 32, "DDR4", 65, 1),
    "cpu-ryzen-7-1700": (8, 16, "DDR4", 65, 1), "cpu-ryzen-7-2700": (8, 16, "DDR4", 65, 1),
    "cpu-ryzen-7-2700x": (8, 16, "DDR4", 105, 1),
    "cpu-ryzen-7-3700x": (8, 32, "DDR4", 65, 1), "cpu-ryzen-7-3800x": (8, 32, "DDR4", 105, 1),
    "cpu-ryzen-7-5700x": (8, 32, "DDR4", 65, 1), "cpu-ryzen-7-5800x": (8, 32, "DDR4", 105, 1),
    "cpu-ryzen-7-5800x3d": (8, 96, "DDR4", 105, 1),
    "cpu-ryzen-9-3900x": (12, 64, "DDR4", 105, 2),
    "cpu-ryzen-9-5900x": (12, 64, "DDR4", 105, 2), "cpu-ryzen-9-5950x": (16, 64, "DDR4", 105, 2),
    # ---- AM5 (Ryzen 7000/9000, DDR5) ----
    "cpu-ryzen-5-7500f": (6, 32, "DDR5", 65, 1), "cpu-ryzen-5-7600": (6, 32, "DDR5", 65, 1),
    "cpu-ryzen-5-7600x": (6, 32, "DDR5", 105, 1),
    "cpu-ryzen-7-7700": (8, 32, "DDR5", 65, 1), "cpu-ryzen-7-7700x": (8, 32, "DDR5", 105, 1),
    "cpu-ryzen-7-7800x3d": (8, 96, "DDR5", 120, 1),
    "cpu-ryzen-9-7900x": (12, 64, "DDR5", 170, 2), "cpu-ryzen-9-7950x": (16, 64, "DDR5", 170, 2),
    "cpu-ryzen-5-9600x": (6, 32, "DDR5", 105, 1), "cpu-ryzen-7-9700x": (8, 32, "DDR5", 65, 1),
    "cpu-ryzen-7-9800x3d": (8, 96, "DDR5", 120, 1),
    "cpu-ryzen-9-9950x": (16, 64, "DDR5", 170, 2), "cpu-ryzen-9-9950x3d": (16, 128, "DDR5", 170, 2),
    # ---- sTR4 (Threadripper 1000/2000, DDR4; ccd stores the die count) ----
    "cpu-threadripper-1900x": (8, 16, "DDR4", 180, 1),
    "cpu-threadripper-1920": (12, 32, "DDR4", 180, 2), "cpu-threadripper-1920x": (12, 32, "DDR4", 180, 2),
    "cpu-threadripper-1950x": (16, 32, "DDR4", 180, 2),
    "cpu-threadripper-2920x": (12, 32, "DDR4", 250, 2), "cpu-threadripper-2950x": (16, 32, "DDR4", 250, 2),
    "cpu-threadripper-2970wx": (24, 64, "DDR4", 250, 4), "cpu-threadripper-2990wx": (32, 64, "DDR4", 250, 4),
}


def main():
    # ---- GPUs ----
    g = json.load(open(GPU, encoding="utf-8"))
    missing = []
    for m in g["models"]:
        if m["id"] not in SN:
            missing.append(m["id"])
            continue
        m["steelNomad"] = SN[m["id"]] or 0
    if missing:
        raise SystemExit(f"GPU ids without SN data: {missing}")
    with open(GPU, "w", encoding="utf-8") as f:
        json.dump(g, f, indent=1, ensure_ascii=False)
        f.write("\n")
    print(f"gpu_catalog.json: {len(g['models'])} models, "
          f"{sum(1 for m in g['models'] if m['steelNomad'] > 0)} with Steel Nomad medians")

    # ---- CPUs ----
    c = json.load(open(CPU, encoding="utf-8"))
    missing = [m["id"] for m in c["models"] if m["id"] not in S]
    if missing:
        raise SystemExit(f"CPU ids without spec data: {missing}")
    for m in c["models"]:
        cores, llc, mem, tdp, ccd = S[m["id"]]
        # keep the JSON key order stable: id, brand, name, socket, passmark*,
        # cores, llcMb, memType, tdpW, ccd, searchQuery
        out = collections.OrderedDict()
        for k in ("id", "brand", "name", "socket", "passmarkMulti", "passmarkSingle"):
            out[k] = m[k]
        out["cores"] = cores
        out["l3Mb"] = llc
        out["memType"] = mem
        out["tdpW"] = tdp
        out["ccd"] = ccd
        out["searchQuery"] = m["searchQuery"]
        m.clear()
        m.update(out)
    with open(CPU, "w", encoding="utf-8") as f:
        json.dump(c, f, indent=1, ensure_ascii=False)
        f.write("\n")
    print(f"cpu_catalog.json: {len(c['models'])} models, all with cores/llc/mem/tdp/ccd")


if __name__ == "__main__":
    main()
