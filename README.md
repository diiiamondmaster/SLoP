# SLoP - Scraped List of Parts

*(renamed from GPUScout in v6.2.0 - your settings, scan history and kicked list move over automatically on first launch)*

# [Download the latest release](https://github.com/diiiamondmaster/SLoP/releases)

Grab **`SLoP-vX.X.X-win-x64.zip`** from the Releases page - just the runnable files,
no git needed. Extract it to any folder you can write to (e.g. `Documents\SLoP`,
**not** `Program Files`) and run **`SLoP.exe`**. Everything is self-contained -
no .NET install, no prerequisites.

![Deal List](docs/screenshots/deal-list.png)

![Build Wizard](docs/screenshots/wizard.png)

![Build Wizard Results](docs/screenshots/wizard-results.png)

![RAM List](docs/screenshots/ram-list.png)

![RAM Price History](docs/screenshots/ram-history.png)

![Drive List](docs/screenshots/drives-list.png)

![Drive Price History](docs/screenshots/drives-history.png)

![CPU List](docs/screenshots/cpu-list.png)

![CPU Price History](docs/screenshots/cpu-history.png)

![Cooler List](docs/screenshots/cooler-list.png)

![Monitor List](docs/screenshots/monitor-list.png)

![Gaming Laptop List](docs/screenshots/laptop-list.png)

SLoP scans eBay for the lowest-priced **working used** GPUs, tracks market prices
over time, ranks every card by price-to-performance on **anchored performance
scales**, and **builds complete PCs from your live scanned prices** with the
build wizard (GPU: GTX 1080 Ti = 100, a sigmoid blend of 3DMark Time Spy + Steel
Nomad; CPU: Ryzen 5 3600 = 100, separate gaming and multi-tasking scores -
**[docs/PERF_SCORES.md](docs/PERF_SCORES.md)**; the wizard:
**[docs/BUILD_WIZARD.md](docs/BUILD_WIZARD.md)**). Every listing gets one of three
verdicts: **rejected** (broken/parts-only/
box-only/laptop/whole-PC/digital-scam junk - never shown), **flagged for review**
(untested, scam-level prices, brand-new sellers, wrong eBay category, comparison
titles - shown in amber but never counted), or **clean** (counts toward the recorded
market price). This catches junk without raising price floors, so genuinely low-priced
deals stay visible in the review queue.

## Quick start

1. Download and extract the release zip, run `SLoP.exe`.
2. Create free eBay API keys (5 minutes, no credit card): **[docs/SETUP.md](docs/SETUP.md)**.
3. Paste your App ID + Cert ID into Settings and click **Test connection**.
4. Set your zip code (used for accurate price + shipping sorting), click **Scan Now**.
5. Leave it running - it auto-scans on a **quota-paced schedule**: by default it
   spends 80% of the daily eBay API budget, spread evenly across the day (see
   **[docs/API_QUOTA.md](docs/API_QUOTA.md)**), and builds your long-term price
   history. It starts with Windows, minimized, by default; all of that is
   configurable in Settings.
6. Optional: **Settings -> AI listing review -> Enable AI review -> Save**. SLoP
   downloads the local models (1.9 GB text default, 1.9 GB optional vision) and
   runs them on your CPU - six text models to pick from, all benchmarked (see
   **[docs/AI.md](docs/AI.md)**).

Want to kick the tires first? Run `SLoP.exe --demo` for a fully populated demo
database with 3 weeks of synthetic market data (clearly marked, stored separately from
your real data).

## New in v7.8.0 - named small-part categories, audit and cleanup

- **The new scrape categories are visible.** The old "Wi-Fi & fans" navigation
  entry is now **Small parts & accessories**, and its category picker names the
  family of every series: Wi-Fi, fans, thermal paste, zip ties, cable extensions,
  RAM heatsinks and ARGB controllers. The scraped products are no longer hidden
  behind one generic "accessory" label.
- **All-source cost history.** The build-wizard cost-over-time chart reads store
  price points as well as eBay, so a build whose cheapest part is a Newegg or
  AliExpress listing has a real historical line.
- **Audit cleanup.** Removed the unused cooler/case/monitor junk arrays, the
  obsolete `GameStorageTypes` option, the unused `ScanAccessories` setting, a dead
  cable regex and an unused history-page field. The default GPU and CPU
  catalogs are now built once per process instead of re-deserialized on every call.
- **Tests.** 2,025 tests pass, including new tests that every accessory series
  has a named category and that store price points feed the cost history.

[Full v7.8.0 release notes](docs/release_notes_v7.8.0.md) |
[Local scraping guide](docs/SCRAPING.md)

## New in v7.7.0 - lowest-price searches, all-source prices, no verification stalls

- **Lowest price first.** Newegg searches use `Order=1` (Newegg's Lowest Price
  sort); AliExpress uses `SortType=price_asc`; every listing is then sorted
  locally by **item price + shipping**. Broad searches read two pages so the
  cheapest entries are not missed.
- **Unknown shipping never wins.** A store quote with no readable shipping cost is
  flagged "shipping cost unknown", goes to the review queue, and is sorted after
  every listing with a known total - it can no longer become a best price, a
  price point or a wizard pick.
- **No AliExpress storage or GPUs.** The AliExpress plan is limited to cases,
  monitors, motherboards, CPU coolers, PSUs, chargers and the small goods; drives,
  RAM and GPUs stay Newegg-only.
- **Store prices are integrated everywhere.** The parts lists, deals page, CPU
  list, price-history charts and the build wizard read all sources, not only
  eBay; a store listing can be the cheapest live part in a build.
- **No more verification stalls.** Cloudflare's turnstile is clicked
  automatically every two seconds for a short grace period; a check that still
  stands holds the search over and the pass carries on instead of waiting five
  minutes. A challenge on a later page is not a store block.

[Full v7.7.0 release notes](docs/release_notes_v7.7.0.md) |
[Local scraping guide](docs/SCRAPING.md)

## New in v7.6.0 - web stores on their own clock, recovery, live preview, manual AliExpress

- **Separate schedule for the web stores.** Newegg and AliExpress are read by
  your own browser, not through a quota-limited API, so they now run on a
  **time-based schedule of their own** (every 15 minutes to 12 hours, 30 by
  default) next to the quota-paced eBay scan.
- **No browser window on the taskbar.** The scraper's browser runs off-screen.
  What it is reading is shown instead: a small live **preview on the Scan
  page**, which you can **pop out** into a small floating window next to the
  app (it has no taskbar button of its own and closes whenever you like).
- **A pass survives a security check.** Cloudflare's turnstile checkbox is
  clicked automatically; a check that stays holds only its own search over to the
  end of the pass (and first in the next one), while a CAPTCHA or refusal rests
  the store. The position in the plan is checkpointed, so a restart continues
  where it stopped.
- **Cases split correctly.** Each case's product specification decides whether
  it has a **window** or a **solid side panel** and which boards it takes, so
  the no-window series (`case-atx-solid`, `case-matx-solid`) get real listings
  instead of staying empty.
- **More detail on every store listing**: shipping to **your zip code**
  (Newegg), included fans, side panel, board fit, fan size, lighting, pack
  size, paste grams and W/mK tier, Wi-Fi standard and speed.
- **AliExpress is scraped directly** (search pages through the same browser - no
  affiliate keys) and now supplies **fans, Wi-Fi adapters, thermal paste, zip
  ties, PSU cable extensions, RAM heatsinks, ARGB controllers with remotes**,
  CPU coolers and motherboards. Fans, cable extensions and RAM heatsinks have
  **separate ARGB and non-ARGB series and searches**; thermal paste is sorted
  by **grams** (1, 2, 4, 8, 15, 30, 60 g and up, plus a size-not-stated row)
  and then by **W/mK tier** (under 3, 3-8, 8-12, 12-30, liquid metal,
  unrated) - every grams x tier row is its own filterable series. Newegg no
  longer supplies fans or Wi-Fi adapters.
- The listings drawer is ordered **cheapest first (price + shipping)**, with
  listings of unknown shipping listed after those with a known total.

[Full v7.6.0 release notes](docs/release_notes_v7.6.0.md) |
[Local scraping guide](docs/SCRAPING.md)

## New in v7.4.4 - self-contained Newegg scraper, no Edge

The Newegg scraper no longer depends on Edge or on a browser being installed.
The app ships its own Chromium build and runs it **headful but off-screen** with
a persistent profile, which is what gets through Cloudflare from a normal
connection. The first page may show the challenge; the browser solves it and the
clearance cookie is reused for every later category and run. On Linux with no
display it starts a private Xvfb automatically.

The same run also fixes the llama-server leak: startup, a Settings save and the
background reviewer could each start their own server. Startup is now
serialized, so only one text server and one vision server can run.

[Full v7.4.4 release notes](docs/release_notes_v7.4.1.md) |
[Local scraping guide](docs/SCRAPING.md)

## New in v7.4.0 - local store scraping and the RAM fix

SLoP can now read **Newegg** and **AliExpress** locally, next to the eBay scan.
New in Settings -> **Local store scraping**:

- **Newegg**: cases, monitors, motherboards, CPU coolers, case fans and Wi-Fi
  adapters. Category pages are read through the installed Edge/Chromium
  (Cloudflare blocks plain HTTP), then parsed for title, item number, price,
  shipping label, brand and the item-info specs (socket, chipset, M.2, form
  factor). Blocked pages are reported, never parsed as results.
- **AliExpress**: motherboards, CPU coolers, Wi-Fi adapters and fans through the
  official free **Affiliate API** (`aliexpress.affiliate.product.query`). The
  HTML site has a slider CAPTCHA; the affiliate API needs a free affiliate
  account (app key, app secret, tracking id) and then runs unattended.
- New rows carry a **NEWEGG** / **ALIEXPRESS** badge, and a new **Wi-Fi & fans**
  page lists USB/PCIe adapters and 120mm/140mm fans.
- A **Scrape now** button and a 12-hour timer keep the stores fresh.

The build wizard's wrong-RAM bug is fixed: the half-capacity fallback used to
try DDR3/DDR4/DDR5 in a fixed order, which could pair an X99 Xeon with DDR3. It
now only tries the CPU's allowed memory families.

[Full v7.4.0 release notes](docs/release_notes_v7.4.0.md) |
[Local scraping guide](docs/SCRAPING.md)

## New in v7.3.0 - the build wizard: Guided and Pro

The wizard has two new faces.

**Guided** is for someone who does not want to know what a socket is. Answer
four questions - what you play, your monitor, your budget, used or new - and
get **three builds: Good, Better and Best**. Each card says why it was chosen,
what the next tier costs, and how much used-part risk the priced listings
carry. No slots, no DDR generations, no jargon.

**Pro** keeps the full slot control and replaces the results page with a
**performance map**: every dot is a complete build, the dashed line is the
cheapest build at each performance level (the Pareto frontier), and the
performance-target matrix lists the cheapest build inside each score band.
Click a dot to open its component cost breakdown, compatibility checks and
used-part risk, plus a **cost over time** chart reconstructed from the stored
price history.

The Classic four-archetype flow is still available from the mode picker.

[Full v7.3.0 release notes](docs/release_notes_v7.3.0.md) |
[Build wizard guide](docs/BUILD_WIZARD.md)

## New in v7.2.0 - RTX 50 / RX 9000 / Arc, cleaner cases, coolers, boards and drives

**20 new GPU models.** The catalog grows from 78 to 98: NVIDIA's RTX 50 series
(5050, 5060, 5060 Ti 8/16GB, 5070, 5070 Ti, 5080, 5090), AMD's RX 9000 series
(9060 XT 8/16GB, 9070, 9070 XT, 9070 GRE) and Intel Arc (A380, A580, A750,
A770 8/16GB, B570, B580). Each has its own include/exclude patterns (a 5070 Ti
never feeds the 5070, an A770 needs a GPU context word), search query and
performance data. The Deals page gets an **Intel** brand filter.

**Cases.** Open-air cases, test benches, mining/rack frames and "no side
panels" builds are rejected before they can reach the mATX/ATX lists - the
owner's kicked "Versatile Black Alloy Steel Gaming Case for ATX/Micro/ITX" is
one of the patterns. The solid-side-panel sections now actually fill: the old
`-glass -tempered -window` negated search returned **zero** results on live
scans, so both the glass and solid series run the same query and the local
parser routes each listing by its side-panel wording.

**CPU coolers.** The air-cooler list was 100% laptop heatsinks ("Toshiba
Satellite heatsink / CPU cooling fan", "Genuine HP ENVY x360 ..."). Those are
now rejected by laptop-model/OEM/part-number markers, and a desktop cooler that
only says "cooling fan" still needs a desktop marker (socket, 120/140mm fan,
heatpipes, TDP, a known cooler family). The air query changed from
`CPU (cooler,heatsink)` to `CPU cooler` so desktop towers surface. AIO lists
now reject custom-loop parts (reservoirs, G1/4 fittings, bare heat exchangers)
and radiator fan packs.

**Motherboards.** RAM-slot detection understands every title shape
("4 x DIMM", "DDR4 4x", "4-DIMM", "memory slots: 4", "dual/quad channel") and
the eBay item aspect names ("Number of Memory Slots", "DIMM Slots", ...).
"X99 motherboard DDR3" is rejected (X99 is DDR4-only), "*BOARD ONLY*" and
"repaired" boards are rejected, "Motherboard & CPU" bundles are caught, and
"E3-1200 v5" no longer reads as the LGA 1200 socket.

**NVMe.** Gen4/Gen5 coverage was thin because the base query ("1TB NVMe SSD")
is sorted by price and its first 100 results are almost all Gen3. NVMe scan
groups now run Gen4/Gen5 and PCIe 4.0/5.0 queries after the base one and route
every result to its generation series. The known-model table gained the
current Gen5 drives (T705, 9100 Pro, SN8100, MP700, Legend 970, Rocket 5,
FireCuda 540), and a regex collision that made "SN8100" look like both Gen4
and Gen5 is fixed.

**CPUs.** "Empty box", "Box Only", "box and cooler only" and "without CPU"
listings are rejected - the three box-only listings in the owner's kick list
had all reached the clean list.

**Background AI re-check (new toggle).** Settings -> AI listing review ->
**Re-check scanned listings in the background**. Off by default. When on, a
timer walks the listings already in the database (cheapest clean first), skips
anything the AI has already judged, and asks for a **two-pass verdict**: the
normal classifier plus an adversarial "find the catch" reviewer. A confident
agreement moves a listing into the review queue; nothing is deleted and every
action is logged in `ai_recheck_log`. Scan-time AI thresholds were raised too
(promote 0.85, demote 0.90) so a single weak verdict cannot move a listing.

[Full v7.2.0 release notes](docs/release_notes_v7.2.0.md) |
[Built-in AI guide](docs/AI.md)

## New in v7.1.0 - model picker, benchmarked defaults, a faster vision model

The built-in AI now has a **model picker**: Settings -> AI listing review lists
six pinned text models with size and a one-line benchmark note, downloads
whichever you choose, and switches to it live. The default is no longer a
guess - every candidate was run through a **227-case benchmark of real eBay
titles** (the labeled corpus, hand-labeled cheap flagships, and the kicked
list), scored on accuracy, junk caught, false kicks and latency.

The new default text model is **SmolLM3 3B** (81.4% accuracy, 89.8% of junk
caught, and only 4.9% wrong calls once the app's confidence gates are applied -
vs 15.9% for the previous default). Qwen2.5 1.5B stays in the picker as the
~2x-faster option, Qwen3.5 4B as the max-accuracy option (needs ~4 GB free
RAM), plus Granite 3.3 2B (cautious), Qwen3 1.7B and Qwen3 0.6B (smallest).
The vision model default switches to **Qwen3-VL 2B** - 6/7 vs 4/7 on the
photo-vs-placeholder set, about twice as fast, and 0.8 GB smaller than the
v7.0 model (which remains in the picker).

Full method and per-model numbers: **[docs/AI_MODEL_EVAL.md](docs/AI_MODEL_EVAL.md)** -
including the three models that were rejected outright for calling everything
"the part". The benchmark ships with the repo (`tests/SLoP.Tests/Data/ai_eval_corpus.json`
+ `scripts/ai_eval.py`).

[Full v7.1.0 release notes](docs/release_notes_v7.1.0.md) |
[Built-in AI guide](docs/AI.md)

## New in v7.0.0 - built-in llama.cpp: the AI downloads itself

The optional local-AI reviewer no longer needs Ollama, LM Studio or a model
hunt. SLoP now downloads the **llama.cpp CPU runtime** and two pinned GGUF
models (text: Qwen2.5 1.5B Instruct, 1.1 GB; optional vision: Qwen2.5-VL 3B,
2.7 GB), verifies every file against SHA-256, and runs them on 127.0.0.1 with a
random per-run API key. Nothing leaves your network and the app zip stays small.

Enable it in **Settings -> AI listing review -> Save**; the first save downloads
the models (or click **Download AI models**). The text model scored 8/8 on the
title test and answers through a JSON-schema grammar, so even a 1.5B model
always returns a valid verdict. The vision model answers a forced A/B "photo or
placeholder" question and only annotates - a stock image never rejects a
listing. Custom OpenAI-compatible endpoints still work for a remote server, and
the same engine is ready for the Linux/web build.

[Full v7.0.0 release notes](docs/release_notes_v7.0.0.md) |
[Built-in AI guide](docs/AI.md)

## New in v6.4.0 - AI tie-breaker, thumbnails, kick reasons with undo, true cost, deal alerts

v6.4.0 adds the feedback loop. An optional **local AI reviewer** (any
OpenAI-compatible endpoint - Ollama, LM Studio, llama.cpp server; 0.5B-1B
instruct models run on an old CPU) double-checks only the listings the rules
are unsure about: it can promote a confident flagged listing to clean or demote
confident junk into the review queue, never silently reject. Every verdict is
cached and budgeted, an optional vision model annotates listing thumbnails
without ever punishing a missing placeholder image, and the app works
identically with the AI switched off.

Listings now show their **real eBay thumbnails** in every details drawer.
**Kicking asks why** (quick reasons + a note) and has a full **undo** - the
deleted rows are captured and restored exactly. One click exports a **kick
digest** markdown file you can drop into a prompt to turn rejections into
filter fixes. Laptops get a **True cost** column (machine + the charger it
needs at live prices) and a "finish this machine" panel with live cheapest
missing parts. A **deal watcher** records every new listing 20%+ below the
previous best, with thumbnails and links on the Scan page plus a header badge.
Unrated sellers stay clean; only genuinely bad review percentages flag
(90% norm). Auctions stay out - Buy-It-Now prices only.

[Full v6.4.0 release notes](docs/release_notes_v6.4.0.md)

## New in v6.3.0 - search quality, laptop value columns, chargers and panel/case splits

The category searches were asking eBay for words real titles do not use, then
the local filter was hiding the cheap survivors. v6.3.0 fixes the three biggest:
the gaming-laptop query is now the GPU token alone (category 177 already means
"laptop", so the $512 Dell G15 is finally found), the monitor query no longer
requires the word "monitor" (the clean 24" 1080p floor drops to $25), and the
cooler/case queries no longer negate "mounting", "bracket" or "screws" - words
real coolers and cases use.

Gaming laptops get dedicated **GPU score**, **CPU score**, **Pts/$100**
(price-to-performance from the GPU score) and **Charger** columns, plus a
**Completeness** filter for working machines missing RAM/SSD/battery/charger.
Laptop chargers are a new tracked market (65-330W, brand + connector parsed) with
its own page, so a machine that ships without its brick tells you exactly what
to buy. Minor-defect monitors are separate series (hidden by default), glass and
sheet-metal cases are separate series with radiator/GPU-length/CPU-cooler-height
stats, test-bench and accessory cases are rejected, motherboards record their
RAM slot count (and the wizard respects it), cooler socket detection reads real
"1700/1200/115X" titles, and ECC is now restricted to Xeons on LGA 2011 /
2011-3 only.

[Full v6.3.0 release notes](docs/release_notes_v6.3.0.md)

## New in v6.2.0 - the launch fix and the rename: SLoP

v6.1.2 shipped a **broken package**: the publish switched to a single-file
`GPUScout.exe`, but that style leaves four native DLLs (`libSkiaSharp.dll`,
`libHarfBuzzSharp.dll`, `e_sqlite3.dll`, `av_libglesv2.dll`) outside the single
file - and the zip only contained the exe, so the app could not start at all.
v6.2.0 restores the proven multi-file package (exe + all DLLs, exactly the
v6.1.1 layout) and the publish script now **verifies the native DLLs are inside
the zip before it can ship**.

The app is now called **SLoP - Scraped List of Parts** (repo, exe, window
title, updater and releases all renamed; old `gpuscout` links redirect). On
first launch SLoP moves your old data folder over automatically
(`%APPDATA%\GPUScout` -> `%APPDATA%\SLoP`, `gpuscout.db` -> `slop.db`) - settings,
price history, kicked listings and logs all survive the rename untouched.

## New in v6.1.2 - every page shows its data, the wizard stays compatible

Four owner reports, four root causes: the cooler/case/monitor/laptop list
pages and graphs showed NOTHING after a scan (they were never wired into the
refresh chain - the data was in the database all along), the what-if drawer
had almost nothing to say (the refresh trade-off only fired at 240Hz+, and
there was no "what would more budget buy" line), the wizard paired i7
Extremes on x79/x99 with registered ECC RAM (the RDIMM gate keyed off the
socket, not the CPU), and the wizard linked AM4-only coolers onto Intel
builds while pricing listings that had already ended.

- **All ten categories refresh.** The eight v6.x pages joined the dirty-page
  refresh chain, and the `--shots` automation report now covers them - the
  demo walk shows every list priced (coolers 4/4, cases 2/2, monitors 15/15,
  laptops 95/95). Demo mode seeds real cooler/case/monitor/laptop data now.
- **The what-if drawer answers questions.** The refresh-tier trade-off is
  quantified at every tier, a new pivot names the next real GPU tier past the
  8% grace slack with its price, and leftover budget is spent on a live RAM
  step. Up to four concrete "What if:" lines.
- **ECC/RDIMM gating is CPU-aware.** i7 Extremes (x79/x99) get consumer
  unbuffered DIMMs only; E5 v3/v4 Xeons prefer registered DDR4 with a warned
  fallback; X79 Xeons accept both, as before.
- **Coolers match the platform.** The price, the linked listing AND every
  backup are socket-fitting (with the real mount families: AM4=AM5,
  115x=1200, 2011=2011-3, 1700=1851) - an AMD bracket never lands on an
  Intel build. Monitors (refresh/defects), cases (bays) and RAM kits (stick
  count) get the same treatment.
- **The wizard only prices live listings.** One shared liveness definition
  (end date in the future) gates the wizard market, the solver, the peek, the
  parts lists and the drawer - the ended 2TB HDD can no longer be picked.

## New in v6.1.1 - shipping is back in the Best price total

The v5.1 change made every "Best price" column show the bare item price, which
read like every price on the page being wrong: the sort, the charts, $/GB,
pts/$100 and the wizard budget all use the item + shipping total. The column
now shows that total again - and shipping is still never shown twice: the old
inline "$9.99 ship" tag stays gone, and the per-listing `price + ship = total`
breakdown stays in the details drawer. The wizard's part peek leads with the
total too, with the shipping share as a small "incl. $X ship" note.

## New in v6.1 - the four sourcing categories actually scan

v6.0 shipped the cooler/case/monitor/laptop UI, but every one of those scans
came back empty or threw `NullReferenceException`. v6.1 rebuilds the search and
filter layer for all four (live-verified 2026-12-05: 10 targets, 0 errors, price
points written for every category, including OLED and laptops):

- **The query negations were the killer.** v6.0 negated words that appear in
  almost every real title: `-fan -panel -psu` for cases, `-stand -cable -power
  -glass` for monitors, `-radiator -pump -mount` for coolers, and
  `-ram -ssd -cpu -gpu -display` for laptops. Those are gone; only unambiguous
  accessory tokens are negated (lots, brackets, thermal paste, cooling pads),
  and the accessory trade is rejected by the local title filter instead.
- **The `Bounds()` NRE.** Coolers, cases, monitors and laptops were priced
  through the RAM/drive $/GB sanity check, which answered `DriveType(...)!` -
  null for those kinds - and killed the scan. They now use absolute-dollar
  bounds ($8-600 coolers, $12-900 cases, $25-3,500 monitors, $120-6,000
  laptops).
- **Monitors:** 24"/24.5"/25"/`24in`/`24-inch` all parse now (v6.0 only
  understood the word "inch"), resolution synonyms (QHD/WQHD/FHD/UHD) ride the
  query's OR groups, the 24-25" band is one search, multi-size listings
  ("22/23/24 inch") are rejected, and no-stand / scratch / dead-pixel are
  separate listing attributes.
- **Cases:** mATX/ATX is parsed with the right priority (Micro ATX contains
  ATX), an unstated form factor is no longer silently called ATX, open-frame
  test benches and panel/fan accessories are rejected, and bay counts, glass,
  fans and ARGB parse from the title.
- **Coolers:** sockets need `LGA`/`socket` in front of them (a bare `1200` is
  no longer LGA1200), `115X` is a family, "radiator pump no fans" and
  heatsink-only listings are rejected, and the wizard picks a cooler whose
  socket list covers the CPU and whose class covers the TDP.
- **Gaming laptops:** the 78-model catalog is a fallback, not a gate - a title
  that names a catalog line lands in that model, everything else lands in a
  per-GPU-family generic series, so a search never comes back empty because the
  exact line is missing. A CPU mismatch (an i9 Omen vs the catalog's i7 model)
  routes to the generic series instead of the wrong model. "No RAM/SSD/OS/
  charger/battery" states are parsed (including slash lists) and flagged, and
  the list sorts by GPU points per $100.
- **The laptop search now covers 17 GPU families** (adds GTX 1660 Ti, RTX
  2070/2080, RTX 4080, RTX 5060/5070/5080) at a $150 floor, still one search
  per family - 17 searches for the whole laptop category.

## New in v6.0 - the wizard hits your target, coolers/cases/monitors/laptops

- **The FPS floor:** a build below the minimum GPU score for your
  resolution/refresh target is only a fallback when nothing better exists -
  a 2070-class card can no longer lead a "1440p 144Hz" build. The default
  target is 1080p 90-120Hz, and a **Requirements-first** toggle ignores the
  budget and does the minimum that hits the target.
- **RAM combine fixed:** 2x16GB for a 32GB request (same speed), never two
  32GB sticks - and it fires before the step-down ladder.
- **Platform longevity is actually calculated** (socket x memory generation),
  so dead x79/x99 boards stop winning the low end. Archetypes are **distinct**
  and three **alternates** with different GPUs join the results.
- **Game storage fits the budget:** SSD and/or HDD, up to 16TB, filled from up
  to 4 drives, stepping down (with a warning) when it does not fit.
- **"Open all part listings on eBay"** in the build detail.
- **Four new categories** (each toggleable): **CPU coolers** (sockets, TDP,
  ARGB, NEW listings, multi-variation-exempt), **cases** (mATX/ATX, 3.5"/2.5"
  bays, glass, fans), **monitors** (24-25/27/32" x 1080p/1440p/4K x
  standard/OLED series; refresh + dead-pixel as attributes) and **gaming
  laptops** (78-model catalog, GPU-family searches, "no ram/no charger" state,
  sorted by GPU pts/$100). The wizard prices real coolers, cases and monitors,
  and the case must fit the board's form factor.

## New in v5.1 - RAM backups, form-factor filtering, honest shipping

- **RAM form factor is filtered by eBay's item aspect**, not the title: desktop
  searches ask for `Form Factor: DIMM`, laptop searches for `SO-DIMM`. Laptop
  sticks no longer leak into the desktop section. CAMM/CAMM2 is rejected.
- **The coverage holes are filled:** 25 RAM groups (20 capacity chunks plus
  targeted hotspots), including `(2x8GB) DDR4 RAM` for the 16GB kit hotspot,
  `(2x16GB) DDR4 RAM`, `(64GB) DDR4 RAM`, and `(32GB) DDR4 SODIMM` for the
  missing 32GB laptop option.
- **Backups are the point:** 12 clean + 8 flagged snapshots per series, a
  Backups column on the RAM list, and $/GB on every RAM listing in the drawer
  and the wizard's part peek.
- **Shipping is out of the list column:** every category's Best price column
  shows the item price only; the drawer breaks out `price + ship = total` per
  listing.

## New in v5.0 - the RAM rebuild, storage wizard, and a new look

- **RAM series are total capacities now.** "DDR4 32GB" is one entry whether the
  kit is 2x16GB, 4x8GB or a single stick; kit shape and MT/s are listing
  attributes. This fixes the empty DDR4 16GB series, the duplicated 128GB
  entries and the series that vanished from the price charts after a rescan.
  Searches are 25 OR-grouped capacity and hotspot queries (was 26 groups + 12 gap searches),
  each page at the API maximum of 200 results, with every result cross-routed to
  the capacity it actually sells.
- **Graphs stay populated.** Price points are unique per scan run and model;
  deep verification runs per series (3 clean + 1 flagged, capped at 160 calls per
  scan) instead of a flat per-search budget; cached "no shipping" verdicts retry
  after a week; PSU and motherboard items are no longer verified as junk.
- **The wizard's storage step grew up.** 256GB boot tiers, HDD and M.2 SATA
  boot-drive warnings, an LGA 1150/1151 v1/1155 M.2 guard with an override, and
  **additional game storage** - pick 1-16TB and 1-4 drives, and the solver fills
  it from the cheapest 2.5" SATA SSD and HDD listings, balanced toward SSD.
- **CPU price-to-performance reads gaming points per $50** (GPU stays per $100).
- **The UI was overhauled:** one brand accent across every stock control, a
  refreshed palette and type scale, a stretched navigation rail, collapsed list
  drawers (more table rows), a cleaner chart, a scan page that shows what one
  scan covers, and a wizard with a how-it-works strip, a sticky Solve footer,
  three-up build cards with priced parts and a scrollable build detail.

![RAM List](docs/screenshots/ram-list.png)

![RAM Price History](docs/screenshots/ram-history.png)

## New in v4.1 - the wizard you run through, and a readable value metric

**The build wizard is now a run-through flow, not one long form.** Goal ->
(your owned parts) -> requirements -> a separate results page. Every time you open
the wizard it starts fresh - nothing from the previous run leaks into the new one.

- **Compact title cards first:** every build is a glanceable card (price, system
  score, pts/$100, the parts on one line, how far under budget it is). Click a
  card to expand the full build.
- **Part peek:** every part in a build has a **Peek** button that opens a mini
  parts list - similar parts on the left, the live listing backups on the right,
  scrollable, with a Back button. No full-page parts list, and you never leave
  the wizard.
- **Target display, not a monitor option:** resolution and refresh are required
  whenever a GPU or CPU is in the build, because they set the CPU-GPU pairing
  target. The monitor purchase (size, count, secondary displays) is a separate
  compact popup that only appears when you are actually buying a monitor.
- **Owned parts by the detail that matters:** pick the GPU/CPU by name, the
  motherboard by socket, RAM by type + capacity, storage by type + size, and the
  PSU by wattage - visual chips in small popups, never internal ids.
- **Price-to-performance you can read:** the old Score/$ of 0.4 is now
  **pts/$100** - a GTX 1080 Ti at $260 reads 38.5 points of GPU performance per
  $100. The wizard's value score is on the same scale.
- **Budget is a ceiling, not a target:** the default card is the best
  price-to-performance build under budget, not the most expensive build that
  still fits. The cards show how much is left under budget.
- **Tips are tips:** the amber tip banners are now neutral blue - amber stays
  reserved for real warnings.
- **Scrolling fixed:** the listing pane under every parts list now has a bounded,
  scrollable viewport instead of clipping its rows.

![Build Wizard - step 1](docs/screenshots/wizard.png)

![Build Wizard - results](docs/screenshots/wizard-results.png)

![Build Wizard - build detail](docs/screenshots/wizard-build.png)

![Build Wizard - part peek](docs/screenshots/wizard-peek.png)

## New in v4.0 - the build wizard + the LGA 1151 generation split

**The build wizard** (full design record: **[docs/BUILD_WIZARD.md](docs/BUILD_WIZARD.md)**)
builds complete PCs straight from your live scanned prices:

- **Slot states:** every slot (GPU, CPU, motherboard, RAM, storage, PSU, case,
  cooler, monitor) is NEED (solver picks and price-optimizes from live listings),
  OWNED (your existing part, $0, still enforcing compatibility) or IGNORE - with
  four quick presets (Full PC build / Upgrade existing PC / CPU+mobo+RAM combo /
  GPU+PSU upgrade) plus an advanced toggle for per-slot overrides and a searchable
  owned-parts picker.
- **The pairing solver:** `Target CPU = 35 + Slope_res x GPU_Score x M_hz x
  Bias_slider` with ±25% tolerance (±32% on cheap platforms, ±18% above $1,500),
  the ultra-budget cushion, and the anti-downgrade guard (no weaker CPU for
  trivial savings). Budget searches run to +8% so one great listing slightly over
  budget is never hidden.
- **Hard compatibility, never mixed into the scoring math:** socket, **LGA 1151
  generation**, DDR generation, RDIMM platform rules, PSU wattage (450W floor,
  GPU+CPU TDP+150W, smart upsize to 650-850W when within $5/+8%).
- **Never-invent-prices:** RAM steps down when the capacity cannot be built from
  live listings; coolers/cases/monitors are not scanned yet, so those slots carry
  clear warnings instead of fabricated dollars.
- **Four build archetypes** (Balanced sweet spot / Max FPS / Platform longevity /
  Smart stretch +5-8%), a what-if drawer, **Exclude** buttons that ban a listing
  in-session and promote the next backup instantly, and a session **compare
  tray** that keeps pinned builds across runs.

**LGA 1151 split (the wizard's critical rule):** the CPU list, socket filters and
motherboard series now carry **LGA 1151 v1** (6th/7th gen, 100/200-series
chipsets) and **LGA 1151 v2** (8th/9th gen, 300-series) as separate entries with
their own price histories - a v1 board never takes a v2 CPU. Both series share
one query; the chipset token in each title routes the generation locally, and a
bare "LGA 1151" title with no chipset is rejected rather than guessed.

## New in v3.3 - linear performance scores + metric explanation buttons

Both hardware scales are now anchored to a mid-range standard = **100 with no upper
ceiling** (details and data provenance: **[docs/PERF_SCORES.md](docs/PERF_SCORES.md)**):

- **GPU score (GTX 1080 Ti = 100):** a dynamic sigmoid blend of Time Spy and 4K
  Steel Nomad graphics scores - Time Spy is honest at the budget end, Steel Nomad
  at the high end, and the crossover sits exactly at the 1080 Ti anchor. 69 of the
  78 catalog models carry the official UL Solutions Steel Nomad median
  (fetched from benchmarks.ul.com); cards without one score on Time Spy alone
  (zero-trap guard). RTX 4090 lands at ~415, a 1060 6GB at ~41.
- **CPU gaming score (CGS, Ryzen 5 3600 = 100):** a Throughput half (multi-core,
  sqrt-compressed) and a Consistency half (single-thread + per-core L3 - the
  3D V-Cache effect), gated by a parallelism factor that stops legacy 4-cores
  from outranking their feed rate. 22-core Xeons score what they game at, not
  what they render at.
- **CPU multi-tasking score (MTS, same 3600 = 100):** 80% multi + 20% single,
  no gaming heuristics - read it against CGS to see whether a chip is built for
  games or for work.
- **Every performance column header has a small ? button** that opens a flyout
  explaining the metric in plain language.
- The GPU list gains the Score column and a Score min filter (Score/$ is now on
  the anchored scale, still the default sort); the CPU list gains Gaming / Work /
  Gaming/$ columns and a Min gaming filter; the details panes show the full score
  breakdowns.

## New in v3.2 - shipping settled, NVMe generations as entries, 173 CPUs

Local-pickup-only listings are gone for good, the NVMe list has a separate entry per
generation AND per capacity, and the CPU catalog covers 12 sockets. The shipping
work is live-verified against the real API (see
**[docs/SEARCH_METHODOLOGY.md](docs/SEARCH_METHODOLOGY.md)** - the probe scripts are
checked in):

- **Local shipping is filtered out.** Listings that can only be picked up (the
  owner-reported shape) never enter any list - eBay's search response marks them
  with `pickupOptions`, and the single-item endpoint's delivery options are the
  authoritative confirmation (cached). Listings that ship AND offer pickup stay,
  priced with their real shipping; genuinely-calculated-unknown shipping still
  shows in the review queue. `filter=deliveryCountry` was probed live and does
  NOT do this - the fix rides the response markers instead.
- **NVMe: "NVMe SSD Gen4 1TB" is its own entry** with its own price history -
  every generation x capacity combination visible at once (Category: NVMe SSD +
  Capacity: All) and filterable (PCIe-gen combo on the list, gen pills + filter row
  on the chart). Zero extra API calls: one search per capacity attributes each
  listing to its generation locally. Your existing NVMe history migrates itself.
- **The CPU catalog grew from 126 to 173 models, every score re-scraped from
  PassMark's charts:** the entire missing x79 v2 Xeon line + the v1 staples +
  i7-4960X, the new **LGA 1151** socket (21 models, 6th-9th gen + Xeon E3 v5/v6),
  11th-gen LGA 1200, i5-3570/K, Ryzen 2700X + 3600X. Two matching bugs fixed on
  the way (a bare "E5-2680 LGA 2011" would have matched two models; X-suffix CPUs
  like the i7-4960X never matched their own titles).
- **The CPU scan toggle works now** - a genuine bug found while profiling: with CPU
  scanning disabled, every scan still swept all CPU targets anyway (~173 wasted
  searches + ~43 s of pauses per full scan). Off means off.

## New in v3.1 - quota discipline, multi-listings out, clean means known

Two scans (including the failed one) burned the whole day's API quota on 2026-12-03,
and a multi-variation listing leaked through every filter. Both reports are fixed at
the root, and the tracker is now verifiable (see
**[docs/API_QUOTA.md](docs/API_QUOTA.md)** and
**[docs/SEARCH_METHODOLOGY.md](docs/SEARCH_METHODOLOGY.md)** for the live evidence):

- **Multi-variation ("drop-down") listings are REJECTED in every category.** Their
  search price is only the cheapest variant and can never be attributed honestly -
  the per-selection expansion is gone (each expansion was also an extra API call).
- **Unknown-shipping listings no longer clog the clean list.** A listing whose cost
  not even the single-item endpoint exposes moves to the review queue with a stated
  reason - visible, never counted. The single-item call now uses YOUR zip code, so
  calculated shipping resolves correctly far more often.
- **A scan costs a fraction of what it did.** Verification is capped to the price
  leaders, pagination stops as soon as the stats are fed, and 429s cost 2 retries
  instead of 3 - the 1,791-call scan shape becomes ~300-500 cold and trends toward
  ~1 call per target as the verification cache fills.
- **429 storms are handled like adults.** Requests are spaced 600 ms apart, eBay's
  "day is over" signal (429 errorId 2001 - received while the app's own counter read
  4,019/5,000) stops the scan instead of burning quota, and three failed targets in
  a row abort the sweep.
- **The usage tracker answers "where did the quota go."** The Scan page line and the
  scan-end log break the day down by call kind (searches / item lookups / group /
  token), and every scan logs what the local checker rejected or demoted
  ("84 multi-variation pick-list | 61 unknown shipping -> review | ...").
- **The NVMe generation filter is honest now** (owner report: "doesn't seem right"):
  a Gen4/Gen5 filter no longer falls back to the cheapest snapshot of any
  generation; rows with no matching listing show no listing instead of a wrong one.

## New in v3.0.1 - the search syntax hotfix

The first v3.0 build wrote keyword exclusions as one big comma group
(`-(broken,bricked,...)`). **eBay rejects that** - every single search of a
scan failed with HTTP 400 error 12023 ("response too large"). Probed live
with real API calls and fixed: exclusions are now **stacked single tokens**
(`-broken -bricked -...` - 30 tokens, all verified working), and the PSU brand
OR group is split into two chunks (12 + 10 brands) because a single 22-term OR
group is rejected the same way. The full live-verified operator map and the
"never do this" rules are recorded in
**[docs/SEARCH_METHODOLOGY.md](docs/SEARCH_METHODOLOGY.md)**, and eBay error
messages now surface in the scan log so the next bad query says exactly why
it failed.

## New in v3.0 - the eBay-native search revamp

The single biggest change since the app existed: **filtering now happens on eBay's
side first** (see **[docs/SEARCH_METHODOLOGY.md](docs/SEARCH_METHODOLOGY.md)** - the
home of the whole search methodology and the cookbook for future filters). Every
search is restricted to the right eBay category (Graphics/Video Cards, Computer
Memory (RAM), Internal SSDs/HDDs, Power Supplies, Motherboards, CPUs), carries
eBay keyword-operator exclusions (`-broken -bracket -read ...`, stacked single
tokens) and merges similar searches with OR groups (kept under ~12 terms) - junk
never costs a result slot or an API call in the first place.

- **RAM reads the way you asked.** A RAM series is the **total capacity** -
  "DDR4 32GB" is one entry whether the kit is 2x16GB, 4x8GB or a single stick,
  and each listing still shows its kit shape and exact MT/s. Searches are 20
  OR-grouped capacity chunks (down from 26 groups plus 12 speed-gap searches),
  and every chunk cross-routes its results into the right total-capacity entry,
  so a series keeps its price history even when its own search comes back empty.
- **All NVMe generations are one list with a PCIe-gen filter** (Gen3/Gen4/Gen5,
  parsed from the title or the known-model table). Hard drives get a
  best-effort **era badge** ("c.2012-2016").
- **PSUs**: the reliable-brand gate rides in the query itself as two chunked OR
  groups (12 + 10 brands - a single 22-brand group is rejected by eBay), **modular
  type (full / semi / non) is a filter**, and "UNIT ONLY" / "NO CABLES" /
  "No Cords Included" / "(Missing Cables)" listings are rejected - each of those
  was a hand-kicked listing before.
- **x79 / x99 boards include NEW-condition listings** (the new Chinese-board
  market), while every other socket stays used-only.
- **Laptop RAM pulls with no laptop word in the title are routed correctly** -
  Samsung M471* / Hynix ..S6 / Crucial CT..G4S / HMT..S6 OEM part numbers betray
  them; the desktop buckets stay pure.
- **The local-pickup shipping fix.** 4,397 good listings in the owner's own
  database sat in the review queue purely because eBay's search endpoint exposed
  no shipping cost. Unknown shipping is no longer a "flag": those listings are
  clean, visible rows with a **+?ship** marker; the deep-verification pass
  resolves shipping for every unknown (cached per item, forever) and only
  listings with a known shipping cost enter the statistics.
- **Your data migrates.** Existing databases are remapped to the new RAM bucket
  and merged NVMe ids automatically on first launch - verified against a real
  16,000-snapshot database (price history carries over, scan accounting merges).

## New in v2.4

- **Multi-variation listings are priced per selection.** One eBay listing with
  several selectable CPUs (the "Ryzen 5 5500 / 5600 / 5600X / 5700X / ..." pick-lists)
  exposes only the CHEAPEST variant's price to search - the app used to book that
  price for every chip named in the title, inflating AM4 scores by 200-400 points.
  Now any title that matches two or more catalog models is treated as a pick-list:
  it is expanded through eBay's item-group endpoint into its individual selections,
  each with its own price, its own link and its own model match - or held out of the
  stats entirely when the expansion is unavailable. Selections without a readable
  model label are dropped (never guessed), and every pick-list found in a search is
  expanded (not just the first few). Recorded polluted rows are scrubbed once on
  upgrade.
- **"READ" titles are treated as for-parts.** A standalone READ / FOR READ /
  ***READ*** in the title - eBay's shorthand for "read the description, this thing
  has issues" - is now rejected in every category (GPUs, CPUs, RAM, drives, PSUs,
  boards). The hardware phrasing survives: read/write, read speeds, read errors and
  "READ 3500MB/s" stay clean.
- **Every RAM speed actually gets searched.** The plain per-stick searches sort by
  price, so premium speeds (DDR4 3600/4000, DDR5 6400+) never appeared in the first
  pages and their series stayed blank. The scan now runs a speed-targeted "gap
  search" for every (family x stick size x speed) combination that has no data yet -
  up to 12 per scan, budget-gated, and each gap stops asking once it has data (or
  after four fruitless tries: eBay simply has no such kits). Missing RAM options
  fill in over the first several scans and the extra API spend decays to zero.

## New in v2.3

- **Kick a bad listing.** Every listing row in the details drawer now has a **Kick**
  button: the listing disappears from the list, from every price calculation, and
  from all future scans - permanently. Kicked listings are recorded in **kicked.db**
  (its own file in the data folder, see **[docs/KICKED_LISTINGS.md](docs/KICKED_LISTINGS.md)**),
  which you can package and upload so the filter rules that let them through can be
  analyzed and fixed.
- **CPU lots can't anchor prices anymore.** "10x Ryzen", "lot of 12", "x10 CPUs"
  and job lots are rejected outright (two-digit counts were previously missed, which
  made whole-lot prices land on single AM4 chips); recorded polluted rows are
  scrubbed once on upgrade, and lot snapshots can never show up as a "best deal".
- **Charts are filterable.** The RAM/drive/PSU chart pages carry the same filter row
  as their list pages (max sticks, capacity range, speed range / wattage range), and
  the GPU/CPU chart pages get brand, socket and VRAM filters - the picker AND the
  plotted set follow them. The **List/Chart toggle now stays on** when you switch
  categories: flip to Chart once and every category lands on its chart.
- **Manual scans are always complete.** A manual "Run scan" now runs every enabled
  category regardless of the pacing budget - it only stops at the eBay hard daily
  limit - instead of aborting partway and leaving blank categories late in the
  quota day.
- **The smart scanner learns before it acts.** Priority partial scans only engage
  after **10 complete whole scans** have been recorded; before that the leftover
  budget waits for the reset (previously it started partials on day one, on almost
  no data).

## New in v2.2

- **RAM: one series per exact kit.** A DDR4 2x8GB 3200 kit is its own row with its own
  price history, distinct from a single 8GB stick and from a 2x8GB 2666 kit. Filter by
  **max sticks, total capacity range and speed range**, default sort **$/GB**. The scan
  still costs the same API budget: one search per stick size covers every kit built
  from it.
- **Priority partial scans.** SLoP now records, per scan target, how many results
  *changed* per API call spent. Once the daily budget can't fit another full scan, the
  leftover runs **partial scans of the highest-yield targets**, one at a time, until
  reset - the %-of-day usage target is untouched.
- **UI rework.** The CPU price-history chart (which silently plotted nothing), wrong
  chart presets and dead motherboard platform filters are fixed; the nav is one entry
  per category with a **List / Chart** toggle; the roadmap (coolers, cases, monitors,
  small parts, combo finder, build wizard) is visible in the rail.

## What it does

Every category gets **two pages**: a clean, filterable mega list of the lowest prices,
and a separate full-screen price-history chart. The list always shows the **lowest
clean LIVE listing** (item + shipping, ended items hidden); the best-of-3 average is
chart-only and never gets a column. Multi-variation ("drop-down") listings are
expanded: every selection counts as its own item with its own price and a link that
opens that exact selection on eBay.

- **GPU Deal List** - one row per GPU model (98 models: NVIDIA GT 1030 through RTX 5090,
  AMD RX 570 through RX 9070 XT, Intel Arc A380 through B580). Sorted by **Time Spy points per dollar** by
  default so the best value floats to the top. Search by name, filter by brand, VRAM,
  a **numeric Time Spy minimum** (type any threshold), max price and minimum score/$
  (plus a "more filters" row for VRAM range / speed / bandwidth / TDP / Time Spy
  max), then click a row to see the current lowest-priced used listings and open the
  cheapest one on eBay with one click.
  Laptop GPUs are locked out on three levels: title patterns for every laptop product
  line (ROG Strix Scar, Zephyrus, Razer Blade, Alienware, Omen, Legion, Predator,
  Katana, Nitro, MSI GE/GS/GT...), a **VRAM mismatch rule** (a "3080 Ti 16GB" is the
  mobile card - the desktop one has 12GB), and mobile chip/GA/GN tokens. Sellers with
  1-2 sales are perfectly fine (eBay buyer protection) - only sellers under 50%
  positive feedback stay out of the stats. A card that merely *lacks* its backplate
  or screws is just a card; backplates sold *as the product* are still rejected.
  Localized conditions (French Canadian "D'occasion") are judged by eBay's condition
  id, not the display string, so cross-border used listings count as used.
- **RAM List** - one series per **exact kit configuration** (v2.2 rework: a 2x8GB
  3200 kit is its own row, distinct from a single 8GB stick and from a 2x8GB 2666 kit).
  8 RAM families - **DDR3, DDR4, DDR5**, three **Registered ECC sections** (server
  pulls get their own cheap-per-GB market instead of polluting consumer buckets), and
  two laptop **SO-DIMM** sections - crossed with per-stick capacities, stick counts
  (1 / 2 / 4 / 8) and speeds: ~420 tracked kit configs, each with its own price
  history. Filters: **max sticks** (hide kits bigger than your slot count), **min/max
  total capacity (GB)**, **min/max speed (MT/s)**; default sort **$/GB**. Single
  sticks out of bigger kits ("16GB stick from a 32GB kit", "(1 STICK ONLY) 32GB
  (2x16GB)") are attributed to the sticks actually being sold; SO-DIMM / pin-count /
  laptop markers route listings to the laptop sections; ECC / registered / RDIMM /
  "D-R" / "Reg Memory" wording and server part-number prefixes (Samsung M393, Hynix
  HMT4xGR) route to the Registered ECC sections; unbuffered ECC fits neither side
  and is the only RAM rejected outright. The scan stays cheap: one search per
  (family x per-stick GB) returns every kit built from that stick size, and the title
  parser attributes each listing to the exact series it sells.
- **Drive List** - 25 buckets: SATA HDDs (500GB through 6TB), and 2.5" SATA SSDs,
  M.2 SATA, NVMe Gen3 / Gen4 (each 256GB / 512GB / 1TB / 2TB) plus NVMe Gen5 (512GB+,
  the smallest Gen5 drives made). Ranked by **$/TB** within each capacity bucket
  (the one place $/TB is used - RAM is priced in plain dollars). Generation is
  detected from explicit "Gen4/PCIe 5.0" tokens plus a built-in table of known SSD
  models (a bare "SN850X" files under Gen4, an unmarked OEM pull defaults to Gen3).
  Filter by category, capacity and max $/TB. SATA HDDs with a **stated** spindle
  speed below 7200rpm or a stated SATA link below 6Gbps are rejected (unstated
  specs pass - plenty of sellers never write them).
- **PSU List** (new in v1.8) - ten common wattage buckets (400 / 450 / 500 / 550 / 600 /
  650 / 750 / 850 / 1000 / 1200W). The reliability gate is a name-brand allow-list
  (Corsair, EVGA, Seasonic, be quiet!, Thermaltake, Cooler Master, SilverStone, FSP,
  XFX, NZXT, Antec, Phanteks, Fractal, Lian Li, Super Flower, Enermax, ASUS, Gigabyte,
  MSI, ARCTIC, Rosewill) - server/switch supplies (Cisco/Delta/AcBel), no-name units
  and HP/Dell proprietary PSUs never pass. Modular units sold **without cables**,
  cable kits, replacement fans and untested/blown units are rejected; the multi-wattage
  "drop-down" listings expand into per-selection items. Search by brand or listing
  text, filter by wattage, click a row for the runner-ups. Own full-page price history
  chart, best-of-3 trend like every other category.
- **CPU List** (new in v1.9) - 126 CPUs across the 11 sockets that matter: LGA 1155, 1150,
  1200, 1700, 1851, 2011 (X79), 2011-3 (X99), 3647 (Xeon Scalable), AM4, AM5 and sTR4
  (X399) - the two oldest sockets capped to the models that still matter. Every CPU is
  **PassMark-scored** (multi-core CPU Mark + single-thread rating, both measured, both
  baked into the catalog; nothing under 1000 multi is tracked). Sorted by **multi-core
  points per dollar** by default, with a **single-core points-per-dollar** column beside
  it; filter by socket, brand, minimum multi/single score and max price, then re-sort by
  either metric. Engineering samples, laptop/mobile chips, coolers and pairs/lots are
  rejected; the classic "you pick the CPU" multi-model listings expand into per-selection
  items with their own prices. Own full-page price-history chart.
- **Motherboard List** (new in v2.0) - one series per CPU socket (all 11 tracked sockets),
  working boards only, **with their I/O shield** ("no I/O shield" boards never pass - checked
  in the title AND in the item specifics at deep verification). ATX and mATX today, with
  ITX/EATX room built in. OEM/proprietary boards (Dell/HP/Lenovo SFF/AIO/laptop boards),
  CPU/RAM/GPU combo bundles, accessories and untested/dead boards are rejected. Socket
  attribution is chipset-confirmed (a "Z690" or "B550" token pins the socket - X79 vs X99
  vs sTRX4 never cross-match). Each scan collects at least 5 live boards per socket and
  keeps 10, so there is always a pool to choose from; 3 chart on the price history.
  The snapshots carry a form_factor column so a full spec database can be added later.
- **Price History pages** - one per category (GPU / RAM / drives / PSUs / CPUs / boards): pick any series on
  the left, see the best-of-3 average price in dollars over time on a chart that gets
  the whole page. Zoom with the mouse wheel, pan by dragging, hover for exact values,
  double-click to reset. Presets for whole GPU generations / RAM families / drive
  categories.
- **Scan & Schedule** - run scans manually or on a configurable schedule. The default
  is **quota pacing** (scans spaced evenly so 80% of the daily eBay API budget is
  spent by reset time, self-correcting around manual scans), with a live usage bar,
  a pause switch that reserves the whole quota for manual testing, and the legacy
  fixed-times mode. A full log shows exactly what was found and what was filtered out.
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

- All your data (settings, database, logs, backups) lives in `%APPDATA%\SLoP` and is
  **never touched by app updates**.
- **Check for Updates** (top-right) queries this repository's Releases, downloads the
  new package, backs up your database, swaps the app folder and restarts - your data,
  schedule and keys survive intact. Since v1.6 the updater checks the app folder is
  writable *before* downloading, logs every step of the swap to
  `%APPDATA%\SLoP\logs\update.log`, force-kills a stuck process, retries the copy
  in backup mode and refreshes the Windows icon cache.
- GPU specs, Time Spy scores and PassMark CPU scores are embedded in the app - no
  telemetry, no accounts.
- The RAM and drive trackers shipped in v1.4.0; v1.5.0 redesigned the UI; v1.6.0
  split every category into list + chart pages, moved RAM to plain-dollar pricing
  ($/TB stays drive-only), made all data loading off-thread (no more UI freezes)
  and hardened the updater. v1.7.0 reworked RAM around capacity (laptop SO-DIMM
  sections, no ECC, 7200rpm/6Gbps HDD floors) and locked laptop GPUs out;
  v1.8.0 added the PSU tracker; v1.9.0 the PassMark-scored CPU tracker with
  points-per-dollar metrics; v2.0.0 the motherboard tracker - one series per
  socket, working boards with I/O shields only.

## Building from source

Requires the .NET 8 SDK.

```
dotnet build src/SLoP/SLoP.csproj -c Release          # build
dotnet test tests/SLoP.Tests/SLoP.Tests.csproj        # run the 1,843 test cases
dotnet publish src/SLoP/SLoP.csproj -c Release -r win-x64 --self-contained -o publish/win-x64
```

The GPU catalog is generated by `scripts/make_catalog.py` (with built-in self-tests)
into `src/SLoP/Core/Data/gpu_catalog.json`; the app icon by `scripts/make_icon.py`.
`scripts/ui_shots.py` renders every page under Xvfb for visual verification.

MIT licensed - see [LICENSE](LICENSE). eBay API usage is subject to eBay's Developer
Program terms; you use your own API keys and your own API quota (eBay's default
keyset allows 5,000 calls per application per day - a full sweep of all 273 series
- 78 GPUs + 25 RAM groups + 26 drive buckets + 10 PSU wattages + 173 CPUs + 13 board sockets -
uses roughly 400-600 calls; the quota scheduler paces the day to your target
budget, see **[docs/API_QUOTA.md](docs/API_QUOTA.md)**; turn off categories you
don't care about in Settings).
