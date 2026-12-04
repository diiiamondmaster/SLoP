#!/usr/bin/env python3
"""Fetch official median 3DMark Steel Nomad DX12 Graphics Scores from
benchmarks.ul.com for every GPU in the GPUScout catalog.

The page's featured score lives in <span class='result-pimp-badge-score-item'>
followed by <h3 class='result-pimp-badge-test-subtitle'> naming the test - we
only accept a number when the subtitle says "Steel Nomad".

Outputs steel_nomad.json : { catalog_id: score|null }
"""
import json
import re
import subprocess
import sys
import time

CATALOG = "../src/GPUScout/Core/Data/gpu_catalog.json"
OUT = "steel_nomad.json"

def slug(name: str) -> str:
    return name.replace(" ", "+").replace("(", "").replace(")", "").replace("/", "+")

def fetch(url: str):
    try:
        r = subprocess.run(
            ["curl", "-sL", "-m", "30", "-A",
             "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36",
             url],
            capture_output=True, text=True, timeout=40)
        return r.stdout if r.returncode == 0 else None
    except Exception:
        return None

RX_SCORE = re.compile(
    r"result-pimp-badge-score-item'>([\d,]+)</span>\s*</h2>\s*"
    r"<h3 class='result-pimp-badge-test-subtitle'>(.*?)</h3>", re.S)

def extract(html: str):
    m = RX_SCORE.search(html)
    if not m:
        return None
    num = int(m.group(1).replace(",", ""))
    test = m.group(2)
    if "steel nomad" not in test.lower():
        return ("WRONG-TEST", test.strip(), num)
    return num

def candidates(model: dict):
    name = model["name"]
    brand = model["brand"]  # NVIDIA / AMD
    variants = []
    base = re.sub(r"\s*\([^)]*\)", "", name).strip()      # drop "(Maxwell)"
    variants.append(f"{brand} {base}")
    # VRAM-suffix free version: "GeForce GTX 1050 2GB" -> "GeForce GTX 1050"
    novram = re.sub(r"\s+\d+GB$", "", base)
    if novram != base:
        variants.append(f"{brand} {novram}")
    # special-cased aliases (checked against the UL hardware list naming)
    alias = {
        "Titan X (Maxwell)": ["NVIDIA GeForce GTX TITAN X", "NVIDIA TITAN X"],
        "Titan Xp / Titan X Pascal": ["NVIDIA TITAN Xp", "NVIDIA Titan X Pascal",
                                      "NVIDIA GeForce GTX TITAN Xp"],
        "Titan RTX": ["NVIDIA TITAN RTX"],
        "Radeon VII": ["AMD Radeon VII", "AMD Radeon Rayon"],
        "Radeon RX 590": ["AMD Radeon RX 590"],
    }.get(name, [])
    variants.extend(alias)
    return [slug(v) for v in variants]

def main():
    g = json.load(open(CATALOG, encoding="utf-8"))
    out = {}
    for m in g["models"]:
        got = None
        for cand in candidates(m):
            url = f"https://benchmarks.ul.com/hardware/gpu/{cand}/review"
            html = fetch(url)
            if not html or len(html) < 5000:
                continue
            res = extract(html)
            if isinstance(res, int):
                got = res
                break
            if isinstance(res, tuple):
                # page exists but features another test -> keep the URL for probing
                got = got or res
                continue
        if got is None:
            out[m["id"]] = None
            print(f"{m['id']:26s} MISSING   ({m['name']})", flush=True)
        elif isinstance(got, tuple):
            out[m["id"]] = None
            print(f"{m['id']:26s} WRONG-TEST {got[1]}: {got[2]}  ({m['name']})", flush=True)
        else:
            out[m["id"]] = got
            print(f"{m['id']:26s} SN={got}", flush=True)
        time.sleep(0.35)
    json.dump(out, open(OUT, "w", encoding="utf-8"), indent=1)
    print("saved", OUT)

if __name__ == "__main__":
    main()
