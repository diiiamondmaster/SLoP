# v1.7.0 - Quality pass: laptop-GPU lockout, RAM rework, drive floors

**Live-API validated**: every rule change in this release was verified against real
eBay searches, real multi-variation listings and the real item-group endpoint before
shipping (probe scripts: `scripts/probe_v17*.py`).

## GPUs

- **Laptop GPUs locked out on three levels.** Title patterns now cover every laptop
  product line (ROG Strix Scar / G15-G17, Zephyrus, Razer Blade 14-18, Alienware
  m/x-series, Omen, Legion, Predator/Helios, Katana, Nitro 5/7/V/16/17, MSI
  GE/GS/GT/Raider/Stealth/Sword/Vector/Crosshair, TUF Gaming A15/F15, Dell G15/G16,
  XPS, and more) plus mobile-chip tokens (GA104M, GN20-E...). The headline rule is
  the **VRAM mismatch**: a "3080 Ti 16GB" can only be the laptop card (desktop is
  12GB) - that is what caught the real leaks (Dell Precision mobile workstations).
  Real sibling variants (GTX 1050 Ti 2GB vs 4GB) are exempted via the catalog.
- **Seller rules loosened.** A seller with 1-2 sales is perfectly fine - eBay buyer
  protection refunds misrepresented items, so the "new seller" flag is gone and only
  the positive-feedback **percentage** is judged, with the bar moved from 90% to 50%.
- **No more backplate false positives.** "no backplate", "missing bracket" and
  "without screws" are include-guards now: a card that lacks a cosmetic part is still
  a card. Backplates sold *as the product* ("Copper Backplate for RTX 3080") are
  still rejected, and the noisy "mentions backplate" flag is gone. (This fix also
  repaired a guard bug where "B**lack**" matched the "lacks?" guard word and let
  water-block products through.)
- **Time Spy minimum is a text box** - type any threshold (the old 8/12/16/20k
  presets were too coarse).
- **Deal list shows live listings only.** Ended items are hidden from the listing
  drawer, and the Best deal column prefers the cheapest still-live listing.
- **Localized conditions handled.** Judged by eBay's conditionId (3000/4000/5000/
  6000), so French Canadian "D'occasion" listings count as Used and French junk
  words ("pour pieces", "brise", "neuf") are rejected. Common misspellings of
  "repairable" no longer slip through.
- Shipping: the buyer-location context header is now also sent on single-item calls
  so calculated shipping can resolve there too.

## RAM (full rework - capacity first)

- **Capacity is the series, speed is behind it.** The old speed-based series mixed
  $9 sticks with $90 kits in one row. New: DDR4 8-128GB, DDR5 16-96GB, DDR3 4-16GB -
  14 desktop series, all in plain dollars.
- **Laptop RAM got its own sections**: Laptop DDR4 (SO-DIMM) 4-32GB and Laptop DDR5
  (SO-DIMM) 8-64GB. SO-DIMM / 204-260-262-pin / laptop / notebook / chromebook /
  macbook markers route listings there - the desktop sections now contain exactly
  zero laptop DIMMs.
- **ECC categories removed**; any ECC / registered / RDIMM / server wording is
  rejected outright (server pulls were polluting the consumer buckets).
- **Drop-down listings expanded properly.** A multi-variation listing that would
  enter the cheapest candidates is expanded through eBay's item-group endpoint: every
  selection becomes its own tracked item with its own price, its own shipping and a
  `?var=` link that opens that exact selection on eBay. The old behavior (cheapest
  variant price attributed to the biggest title capacity, producing nonsense $/GB)
  is gone.
- **Single sticks from bigger kits fixed**: "(1 STICK ONLY) 32GB (2x16GB)" now counts
  as one 16GB stick, "16GB stick from a 32GB kit" as 16GB x1. Plural "sticks only"
  still means the whole kit.
- **Max sticks filter** (Any/1/2/4/8) replaces the old 4-stick toggle: every kit
  size stays in the database, and the list recomputes the best listing for your
  slot count.
- **Columns in the order asked for**: price, total capacity, number of sticks, speed.
- **Deeper search**: up to 3 pages per series with an 8-clean early stop, and 12
  clean snapshots stored per series so the stick/speed filters always have data.

## Drives

- **Same drop-down expansion** as RAM - multi-capacity titles are no longer silently
  dropped; they expand into per-variant items when competitive.
- **SATA HDD floors**: a *stated* spindle speed must be >= 7200rpm (7.2K ok,
  5400/5900rpm out) and a *stated* SATA link must be 6Gbps (SATA I/II out).
  Unstated specs pass.

## Other

- Fresh installs default to a 4-hour scan schedule (API headroom for the deeper
  per-series sweeps); existing installs keep their schedule.
- 1,472 tests pass, including new coverage for every live-found regression
  (the "DDRm" laptop query, the "1 STICK ONLY" kit divide, the Black/lacks guard
  collision).
