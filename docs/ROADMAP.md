# SLoP v1.7 - v2.0 roadmap (SHIPPED)

This roadmap covered the four releases that took SLoP from v1.6 (GPU + RAM + drives)
to a full five-category tracker. All four shipped: v1.7.0, v1.8.0, v1.9.0, v2.0.0. Every rule in it was validated against the **live eBay
Browse API** (real searches, real listings, real seller accounts) before it was coded -
probe scripts live in `scripts/probe_v17*.py`.

## What the live probes established (design constraints)

| Question | Answer (measured, not assumed) |
| --- | --- |
| How do multi-variation ("drop-down") listings surface? | The search response exposes NO group info at all. `getItem` returns `primaryItemGroup` with `itemGroupId` + `itemGroupType: SELLER_DEFINED_VARIATIONS`. |
| Can each drop-down selection be priced? | Yes: `get_items_by_item_group?item_group_id=<gid>` returns every variant with its own itemId, its own price, its own shipping and a `?var=` URL that links straight to that selection. |
| How are variants labeled? | Per-variant aspects: `SIZE` ("256GB") for drives, `model` ("i7-2600K") for CPU pick-lists. |
| What is the cheapest variant problem? | The search price of a variation listing is the *lowest* variant's price (often an "adapter only" or lowest-capacity variant), so attributing it to the biggest capacity in the title - as the old parser did - produces nonsense $/GB. Variants must be expanded instead. |
| Shipping coverage | ~90-94% of search results expose `shippingOptions.shippingCost`. The single-item endpoint recovers a few more. The rest genuinely expose nothing (pickup etc.). |
| Laptop GPUs | Slip through when the title never says "laptop" (e.g. "ASUS ROG Strix Scar 15 RTX 3080 Ti"). Mobile cards also carry VRAM counts that differ from desktop (3080 Ti laptop = 16GB vs desktop 12GB) - a strong generic signal. |
| Canadian / French listings | Localized conditions ("D'occasion" = Used) and category paths must be judged by `conditionId` (3000/4000/5000/6000), never by string matching on "used". |
| Server junk contamination | Bare "650W PSU" searches are ~60% Cisco/Delta server PSUs; brand allow-list + ATX form-factor checks are required. CPU searches are flooded with cooler-only and pick-list listings. |

## v1.7.0 - Quality pass: GPU, RAM overhaul, drive fixes

### GPU (Deal list)

- **Zero laptop GPUs**: new title exclusions for laptop product lines (ROG Strix Scar /
  Zephyrus, Razer Blade, Alienware x15/m15/m17, Omen, Legion, Predator/Helios, Katana,
  Nitro, MSI GE/GS/GT, Dell G15...), plus a generic **VRAM-mismatch rejection**: if the
  title states a VRAM count different from the model's actual VRAM, the listing is a
  different (usually mobile) card. Common misspellings of "repairable" added.
- **Seller rules loosened** (eBay buyer protection makes 1-2-sale personal sellers fine):
  the "new seller" flag is GONE - a seller with 1 sale is as clean as one with 10,000.
  Only the positive-feedback **percentage** is judged, and the bar moves 90% -> 50%.
- **Backplate**: "no / missing / without backplate" is now an include-guard - a card
  missing its backplate is still a card, not an accessory listing.
- **Condition**: judged by `conditionId` (3000/4000/5000/6000 = used tier) so localized
  conditions like "D'occasion" (CA) count as Used; French junk words ("pour pieces",
  "brise", "neuf") rejected; "condition: ..." flag removed for used-tier ids.
- **Time Spy filter**: the preset combo is replaced by a numeric **min** box (plus the
  existing max) so any threshold can be typed.
- **Live listings only**: the listing drawer hides anything whose `itemEndDate` has
  passed; the Best deal column prefers the cheapest live clean listing.
- **Shipping**: deeper verification (top 5 clean + 5 flagged per model, up from 5/5 for
  GPUs and 3/2 for parts) and the buyer-location context header is now also sent on
  single-item calls.

### RAM (full rework - the headline complaint)

- **Capacity is the series, speed is behind it.** Old series were speed-based
  (DDR4-3200 mixing $9 sticks with $90 kits). New series are capacity-based:
  `DDR4 8/16/32/64/128GB`, `DDR5 16/24/32/48/64/96GB`, `DDR3 4/8/16GB` -
  14 desktop series, all in plain dollars.
- **Laptop RAM gets its own section**: `Laptop DDR4 (SO-DIMM) 4/8/16/32GB` and
  `Laptop DDR5 (SO-DIMM) 8/16/32/48/64GB`. SO-DIMM / 204-260-262-pin / laptop /
  notebook / chromebook / macbook markers route a listing to the laptop section;
  desktop DDR4/DDR5 series now contain exactly zero laptop DIMMs.
- **ECC categories removed** (DDR3/DDR4 REG ECC series are gone). Any ECC / registered /
  RDIMM / server wording is rejected outright - the used market for those is server
  pulls and was polluting the consumer buckets.
- **Drop-down listings handled properly**: a multi-variation listing found among the
  cheapest candidates is expanded through `get_items_by_item_group`; every selection
  becomes its own tracked item with its own price and a direct `?var=` link to that
  exact selection. The old behavior (lowest variant price attributed to the highest
  title capacity) is gone.
- **Single sticks from bigger kits fixed**: "1x16GB", "single stick 4GB" and
  "(from 32GB kit)" phrasings now parse to the sticks actually being sold; the
  provenance phrase is stripped before capacity parsing, so a 16GB stick from a 32GB
  kit is counted as 16GB / 1 stick.
- **Max-slots filter**: the "Include 4-stick kits" toggle becomes a **Max sticks**
  selector (Any / 1 / 2 / 4 / 8). Each row's best listing is recomputed against it -
  2-slot buyers see only 1-2 stick kits.
- **Columns, in the order asked for**: price, then total capacity, then number of
  sticks, then speed.
- **Deeper search**: up to 3 pages per series with an 8-clean early stop (was 2 pages /
  3-clean), and 12 clean snapshots stored per series so the slot/speed filters always
  have data to work with.

### Drives

- **Same drop-down expansion** as RAM (multi-capacity titles are no longer silently
  dropped - they expand into per-variant items when they're competitive).
- **SATA HDDs**: if RPM is stated it must be >= 7200 (7.2K ok, 5400/5900rpm rejected);
  if a SATA speed is stated it must be SATA III / 6Gbps (3Gbps / 1.5Gbps rejected).
  Unstated specs pass - plenty of sellers never write them.

## v1.8.0 - PSU tracker

- Series = common wattage: 400 / 450 / 500 / 550 / 600 / 650 / 750 / 850 / 1000 / 1200 W.
- Name-brand allow-list (Corsair, EVGA, Seasonic, be quiet!, Thermaltake, Cooler
  Master, SilverStone, FSP, XFX, NZXT, Antec, Phanteks, Fractal Design, Lian Li,
  Super Flower, Enermax, ASUS/ROG, Gigabyte/AORUS, MSI, ARCTIC, Rosewill).
- Rejects: server/switch PSUs (Cisco/Delta/Juniper), TFX/Flex/proprietary OEM units,
  cables/modular-cable products, modular PSUs sold without cables, untested/for-parts,
  "pulled working" wording stays clean.
- List page + full-page price history chart, best-of-3 trend like every other chart.

## v1.9.0 - CPU tracker

- Sockets: LGA 1155, 1150, 1200, 1700, 1851, 2011 (X79), 2011-3 (X99), 3647 (Xeon
  Scalable), AM4, AM5, sTR4 (X399).
- Catalog capped for API budget: old sockets (1155/1150) limited to the ~8 models that
  still matter; the full range tracked on LGA1700/AM4/AM5/X99.
- **PassMark scores baked into the catalog** (multi-core + single-core), sourced from
  cpubenchmark.net's measured CPU list. Anything under 1000 multi-core is not searched
  at all. Engineering samples / QS chips rejected.
- Multi-model "you pick" listings expand through the same variation machinery; each
  variant is matched by its `model` aspect and gets its own price.
- Two price-to-performance metrics (multi-core and single-core score per dollar),
  per-socket filtering, sortable by either metric.
- Charts keyed per CPU model, best-of-3 trend.

## v2.0.0 - Motherboard tracker

- One series per socket (same 11 sockets as CPUs), own tab, own list page + chart.
- Form factors: ATX and mATX tracked today; the filter architecture leaves room for
  ITX/EATX.
- Working boards only, with an I/O shield: "no / missing I/O shield" rejected at title
  level, and the item-specifics check (I/O Shield: Not Included) rejects at the
  deep-verification level. Untested/as-is/bent-pins rejected.
- Proprietary OEM boards (Dell/HP/Lenovo SFF/AIO/laptop boards) rejected; consumer
  chipsets (Z690, B550, X99...) pin each listing to its socket.
- At least 5 live listings collected per scan (10 clean snapshots stored), 3 saved for
  the graph trend; the snapshot table carries socket/form-factor/chipset columns so a
  full spec database can be layered on later without a schema break.

## API budget

A full sweep (all categories, v2.0): ~235 series queries x ~1.4 pages + ~150 deep
verifications + ~20 variation expansions ~= **500 calls**. At the default 3-hour
schedule (8/day) that is ~4,000 calls/day against the 5,000/day default Browse quota -
and every category can be disabled in Settings. Default schedule for fresh installs
moves to every 4 hours to keep more headroom.


## Shipped

- **v3.2.0 (2026-12-04)** - shipping settled (local-pickup-only listings rejected
  at search-consume time via the live-verified `pickupOptions`/`deliveryOptions`
  markers; ships-and-pickup kept; deliveryCountry probed and found useless);
  NVMe generations as separate (gen x capacity) series with unchanged search cost;
  CPU catalog 126 -> 173 models across 12 sockets (x79 v2 line, LGA 1151, 11th-gen
  LGA 1200...) with the E5 v1/v2 and X-suffix matching fixes; the ScanCpus toggle
  leak fixed (~173 wasted calls per scan when CPUs were "off").

- **v1.7.0** - GPU laptop lockout + seller rules + RAM capacity rework + drive floors (live-probed).
- **v1.8.0** - PSU tracker, ten common wattages, 22-brand allow-list (live-probed).
- **v1.9.0** - CPU tracker, 126 PassMark-scored models across 11 sockets, two price-to-performance
  metrics, pick-list expansion (rate limits blocked the final live probe; the shared pipeline
  machinery was live-probed with RAM/drives/PSUs).
- **v2.0.0** - Motherboard tracker, one series per socket, I/O-shield + form-factor rules,
  5+ listings collected per scan.


## Next (v2.1 - after the eBay API quota resets)

A second pass over the filtering rules against live listings - the owner collected
real-world misses from the v2.0 data (shipping costs still being missed on some
listings, plus whatever the fresh sweeps surface). Approach: run a full sweep once
the quota resets, mine the flagged/rejected queues for false positives and false
negatives, tighten the specific rules that fail, and add regression tests for each
case before shipping.

---

# v3.1 shipped notes

**Shipped in v3.1** (owner round 6 - the quota + leak reports): multi-variation
("drop-down") listings are rejected outright in every category (owner spec: "kick
out the big multi listings, they are never worth it" - the per-selection expansion
and its extra group call are gone); unknown-shipping listings are demoted to the
review queue with a stated reason instead of clogging the clean list, and the
single-item call uses the owner's ZIP so calculated shipping resolves correctly;
the scan cost was compressed (verification budget = price leaders, pagination caps,
no expansions) after the 1,791-call scan burned the day's quota; requests are paced
600 ms apart and three consecutive 429'd targets abort the scan (live-verified:
eBay returns 429 errorId 2001 while the app's counter reads 4,019/5,000 - eBay's
ledger runs ahead of the app's); the usage tracker counts every call WITH its kind
(search/item/group/token) and the Scan page plus the scan log show the breakdown
and a per-scan "Local checker" readout of every reject/demotion; the NVMe-gen and
PSU-modular list filters no longer fall back to wrong-attribute listings; and
GPU verdict rows gained a variation_group column (pre-v3.1 rows refetch once).

---

# v3.0 shipped notes

**Shipped in v3.0** (owner round 5 - the eBay-native search revamp, driven by the
owner's own database analysis): every search is now category-restricted (GPU 27386,
RAM 170083, SSD 175669, HDD 56083, PSU 42017, mobo 1244, CPU 164) with
keyword-operator exclusions and OR-group merges per **docs/SEARCH_METHODOLOGY.md**
(the new design home for the whole search methodology and the filter cookbook);
RAM speed became a bucket dimension ("DDR4 64GB (4x16) fast", exact MT/s per
listing) with one OR-grouped fast-bucket gap search per family (~134 -> ~26 searches);
the NVMe generations merged into one type with a PCIe-gen filter; PSUs got the brand
OR-group query, a modular-type filter and the UNIT ONLY / NO CABLES rejects; x79/x99
boards take NEW-condition listings; SODIMM routing reads OEM part numbers (the
kicked laptop-pull listings); unknown shipping is no longer a review flag (4,397
local-pickup listings recovered, price points require known shipping); HDD era
badges (best effort); and the epoch-8 database migration remaps old series ids
(verified against the owner's real 16k-snapshot database: 69 old RAM ids -> 38
bucket ids, 9 NVMe gen types -> 4 merged, zero leftovers).

---

# v2.4 shipped notes

**Shipped in v2.4** (owner round 4): the multi-variation listing fix (titles matching
2+ catalog models are eBay dropdown pick-lists - now expanded per selection with real
per-variant prices via the item-group endpoint, or held out of the stats; unattributable
selections dropped; every pick-list in a search gets expanded; polluted history
scrubbed once as epoch 7), the standalone READ title marker treated as for-parts in
every category (with read/write, read-speed and READ-number exceptions), and the RAM
speed-gap searches (self-limiting targeted queries for every empty
family x per-stick x speed combination, up to 12 per full scan).

---

# v2.3 shipped notes

**Shipped in v2.3** (owner round 3): the kick-listing feature (per-listing Kick
button -> kicked.db, a standalone uploadable database, plus the permanent scan-side
skip), the CPU lot fix (two-digit lots no longer anchor whole-lot prices onto single
AM4 chips; recorded pollution scrubbed once), filterable chart pages (RAM/drives/PSU
inherit the list-page filter row; GPU/CPU get brand/socket/VRAM filters), the
List/Chart toggle persisting across category switches, manual scans that always
cover every category (only the eBay hard limit stops them), and the smart-scanner
learning gate (priority partials wait for 10 whole scans).

The kicked.db database is the intended fuel for the next filter-tightening pass:
every kick is a labeled false-negative the empirical validation loop can replay.

---

# v2.2 status and the road ahead (owner's direction, recorded 2026-12)

**Shipped in v2.2:** RAM one-series-per-kit rework (per-stick x sticks x speed, ~420
kit configs, capacity/speed/sticks range filters, $/GB default sort), priority-ranked
partial scans driven by per-target results-changed-per-call accounting, and the UI
overhaul (CPU history chart fix, category nav with a List/Chart toggle, fixed chart
presets, demo CPU data).

**The direction the owner has stated for what comes next** (kept here so future
work stays pointed the same way):

1. **More categories, same pipeline**: CPU coolers (air + used AiOs), wifi cards /
   adapters, monitors, cables, thermal paste, and the rest of the small parts that a
   build needs. Same pattern per category: search unit, parser, filter framework
   (docs/FILTERING.md), list + history pages.
2. **Multi-site scraping** beyond eBay, added gradually alongside the eBay tracker.
3. **Logic tools on the collected data**: pick-your-combo (CPU + motherboard + RAM
   kit best price-to-performance; or any subset), smarter per-category performance
   metrics - especially CPU value metrics - WITHOUT a naive bottleneck calculator for
   CPU/GPU pairing.
4. **The build wizard (the magnum opus)**: select budget + priorities on sliders,
   get the mathematically best builds from the local price data, presented cleanly.
5. **Eventually: Linux build and a hosted web version** to share with others.
   v7.0 already made the local-AI core UI-agnostic (`SLoP.Core.Ai` uses only
   cross-platform APIs, takes `SLOP_AI_DIR`, and talks plain HTTP to
   llama-server), so the web build can reuse the engine or call the same
   `/v1/chat/completions` endpoint. See **[docs/AI.md](AI.md)**.

The nav rail carries a compact "ON THE ROADMAP" caption for exactly this list, so
the app itself shows where it is going; each item gets its own rail section when it
actually ships.

---

**Shipped in v3.3** (item 3 of the direction list): the anchored performance
scales - GPU score (1080 Ti = 100, Time Spy x Steel Nomad sigmoid blend, the UL
Solutions medians in the catalog) and CPU CGS/MTS (Ryzen 3600 = 100, gaming and
multi-tasking as separate scores) - with metric explanation buttons on every
performance header. The design record is docs/PERF_SCORES.md; the CPU catalog now
carries the spec columns (cores / L3 / memory type / TDP / chiplet count) the
build wizard's pairing and PSU math needs. Items 1 (coolers/cases/monitors
categories) and 4 (the build wizard itself) are next.

---

**Shipped in v4.0** (item 4 of the direction list - the magnum opus): the
**build wizard** (docs/BUILD_WIZARD.md) - the slot-state engine (NEED / OWNED /
IGNORE per slot), goal presets, the searchable owned-parts picker, branching
requirements (budget with the 8% grace slack, workload + settings slider, RAM
capacity with step-down, cooling, monitor configuration, storage tier), the
CPU-GPU pairing solver with the constant-floor linear-slope target, tolerance
bands and the anti-downgrade guard, hard compatibility rules (socket, the LGA
1151 v1/v2 generation split, DDR generation, RDIMM platform rules, PSU wattage
with smart upsize), four build archetypes + a what-if drawer + the session
compare tray, and live Exclude buttons with instant re-solves. The same release
splits LGA 1151 into its two generations across the CPU list, the socket filters
and the motherboard series (one series per generation, local chipset routing,
the shared socket-name query). Remaining from the direction list: item 1
(coolers/cases/monitors categories - the wizard's cooler/case/monitor slots and
the build engine are already waiting for the data) and item 5 (Linux build /
hosted web version).

---

## v5.1 - RAM backups and form-factor filtering

**Shipped in v5.1** (the owner's 2026-12-05 scan review):

- **Form factor is an eBay item aspect.** Desktop RAM searches carry
  `Form Factor: DIMM`, laptop searches `SO-DIMM`; a title with no laptop word
  can no longer leak a laptop pull into a desktop series. CAMM/CAMM2 is
  rejected.
- **25 RAM groups** (20 capacity chunks plus 5 hotspot queries) fill the DDR4
  16GB kit hotspot, the 32GB kit and 64GB holes, and the missing 32GB DDR4
  laptop option.
- **Backups are the point:** 12 clean + 8 flagged snapshots per series, a
  Backups column on the RAM list, and $/GB on every RAM backup in the drawer
  and the wizard's part peek.
- **Shipping is out of the list column:** Best price shows the item price only;
  the drawer breaks out `price + ship = total` per listing.

## v5.0 - the RAM rebuild, storage wizard, UI overhaul

**Shipped in v5.0** (the owner's 2026-12-05 review):

- **RAM identity rebuilt around the total capacity.** A series is
  (family x form factor x ECC x total GB) - "DDR4 32GB" - with kit shape and MT/s
  as listing attributes. 43 capacities replace 174 per-stick/sticks/bucket
  series; the DDR4 16GB hole and the duplicated 128GB entries are gone, and a
  series' price history no longer fragments or disappears.
- **20 OR-grouped capacity-chunk searches** replace 26 per-stick groups plus 12
  speed-gap searches. Every group cross-routes into the whole family, so the
  chunk that finds a listing does not need to be the chunk that owns its series.
- **Price history stays populated:** unique (run, model) price points, per-series
  deep verification (3 clean + 1 flagged, capped at 160 calls/scan), weekly retry
  of cached "no shipping" verdicts, and PSU/motherboard items no longer
  verified as junk.
- **Wizard storage:** 256GB tiers, HDD/M.2 SATA warnings, LGA 1150/1151 v1/1155
  M.2 guard with override, and 1-16TB of additional game storage filled from
  1-4 cheap SATA SSD/HDD listings.
- **CPU value scale** is gaming points per $50 (GPU stays $100).
- **UI overhaul:** one brand accent (Fluent overrides), refreshed palette/type
  scale, stretched nav rail, collapsed list drawers, one-row GPU toolbar, cleaner
  chart, scan coverage strip, wizard how-it-works strip, sticky Solve footer,
  three-up build cards with priced parts, scrollable build detail.

**Shipped in v4.1** (the owner's prototype review): the wizard rebuilt as a
run-through flow (Goal -> Owned -> Requirements -> a separate results page, fresh
on every navigation), compact title cards with click-to-expand build details, a
per-part **Peek** mini parts list (similar parts + scrollable live backups),
visual owned-part pickers (GPU/CPU names, motherboard socket chips, RAM
type/capacity chips, storage type/size chips, PSU wattage chips), the target
display (resolution/refresh) required whenever a GPU or CPU is in the build
instead of being wired to the monitor part, neutral blue tip banners, the
listing-pane scrolling fix, and the readable **pts/$100** price-to-performance
scale (the old 0.4 score-per-dollar). The solver's default card is now the best
price-to-performance build under budget - the budget is a ceiling, not a target.
