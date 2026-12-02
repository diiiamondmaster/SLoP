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

## Gate 1 - eBay API filters

```
filter = conditionIds:{3000|4000|5000|6000},   # Used + used sub-grades
         buyingOptions:{FIXED_PRICE},          # Buy-It-Now only, no auctions
         price:[model_floor], priceCurrency:USD
sort   = price                                  # price + shipping, ascending
header X-EBAY-C-ENDUSERCTX: contextualLocation=country=US,zip=<your zip>
```

- `sort=price` ranks by **price + shipping to your zip code** (that's why the zip
  matters), so the cheapest delivered listings come back first.
- Search queries are collision-proofed: models whose bare number collides with other
  products search with their brand ("**GeForce** GT 1030", "**Radeon** RX 580",
  "**Radeon** RX 6400", "**NVIDIA** Titan Xp"). Without it, "RX 6400" returns almost
  only PC2-6400 memory sticks, "RX 570" returns Yamaha receivers, "Titan Xp" returns
  LEGO sets - all junk the title filter then rejects, but each junk result wastes one
  of the 200 slots per model scan and pushes real cards out of the price-sorted window.
- "For parts or not working" (condition 7000) is excluded on eBay's side. If eBay ever
  rejects the extended used-condition set, the client automatically falls back to the
  classic `{3000}` condition id.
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
- **Shipping cost not exposed by the API**: many listings (calculated shipping, some
  pickup/handling setups) return **no shipping cost at all** from eBay's search
  endpoint. Treating those as "free" silently understates their totals and drags the
  recorded market price down, so they are flagged for review instead of counted.
  The deep-verification pass fetches their real cost from the single-item endpoint
  whenever eBay exposes one there, which promotes them back to clean. See
  *Shipping transparency* below.

The market median needs at least 3 clean price points from the last 30 days; without
history only the static floor applies.

## Gate 7 - deep verification (single-item API check)

The cheapest 5 clean and 5 flagged candidates per model are verified against their own
single-item API response (`GET /item/{id}`) before anything is recorded:

- **Category path**: the item's own category placement. A card-like title listed under
  *Fans & Heatsinks*, *Motherboards*, *Laptop Components*... is junk no matter how
  convincing the title - rejected as `verified category: <leaf>`.
- **Item specifics**: "Compatible Product: Laptop" (never a desktop card) or
  "Type: Fan/Cooler/Heatsink/Water Block" (a part, not a card).
- **Shipping cost**: the same response carries the item's real shipping options, which
  the search endpoint omits for many listings (see *Shipping transparency*).

Verification results and shipping costs are **cached per item** in the database, so an
item is fetched once across scans (~5-10 extra API calls per model on first scan, near
zero afterwards). A failed lookup (ended item, network hiccup, rate limit) **never**
rejects a listing - an unverifiable item is kept exactly as the title filter judged it.

One deliberate non-signal: real cards and heatsink kits share the item specific
"Cooling Component Included: Fan with Heatsink", so it is never used - rejecting on it
would throw away perfectly good cards.

## Shipping transparency (v1.2)

Every price in the app is a **landed total**: item price + shipping to your zip code.
For that to mean anything, the shipping cost must actually be known:

1. The search endpoint returns a cost for ~90% of listings (free or flat-rate). Those
   totals are exact.
2. For the rest the app asks the single-item endpoint, which exposes a cost for a good
   share of them; the listing is patched and re-evaluated with the real total.
3. Listings whose shipping cost eBay's API does not expose **anywhere** are shown in
   the review queue as `$price + ?ship` with the reason "shipping cost not exposed by
   eBay API" - visible and clickable, but never mixed into the averages. Assuming
   they ship free would skew every model's recorded price downward; assuming a fixed
   fee would fabricate data. Click through and check the listing yourself - if the
   shipping turns out to be free or cheap, it may well be the best deal on the page.

Recorded averages therefore come from listings with a known shipping cost. On some
models that reads slightly higher than before v1.2 - that is the skew being removed,
not prices rising.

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


## RAM and drive listings (v1.4.0, RAM series reworked in v2.2)

The RAM Tracker and Drives Tracker run through their own filter built on the same
three-verdict model, with every rule validated against live eBay search results
(46 probe queries, ~2,700 raw listings).

**RAM series dimension (v2.2):** a RAM series is one **exact kit configuration** -
(family x per-stick GB x stick count x speed). "DDR4 2x8GB 3200" is a different row
with a different price history from "DDR4 1x8GB 3200" and from "DDR4 2x8GB 2666".
The SCAN unit is coarser on purpose: one search per (family x per-stick GB) - the
query "8GB DDR4 RAM" returns every kit built from 8GB sticks, and the title parser
attributes each listing to the exact (sticks x speed) series it sells. That keeps
the API cost flat (~26 RAM searches) while the catalog tracks ~420 kit configs.
The parsed per-stick size must match the search group (fuzzy noise of other sizes
drops), and a kit whose stick count is not tracked for the family drops as well.

**RAM speed-gap searches (v2.4):** the per-stick query sorts by price, so its first
pages are the cheapest kits - overwhelmingly the family's base speeds. Premium
speeds (DDR4 3600/4000, DDR5 6400+) sit pages deeper and their series never received
listings: blank options in the RAM list ("a lot of missing ram options"). The scan
therefore also runs a speed-TARGETED query ("3200 8GB DDR4 RAM") for every
(family x per-stick x speed) combination that still has no recorded price point:
up to 12 gap searches per full scan (never on priority partials), budget-gated like
every other target, and self-limiting - a gap stops searching once its series have
data, and gives up entirely after four fruitless searches (eBay has no such kits),
so the extra API spend decays to zero as the options fill in.

**RAM - a listing must state, unambiguously:**
- The DDR generation (`DDR4`, `DDR3L`, `PC4-...`). LPDDR (soldered) and DDR2 are rejected.
- One consistent speed: `DDR4-3200`, `3200MHz`, `6000MT/s`, `PC4-25600` (=3200),
  `PC5-6000` all snap to the nearest standard speed; two conflicting speeds in one
  title ("DDR5-6000" + "PC5-57600" = 7200) reject as ambiguous.
- A parseable kit capacity: "16GB (2x8GB)" = 16GB total / 2 sticks; a bare "2x8GB"
  = 16GB / 2 sticks; "4GB (4x1GB)" = 4GB / 4 sticks. Kit sizes outside 1/2/4 sticks
  ("Lot of 3") are rejected; 4-stick kits can be disabled in Settings.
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
- PCIe generation: an explicit token ("Gen4", "PCIe 5.0", "4.0 x4") or a known model
  (980 PRO = Gen4, P3 Plus = Gen3, T700 = Gen5...); conflicting tokens reject; an
  unmarked unknown model defaults to Gen3 (the cheap used pool is overwhelmingly
  Gen3 OEM pulls).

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

- **PSUs** (10 wattage buckets): name-brand allow-list only; rejects modular PSUs
  sold without cables, cable/extension products, SFX/TFX/Flex form factors, and
  multi-wattage drop-down listings (expanded via the variation endpoint instead).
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
  (scores 200-400 points high). Now they are routed to the per-selection expansion
  (every pick-list found per search, not just the first three): each selection gets
  its own price/link/label from the item-group endpoint, selections without a
  readable model label are dropped rather than guessed, and an unexpandable
  pick-list is held out of the stats (visible, flagged) - never recorded at the
  parent price. Recorded polluted rows are scrubbed once (epoch 7).
- **Motherboards** (11 socket series): **working boards with I/O shield only** - dead/
  defective/untested boards, boards missing socket pins, accessories (shields, cables,
  brackets), OEM/proprietary boards (OptiPlex/ThinkCentre/XPC/ProLiant/PowerEdge...),
  laptop boards, and CPU/RAM combo listings ("+ Celeron G1820", "with Xeon
  E5-2687V2") are all rejected. Spec-sheet phrasing ("8*DDR3 64G max", "Core i7 V3V4
  supported") is not - a board's own specs legitimately name CPUs and RAM.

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
