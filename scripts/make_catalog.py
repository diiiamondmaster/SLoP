#!/usr/bin/env python3
"""Generates src/GPUScout/Core/Data/gpu_catalog.json - the baked-in GPU database.

Fields per model:
  id, brand, name, series, vramGb, vramType, vramSpeedGbps (effective), bandwidthGBs,
  tdpW, timeSpyGraphics (3DMark Time Spy GRAPHICS score, stock desktop reference),
  msrpUsd, releaseYear, searchQuery (eBay q=), defaultEnabled,
  includePatterns (STRICT: a match alone identifies the model - e.g. "gtx 1060",
                   "radeon ... 570": token pairs that never occur in non-GPU products),
  looseIncludePatterns (a match only counts when contextPatterns also match - e.g. the
                   bare number "1060", or AMD's "rx 570" which collides with Yamaha
                   RX-570 receivers and Epson RX 580 printers),
  contextPatterns (GPU-context words required to accept a loose match),
  excludePatterns (NONE may match title), requirePatterns (ANY must match).

Regex syntax: .NET, evaluated case-insensitively. Generic junk exclusions
(broken/parts/box-only/laptop...) live in ListingFilter.cs and apply to every model.

Time Spy Graphics values are stock reference scores compiled and cross-checked
against TechPowerUp/Guru3D/LegitReviews/KitGuru reviews and real 3DMark result data.
See docs/TIME_SPY.md for the source table and confidence notes.
"""
import json, os, re, sys

# GPU-context words. A title that mentions ONLY a bare number ("1060", "rx 570")
# must also contain one of these to count as a GPU listing. Brand-specific so that
# "GeForce FX 5600 XT" (an AGP card from 2003) can never satisfy the AMD context
# and a Yamaha "RX-570" stereo receiver can never satisfy it either.
NVIDIA_CONTEXT = (
    r"nvidia|geforce|\bgtx\b|\brtx\b|graphics|gpu\b|video\s?card|graphic\s?card|gddr|vram|"
    r"pcie|pci-?e|displayport|hdmi|\bdvi\b|\bdp\b|gaming|\boc\b|\bitx\b|low\s?profile|\blp\b|"
    r"msi|asus|gigabyte|evga|zotac|palit|gainward|\bpny\b|inno3d|galax|kfa2|colorful|yeston|"
    r"maxsun|peladn|\bdell\b|\bhp\b|single\s?fan|dual\s?fan|triple\s?fan|twin\s?fan|founders|"
    r"armor|ventus|strix|aorus|eagle|gaming\s?[xz]\b|\b\d{1,2}\s*g[bb]?\b"
)
# NOTE: no model suffixes (ti/super/xt/xtx/gre) and no AMD-only brands here - "GeForce FX
# 5600 XT" must never count as AMD context. Shared AIB brands (msi/asus/gigabyte...) are
# fine on the NVIDIA side because NVIDIA's loose numbers are not AMD card numbers.
AMD_CONTEXT = (
    r"\bamd\b|radeon|\bati\b|graphics|gpu\b|video\s?card|graphic\s?card|gddr|vram|hbm|"
    r"pcie|pci-?e|displayport|hdmi|\bdvi\b|\bdp\b|gaming|\boc\b|\bitx\b|low\s?profile|\blp\b|"
    r"\bxfx\b|sapphire|powercolor|asrock|\bhis\b|diamond|visiontek|peladn|showkings|"
    r"single\s?fan|dual\s?fan|triple\s?fan|twin\s?fan|nitro|pulse|thicc|red\s?devil|hellhound|"
    r"phantom|\bmech\b|swft|qick|\bmerc\b|challenger|gaming\s?[xz]\b|\b\d{1,2}\s*g[bb]?\b"
)
# NOTE: no shared brands (msi/asus/gigabyte/dell/hp make NVIDIA cards too) and no model
# suffixes (xt/xtx/gre are part of the token being matched) - a Yamaha RX-570 receiver,
# an Epson RX 580 printer or 2003's "GeForce FX 5600 XT" can never satisfy this.

# Extra sibling/SKU exclusions discovered from real-world data (v1.2.0).
EXTRA_EXCLUDES = {
    "rtx-2080":      [r"2080\s*ti"],
    "rx-590":        [r"590\s*gme"],
    "gtx-1060-6gb":  [r"\b3\s?gt\b", r"\b2\s*gb?\b", r"\b8\s*gb?\b"],   # no real 1060 2/8GB exists - mislabels/fakes
    "gtx-1060-3gb":  [r"\b2\s*gb?\b"],
    "rx-570-4gb":    [r"570\s*de", r"570\s*gme"],
    "rtx-3050-8gb":  [r"\b4\s*gb?\b"],
    "gt-1030":       [r"\bg?ddr4\b", r"\b1030\s*-?\s*d4\b", r"2gd4\b"],
}

def derive_strict_loose(model):
    """Splits the v1 include patterns into strict (self-sufficient) and
    loose (need GPU context) forms."""
    strict, loose = [], []
    num_rx = re.compile(r"^\\b(\d{3,4})\\b$")
    tok_rx = re.compile(r"^(\d{3,4})\\s\*(ti|super|xt|xtx|gre)$")
    for p in model["includePatterns"]:
        if p == r"titan\s*x\b":
            # "Titan X" collides with LEGO sets / Nissan Titan pickups -> context required
            loose.append(r"titan\s*x\b")
        elif p in (r"titan\s*xp", r"titan\s*x\s*[\(\s]*pascal", r"titan\s*rtx"):
            loose.append(p)
        elif p == r"radeon\s*vii":
            strict.append(p)          # "Radeon VII" is inherently GPU-specific
        elif p == r"golden\s*rabbit":
            loose.append(p)           # Chinese-market 7900 GRE name
        elif p.startswith(r"vega\s*"):
            n = p[len(r"vega\s*"):]
            strict.append(r"radeon[\w\s/-]{0,20}vega\s*" + n)
            loose.append(r"\bvega\s*" + n + r"\b")
        else:
            m = num_rx.match(p)
            t = tok_rx.match(p)
            if m:
                num = m.group(1)
                if model["brand"] == "NVIDIA":
                    prefix = "gt" if model["id"].startswith("gt-") else \
                             "gtx" if model["id"].startswith("gtx-") else "rtx"
                    strict.append(rf"\b{prefix}[\s-]*{num}\b")
                    loose.append(rf"\b{num}\b")
                else:
                    strict.append(rf"radeon[\w\s/-]{{0,14}}\b{num}\b")
                    loose.append(rf"\brx[\s-]*{num}\b")
            elif t:
                num, suffix = t.group(1), t.group(2)
                if model["brand"] == "NVIDIA":
                    prefix = "gtx" if model["id"].startswith("gtx-") else "rtx"
                    strict.append(rf"\b{prefix}[\s-]*{num}\s*{suffix}")
                    loose.append(rf"\b{num}\s*{suffix}")
                    if suffix == "ti":
                        # "GTX 1660 06G-P4-1267-KR Ti" - the Ti lands after the part number
                        loose.append(rf"\b{num}[\s\w/-]{{0,20}}\bti\b")
                else:
                    strict.append(rf"radeon[\w\s/-]{{0,14}}\b{num}\s*{suffix}")
                    loose.append(rf"\brx[\s-]*{num}\s*{suffix}")
                    loose.append(rf"\b{num}\s*{suffix}")
            else:
                # already a strict-looking custom pattern
                strict.append(p)
    return strict, loose

def derive(model):
    # Mention patterns (cross-model detection in ListingFilter): the ORIGINAL bare
    # tokens - "3060 3070 3080 3090" keyword spam must be visible even without brand prefixes.
    model["mentionPatterns"] = list(model["includePatterns"])
    strict, loose = derive_strict_loose(model)
    model["includePatterns"] = strict
    model["looseIncludePatterns"] = loose
    model["contextPatterns"] = [NVIDIA_CONTEXT if model["brand"] == "NVIDIA" else AMD_CONTEXT]
    ex = list(model.get("excludePatterns", []))
    for extra in EXTRA_EXCLUDES.get(model["id"], []):
        if extra not in ex:
            ex.append(extra)
    # VRAM require/exclude patterns must accept "3G"/"8G" shorthand, not just "3GB"
    ex = [p.replace(r"\s*gb\b", r"\s*gb?\b") for p in ex]
    model["excludePatterns"] = ex
    model["requirePatterns"] = [p.replace(r"\s*gb\b", r"\s*gb?\b") for p in model.get("requirePatterns", [])]
    return model

def m(**kw):
    base = dict(defaultEnabled=True)
    base.update(kw)
    return base

MODELS = [
    # ---------------- NVIDIA GeForce 10 series ----------------
    m(id="gt-1030", brand="NVIDIA", name="GeForce GT 1030", series="GeForce 10",
      vramGb=2, vramType="GDDR5", vramSpeedGbps=6.0, bandwidthGBs=48, tdpW=30,
      timeSpyGraphics=1088, msrpUsd=79, releaseYear=2017, searchQuery="GeForce GT 1030",
      includePatterns=[r"\b1030\b"], excludePatterns=[r"\bddr4\b"]),
    m(id="gtx-1050", brand="NVIDIA", name="GeForce GTX 1050 2GB", series="GeForce 10",
      vramGb=2, vramType="GDDR5", vramSpeedGbps=7.0, bandwidthGBs=112, tdpW=75,
      timeSpyGraphics=1728, msrpUsd=109, releaseYear=2016, searchQuery="GTX 1050",
      includePatterns=[r"\b1050\b"], excludePatterns=[r"1050\s*ti", r"\b3\s*gb\b"]),
    m(id="gtx-1050-ti", brand="NVIDIA", name="GeForce GTX 1050 Ti", series="GeForce 10",
      vramGb=4, vramType="GDDR5", vramSpeedGbps=7.0, bandwidthGBs=112, tdpW=75,
      timeSpyGraphics=2357, msrpUsd=139, releaseYear=2016, searchQuery="GTX 1050 Ti",
      includePatterns=[r"1050\s*ti"], excludePatterns=[]),
    m(id="gtx-1060-3gb", brand="NVIDIA", name="GeForce GTX 1060 3GB", series="GeForce 10",
      vramGb=3, vramType="GDDR5", vramSpeedGbps=8.0, bandwidthGBs=192, tdpW=120,
      timeSpyGraphics=3870, msrpUsd=199, releaseYear=2016, searchQuery="GTX 1060",
      includePatterns=[r"\b1060\b"], excludePatterns=[r"\bp10[246]\b"], requirePatterns=[r"\b3\s*gb\b"]),
    m(id="gtx-1060-6gb", brand="NVIDIA", name="GeForce GTX 1060 6GB", series="GeForce 10",
      vramGb=6, vramType="GDDR5", vramSpeedGbps=8.0, bandwidthGBs=192, tdpW=120,
      timeSpyGraphics=4204, msrpUsd=249, releaseYear=2016, searchQuery="GTX 1060",
      includePatterns=[r"\b1060\b"], excludePatterns=[r"\b3\s*gb\b", r"\bp10[246]\b"]),
    m(id="gtx-1070", brand="NVIDIA", name="GeForce GTX 1070", series="GeForce 10",
      vramGb=8, vramType="GDDR5", vramSpeedGbps=8.0, bandwidthGBs=256, tdpW=150,
      timeSpyGraphics=6080, msrpUsd=379, releaseYear=2016, searchQuery="GTX 1070",
      includePatterns=[r"\b1070\b"], excludePatterns=[r"1070\s*ti"]),
    m(id="gtx-1070-ti", brand="NVIDIA", name="GeForce GTX 1070 Ti", series="GeForce 10",
      vramGb=8, vramType="GDDR5", vramSpeedGbps=8.0, bandwidthGBs=256, tdpW=180,
      timeSpyGraphics=6847, msrpUsd=449, releaseYear=2017, searchQuery="GTX 1070 Ti",
      includePatterns=[r"1070\s*ti"], excludePatterns=[]),
    m(id="gtx-1080", brand="NVIDIA", name="GeForce GTX 1080", series="GeForce 10",
      vramGb=8, vramType="GDDR5X", vramSpeedGbps=10.0, bandwidthGBs=320, tdpW=180,
      timeSpyGraphics=7567, msrpUsd=599, releaseYear=2016, searchQuery="GTX 1080",
      includePatterns=[r"\b1080\b"], excludePatterns=[r"1080\s*ti"]),
    m(id="gtx-1080-ti", brand="NVIDIA", name="GeForce GTX 1080 Ti", series="GeForce 10",
      vramGb=11, vramType="GDDR5X", vramSpeedGbps=11.0, bandwidthGBs=484, tdpW=250,
      timeSpyGraphics=9965, msrpUsd=699, releaseYear=2017, searchQuery="GTX 1080 Ti",
      includePatterns=[r"1080\s*ti"], excludePatterns=[]),
    # The ORIGINAL Maxwell Titan X (GM200, 2015, GDDR5) - plain "Titan X" listings.
    # Time Spy ~5,900 graphics (about half of the Pascal Titan X / Titan Xp), so it
    # must never borrow the Pascal card's score: eBay's plain "Titan X" supply is
    # overwhelmingly the Maxwell card.
    m(id="titan-x-maxwell", brand="NVIDIA", name="Titan X (Maxwell)", series="Titan",
      vramGb=12, vramType="GDDR5", vramSpeedGbps=7.0, bandwidthGBs=336, tdpW=250,
      timeSpyGraphics=5900, msrpUsd=999, releaseYear=2015, searchQuery="NVIDIA Titan X",
      includePatterns=[r"titan\s*x\b"],
      excludePatterns=[r"titan\s*xp", r"\bpascal\b", r"gddr5x", r"1g611",
                       r"titan\s*rtx", r"titan\s*black", r"titan\s*z\b", r"nissan", r"truck", r"tailgate"]),
    # The Pascal-generation Titan X (GP102, 2016) and the Titan Xp (2017 refresh)
    # are the same card family (~11k Time Spy, 3% apart); both spellings land here.
    m(id="titan-xp", brand="NVIDIA", name="Titan Xp / Titan X Pascal", series="Titan",
      vramGb=12, vramType="GDDR5X", vramSpeedGbps=11.4, bandwidthGBs=547, tdpW=250,
      timeSpyGraphics=10500, msrpUsd=1199, releaseYear=2017, searchQuery="NVIDIA Titan Xp",
      includePatterns=[r"titan\s*xp", r"titan\s*x\s*[\(\s]*pascal"], excludePatterns=[r"maxwell", r"2015"]),
    # ---------------- NVIDIA GeForce 16 series ----------------
    m(id="gtx-1630", brand="NVIDIA", name="GeForce GTX 1630", series="GeForce 16",
      vramGb=4, vramType="GDDR6", vramSpeedGbps=12.0, bandwidthGBs=96, tdpW=75,
      timeSpyGraphics=2091, msrpUsd=169, releaseYear=2022, searchQuery="GTX 1630",
      includePatterns=[r"\b1630\b"], excludePatterns=[]),
    m(id="gtx-1650", brand="NVIDIA", name="GeForce GTX 1650", series="GeForce 16",
      vramGb=4, vramType="GDDR5", vramSpeedGbps=8.0, bandwidthGBs=128, tdpW=75,
      timeSpyGraphics=3543, msrpUsd=149, releaseYear=2019, searchQuery="GTX 1650",
      includePatterns=[r"\b1650\b"], excludePatterns=[r"1650\s*super"]),
    m(id="gtx-1650-super", brand="NVIDIA", name="GeForce GTX 1650 Super", series="GeForce 16",
      vramGb=4, vramType="GDDR6", vramSpeedGbps=12.0, bandwidthGBs=192, tdpW=100,
      timeSpyGraphics=4702, msrpUsd=159, releaseYear=2019, searchQuery="GTX 1650",
      includePatterns=[r"1650\s*super"], excludePatterns=[]),
    m(id="gtx-1660", brand="NVIDIA", name="GeForce GTX 1660", series="GeForce 16",
      vramGb=6, vramType="GDDR5", vramSpeedGbps=8.0, bandwidthGBs=192, tdpW=120,
      timeSpyGraphics=5457, msrpUsd=219, releaseYear=2019, searchQuery="GTX 1660",
      includePatterns=[r"\b1660\b"], excludePatterns=[r"1660\s*super", r"1660\s*ti", r"1660\s*s\b"]),
    m(id="gtx-1660-super", brand="NVIDIA", name="GeForce GTX 1660 Super", series="GeForce 16",
      vramGb=6, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=336, tdpW=125,
      timeSpyGraphics=6094, msrpUsd=229, releaseYear=2019, searchQuery="GTX 1660",
      includePatterns=[r"1660\s*super", r"1660\s*s\b"], excludePatterns=[]),
    m(id="gtx-1660-ti", brand="NVIDIA", name="GeForce GTX 1660 Ti", series="GeForce 16",
      vramGb=6, vramType="GDDR6", vramSpeedGbps=12.0, bandwidthGBs=288, tdpW=120,
      timeSpyGraphics=6383, msrpUsd=279, releaseYear=2019, searchQuery="GTX 1660",
      includePatterns=[r"1660\s*ti"], excludePatterns=[]),
    # ---------------- NVIDIA GeForce 20 series ----------------
    m(id="rtx-2060", brand="NVIDIA", name="GeForce RTX 2060", series="GeForce RTX 20",
      vramGb=6, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=336, tdpW=160,
      timeSpyGraphics=7613, msrpUsd=349, releaseYear=2019, searchQuery="RTX 2060",
      includePatterns=[r"\b2060\b"], excludePatterns=[r"2060\s*super"]),
    m(id="rtx-2060-super", brand="NVIDIA", name="GeForce RTX 2060 Super", series="GeForce RTX 20",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=448, tdpW=175,
      timeSpyGraphics=8804, msrpUsd=399, releaseYear=2019, searchQuery="RTX 2060",
      includePatterns=[r"2060\s*super"], excludePatterns=[]),
    m(id="rtx-2070", brand="NVIDIA", name="GeForce RTX 2070", series="GeForce RTX 20",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=448, tdpW=175,
      timeSpyGraphics=9132, msrpUsd=499, releaseYear=2018, searchQuery="RTX 2070",
      includePatterns=[r"\b2070\b"], excludePatterns=[r"2070\s*super"]),
    m(id="rtx-2070-super", brand="NVIDIA", name="GeForce RTX 2070 Super", series="GeForce RTX 20",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=448, tdpW=215,
      timeSpyGraphics=10186, msrpUsd=499, releaseYear=2019, searchQuery="RTX 2070",
      includePatterns=[r"2070\s*super"], excludePatterns=[]),
    m(id="rtx-2080", brand="NVIDIA", name="GeForce RTX 2080", series="GeForce RTX 20",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=448, tdpW=215,
      timeSpyGraphics=11095, msrpUsd=699, releaseYear=2018, searchQuery="RTX 2080",
      includePatterns=[r"\b2080\b"], excludePatterns=[r"2080\s*super"]),
    m(id="rtx-2080-super", brand="NVIDIA", name="GeForce RTX 2080 Super", series="GeForce RTX 20",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=448, tdpW=250,
      timeSpyGraphics=11632, msrpUsd=699, releaseYear=2019, searchQuery="RTX 2080",
      includePatterns=[r"2080\s*super"], excludePatterns=[]),
    m(id="rtx-2080-ti", brand="NVIDIA", name="GeForce RTX 2080 Ti", series="GeForce RTX 20",
      vramGb=11, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=616, tdpW=260,
      timeSpyGraphics=14623, msrpUsd=999, releaseYear=2018, searchQuery="RTX 2080 Ti",
      includePatterns=[r"2080\s*ti"], excludePatterns=[]),
    m(id="titan-rtx", brand="NVIDIA", name="Titan RTX", series="Titan",
      vramGb=24, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=672, tdpW=280,
      timeSpyGraphics=14300, msrpUsd=2499, releaseYear=2018, searchQuery="Titan RTX",
      includePatterns=[r"titan\s*rtx"], excludePatterns=[]),
    # ---------------- NVIDIA GeForce 30 series ----------------
    m(id="rtx-3050-8gb", brand="NVIDIA", name="GeForce RTX 3050 8GB", series="GeForce RTX 30",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=224, tdpW=130,
      timeSpyGraphics=6213, msrpUsd=249, releaseYear=2022, searchQuery="RTX 3050",
      includePatterns=[r"\b3050\b"], excludePatterns=[r"\b6\s*gb?\b"]),
    m(id="rtx-3050-6gb", brand="NVIDIA", name="GeForce RTX 3050 6GB", series="GeForce RTX 30",
      vramGb=6, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=168, tdpW=70,
      timeSpyGraphics=4400, msrpUsd=179, releaseYear=2024, searchQuery="RTX 3050",
      includePatterns=[r"\b3050\b"], excludePatterns=[], requirePatterns=[r"\b6\s*gb?\b"]),
    m(id="rtx-3060-8gb", brand="NVIDIA", name="GeForce RTX 3060 8GB", series="GeForce RTX 30",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=15.0, bandwidthGBs=240, tdpW=170,
      timeSpyGraphics=8000, msrpUsd=329, releaseYear=2022, searchQuery="RTX 3060",
      includePatterns=[r"\b3060\b"], excludePatterns=[r"3060\s*ti"], requirePatterns=[r"\b8\s*gb?\b"]),
    m(id="rtx-3060-12gb", brand="NVIDIA", name="GeForce RTX 3060 12GB", series="GeForce RTX 30",
      vramGb=12, vramType="GDDR6", vramSpeedGbps=15.0, bandwidthGBs=360, tdpW=170,
      timeSpyGraphics=8761, msrpUsd=329, releaseYear=2021, searchQuery="RTX 3060",
      includePatterns=[r"\b3060\b"], excludePatterns=[r"3060\s*ti", r"\b8\s*gb?\b"]),
    m(id="rtx-3060-ti", brand="NVIDIA", name="GeForce RTX 3060 Ti", series="GeForce RTX 30",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=448, tdpW=200,
      timeSpyGraphics=11793, msrpUsd=399, releaseYear=2020, searchQuery="RTX 3060",
      includePatterns=[r"3060\s*ti"], excludePatterns=[]),
    m(id="rtx-3070", brand="NVIDIA", name="GeForce RTX 3070", series="GeForce RTX 30",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=448, tdpW=220,
      timeSpyGraphics=13703, msrpUsd=499, releaseYear=2020, searchQuery="RTX 3070",
      includePatterns=[r"\b3070\b"], excludePatterns=[r"3070\s*ti"]),
    m(id="rtx-3070-ti", brand="NVIDIA", name="GeForce RTX 3070 Ti", series="GeForce RTX 30",
      vramGb=8, vramType="GDDR6X", vramSpeedGbps=19.0, bandwidthGBs=608, tdpW=290,
      timeSpyGraphics=14845, msrpUsd=599, releaseYear=2021, searchQuery="RTX 3070",
      includePatterns=[r"3070\s*ti"], excludePatterns=[]),
    m(id="rtx-3080-10gb", brand="NVIDIA", name="GeForce RTX 3080 10GB", series="GeForce RTX 30",
      vramGb=10, vramType="GDDR6X", vramSpeedGbps=19.0, bandwidthGBs=760, tdpW=320,
      timeSpyGraphics=17670, msrpUsd=699, releaseYear=2020, searchQuery="RTX 3080",
      includePatterns=[r"\b3080\b"], excludePatterns=[r"3080\s*ti", r"\b12\s*gb?\b"]),
    m(id="rtx-3080-12gb", brand="NVIDIA", name="GeForce RTX 3080 12GB", series="GeForce RTX 30",
      vramGb=12, vramType="GDDR6X", vramSpeedGbps=19.0, bandwidthGBs=912, tdpW=350,
      timeSpyGraphics=18591, msrpUsd=1189, releaseYear=2022, searchQuery="RTX 3080",
      includePatterns=[r"\b3080\b"], excludePatterns=[r"3080\s*ti"], requirePatterns=[r"\b12\s*gb?\b"]),
    m(id="rtx-3080-ti", brand="NVIDIA", name="GeForce RTX 3080 Ti", series="GeForce RTX 30",
      vramGb=12, vramType="GDDR6X", vramSpeedGbps=19.0, bandwidthGBs=912, tdpW=350,
      timeSpyGraphics=19613, msrpUsd=1199, releaseYear=2021, searchQuery="RTX 3080",
      includePatterns=[r"3080\s*ti"], excludePatterns=[]),
    m(id="rtx-3090", brand="NVIDIA", name="GeForce RTX 3090", series="GeForce RTX 30",
      vramGb=24, vramType="GDDR6X", vramSpeedGbps=19.5, bandwidthGBs=936, tdpW=350,
      timeSpyGraphics=19922, msrpUsd=1499, releaseYear=2020, searchQuery="RTX 3090",
      includePatterns=[r"\b3090\b"], excludePatterns=[r"3090\s*ti"]),
    m(id="rtx-3090-ti", brand="NVIDIA", name="GeForce RTX 3090 Ti", series="GeForce RTX 30",
      vramGb=24, vramType="GDDR6X", vramSpeedGbps=21.0, bandwidthGBs=1008, tdpW=450,
      timeSpyGraphics=21810, msrpUsd=1999, releaseYear=2022, searchQuery="RTX 3090",
      includePatterns=[r"3090\s*ti"], excludePatterns=[]),
    # ---------------- NVIDIA GeForce 40 series ----------------
    m(id="rtx-4060", brand="NVIDIA", name="GeForce RTX 4060", series="GeForce RTX 40",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=17.0, bandwidthGBs=272, tdpW=115,
      timeSpyGraphics=10600, msrpUsd=299, releaseYear=2023, searchQuery="RTX 4060",
      includePatterns=[r"\b4060\b"], excludePatterns=[r"4060\s*ti"]),
    m(id="rtx-4060-ti-8gb", brand="NVIDIA", name="GeForce RTX 4060 Ti 8GB", series="GeForce RTX 40",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=18.0, bandwidthGBs=288, tdpW=160,
      timeSpyGraphics=13300, msrpUsd=399, releaseYear=2023, searchQuery="RTX 4060",
      includePatterns=[r"4060\s*ti"], excludePatterns=[r"\b16\s*gb?\b"]),
    m(id="rtx-4060-ti-16gb", brand="NVIDIA", name="GeForce RTX 4060 Ti 16GB", series="GeForce RTX 40",
      vramGb=16, vramType="GDDR6", vramSpeedGbps=18.0, bandwidthGBs=288, tdpW=160,
      timeSpyGraphics=13400, msrpUsd=499, releaseYear=2023, searchQuery="RTX 4060",
      includePatterns=[r"4060\s*ti"], requirePatterns=[r"\b16\s*gb?\b"]),
    m(id="rtx-4070", brand="NVIDIA", name="GeForce RTX 4070", series="GeForce RTX 40",
      vramGb=12, vramType="GDDR6X", vramSpeedGbps=21.0, bandwidthGBs=504, tdpW=200,
      timeSpyGraphics=17600, msrpUsd=599, releaseYear=2023, searchQuery="RTX 4070",
      includePatterns=[r"\b4070\b"], excludePatterns=[r"4070\s*ti", r"4070\s*super"]),
    m(id="rtx-4070-super", brand="NVIDIA", name="GeForce RTX 4070 Super", series="GeForce RTX 40",
      vramGb=12, vramType="GDDR6X", vramSpeedGbps=21.0, bandwidthGBs=504, tdpW=220,
      timeSpyGraphics=21300, msrpUsd=599, releaseYear=2024, searchQuery="RTX 4070",
      includePatterns=[r"4070\s*super"], excludePatterns=[r"\bti\b"]),
    m(id="rtx-4070-ti", brand="NVIDIA", name="GeForce RTX 4070 Ti", series="GeForce RTX 40",
      vramGb=12, vramType="GDDR6X", vramSpeedGbps=21.0, bandwidthGBs=504, tdpW=285,
      timeSpyGraphics=22500, msrpUsd=799, releaseYear=2023, searchQuery="RTX 4070",
      includePatterns=[r"4070\s*ti"], excludePatterns=[r"\bsuper\b"]),
    m(id="rtx-4070-ti-super", brand="NVIDIA", name="GeForce RTX 4070 Ti Super", series="GeForce RTX 40",
      vramGb=16, vramType="GDDR6X", vramSpeedGbps=21.0, bandwidthGBs=672, tdpW=285,
      timeSpyGraphics=24000, msrpUsd=799, releaseYear=2024, searchQuery="RTX 4070",
      includePatterns=[r"4070\s*ti\s*super", r"4070\s*ti\s*s\b"]),
    m(id="rtx-4080", brand="NVIDIA", name="GeForce RTX 4080", series="GeForce RTX 40",
      vramGb=16, vramType="GDDR6X", vramSpeedGbps=22.4, bandwidthGBs=717, tdpW=320,
      timeSpyGraphics=28200, msrpUsd=1199, releaseYear=2023, searchQuery="RTX 4080",
      includePatterns=[r"\b4080\b"], excludePatterns=[r"4080\s*super"]),
    m(id="rtx-4080-super", brand="NVIDIA", name="GeForce RTX 4080 Super", series="GeForce RTX 40",
      vramGb=16, vramType="GDDR6X", vramSpeedGbps=23.0, bandwidthGBs=736, tdpW=320,
      timeSpyGraphics=28900, msrpUsd=999, releaseYear=2024, searchQuery="RTX 4080",
      includePatterns=[r"4080\s*super"], excludePatterns=[]),
    m(id="rtx-4090", brand="NVIDIA", name="GeForce RTX 4090", series="GeForce RTX 40",
      vramGb=24, vramType="GDDR6X", vramSpeedGbps=21.0, bandwidthGBs=1008, tdpW=450,
      timeSpyGraphics=35500, msrpUsd=1599, releaseYear=2023, searchQuery="RTX 4090",
      includePatterns=[r"\b4090\b"], excludePatterns=[]),
    # ---------------- AMD Radeon RX 500 / Vega ----------------
    m(id="rx-570-4gb", brand="AMD", name="Radeon RX 570 4GB", series="Radeon RX 500",
      vramGb=4, vramType="GDDR5", vramSpeedGbps=7.0, bandwidthGBs=224, tdpW=150,
      timeSpyGraphics=3846, msrpUsd=169, releaseYear=2017, searchQuery="Radeon RX 570",
      includePatterns=[r"\b570\b"], excludePatterns=[r"gtx\s*570", r"\b8\s*gb?\b"]),
    m(id="rx-570-8gb", brand="AMD", name="Radeon RX 570 8GB", series="Radeon RX 500",
      vramGb=8, vramType="GDDR5", vramSpeedGbps=7.0, bandwidthGBs=224, tdpW=150,
      timeSpyGraphics=3846, msrpUsd=199, releaseYear=2017, searchQuery="Radeon RX 570",
      includePatterns=[r"\b570\b"], excludePatterns=[r"gtx\s*570"], requirePatterns=[r"\b8\s*gb?\b"]),
    m(id="rx-580-4gb", brand="AMD", name="Radeon RX 580 4GB", series="Radeon RX 500",
      vramGb=4, vramType="GDDR5", vramSpeedGbps=8.0, bandwidthGBs=256, tdpW=185,
      timeSpyGraphics=4344, msrpUsd=199, releaseYear=2017, searchQuery="Radeon RX 580",
      includePatterns=[r"\b580\b"], excludePatterns=[r"gtx\s*580", r"2048\s*sp"], requirePatterns=[r"\b4\s*gb?\b"]),
    m(id="rx-580-8gb", brand="AMD", name="Radeon RX 580 8GB", series="Radeon RX 500",
      vramGb=8, vramType="GDDR5", vramSpeedGbps=8.0, bandwidthGBs=256, tdpW=185,
      timeSpyGraphics=4344, msrpUsd=229, releaseYear=2017, searchQuery="Radeon RX 580",
      includePatterns=[r"\b580\b"], excludePatterns=[r"gtx\s*580", r"2048\s*sp", r"\b4\s*gb?\b"]),
    m(id="rx-590", brand="AMD", name="Radeon RX 590", series="Radeon RX 500",
      vramGb=8, vramType="GDDR5", vramSpeedGbps=8.0, bandwidthGBs=256, tdpW=175,
      timeSpyGraphics=4777, msrpUsd=279, releaseYear=2018, searchQuery="RX 590",
      includePatterns=[r"\b590\b"], excludePatterns=[r"gtx\s*590"]),
    m(id="rx-vega-56", brand="AMD", name="Radeon RX Vega 56", series="Radeon Vega",
      vramGb=8, vramType="HBM2", vramSpeedGbps=1.6, bandwidthGBs=410, tdpW=210,
      timeSpyGraphics=6766, msrpUsd=399, releaseYear=2017, searchQuery="RX Vega 56",
      includePatterns=[r"vega\s*56"], excludePatterns=[]),
    m(id="rx-vega-64", brand="AMD", name="Radeon RX Vega 64", series="Radeon Vega",
      vramGb=8, vramType="HBM2", vramSpeedGbps=1.9, bandwidthGBs=484, tdpW=295,
      timeSpyGraphics=7352, msrpUsd=499, releaseYear=2017, searchQuery="RX Vega 64",
      includePatterns=[r"vega\s*64"], excludePatterns=[]),
    m(id="radeon-vii", brand="AMD", name="Radeon VII", series="Radeon Vega",
      vramGb=16, vramType="HBM2", vramSpeedGbps=2.0, bandwidthGBs=1024, tdpW=300,
      timeSpyGraphics=10600, msrpUsd=699, releaseYear=2019, searchQuery="Radeon VII",
      includePatterns=[r"radeon\s*vii"], excludePatterns=[]),
    # ---------------- AMD Radeon RX 5000 ----------------
    m(id="rx-5500-xt-4gb", brand="AMD", name="Radeon RX 5500 XT 4GB", series="Radeon RX 5000",
      vramGb=4, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=224, tdpW=130,
      timeSpyGraphics=4856, msrpUsd=169, releaseYear=2019, searchQuery="RX 5500 XT",
      includePatterns=[r"5500\s*xt"], excludePatterns=[r"5500\s*m"], requirePatterns=[r"\b4\s*gb?\b"]),
    m(id="rx-5500-xt-8gb", brand="AMD", name="Radeon RX 5500 XT 8GB", series="Radeon RX 5000",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=224, tdpW=130,
      timeSpyGraphics=4856, msrpUsd=199, releaseYear=2019, searchQuery="RX 5500 XT",
      includePatterns=[r"5500\s*xt"], excludePatterns=[r"5500\s*m", r"\b4\s*gb?\b"]),
    m(id="rx-5600-xt", brand="AMD", name="Radeon RX 5600 XT", series="Radeon RX 5000",
      vramGb=6, vramType="GDDR6", vramSpeedGbps=12.0, bandwidthGBs=288, tdpW=160,
      timeSpyGraphics=7580, msrpUsd=279, releaseYear=2020, searchQuery="Radeon RX 5600 XT",
      includePatterns=[r"5600\s*xt"], excludePatterns=[r"5600\s*m"]),
    m(id="rx-5700", brand="AMD", name="Radeon RX 5700", series="Radeon RX 5000",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=448, tdpW=180,
      timeSpyGraphics=8310, msrpUsd=349, releaseYear=2019, searchQuery="RX 5700",
      includePatterns=[r"\b5700\b"], excludePatterns=[r"5700\s*xt", r"5700\s*m"]),
    m(id="rx-5700-xt", brand="AMD", name="Radeon RX 5700 XT", series="Radeon RX 5000",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=448, tdpW=225,
      timeSpyGraphics=9394, msrpUsd=399, releaseYear=2019, searchQuery="RX 5700",
      includePatterns=[r"5700\s*xt"], excludePatterns=[]),
    # ---------------- AMD Radeon RX 6000 ----------------
    m(id="rx-6400", brand="AMD", name="Radeon RX 6400", series="Radeon RX 6000",
      vramGb=4, vramType="GDDR6", vramSpeedGbps=16.0, bandwidthGBs=128, tdpW=53,
      timeSpyGraphics=3602, msrpUsd=159, releaseYear=2022, searchQuery="Radeon RX 6400",
      includePatterns=[r"\b6400\b"], excludePatterns=[r"6400\s*m"]),
    m(id="rx-6500-xt", brand="AMD", name="Radeon RX 6500 XT", series="Radeon RX 6000",
      vramGb=4, vramType="GDDR6", vramSpeedGbps=18.0, bandwidthGBs=144, tdpW=107,
      timeSpyGraphics=4967, msrpUsd=199, releaseYear=2022, searchQuery="RX 6500 XT",
      includePatterns=[r"6500\s*xt"], excludePatterns=[r"6500\s*m"]),
    m(id="rx-6600", brand="AMD", name="Radeon RX 6600", series="Radeon RX 6000",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=224, tdpW=132,
      timeSpyGraphics=8150, msrpUsd=329, releaseYear=2021, searchQuery="RX 6600",
      includePatterns=[r"\b6600\b"], excludePatterns=[r"6600\s*xt", r"6600\s*m"]),
    m(id="rx-6600-xt", brand="AMD", name="Radeon RX 6600 XT", series="Radeon RX 6000",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=14.0, bandwidthGBs=224, tdpW=160,
      timeSpyGraphics=9717, msrpUsd=379, releaseYear=2021, searchQuery="RX 6600",
      includePatterns=[r"6600\s*xt"], excludePatterns=[r"\bm\b.*6600|6600.*\bm\b"]),
    m(id="rx-6650-xt", brand="AMD", name="Radeon RX 6650 XT", series="Radeon RX 6000",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=17.5, bandwidthGBs=280, tdpW=180,
      timeSpyGraphics=9983, msrpUsd=399, releaseYear=2022, searchQuery="RX 6650 XT",
      includePatterns=[r"\b6650\b"], excludePatterns=[r"6650\s*m"]),
    m(id="rx-6700-xt", brand="AMD", name="Radeon RX 6700 XT", series="Radeon RX 6000",
      vramGb=12, vramType="GDDR6", vramSpeedGbps=16.0, bandwidthGBs=384, tdpW=230,
      timeSpyGraphics=12753, msrpUsd=479, releaseYear=2021, searchQuery="RX 6700 XT",
      includePatterns=[r"6700\s*xt"], excludePatterns=[r"6700\s*m"]),
    m(id="rx-6750-xt", brand="AMD", name="Radeon RX 6750 XT", series="Radeon RX 6000",
      vramGb=12, vramType="GDDR6", vramSpeedGbps=18.0, bandwidthGBs=432, tdpW=250,
      timeSpyGraphics=13535, msrpUsd=549, releaseYear=2022, searchQuery="RX 6750 XT",
      includePatterns=[r"\b6750\b"], excludePatterns=[r"6750\s*m"]),
    m(id="rx-6800", brand="AMD", name="Radeon RX 6800", series="Radeon RX 6000",
      vramGb=16, vramType="GDDR6", vramSpeedGbps=16.0, bandwidthGBs=512, tdpW=250,
      timeSpyGraphics=15647, msrpUsd=579, releaseYear=2020, searchQuery="RX 6800",
      includePatterns=[r"\b6800\b"], excludePatterns=[r"6800\s*xt", r"6800\s*m"]),
    m(id="rx-6800-xt", brand="AMD", name="Radeon RX 6800 XT", series="Radeon RX 6000",
      vramGb=16, vramType="GDDR6", vramSpeedGbps=16.0, bandwidthGBs=512, tdpW=300,
      timeSpyGraphics=19003, msrpUsd=649, releaseYear=2020, searchQuery="RX 6800",
      includePatterns=[r"6800\s*xt"], excludePatterns=[]),
    m(id="rx-6900-xt", brand="AMD", name="Radeon RX 6900 XT", series="Radeon RX 6000",
      vramGb=16, vramType="GDDR6", vramSpeedGbps=16.0, bandwidthGBs=512, tdpW=300,
      timeSpyGraphics=20416, msrpUsd=999, releaseYear=2020, searchQuery="RX 6900 XT",
      includePatterns=[r"6900\s*xt"], excludePatterns=[]),
    m(id="rx-6950-xt", brand="AMD", name="Radeon RX 6950 XT", series="Radeon RX 6000",
      vramGb=16, vramType="GDDR6", vramSpeedGbps=18.0, bandwidthGBs=576, tdpW=335,
      timeSpyGraphics=21770, msrpUsd=1099, releaseYear=2022, searchQuery="RX 6950 XT",
      includePatterns=[r"\b6950\b"], excludePatterns=[r"6950\s*m"]),
    # ---------------- AMD Radeon RX 7000 ----------------
    m(id="rx-7600", brand="AMD", name="Radeon RX 7600", series="Radeon RX 7000",
      vramGb=8, vramType="GDDR6", vramSpeedGbps=18.0, bandwidthGBs=288, tdpW=165,
      timeSpyGraphics=10800, msrpUsd=269, releaseYear=2023, searchQuery="RX 7600",
      includePatterns=[r"\b7600\b"], excludePatterns=[r"7600\s*xt", r"7600\s*m"]),
    m(id="rx-7600-xt", brand="AMD", name="Radeon RX 7600 XT", series="Radeon RX 7000",
      vramGb=16, vramType="GDDR6", vramSpeedGbps=18.0, bandwidthGBs=288, tdpW=190,
      timeSpyGraphics=11200, msrpUsd=329, releaseYear=2024, searchQuery="RX 7600",
      includePatterns=[r"7600\s*xt"], excludePatterns=[r"\bm\b.*7600|7600.*\bm\b"]),
    m(id="rx-7700-xt", brand="AMD", name="Radeon RX 7700 XT", series="Radeon RX 7000",
      vramGb=12, vramType="GDDR6", vramSpeedGbps=18.0, bandwidthGBs=432, tdpW=245,
      timeSpyGraphics=17600, msrpUsd=449, releaseYear=2023, searchQuery="RX 7700 XT",
      includePatterns=[r"7700\s*xt"], excludePatterns=[]),
    m(id="rx-7800-xt", brand="AMD", name="Radeon RX 7800 XT", series="Radeon RX 7000",
      vramGb=16, vramType="GDDR6", vramSpeedGbps=19.5, bandwidthGBs=624, tdpW=263,
      timeSpyGraphics=19300, msrpUsd=499, releaseYear=2023, searchQuery="RX 7800 XT",
      includePatterns=[r"7800\s*xt"], excludePatterns=[]),
    m(id="rx-7900-gre", brand="AMD", name="Radeon RX 7900 GRE", series="Radeon RX 7000",
      vramGb=16, vramType="GDDR6", vramSpeedGbps=18.0, bandwidthGBs=576, tdpW=260,
      timeSpyGraphics=20400, msrpUsd=549, releaseYear=2024, searchQuery="RX 7900 GRE",
      includePatterns=[r"7900\s*gre", r"golden\s*rabbit"], excludePatterns=[]),
    m(id="rx-7900-xt", brand="AMD", name="Radeon RX 7900 XT", series="Radeon RX 7000",
      vramGb=20, vramType="GDDR6", vramSpeedGbps=20.0, bandwidthGBs=800, tdpW=315,
      timeSpyGraphics=24700, msrpUsd=899, releaseYear=2022, searchQuery="RX 7900 XT",
      includePatterns=[r"7900\s*xt\b"], excludePatterns=[r"xtx"]),
    m(id="rx-7900-xtx", brand="AMD", name="Radeon RX 7900 XTX", series="Radeon RX 7000",
      vramGb=24, vramType="GDDR6", vramSpeedGbps=20.0, bandwidthGBs=960, tdpW=355,
      timeSpyGraphics=28300, msrpUsd=999, releaseYear=2022, searchQuery="RX 7900 XTX",
      includePatterns=[r"7900\s*xtx\b"], excludePatterns=[]),
]

def main():
    # apply the strict/loose/context derivation to every model
    for x in MODELS:
        derive(x)

    # sanity checks
    ids = [x["id"] for x in MODELS]
    assert len(ids) == len(set(ids)), "duplicate ids"
    bad = []
    for x in MODELS:
        for key in ("includePatterns", "looseIncludePatterns", "contextPatterns", "excludePatterns", "requirePatterns", "mentionPatterns"):
            for p in x.get(key, []):
                try:
                    re.compile(p, re.IGNORECASE)
                except re.error as e:
                    bad.append((x["id"], p, str(e)))
    if bad:
        for b in bad: print("BAD REGEX:", b)
        sys.exit(1)
    # confusables must NOT cross-match: run quick self-tests
    # (mirrors GpuCatalog.TitleMatches: strict include, or loose include + context;
    #  excludes are forgiven when directly negated like "not a 3080 Ti")
    def matches(model, title):
        t = title.lower()
        if model.get("requirePatterns") and not any(re.search(p, t, re.IGNORECASE) for p in model["requirePatterns"]):
            return False
        strict = any(re.search(p, t, re.IGNORECASE) for p in model["includePatterns"])
        loose = any(re.search(p, t, re.IGNORECASE) for p in model["looseIncludePatterns"])
        if not strict and not loose:
            return False
        if not strict and not any(re.search(p, t, re.IGNORECASE) for p in model["contextPatterns"]):
            return False
        for p in model.get("excludePatterns", []):
            m2 = re.search(p, t, re.IGNORECASE)
            if m2:
                # VRAM-shaped excludes ("4gb", "8g") are never negated - "(not XT) 4GB"
                # must NOT forgive the 4GB conflict. Model-suffix excludes ("3080 ti") are
                # forgiven when directly negated ("not a 3080 Ti").
                if re.match(r"^\d{1,2}\s*g[bb]?e?d?\d*$", m2.group(0), re.IGNORECASE):
                    return False
                before = t[max(0, m2.start() - 24):m2.start()]
                if not re.search(r"\b(?:not|no|non|never|without)\s+(?:a\s+|an\s+|the\s+)?(?:\S+\s+){0,2}$", before):
                    return False
        return True
    byid = {x["id"]: x for x in MODELS}
    tests = [
        ("rtx-3080-10gb", "MSI GeForce RTX 3080 Ventus 3X 10G OC", True),
        ("rtx-3080-10gb", "NVIDIA GeForce RTX 3080 Ti Founders Edition", False),
        ("rtx-3080-10gb", "EVGA RTX 3080 12GB FTW3 Ultra", False),
        ("rtx-3080-12gb", "EVGA RTX 3080 12GB FTW3 Ultra", True),
        ("rtx-3080-12gb", "RTX 3080 Ti 12GB", False),
        ("rtx-3080-ti", "NVIDIA GeForce RTX 3080 Ti Founders Edition", True),
        ("gtx-1060-3gb", "Gigabyte GTX 1060 Windforce OC 3GB", True),
        ("gtx-1060-3gb", "Gigabyte GTX 1060 WINDFORCE 6GB", False),
        ("gtx-1060-6gb", "ASUS GTX 1060 6GB Dual", True),
        ("gtx-1060-6gb", "P106-100 Mining Card 6GB", False),  # p106 excluded via generic list; also no include here
        ("rx-580-8gb", "Sapphire Pulse Radeon RX 580 8GB", True),
        ("rx-580-8gb", "XFX RX 580 4GB GTS Black", False),
        ("rx-580-8gb", "RX 580 2048SP 8GB", False),
        ("rx-570-4gb", "MSI Radeon RX 570 Armor 8GB OC", False),
        ("rx-570-8gb", "MSI Radeon RX 570 Armor 8GB OC", True),
        ("rx-7900-xt", "AMD Radeon RX 7900 XT Reference", True),
        ("rx-7900-xt", "AMD Radeon RX 7900 XTX", False),
        ("rx-7900-xtx", "AMD Radeon RX 7900 XTX", True),
        ("rtx-4070-ti", "Gigabyte RTX 4070 Ti Gaming OC", True),
        ("rtx-4070-ti", "Gigabyte RTX 4070 Ti Super Gaming OC", False),
        ("rtx-4070-ti-super", "Gigabyte RTX 4070 Ti Super Gaming OC", True),
        ("rtx-4070", "Zotac RTX 4070 Twin Edge", True),
        ("rtx-4070", "Zotac RTX 4070 Super Twin Edge", False),
        ("rtx-4060", "RTX 4060 Dual OC 8GB", True),
        ("rtx-4060", "RTX 4060 Ti 16GB", False),
        ("rx-6600", "ASRock RX 6600 Challenger D 8GB", True),
        ("rx-6600", "ASRock RX 6600 XT Challenger D 8GB", False),
        ("rx-5700", "Sapphire Pulse RX 5700 8GB", True),
        ("rx-5700", "Sapphire Pulse RX 5700 XT 8GB", False),
        ("titan-x-maxwell", "NVIDIA TITAN X Pascal 12GB", False),
        ("titan-x-maxwell", "NVIDIA Titan Xp 12GB", False),
        ("titan-x-maxwell", "NVIDIA GeForce GTX TITAN X 12GB GDDR5 Graphics Card Video Card", True),
        ("titan-x-maxwell", "NVIDIA GeForce GTX Titan X 12GB 2015", True),
        ("titan-xp", "NVIDIA TITAN X Pascal 12GB", True),
        ("titan-xp", "NVIDIA Titan Xp 12GB", True),
        ("titan-xp", "NVIDIA Titan X (Pascal) 12GB GDDR5X", True),
        ("titan-xp", "NVIDIA GeForce GTX Titan X (Maxwell) 12GB", False),
        ("gtx-1050", "EVGA GTX 1050 Ti SC Gaming 4GB", False),
        ("gtx-1050-ti", "EVGA GTX 1050 Ti SC Gaming 4GB", True),
        ("gtx-1660", "GTX 1660 Super Gaming X", False),
        ("gtx-1660-super", "GTX 1660 Super Gaming X", True),
        ("rtx-3050-8gb", "RTX 3050 8GB Dual OC", True),
        ("rtx-3050-8gb", "RTX 3050 6GB Low Profile", False),
        ("rtx-3050-6gb", "RTX 3050 6GB Low Profile", True),
        ("rx-5500-xt-8gb", "Sapphire Pulse RX 5500 XT 8GB", True),
        ("rx-5500-xt-4gb", "Sapphire Pulse RX 5500 XT 4GB", True),
        ("rx-5500-xt-8gb", "Sapphire Pulse RX 5500 XT 4GB", False),
        ("rtx-3060-12gb", "RTX 3060 12GB Gaming OC", True),
        ("rtx-3060-8gb", "RTX 3060 8GB", True),
        ("rtx-3060-ti", "RTX 3060 Ti 8GB", True),
        ("rtx-3060-12gb", "RTX 3060 Ti 8GB", False),
        # --- real-world junk that MUST NOT match (from live eBay data) ---
        ("rx-570-4gb", "Genuine OEM Original Parts for Yamaha RX-570 Stereo Receiver", False),
        ("rx-570-4gb", "YAMAHA RX-570 RX-770 Receiver Owners Manual Original", False),
        ("rx-570-4gb", "Pioneer RX-570 RX-570S RX-370 Double Cassette Receiver OEM Service Manual", False),
        ("rx-580-8gb", "Epson Stylus Photo RX 580 POWER SUPPLY BOARD 2110194 EPS-118 TESTED", False),
        ("rx-6400", "KINGSTON 1 GB 1Rx8 PC2 6400 S 666 12 82. Memory stick.", False),
        ("rx-6400", "LOT OF 3 HYNIX HYMP512U64CP8-S6 1GB 2RX8 PC2-6400U-666-12 RAM", False),
        ("rx-6600", "HP LED DISPLAY BOARD RX36/6600", False),
        ("rx-6600", "Vintage G-Shock DW-6600 Gundam RX78 Metallic RED UNIQUE Customized Only one", False),
        ("rx-5600-xt", "GAINWARD GeFORCE FX5600XT 128MB DDR AGP GRAPHICS CARD DVI VGA S-Video", False),
        ("rx-5600-xt", "Msi Nvidia GeForce Fx 5600 Xt 128Mb Ms-8930", False),
        ("rx-5600-xt", "AOPEN NVIDIA GEFORCE FX 5600 XT 128MB FX5600XT-DV128 AGP", False),
        ("rx-5600-xt", "Trimble 20898 TDC-1 Datalogger 4000 4400 Geodimeter 5600 Rec. Antenna Cable", False),
        ("gt-1030", "Mini GT Mercedes Benz 190E 2.3 16 #6 SCHURTI - 1030", False),
        ("gt-1030", "Genuine NEC MT830/1030 Projector Lamp for NEC GT2000 MT1030 MT830 S830 GT2000", False),
        ("gt-1030", "mr-restore Kawasaki Z1100 GT550 EL250 EX250 KLE500 etc. Regulator Rectifier - 21066-1030", False),
        ("titan-xp", "LEGO Creator Designer Set Titan XP 4508 100% Complete w/ Manual & Box", False),
        ("titan-xp", "LEGO CREATOR: Titan XP (4508) -Complete With Box And Manual", False),
        ("rtx-2080", "heatsink for Palit RTX 2080 Ti", False),
        ("rtx-2080-ti", "heatsink for Palit RTX 2080 Ti", True),
        ("rx-5500-xt-8gb", "AMD Radeon RX 5500 (not XT) 4GB GDDR6 HDMI/DP*2 Graphics Card", False),
        ("rx-5500-xt-8gb", "PowerColor Radeon RX 5500 XT 4GB GDDR6 Graphics Card (OC Edition)", False),
        ("rx-5500-xt-8gb", "AMD Radeon HP RX 5500 (not XT) 4GB GDDR6 HDMI/DP*2 Graphics Card", False),
        ("rx-590", "SRhonyra Radeon RX 590 8GB GDDR5 Graphics Card SR59D5M8G1/RX590GME", False),
        ("rx-590", "AMD Radeon RX 590 GME 8GB GDDR5 Desktop Graphics Card", False),
        ("gtx-1060-6gb", "MSI GEFORCE GTX 1060 3GT OC", False),
        ("gtx-1060-6gb", "NVIDIA GeForce GTX 1060 3gb ddr5 vram", False),
        ("gtx-1060-3gb", "NVIDIA GeForce GTX 1060 3gb ddr5 vram", True),
        # --- real-world listings that MUST match ---
        ("rx-570-4gb", "ASRock Phantom Gaming GDR RX570 4GB PCI-E 3x DisplayPort/HDMI/DVI Graphic Card", True),
        ("rx-570-8gb", "RX-570P8D VL.0 RS XXX ED RX 570 8GB 1286M D5 3xDP HDMI DVI", True),
        ("rx-570-4gb", "Sapphire RX570 4GB", True),
        ("gt-1030", "GT1030", True),
        ("gt-1030", "GIGABYTE GeForceGT 1030 Graphics Card GV 1030D4-2GL", False),  # DDR4 SKU - excluded for GDDR5 price purity
        ("gtx-1060-6gb", "ZOTAC GEFORCE GTX 1060 CARD", True),
        ("rx-7900-gre", "GIGABYTE GEFORCE RX 7900 GRE GAMING OC 16GB GDDR6 256 Bit Bus", True),
        ("rx-5600-xt", "rx 5600 xt 6gb", True),
        ("titan-xp", "NVIDIA GeForce GTX TITAN XP 12GB GDDR5X Graphics Card 900-1G611-2530-000", True),
        ("titan-xp", "NVIDIA GeForce GTX Titan X Pascal EK Waterblocked 12GB GDDRX5 Graphics Card", True),
        ("titan-x-maxwell", "NVIDIA GeForce GTX TITAN X 12GB Maxwell GM200 Tested", True),
        ("rtx-4060-ti-8gb", "Gigabyte RTX 4060 Ti Gaming OC 8GB", True),
    ]
    failed = 0
    for mid, title, want in tests:
        got = matches(byid[mid], title)
        if got != want:
            print(f"SELFTEST FAIL: {mid} vs '{title}': got {got}, want {want}")
            failed += 1
    if failed:
        sys.exit(1)

    out = os.path.join(os.path.dirname(__file__), "..", "src", "GPUScout", "Core", "Data", "gpu_catalog.json")
    out = os.path.abspath(out)
    for x in MODELS:
        x.setdefault("requirePatterns", [])
        # order keys nicely
    data = {"schemaVersion": 2, "models": MODELS}
    with open(out, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=1, ensure_ascii=False)
        f.write("\n")
    print(f"Wrote {out} with {len(MODELS)} models. All self-tests passed ({len(tests)} cases).")

if __name__ == "__main__":
    main()
