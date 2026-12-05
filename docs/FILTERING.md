# How GPUScout filters eBay listings

The goal: for each GPU model, find the **lowest-priced, actually-working, actually-the-card**
used Buy-It-Now listings - and never let junk distort the price data, while never hiding a
genuinely great deal from you. Every listing gets one of three verdicts:

| Verdict  | Meaning | Shown? | Counts toward prices? |
|----------|---------|--------|-----------------------|
| **REJECT** | Certainly not a working single card of this model | never | no |
| **FLAG** | Plausible but suspicious (review queue) | yes - amber rows with the reason in the Deal List | no |
| **CLEAN** | A normal working-card listing | yes | yes |

The FLAG tier is the important idea: eBay is full of "maybe" listings (untested pulls,
too-good-to-be-true prices, brand-new sellers). Deleting them would hide real deals;
counting them would poison your price history. So they are **shown for you to judge,
but kept out of the statistics**. Clean-listing prices also feed a rolling 30-day market
median per model, which powers the too-good-to-be-true check.

## Gate 1 - eBay-side narrowing (v3.0: the primary gate)

```
q       = "<query> -broken -bracket -read ..."   # STACKED single-token negations
          OR groups: "(3000,3200,3600,4000) 8GB DDR4 RAM"
          PSU brand chunks: "(Corsair,...,Gigabyte)" + "(NZXT,...,Arctic)" - 2 searches
category = &category_ids=27386                    # one per category, see below
filter  = conditionIds:{3000|4000|5000|6000},     # Used + used sub-grades
          buyingOptions:{FIXED_PRICE},            # Buy-It-Now only, no auctions
          price:[model_floor], priceCurrency:USD
sort    = price                                   # price + shipping, ascending
header X-EBAY-C-MARKETPLACE-ID: EBAY_US
header X-EBAY-C-ENDUSERCTX: contextualLocation=country=US,zip=<your zip>
```

**The design home for all of this is [docs/SEARCH_METHODOLOGY.md](docs/SEARCH_METHODOLOGY.md)** -
the per-category keyword tables, the safety rules for what may ride as a negation,
the live-verified operator limits (never `-(a,b,c)` groups; keep positive OR
groups under ~12 terms), and the cookbook for adding new filters.

- **Category restriction is the collision-killer**: GPU searches are pinned to
  Graphics/Video Cards (27386), so Yamaha receivers, LEGO sets and PC2-6400 RAM
  never come back at all - they are not in the category. RAM: 170083; SSDs (SATA,
  M.2 and NVMe together): 175669; HDDs: 56083; PSUs: 42017; motherboards: 1244;
  CPUs: 164.
- **Keyword exclusions** remove the unambiguous junk tokens before a result slot is
  spent (`-broken -bricked -faulty -untested -read -bracket -backplate ...` per
  category, stacked as single tokens). Phrases and ambiguous words stay local (a
  multi-word phrase would split into the lethal bare word "for"; "damaged box"
  needs negation-awareness; `cables`, `pc`, `mining`, `mac` never ride as
  negations). Comma negation groups `-(a,b,c)` are never used: live-verified
  2026-12-03, eBay ignores small ones and hard-fails large ones with HTTP 400
  error 12023 - the incident that killed every v3.0.0 scan.
- **OR groups merge similar searches**: the RAM fast-bucket gap search is ONE query
  per family, and low-value colliders no longer need brand prefixes in queries.
  Positive OR groups are kept under ~12 terms (the 22-brand PSU list runs as two
  chunked searches - a single 22-term group is rejected with error 12023,
  live-verified 2026-12-03).
- `sort=price` ranks by **price + shipping to your zip code** (that's why the zip
  matters), so the cheapest delivered listings come back first.
- "For parts or not working" (condition 7000) is excluded on eBay's side; x79/x99
  board searches add NEW (`{1000|1500}`) - the new Chinese-board market. If eBay
  rejects the extended used-condition set, the client automatically falls back to
  the classic `{3000}` id, then drops defensive filter pieces, never the scan.
- The API-side price floor is ~8% of MSRP - it only stops obvious $9 "RTX 3080" junk
  from wasting result slots.

## Gate 2 - exact model matching

A title must match the model's `include` pattern (e.g. `\b3080\b`) and none of its
`exclude` patterns, with `require` patterns for VRAM variants:

| Listing title                    | Counts as                          |
|----------------------------------|------------------------------------|
| RTX 3080 Ti FE                   | 3080 Ti, never 3080 10GB           |
| RTX 3080 12GB                    | 3080 12GB, never 3080 10GB         |
| GTX 1060 3GB                     | 1060 3GB, never 1060 6GB           |
| RX 580 2048SP                    | neither 580 variant (cut-down OEM) |
| GTX 1060 (no VRAM stated)        | 1060 6GB (the common variant)      |
| RX 7900 XTX                      | 7900 XTX, never 7900 XT            |
| GT 1030 DDR4                     | nothing (much slower DDR4 variant) |

Exclusions are negation-aware: "**not** a 3080 Ti" is a plain 3080 listing and counts
as one.

Ambiguity policies: bare "GTX 1060" -> 6GB, bare "RX 580" -> 8GB, bare "RTX 3060" ->
12GB, bare "RTX 3080" -> 10GB, bare "RX 570" -> 4GB (the most common configurations).
A few rare OEM-only numbers (bare "RX 6700") are deliberately not counted anywhere.

## Gate 3 - cross-model title analysis

Which GPU models does the title mention, and in what order?

- **A different model is mentioned before ours** (and isn't preceded by "not", "vs",
  "from", "upgraded from"...): the listing describes that other card - REJECTED.
  "GTX 1070 vs RTX 3080 benchmark" and "RTX 3070 or 3080, pick one" are not 3080
  listings.
- **Two models joined like a bundle** ("3080 + 3090 combo"): REJECTED - the price is
  meaningless for either model.
- **Another model mentioned later in a neutral or comparison context** ("3080 vs 3090"):
  FLAGGED as `mentions <model>` - usually comparison/SEO spam, but "selling my 3080,
  upgraded from a 3070" passes clean because "from" marks an upgrade context.
- Overlapping mentions ("3080 Ti" contains "3080") count as one reference - matching a
  3080 Ti never flags "mentions 3080".

## Gate 4 - the junk title filter (hard rejects)

One case-insensitive regex per line (editable in **Settings -> Listing title filters**).
A match rejects the listing. The built-in list covers:

- **Dead/damaged**: broken, bricked, for parts, parts only, for spares, for repair,
  needs repair, repairable, faulty, defective, defects, damaged (except "damaged
  box/packaging"), cracked, bent, artifacts (unless "no artifacts"), no display
  output/signal, dead, died, overheating, thermal throttling, shuts down, BSOD, driver
  crash/timeout, crashes, fan not working/dead/broken/missing/fail, no fans, missing
  fan/heatsink, modded/flashed BIOS, reball, reflow, baked, core only, PCB only,
  board only, stripped.
- **Gutted boards (v1.3)** - dead cards sold as PCB or cooler, the exact phrasings
  found in live listings: **"No Core No VRAM"**, "(No Core & VRAM)", "(No Core
  VRAM)", "No GPU/VRAM", "no pcb", "No PCB*", "without PCB board", "no board",
  "no gpu", "no chip", "no die", "no memory/vram chips", "bare PCB", "core and
  vram removed", "GPU core missing", "vram harvested", "gutted", "skeleton".
  These used to slip through when the seller avoided the words "for parts" and
  "heatsink" - a $500 "RTX 4090 ... no core no vram" listing reached a real user's
  Deal List in v1.2.
- **Not the actual product - accessories**: bracket only, backplate for/only/copper/
  replacement (in either word order - "Backplate Replacement for RTX 4090"),
  bracket-and-backplate combos, box only, empty box, "Box for <card>", "BOX /
  PACKAGING ONLY", packaging only, no card, card not included, GPU not included,
  no GPU, shroud only, cooler only, "cooler shroud for", heatsink for/only,
  water-block products ("GPU Water Block", "water block (Read)", "Water Block" as
  the product noun - but a card WITH a block passes: "with water block installed",
  "Waterblock (card included)", "EK Waterblocked"), fans only, fan assembly, fan
  shroud, replacement fans, fan replacement, fan kit, IO shield/plate, case badge,
  driver CD, manual only, sticker, keychain, keycap, lanyard, mouse pad, desk mat,
  poster, art print, t-shirt, mug, phone case, decal, skin, stand, riser,
  extension/adapter/power cable, 12VHPWR, 6/8-pin cable or adapter, screws set,
  thermal pads/paste, anti-sag bracket, GPU stand/mount, vertical mount, replacement
  shroud/cover, 3D printed, dummy, replica, fake, paperweight, display model/unit,
  test card.
- **Digital & service scams**: digital code, e-delivery, instant delivery, activation
  code, code only, voucher, coupon, gift card, promo code, NFT, cryptocurrency,
  mining contract, cloud mining, repair/reballing/reflow service, "we repair".
- **Wrong hardware**: laptop, notebook, MXM (incl. "MXM3.2" module boards), mobile,
  Max-Q, laptop module chips (N18E-G2, GN20-E7), Clevo parts, laptop "M" GPU names
  ("RTX 3080M"), graphics/GPU module or board-only phrasing, motherboards,
  P102/P104/P106 and CMP 30HX-90HX (mining cards without display outputs),
  AMD Instinct, driver/utility discs.
- **Whole PCs / system bundles**: gaming PC/desktop/computer/rig/system, desktop PC,
  custom PC, PC build, PC bundle/combo, prebuilt, pre-assembled, full/complete/whole
  build or system, "bundled with <component>", "includes <component>",
  "with motherboard/PSU/power supply/i7/Ryzen", workstation. These have **pull
  guards**: "pulled from my gaming PC", "removed from a working system", "out of a
  Dell desktop" and similar phrases mean the *card* was merely inside that machine -
  those listings pass. Negations ("no PC included") and marketing speak ("perfect for
  a new PC build") are also forgiven.
- **Problem words with negation handling**: "issues"/"problems" are rejected *unless*
  preceded by "no", "zero" or "without" - so "no issues, runs great" passes while
  "fan issues" does not.
- **The standalone READ marker (v2.4, user spec: "listings that clearly state READ
  in the title basically mean the same as for parts")**: a lone `READ` word -
  "FOR READ", "***READ***", "READ ONLY", "(READ DESCRIPTION)" - rejects in every
  category. Word boundaries keep THREADRIPPER, "ready" and "threaded" safe, and the
  hardware phrasing survives: `read/write`, `read speeds`, `read errors`,
  `READ 3500MB/s` (a number right behind) stay clean.

Deliberately **allowed**: mining history ("used for mining", hashrate in the title),
coil whine, scratched cosmetics, "pulled from working system", "no box" (card-only
sales), custom-loop cards' "water cooling system" phrasing. These are normal used-card
conditions, not defects.

## Gate 5 - multi-card lots

"2x RTX 3080", "3080 x2", "lot of 3", "pair of", "2 cards" are detected as lots and
**excluded by default** (a cheap bundle can hide one dead card). Enable
*Include multi-card lots* in Settings to count them at per-card price
($700 lot / 2 = $350/card). Lot detection is deliberately conservative:
"Ventus **3X**", "Gaming **2X**", "**2x** 8pin", "**3x** fans", "PCIe **x16**" are all
recognized as card features, not lots.

## Gate 6 - the review queue (flags)

Not rejected, but excluded from statistics and shown in amber with the reason:

- **Wording**: untested, sold as-is, mentions backplate/cooler/heatsink/screws,
  waterblock (maybe block-only), watercooled/custom loop (different product tier),
  refurbished/renewed wording.
- **Condition**: anything that is not "Used" (e.g. Seller refurbished) - real cards,
  but not the used-card price you are tracking.
- **Accessory phrasing**: "for RTX 3080" directly before the model number almost
  always means "an accessory for that card" ("For sale: RTX 3080" is excluded from
  this rule).
- **PC/system mentions** that are not pull-guarded.
- **Other GPU model** mentioned later in the title (comparison leftovers).
- **Seller reputation**: fewer than 10 feedback points, or feedback below 90%.
  Missing feedback data is neutral.
- **eBay category**: listed under Video Games, Cell Phones, Clothing, Art, Toys,
  Books, Desktops, Laptops, Monitors... - categories where a working card does not
  belong. (Category is a hint, never a rejection.)
- **Price sanity**, two signals:
  - below the scam floor `max($20, 10% of MSRP)` (configurable) - a $45 "3080" is
    flagged, not deleted;
  - below 40% of the model's **30-day market median** (built from clean listings
    only) - "too good to be true" territory. A $330 3080 with a $420 median passes
    clean; a $140 one gets flagged for review.
- ~~Shipping cost not exposed by the API~~ **(removed in v3.0)**: the owner's report
  was that good local-pickup-and-ship listings were vanishing into the review queue.
  Unknown shipping is no longer a flag at all: the listing stays a clean, visible row
  with a `+?ship` marker, the deep-verification pass resolves the real cost for
  every unknown (cached per item), and only listings with a known cost are averaged
  into the statistics. See *Shipping transparency* below.

The market median needs at least 3 clean price points from the last 30 days; without
history only the static floor applies.

## Gate 7 - deep verification (single-item API check)

The cheapest 5 clean and 3-5 flagged candidates per model are verified against their own
single-item API response (`GET /item/{id}`) before anything is recorded (v3.1: that is
the whole verification budget - the price leaders and the top review rows; the v3.0
loop that also chased every unknown-shipping listing is what cost ~16 calls per target
and put one scan at ~1,800 API calls):

- **Category path**: the item's own category placement. A card-like title listed under
  *Fans & Heatsinks*, *Motherboards*, *Laptop Components*... is junk no matter how
  convincing the title - rejected as `verified category: <leaf>`.
- **Item specifics**: "Compatible Product: Laptop" (never a desktop card) or
  "Type: Fan/Cooler/Heatsink/Water Block" (a part, not a card).
- **Multi-variation group (v3.1)**: the same response exposes `primaryItemGroup`
  when the listing is a "drop-down" pick-list. Those are REJECTED outright in every
  category (owner spec: "kick out the big multi listings, they are never worth it") -
  the search-side price of a variation listing is only its cheapest variant and can
  never be attributed honestly. The per-selection expansion of v2.4/v3.0 is gone
  (each expansion was also an extra API call). CPU multi-model pick-lists are caught
  at the title gate for the same reason; RAM/drive/PSU multi-option titles carry a
  RejectReason from the filter.
- **Shipping cost**: the same response carries the item's real shipping options, which
  the search endpoint omits for many listings (see *Shipping transparency*).

Verification results and shipping costs are **cached per item** in the database, so an
item is fetched once across scans (~5-10 extra API calls per model on first scan, near
zero afterwards). A failed lookup (ended item, network hiccup, rate limit) **never**
rejects a listing - an unverifiable item is kept exactly as the title filter judged it.
GPU cache rows written before v3.1 carry no variation flag (NULL); such a row is
refetched exactly once when the item next surfaces as a price leader, and ''
("verified not a variation") is stored forever after.

One deliberate non-signal: real cards and heatsink kits share the item specific
"Cooling Component Included: Fan with Heatsink", so it is never used - rejecting on it
would throw away perfectly good cards.

## Shipping transparency (v1.2, v3.0, reworked again in v3.1)

Every price in the app is a **landed total**: item price + shipping to your zip code.
For that to mean anything, the shipping cost must actually be known:

1. The search endpoint returns a cost for ~90% of listings (free or flat-rate). Those
   totals are exact.
2. For the rest the app asks the single-item endpoint - **called with the owner's
   ZIP code since v3.1** (a hard-coded 10001 used to resolve calculated shipping to
   the wrong destination and leave real costs "unknown") - which exposes a cost for a
   good share of them; the listing is patched and re-evaluated with the real total.
3. A listing whose cost eBay exposes **anywhere** is known. A listing with no exposed
   cost anywhere (true local-pickup-only) is **demoted to the review queue with the
   stated reason "shipping cost unknown (local pickup / calculated)"** (v3.1 - they
   were clogging every category's clean list under the v3.0 "let them through clean"
   policy, per the owner's 2026-12-03 report). Visible with the `+?ship` marker,
   never in the clean list, never in the statistics.

Recorded averages therefore come from listings with a known shipping cost, and the
clean lists show only fully-known listings. The review queue keeps the unknown-shipping
rows visible with a stated reason - click through to eBay and check the shipping
yourself; if it turns out free, it may well be the best deal on the page.

## What gets recorded

For each model the **lowest 3 CLEAN listings** (by price + shipping, after deep
verification) are averaged into a price point with a timestamp; the top 5 clean + top 5
flagged listings are snapshotted for the Deal List details pane. Fewer than 3 clean
listings -> the average is over what exists; zero -> no data point that run (flagged
listings still show in the Deal List so a real deal is never hidden).

**Upgrading from v1.0.x:** on first launch the new version automatically re-runs the
current filter over your stored price points and snapshots and deletes every row that
would now be rejected (heatsinks, receivers, printer boards, RAM that collided with
model numbers...). Clean history is untouched; no manual reset is needed. A full reset
remains available in **Settings -> Data -> Reset price history**.


## RAM and drive listings (v1.4.0, RAM series rebuilt in v5.0)

The RAM Tracker and Drives Tracker run through their own filter built on the same
three-verdict model, with every rule validated against live eBay search results
and the owner's real scan database.

**RAM series identity (v5.0): the TOTAL capacity.** A RAM series is
(family x form factor x ECC type x total GB) - the label reads **"DDR4 32GB"**,
"DDR3 Reg ECC 64GB" or "Laptop DDR5 16GB". Kit composition ("2x16GB", "4x8GB",
"1x32GB") and the exact MT/s are **listing attributes**, shown on each row and
filterable, never series dimensions. The old per-stick x sticks x speed-bucket
model tracked 174 series for eight families and fragmented one capacity across
up to eight entries; the new model tracks 43 capacities and a series' price
history stays continuous across kit shapes and speeds.

**Search chunks (v5.0, expanded in v5.1).** Each family runs 2-3 OR-grouped
capacity queries, for example `(4GB,8GB) DDR4 RAM`, `(16GB,32GB) DDR4 RAM` and
`(64GB,128GB) DDR4 RAM`, plus targeted hotspot queries - `(2x8GB) DDR4 RAM`,
`(2x16GB) DDR4 RAM`, `(64GB) DDR4 RAM`, `(32GB) DDR4 SODIMM`, `(48GB) DDR5 RAM` -
25 RAM groups in total (down from 26 groups plus 12 speed-gap searches). Every group carries the WHOLE family: a listing found by
one chunk is attributed to whichever total capacity it actually sells, so a
32GB kit found by the 4/8GB chunk still lands in DDR4 32GB. This cross-routing is
what keeps a series' graph continuous when its own search returns nothing.
Positive OR groups stay under 12 terms (eBay's operator limit).

**Form factor is an eBay item aspect (v5.1).** Every consumer RAM search carries
`aspect_filter=categoryId:170083,Form Factor:{DIMM}` for desktop families and
`Form Factor:{SO-DIMM}` for laptop families. A laptop pull whose title never
says "laptop" or "SODIMM" can no longer land in a desktop series, because the
item's own aspect says what it is. Reg ECC families stay unfiltered (server
RDIMM wording does not map cleanly onto the aspect). CAMM / CAMM2 modules are
rejected outright - a laptop-only module format, not a DIMM or SO-DIMM.

**Attribution.** The title must state the DDR generation, the form factor must
match the family (SO-DIMM markers or OEM part numbers route laptop pulls; DDR5
adds Samsung M425*, SK hynix HMCG*, Crucial CT..G..C..S*, Corsair CMSX*/CMSO*
and Kingston Fury KF5..S*), and ECC/registered wording routes to the Reg ECC
families. The parsed total capacity is bucketed into the family's nearest
tracked capacity (+-7%), so a 2x16GB kit is 32GB. Speed is **not** required: a
"16GB DDR4" title with no MT/s token is still 16GB of DDR4 and is attributed.
Any stick count from 1 to 8 is a valid total (a 3x8GB kit is 24GB); 5+ packs are
rejected as lots.

**OEM compatibility suffixes.** "Samsung 8GB DDR5 4800 UDIMM Non-ECC
PC5-4800B-U for DELL HP Lenovo" is a valid OEM pull, not an accessory. The
"for <system>" review flag is dropped when the title also carries a memory-form
marker (DIMM/UDIMM/SODIMM/RDIMM, a PCx speed code, MT/s or an OEM part number).

**Open Box (conditionId 1500) is accepted as clean** alongside the used grades
(3000/4000/5000/6000).

**Empty series are hidden by default** in the RAM list; the "Show empty series"
toggle reveals them, and the "All types" entry shows every family at once.

**RAM - a listing must state, unambiguously:**
- The DDR generation (`DDR4`, `DDR3L`, `PC4-...`). LPDDR (soldered) and DDR2 are rejected.
- A consistent speed when one is stated: `DDR4-3200`, `3200MHz`, `6000MT/s`,
  `PC4-25600` (=3200), `PC5-6000` all snap to the nearest standard speed; two
  conflicting speeds in one title ("DDR5-6000" + "PC5-57600" = 7200) reject as
  ambiguous. **Speed is optional** - a title with no MT/s token still attributes
  (v5.0; the old requirement dropped a large share of used listings).
- A parseable kit capacity: "16GB (2x8GB)" = 16GB total / 2 sticks; a bare "2x8GB"
  = 16GB / 2 sticks; "4GB (4x1GB)" = 4GB / 4 sticks. Any stick count from 1 to 8
  is a valid total (a 3x8GB kit is 24GB); 5+ packs are rejected as lots.
- Registered ECC sticks only match the REG ECC series; "Non-ECC" wording stays
  consumer; ECC unbuffered is excluded from both (rare, ambiguous).

**RAM - always rejected:** GPUs caught by DDR queries (Quadro 6000 "DDR5"), motherboards
("DDR4 4000" boards, N4000 laptops), whole systems and thin clients, box-only listings,
heat spreaders, "select 1-2" pick lists, and prices outside the per-family $/GB sanity
bounds (DDR4 $0.15-12/GB, DDR5 $0.50-25/GB...).

**Drives - a listing must match the bucket:**
- Exactly one capacity within ~7% of the bucket (480/500/512GB all file as "512GB");
  multi-capacity pick lists ("128 256 512GB 1TB") and ranges ("80GB to 2TB", "up to
  2TB") are rejected.
- The right interface: HDDs must say HDD/hard drive; 2.5" SATA SSDs must say SSD and
  SATA/2.5"; M.2 SATA must say M.2 + SATA; NVMe buckets need NVMe/PCIe tokens. SAS,
  SCSI, U.2, Apple blade SSDs (MacBook/655-xxxx/SSPOLARIS), SSHDs and storage-array
  pulls are always rejected.
- PCIe generation (v3.0: an ATTRIBUTE, not a series dimension - all NVMe generations
  are one "NVMe SSD" list with a Gen3/Gen4/Gen5 filter): an explicit token ("Gen4",
  "PCIe 5.0", "4.0 x4") or a known model (980 PRO = Gen4, P3 Plus = Gen3, T700 =
  Gen5...); conflicting tokens reject; an unmarked unknown model defaults to Gen3
  (the cheap used pool is overwhelmingly Gen3 OEM pulls).

**Drives - always rejected:** box-only, trays/caddies, PCBs/controller boards,
enclosures/adapters/cables, external/portable/USB drives, "Windows 11 Pro installed"
drives, multi-packs ("3x 1TB SSD"), and prices outside the bucket's $/GB bounds.

**Both:** the cheapest listings are deep-verified against their own item page
(category check with a parts-specific junk list + authoritative shipping cost), and
unknown-shipping, untested, as-is, new-seller and below-median listings land in the
review queue - visible, never counted. RAM charts record the average $/TB of the
lowest 3 clean listings per speed series; drive charts record the average total price
of the lowest 3 per bucket. (Since v1.5.0 the UI shows $/TB everywhere; the sanity
bounds above remain expressed per GB internally, 1 TB = 1000 GB.)

## PSU, CPU and motherboard listings (v1.8 - v2.0)

Same three-verdict model, tuned per category against live scans:

- **PSUs** (10 wattage buckets): the name-brand allow-list (Corsair, EVGA, Seasonic,
  Thermaltake, Antec, Rosewill, Cooler Master, be quiet!, SilverStone, FSP...) rides
  in the SEARCH as an OR group and stays as the local gate; **modular type (full /
  semi / non) is a filterable listing attribute**; rejects units sold without cables
  ("UNIT ONLY", "NO CABLES", "No Cords Included", "(Missing Cables)" - each a
  hand-kicked listing), cable/extension products, SFX/TFX/Flex form factors, and
  multi-wattage drop-down listings (REJECTED since v3.1 - see the variation note).
- **CPUs** (126 PassMark-scored models): ES/engineering-sample, laptop chips, whole
  systems, coolers, "no CPU" motherboard listings, lots/matched pairs, and pick-list
  titles are rejected. Tray/OEM/pulled phrasing is deliberately NOT rejected - a tray
  pull is the same working silicon as a boxed chip (v2.1 removed those flags).
  v2.3 lot coverage: two-digit lot sizes ("10x Ryzen", "lot of 12", "x10 CPUs",
  "CPUs x10"), "job lot" and "wholesale" phrasings are rejected too - a 10-CPU lot
  used to slip through the single-digit patterns and anchor its whole-lot price onto
  a single AM4 chip, dragging that model's "best deal" down by ~10x. The recorded
  history of such polluted rows is scrubbed once (epoch 6) and the CPU list never
  picks a lot snapshot (or a lot-anchored price point) as the best deal again.
  v2.4 multi-variation coverage (the AM4 report): a title matching **two or more
  catalog models** (counted with the full strict/loose semantics, so
  "Ryzen 5 5500 5600 5600X ... 5950X" counts every listed chip) is an eBay
  multi-variation pick-list - one item with a dropdown of different CPUs whose
  search price is only the CHEAPEST variant. Those titles previously matched each
  high-value chip loosely and booked the cheapest variant's price for all of them
  (scores 200-400 points high). **v3.1: pick-lists are REJECTED outright**
  (owner spec: "I dont mind you just kicking out these big multi listings, they
  are never worth it") - the v2.4/v3.0 per-selection expansion (one extra
  item-group call per variation root) is gone; a missing price always beats a
  wrong one. Recorded polluted rows were scrubbed once (epoch 7).
- **Motherboards** (13 socket series - v4.0 splits LGA 1151 into its two
  generations): **working boards with I/O shield only** - dead/
  defective/untested boards, boards missing socket pins, accessories (shields, cables,
  brackets), OEM/proprietary boards (OptiPlex/ThinkCentre/XPC/ProLiant/PowerEdge...),
  laptop boards, and CPU/RAM combo listings ("+ Celeron G1820", "with Xeon
  E5-2687V2") are all rejected. Spec-sheet phrasing ("8*DDR3 64G max", "Core i7 V3V4
  supported") is not - a board's own specs legitimately name CPUs and RAM. **x79/x99
  searches include NEW-condition listings** (owner spec: the new Chinese-board
  market is where that supply is); every other socket stays used-only.
  **LGA 1151 generation split (v4.0, the build wizard's critical compatibility
  rule):** v1 (6th/7th gen Skylake/Kaby Lake - 100/200-series chipsets H110/B150/
  H170/Z170/B250/H270/Z270, Xeon C232/C236) and v2 (8th/9th gen Coffee Lake -
  300-series H310/B360/B365/H370/Z370/Z390, Xeon C242/C246) are separate series
  with their own price histories. Both ride the shared "LGA 1151 motherboard"
  query; the chipset token routes each listing locally (layer-4 routing: route
  look-alikes, reject what belongs to none) - a bare "LGA 1151" title that names
  no chipset names no generation and is rejected rather than guessed onto either
  series. The CPU catalog's sockets split identically ("LGA 1151 v1" /
  "LGA 1151 v2"), so the wizard's socket matching strictly enforces matching
  generations. (The same change fixed the C246 token, which was wrongly listed
  under LGA 3647 - C246 is a Coffee Lake Xeon E chipset - and added digit
  boundaries to the short 1155/1150 tokens h61/h67/h77/h81/b85, which were
  matching inside H610M/H670/H770/H810/B850.)

## The v2.1 filter framework (how to add a category, and how to keep one clean)

Every category follows the same five-layer pipeline, and the order matters:

1. **eBay-side narrowing (Gate 1).** Put everything eBay can filter INTO the query:
   used-condition ids, Buy-It-Now, price floor, and a query that names the exact
   product family (`32GB DDR4 ECC Registered`, `750W power supply`). Every junk
   listing eBay never returns is a junk listing you never spend a slot or an API call
   on. Collision-proof the query (bare numbers collide: "RX 6400" = PC2-6400 RAM).
2. **Identity parse.** For each result decide: is this the PRODUCT the series tracks,
   and WHICH variant of it? Capacity/speed/wattage/socket attributes come from the
   title; ambiguity (two speeds, pick lists, "you choose") routes to the variation
   expansion or rejection - the parent listing's price is the cheapest variant's, so
   it must never be recorded as-is.
3. **Junk rejection.** One regex list per category for the certain negatives:
   dead/damaged/untested, not-the-product (accessories, parts, boxes), wrong form
   factor (laptop into desktop, SAS into SATA, OEM into consumer). Regexes must be
   grounded in real leaked listings - every pattern in this file maps to a listing
   that actually reached a clean list and was fixed.
4. **Routing rules for look-alikes.** When two product families share search results
   (registered ECC vs consumer RAM, SAS vs SATA drives, laptop vs desktop DIMMs),
   never just reject - ROUTE each listing to the family it belongs to, and only
   reject when it belongs to none. v1.7's mistake (deleting registered ECC) and v1.4's
   mistake (mixing it into consumer buckets) were both routing failures; the stable
   end state is separation.
5. **Deep verification + flags.** The cheapest candidates get the single-item check
   (category path, item specifics, real shipping); the plausible-but-suspicious tier
   stays visible but out of the stats.

**Empirical validation loop (how a filter change gets made):** replay a real scanned
database through the changed filter - every previously-clean row must still be clean
unless the change intentionally rejects it, and every rejected row gets eyeballed.
The test corpus (1,338 hand-labeled live listings) and the replay harness pin both
directions. A filter that hides real products is worse than one that leaks junk -
rejection rules must cite a listing that actually leaked.

**The category checklist, in one line each:**
- Wrong generation/interface? reject (DDR3 into DDR4, SAS into SATA, laptop into desktop).
- A range/pick-list/drop-down? expand via variations or reject, never record as-is.
- Partial/one-of-a-set ("8GB of a 32GB kit", "no CPU")? reject or route by the real amount.
- Dead/untested/for-parts? reject (working products only, per spec) - except where the
  category's market IS untested (then flag instead).
- OEM/proprietary/pulls? route: server pulls have their own series (reg ECC, server
  boards); consumer series stay pure.
- Combos/bundles with other components? reject; per-component prices are meaningless.
- Prices outside $/unit sanity bounds? reject as junk; below median but inside bounds? flag.
