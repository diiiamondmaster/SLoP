# GPUScout - eBay GPU Deal Hunter

# [Download the latest release](https://github.com/diiiamondmaster/gpuscout/releases)

Grab **`GPUScout-vX.X.X-win-x64.zip`** from the Releases page - just the runnable files,
no git needed. Extract it to any folder you can write to (e.g. `Documents\GPUScout`,
**not** `Program Files`) and run **`GPUScout.exe`**. Everything is self-contained -
no .NET install, no prerequisites.

![Deal List](docs/screenshots/deal-list.png)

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
  AMD RX 570 through RX 7900 XTX). Sorted by **$ per 1,000 Time Spy points** by default
  so the best value floats to the top. Click a row to see the current lowest-priced
  used listings, then open the cheapest one on eBay with one click.
- **Price History** - pick any models and chart the average-of-lowest-3 price over time.
  Zoom with the mouse wheel, pan by dragging, hover for exact values, double-click to
  reset. Presets for whole GPU generations.
- **Scan & Schedule** - run scans manually or on a configurable schedule (any list of
  daily times). A full log shows exactly what was found and what was filtered out.
- **Settings** - eBay keys, zip code, scan times, junk-listing filters (fully editable),
  which models to track, Windows startup options, data folder and backups.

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

### Price-to-performance

Each model's 3DMark **Time Spy Graphics** score is baked into the app. Since v1.3.0
these are **real measured values**: averages of 3DMark's global result database
(single-GPU runs) for 56 cards, cross-checked consensus for everything newer - not
estimates (v1.0-v1.2 carried estimated scores that were off by up to ~40%, e.g. the
GTX 1060 6GB was listed 5,800 vs ~4,200 real). The $/1k pts column divides the
average-of-lowest-3 price by the score - lower is better value. Sources and
confidence notes for every score: **[docs/TIME_SPY.md](docs/TIME_SPY.md)**.

## Data, updates and privacy

- All your data (settings, database, logs, backups) lives in `%APPDATA%\GPUScout` and is
  **never touched by app updates**.
- **Check for Updates** (top-right) queries this repository's Releases, downloads the
  new package, backs up your database, swaps the app folder and restarts - your data,
  schedule and keys survive intact.
- GPU specs and Time Spy scores are embedded in the app - no telemetry, no accounts.
- CPU and RAM deal hunting are planned (placeholders in the navigation); the
  price-to-performance formula will be refined in future releases.

## Building from source

Requires the .NET 8 SDK.

```
dotnet build src/GPUScout/GPUScout.csproj -c Release          # build
dotnet test tests/GPUScout.Tests/GPUScout.Tests.csproj        # run the 206 tests
dotnet publish src/GPUScout/GPUScout.csproj -c Release -r win-x64 --self-contained -o publish/win-x64
```

The GPU catalog is generated by `scripts/make_catalog.py` (with built-in self-tests)
into `src/GPUScout/Core/Data/gpu_catalog.json`; the app icon by `scripts/make_icon.py`.
`scripts/ui_shots.py` renders every page under Xvfb for visual verification.

MIT licensed - see [LICENSE](LICENSE). eBay API usage is subject to eBay's Developer
Program terms; you use your own API keys and your own API quota (a full 78-model scan
uses roughly 80-160 calls against the free 5,000/day allocation).
