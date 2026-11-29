# GPUScout - eBay GPU Deal Hunter

# [Download the latest release](https://github.com/diiiamondmaster/gpuscout/releases)

Grab **`GPUScout-vX.X.X-win-x64.zip`** from the Releases page - just the runnable files,
no git needed. Extract it to any folder you can write to (e.g. `Documents\GPUScout`,
**not** `Program Files`) and run **`GPUScout.exe`**. Everything is self-contained -
no .NET install, no prerequisites.

![Deal List](docs/screenshots/deal-list.png)

![RAM Tracker](docs/screenshots/ram-tracker.png)

![Drives Tracker](docs/screenshots/drives-tracker.png)

GPUScout scans eBay for the lowest-priced **working used** GPUs, tracks market prices
over time, and ranks every card by price-to-performance using baked-in 3DMark Time Spy
scores. Every listing gets one of three verdicts: **rejected** (broken/parts-only/
box-only/laptop/whole-PC/digital-scam junk - never shown), **flagged for review**
(untested, scam-level prices, brand-new sellers, wrong eBay category, comparison
titles - shown in amber but never counted), or **clean** (counts toward the recorded
market price). This catches junk without raising price floors, so genuinely low-priced
deals stay visible in the review queue.

## Quick start

1. Download and extract the release zip, run `GPUScout.exe`.
2. Create free eBay API keys (5 minutes, no credit card): **[docs/SETUP.md](docs/SETUP.md)**.
3. Paste your App ID + Cert ID into Settings and click **Test connection**.
4. Set your zip code (used for accurate price + shipping sorting), click **Scan Now**.
5. Leave it running - it auto-scans on a schedule (default: every 3 hours) and builds
   your long-term price history. It starts with Windows, minimized, by default; all of
   that is configurable in Settings.

Want to kick the tires first? Run `GPUScout.exe --demo` for a fully populated demo
database with 3 weeks of synthetic market data (clearly marked, stored separately from
your real data).

## What it does

- **Deal List** - one row per GPU model (78 models: NVIDIA GT 1030 through RTX 4090,
  AMD RX 570 through RX 7900 XTX). Sorted by **Time Spy points per dollar** by
  default so the best value floats to the top. Search by name, filter by brand, VRAM,
  Time Spy, max price and minimum score/$ (plus a "more filters" row for VRAM
  speed / bandwidth / TDP), then click a row to see the current lowest-priced used
  listings and open the cheapest one on eBay with one click.
- **RAM Tracker** - 31 series across DDR3, DDR3 Registered ECC, DDR4, DDR4 Registered
  ECC and DDR5, each split by speed (1066 through 8000 MT/s). The searchable,
  filterable list shows the best listing per series ranked by **$/TB** (search by
  series, brand or listing text; filter by type, speed, minimum kit size and max
  $/TB; single sticks, 2-stick kits and 4-stick kits - the 4-stick ones can be turned
  off). The value is speed-weighted: 2.5% of the speed difference for DDR3, 5% for
  DDR4 and 7.5% for DDR5, so a faster kit needs slightly fewer dollars per TB to win.
  Charts track the average-of-lowest-3 $/TB per speed series.
- **Drives Tracker** - 25 buckets: SATA HDDs (500GB through 6TB), and 2.5" SATA SSDs,
  M.2 SATA, NVMe Gen3 / Gen4 (each 256GB / 512GB / 1TB / 2TB) plus NVMe Gen5 (512GB+,
  the smallest Gen5 drives made). Generation is detected from explicit "Gen4/PCIe 5.0"
  tokens plus a built-in table of known SSD models (a bare "SN850X" files under Gen4,
  an unmarked OEM pull defaults to Gen3). The list is searchable and filterable
  (category, capacity, max $/TB); rankings are $/TB within each capacity bucket;
  charts track the average-of-lowest-3 total price.
- **Price History** - pick any models and chart the average-of-lowest-3 price over time.
  Zoom with the mouse wheel, pan by dragging, hover for exact values, double-click to
  reset. Presets for whole GPU generations.
- **Scan & Schedule** - run scans manually or on a configurable schedule (any list of
  daily times). A full log shows exactly what was found and what was filtered out.
- **Settings** - eBay keys, zip code, scan times, which categories to scan (GPUs /
  RAM / drives), junk-listing filters (fully editable), which models to track, Windows
  startup options, data folder and backups.

### How listings are filtered

Every listing gets one of **three verdicts** - REJECT (certain junk, hidden),
FLAG (suspicious, shown in amber for review, never counted) or CLEAN (counted):

1. eBay-side: condition = Used (plus used sub-grades; "For parts or not working"
   excluded at the API level), Buy-It-Now only, USD, price above a per-model scam floor.
2. Title must match the exact model - a "3080 Ti" never counts as a "3080", a 4GB RX 580
   never counts as an 8GB, a "Gaming 3X" cooler name is not a 3-card lot, and "not a
   3080 Ti" is understood as a plain 3080.
3. Cross-model analysis: a title that leads with a *different* GPU ("GTX 1070 vs RTX
   3080", "3070 or 3080, pick one") or joins two models like a bundle ("3080 + 3090")
   is rejected; "selling my 3080, upgraded from a 3070" passes clean.
4. Title junk filter (fully editable in Settings): broken, bricked, for parts/parts
   only, for repair, faulty, damaged, artifacts, no display, dead, overheating,
   crashing, fan problems, **gutted boards ("no core", "no vram", "no pcb", "without
   pcb board", "core and vram removed", "vram harvested", bare PCB, stripped)**,
   bracket/backplate/box ("box only", "box for ...", "packaging only")/heatsink/
   water-block/cooler-shroud/riser/IO-shield/cable/thermal-pad/keychain/mousepad
   sales, 3D-printed trinkets, dummy/replica cards, digital codes and gift-card
   scams, repair services, laptop/MXM cards, mining-only P10x/CMP cards, whole-PC
   and system-bundle listings ("pulled from my gaming PC" passes), and problem-words
   unless negated ("no issues", "zero problems"). A card WITH a water block installed
   ("with water block", "EK Waterblocked") still passes - the block being the product
   ("Corsair XG7 RTX 4090 GPU Water Block") is rejected.
5. Multi-card lots ("2x RTX 3080") are excluded by default (toggle in Settings).
6. Review-queue signals: untested, as-is, refurbished, accessory phrasing ("for RTX
   3080"), other models mentioned in comparison, sellers with < 10 feedback or < 90%,
   odd eBay categories, prices below the scam floor, and prices below 40% of the
   model's rolling 30-day market median - all visible in amber, none counted.
7. Shipping transparency: every price is a landed total (item + shipping to your zip).
   Listings whose shipping cost eBay's API does not expose (calculated shipping,
   some pickup setups) are shown as `$price + ?ship` in the review queue instead of
   being counted as free - the real cost is fetched from the item's own API page and
   the listing is promoted back to clean when it turns out to be known.

See **[docs/FILTERING.md](docs/FILTERING.md)** for the complete list and rationale.

### RAM and drive filtering

The same three-verdict engine guards the parts trackers, with rules built from a
corpus of live eBay search results:

- **RAM**: the title must state the DDR generation, a single consistent speed (a
  "DDR5-6000" kit whose PC5-57600 token means 7200 is rejected as ambiguous), a
  parseable kit capacity ("16GB (2x8GB)" = 16GB, 2 sticks; a bare "2x8GB" = 16GB),
  and a kit size of 1, 2 or 4 sticks. Registered/server sticks only match the
  REG ECC series, "Non-ECC" wording stays consumer, ECC-unbuffered is excluded
  from both, and LPDDR (soldered) is rejected. Box-only listings, GPUs caught by
  DDR queries ("Quadro 6000 DDR5"), motherboards advertising "DDR4 4000", whole
  thin clients, heat-spreader products and multi-capacity pick lists are all
  rejected outright.
- **Drives**: capacity must match the bucket (multi-capacity "128 256 512GB 1TB"
  pick lists and "80GB to 2TB" ranges are rejected), interface must match (SAS,
  SCSI, U.2 and Apple blade SSDs never enter the SATA/NVMe buckets; M.2 SATA and
  NVMe are kept apart; SSHDs are excluded), PCIe generation must be evidenced
  (explicit token or a known model; conflicting tokens reject), and the usual
  junk (box only, trays/caddies, PCBs, enclosures, adapters, "Windows 11
  installed" drives, external/portable/USB) is rejected.
- Both trackers apply $/GB sanity bounds per family (a $3 "32GB DDR4 kit" or a $648
  1TB SATA SSD is rejected), deep-verify the cheapest listings' category via the
  item API, patch the authoritative shipping cost, and flag unknown-shipping /
  new-seller / below-median listings for review - exactly like the GPU pipeline.

### Price-to-performance

Each model's 3DMark **Time Spy Graphics** score is baked into the app. Since v1.3.0
these are **real measured values**: averages of 3DMark's global result database
(single-GPU runs) for 56 cards, cross-checked consensus for everything newer - not
estimates (v1.0-v1.2 carried estimated scores that were off by up to ~40%, e.g. the
GTX 1060 6GB was listed 5,800 vs ~4,200 real). The **Score/$** column divides the
score by the average-of-lowest-3 price - higher is better value, the convention used
by most benchmark sites. (v1.4.0 also fixed the Titan X split: plain "Titan X"
listings are the 2015 Maxwell card at ~5,900 points, while "Titan Xp" and "Titan X
Pascal" share the ~10,500-point Pascal entry.) Sources and confidence notes for
every score: **[docs/TIME_SPY.md](docs/TIME_SPY.md)**.

## Data, updates and privacy

- All your data (settings, database, logs, backups) lives in `%APPDATA%\GPUScout` and is
  **never touched by app updates**.
- **Check for Updates** (top-right) queries this repository's Releases, downloads the
  new package, backs up your database, swaps the app folder and restarts - your data,
  schedule and keys survive intact.
- GPU specs and Time Spy scores are embedded in the app - no telemetry, no accounts.
- CPU and PSU trackers are planned next - the navigation already reserves their
  sections. The RAM and drive trackers shipped in v1.4.0; the full UI redesign,
  searchable parts lists, the 256GB SSD tier and the switch to $/TB shipped in
  v1.5.0.

## Building from source

Requires the .NET 8 SDK.

```
dotnet build src/GPUScout/GPUScout.csproj -c Release          # build
dotnet test tests/GPUScout.Tests/GPUScout.Tests.csproj        # run the 1,465 test cases
dotnet publish src/GPUScout/GPUScout.csproj -c Release -r win-x64 --self-contained -o publish/win-x64
```

The GPU catalog is generated by `scripts/make_catalog.py` (with built-in self-tests)
into `src/GPUScout/Core/Data/gpu_catalog.json`; the app icon by `scripts/make_icon.py`.
`scripts/ui_shots.py` renders every page under Xvfb for visual verification.

MIT licensed - see [LICENSE](LICENSE). eBay API usage is subject to eBay's Developer
Program terms; you use your own API keys and your own API quota (a full scan of all
134 series - 78 GPUs + 31 RAM + 25 drives - uses roughly 150-350 calls against the
free 5,000/day allocation; turn off categories you don't care about in Settings).
