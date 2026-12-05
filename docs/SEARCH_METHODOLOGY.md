# Search methodology (v3.2 - the eBay-native filtering revamp)

> **This is the home of the search methodology.** Every filter decision, every
> per-category keyword table and the "how do I add a new filter" cookbook lives
> here. When the owner asks for a new thing to filter for, start in this file.

> **New in v3.2 (the 2026-12-04 owner direction):**
> - **Local-pickup-only listings are rejected at search-consume time** (owner spec:
>   *"filter out local shipping and keep listings that have both, and just shipping
>   once and for all"*). The live-verified markers: the SEARCH response's
>   `pickupOptions` (present exactly on listings offering seller-arranged pickup)
>   combined with no parsable shipping cost; the single-item response's
>   `estimatedAvailabilities[].deliveryOptions` (`SELLER_ARRANGED_LOCAL_PICKUP` only
>   = no shipping service at all) is the authoritative confirmation at deep-verify,
>   cached forever. Ships-and-pickup listings keep their real cost.
>   **`filter=deliveryCountry:US` does NOT exclude local-pickup-only listings** -
>   probed live (the docs promise more than the filter delivers); the probes are
>   checked in as `scripts/ebay_shipping_probe*.py`.
> - **NVMe generations are SEPARATE series** (generation x capacity) with the scan
>   unit still one search per capacity - the group pattern the RAM side already
>   used. See section 2's drive notes.
>
> **New in v3.1 (the 2026-12-03 incident + owner direction):**
> - **Multi-variation ("drop-down") listings are REJECTED outright, in every
>   category.** Owner spec: *"I dont mind you just kicking out these big multi
>   listings, they are never worth it anyways."* Their search-side price is only
>   the cheapest variant and can never be attributed honestly; the v2.4/v3.0
>   per-selection expansion (one extra group call per variation root) is gone.
> - **Unknown shipping no longer clogs the clean list.** A listing whose cost not
>   even the single-item endpoint exposes is demoted to the review queue with a
>   stated reason - visible, never counted. Clean now means fully known.
> - **Deep-verify budget is capped to the price leaders** (5 clean + 3-5 flagged
>   per target). The v3.0 "resolve every unknown-shipping listing" loop is what
>   put one scan at ~1,800 calls and burned the day's quota in two scans.
> - **Requests are paced** (~1.7/sec max) and a 429 storm aborts the scan - see
>   API_QUOTA.md for the live evidence behind both.

The core principle (owner spec, 2026-12): *"You are not going to write a better
filter than eBay writes on its own API, ever."* eBay's own search machinery -
keyword operators, category restriction, condition and price filters - runs on
eBay's servers over the whole marketplace. Every junk listing eBay never returns
is a result slot we never waste, a listing we never parse, and an API call we
never spend on garbage. Local filtering is the backstop for the nuances eBay's
operators cannot express (word-boundary regex, negation-awareness, exact kit
parsing) - no longer the first line of defense.

The practical payoff measured on the owner's own databases (~16,300 stored
snapshots): about **one third of everything the old searches returned was
flagged junk** (4,397 of 13,898 snapshots in the latest DB were flagged, most
outright rejected after deep verification) and **another 4,397 were good
listings hidden in the review queue purely because eBay's search endpoint did
not expose their shipping cost** (local-pickup-and-ship listings). Searching
into the right category with the right keyword operators removes most of the
first group before it costs a slot, and the shipping-resolution pass (below)
recovers the second group.

## 1. The eBay-side toolbox (all live-verified or doc-verified)

The Browse API `item_summary/search` call supports, in order of value:

| Tool | Syntax | What it does for us |
| --- | --- | --- |
| **Category restriction** | `&category_ids=27386` | Results only from that eBay category. This IS the "be under the right general category" rule - one filter kills Yamaha receivers, PC2-6400 RAM, LEGO sets and PC desktops in a GPU search. |
| **Category exclusion** | `filter=excludeCategoryIds:{a\|b}` | The inverse - rarely needed once `category_ids` is used, kept available. |
| **Keyword exclusion** | `q=RTX 3080 -broken -bricked` | STACKED single-token negations remove listings whose title contains those tokens. Free junk removal - single unambiguous tokens only (rules below). **Never a comma group `-(a,b,c)`** - see the incident box. |
| **Keyword OR group** | `q=(3000,3200,3600) 8GB DDR4 RAM` | `(a,b,c)` matches any - merges similar searches (speed buckets, brand lists, low-volume GPU models) into ONE call. |
| **Condition ids** | `filter=conditionIds:{3000\|4000\|5000\|6000}` | Used + used grades, `7000` (for parts) never returned. x79/x99 boards add NEW (`1000\|1500`) - the Chinese new-board market. |
| **Price floor** | `filter=price:[floor],priceCurrency:USD` | Kills the $9 "RTX 3080" junk band before slots are spent. |
| **Buy-It-Now** | `filter=buyingOptions:{FIXED_PRICE}` | No auctions. |
| **Sort by delivered price** | `sort=price` + buyer-zip header | Cheapest-to-you first (unchanged). |

### Category IDs (eBay US, verified 2026-12)

| Category | category_ids |
| --- | --- |
| Graphics/Video Cards (GPU) | `27386` |
| Computer Memory (RAM) | `170083` |
| Internal (Desktop) Solid State Drives (SATA SSD, M.2 SATA, NVMe) | `175669` |
| Internal Hard Disk Drives (HDD) | `56083` |
| Computer Power Supplies (PSU) | `42017` |
| Computer Motherboards | `1244` |
| CPUs/Processors | `164` |

### The keyword-operator safety rules (why most filtering stays OUT of the query)

1. **Exclusions are STACKED single tokens: `-broken -bricked -faulty`.** A
   multi-word phrase ("for parts", "no cables") cannot ride as one negation - if
   the parser treats the words separately, a bare `-for` would nuke every
   "for sale" listing on eBay. Phrase-level rules stay local.
2. **Never exclude a word that a good listing could legitimately contain.**
   `cables` is out ("W/ Cables & Power Cord" is a plus), `pc` is out ("pulled
   from my gaming PC" is a good pull-guard), `mining` is out (mining history is
   an accepted used-card condition), `mac` is out (Mac-flashed cards are real
   cards), `damaged` is out (the local layer forgives "damaged box/packaging").
3. **The local layer keeps the nuance:** word-boundary regex, negation-aware
   rejection ("**no** issues" passes, "fan issues" rejects), VRAM-variant
   matching, kit parsing, routing of look-alikes. eBay's operators have no
   negation handling - that is precisely why `-damaged` would be wrong there
   but works locally.
4. **"READ" rule (owner spec):** a standalone READ token in the title is the
   sellers' "read the description = it's busted" signal. It is excluded
   eBay-side on GPU/PSU/mobo/CPU searches (single token, no good listing in
   those categories says READ), and checked locally everywhere with hardware
   exceptions (`read/write`, `read speeds`, `read 3500MB/s` in RAM/drives).

### ⚠ Live-verified eBay operator limits (the 2026-12-03 all-400 incident)

The first v3.0 build sent `q = GeForce RTX 3050 8GB -(broken,bricked,...,keychain)`
for every category. **Every single search failed with HTTP 400 error 12023
("This keyword search results in a response that is too large to return")** -
every model, every rung of the fallback ladder, the whole scan. Probed live
with the owner's keys (scripts `ebay_probe*.py`), the verified operator map is:

| Operator shape | eBay's behavior |
| --- | --- |
| `-broken` single negation | ✅ works, measurably filters |
| `-broken -bricked -...` 30 stacked singles (267 chars) | ✅ works (2067 → 1503 results, plus filters → 610) |
| `-(a,b,c)` SMALL negation group | ⚠ accepted but **silently ignored** (result total unchanged) |
| `-(a,b,c,...)` LARGE group (30 tokens) | ❌ HTTP 400 error 12023 - the scan killer |
| `(a,b,c)` positive OR group, ≤ 12 tokens | ✅ works (RAM speed buckets, brand chunks) |
| `(22 terms)` positive OR group (PSU brands) | ❌ HTTP 400 error 12023 |

The rules that fall out (and are enforced in `EbayCategory.Query`/
`PsuBrandChunks`):

- **Negations: stacked singles only, never comma groups.** Groups either do
  nothing or hard-fail - they are never correct.
- **Positive OR groups: keep under ~12 terms.** The 22-brand PSU group was
  chunked into 12 + 10 (two searches per wattage, each result page still
  brand-pure).
- **Error messages are surfaced.** Since v3.0.1 the client keeps eBay's own
  error text (error id + message) and the scan log prints it, so the next
  bad operator says exactly WHY it failed instead of a generic 400.

## 2. Per-category search design

### GPUs - "a full working GPU that is exactly what it says it is"

```
q       = <model query>                       (unchanged per-model queries)
          -broken -bricked -faulty -defective -untested -dead -died -artifacts
          -reball -reflow -gutted -skeleton -spares -repairable -salvage -scrap
          -cracked -bent -read -bracket -backplate -waterblock -shroud -riser
          -laptop -notebook -mxm
          (stacked singles - 30 tokens verified live, 200 OK)
category = 27386
```

The category restriction is the real win: every receiver/LEGO/PC2-6400/board
collision never comes back. Exclusions carry the unambiguous damage/accessory
tokens. Everything nuanced (damaged-box, Mac-flashed, mining history, pull
guards, lot detection) stays local as before.

**Low-volume merge:** models whose MSRP is under $150 share one search with an
OR group of queries (`q=(GT 1030, GTX 1050, GTX 1050 Ti, ...) -broken -bricked
...` - stacked singles, group kept under ~12 terms) - they are all in the same
price band, so price-sorted pages serve them fairly, and ~20 searches per full
scan collapse into ~5. (Design intent; the per-model searches are live today.)

### RAM - total-capacity series and OR-grouped chunks (v5.0)

- **The series is the TOTAL capacity.** A series is (family x form factor x ECC
  type x total GB) - "DDR4 32GB", "DDR3 Reg ECC 64GB", "Laptop DDR5 16GB". Kit
  composition and the exact MT/s are listing attributes; the old per-stick x
  sticks x speed-bucket model (174 series) fragmented one capacity across up to
  eight entries and made a series' history disappear when a speed-gap search
  stopped. The new model tracks 43 capacities.
- **Searches are OR-grouped capacity chunks plus targeted hotspots.** Each
  family runs 2-3 capacity queries such as `(4GB,8GB) DDR4 RAM`,
  `(16GB,32GB) DDR4 RAM` and `(64GB,128GB) DDR4 RAM`, plus hotspot queries for
  the coverage holes: `(2x8GB) DDR4 RAM` (16GB kits), `(2x16GB) DDR4 RAM`
  (32GB kits), `(64GB) DDR4 RAM`, `(32GB) DDR4 SODIMM` (the missing laptop
  option) and `(48GB) DDR5 RAM`. 25 RAM groups total (down from 26 groups plus
  12 gap searches). The chunks are
  split so the cheapest 200 results of one query are not 96% 4GB sticks - the
  live probe showed a combined `(4GB,8GB,16GB)` query returning 193 4GB, 5 8GB
  and 2 16GB listings, which starved the 8/16GB series.
- **Every group carries the whole family and cross-routes.** A listing found by
  one chunk is attributed to the total capacity it actually sells, so a 32GB kit
  found by the 4/8GB chunk still lands in DDR4 32GB. A series keeps its price
  history even when its own search returns nothing one day.
- **Speed is optional** for attribution (it remains a displayed listing
  attribute); any stick count from 1 to 8 is a valid total.
- **Form factor is an eBay item aspect (v5.1).** Consumer desktop searches
  carry `aspect_filter=categoryId:170083,Form Factor:{DIMM}` and laptop
  searches `Form Factor:{SO-DIMM}`. The aspect is authoritative where a title
  is silent: a laptop pull with no laptop word is still a SO-DIMM. Reg ECC
  families stay unfiltered. CAMM/CAMM2 is rejected outright.
- **SODIMM routing is part-number-aware** (the kicked-list analysis showed
  laptop pulls with no SODIMM word in the title): Samsung `M471*` and `M425*`,
  Hynix `HMA..S6/S8` and `HMCG*`, Crucial `CT..4S..` and `CT..G..C..S*`, Corsair
  `CMSX*/CMSO*`, Kingston Fury `KF5..S*` route to the laptop families, and the
  deep-verify "Form Factor" aspect remains the authoritative backstop.
- Reg ECC families search `8GB DDR4 ECC Registered` as before.

### Storage - NVMe generations as separate entries (v3.2)

- **One series per (PCIe generation x capacity)** - "NVMe SSD Gen4 1TB" is its own
  entry with its own price history (owner spec: *"separate entries for all the
  speeds and capacities... see them all at once and then be able to filter by
  them"*). All rows show at once (Category: NVMe SSD + Capacity: All); the PCIe-gen
  combo filters whole rows on the list, and the chart gained per-gen pills + a gen
  filter row.
- **The SCAN unit is unchanged: one search per capacity** ("1TB NVMe SSD") - the
  parsed generation (explicit title token > known-model table > Gen3 default) routes
  each result to its gen series, exactly like RAM groups attribute to (sticks x
  speed) series. 12 tracked series still cost 4 searches.
- The listing-level generation parse is unchanged: title tokens + the
  known-model table (980 PRO = Gen4, T700 = Gen5...; unstated = Gen3, the cheap
  used pool), and the per-listing Gen badge shows in the details drawer.
- SATA HDD, 2.5" SATA SSD and M.2 SATA stay separate types (one series per
  capacity, scanned through the same group mechanism).
- **HDD age (best effort, owner: "don't focus too hard")**: a small
  model-family -> market-era table estimates the age of the common drive
  families (e.g. Caviar Green era) and shows it with the listing. Never a
  filter, only an information badge.
- Search exclusions per type: HDD `-sas -scsi -caddy ...`, SSD `-upgrade
  -enclosure -caddy ...` (stacked singles) - "Upgrade for <laptop>" is the
  mass-listed clone pattern from the kicked DB.

### PSUs - reliable brands, modular as a filter

- Brand allow-list moves INTO the query as CHUNKED OR groups - two searches
  per wattage: `(Corsair,EVGA,...,Gigabyte) 650W ATX power supply` then
  `(NZXT,...,Arctic) 650W ATX power supply` (12 + 10 brands - a single
  22-term OR group is rejected by eBay with error 12023, live-verified
  2026-12-03), kept as a local backstop. "Mostly reliable brands" only -
  house brands like Rosewill are in, junk-tier brands stay out.
- **Modular type (full/semi/non) parses from the title and is a filter** within
  the PSU list, like PCIe gen for NVMe.
- **"no cables / unit only / no cords / missing cables" rejects** - straight
  from the owner's kicked list (an 850W unit without its cables is not a
  usable PSU at a wattage-honest price). Multi-word, so the phrase rules are
  local.

### Motherboards - working, with I/O shield; new x79/x99; LGA 1151 split

- Unchanged identity rules (working, shield included, no OEM/proprietary,
  no combos). "IO-Shield" in the title is a positive signal (11 of 458 in the
  owner's corpus say it; Chinese new boards often include it).
- **x79 and x99 searches include NEW condition listings** (`1000|1500` added to
  the used set) - the HUANANZHI/Jingsha/JGINYUE new-board market is where the
  supply is, per the owner's corpus (78 x79/x99 titles, dominated by new
  Chinese boards).
- **v4.0 - LGA 1151 is TWO series** (the build wizard's generation split): v1
  (6th/7th gen, 100/200-series chipsets) and v2 (8th/9th gen, 300-series). Both
  share ONE query - `LGA 1151 motherboard`, the established per-socket pattern,
  chosen deliberately over chipset OR-group queries because it is immune to
  eBay keyword-tokenization quirks ("H110M" is a different token than "H110" -
  most budget boards carry the M suffix, and a chipset-OR query risks missing
  the whole budget end of the market). The generation is ROUTED locally by the
  `MoboParser` chipset tokens: an H110M/B250M/Z270/C236 title routes to v1, an
  H310M/B360M/Z390/C246 title routes to v2, and a bare "LGA 1151" with no
  chipset names no generation - rejected on both series (ambiguity routes to
  rejection, never a guess). Price-sorted per-series stats still work: each
  series parses the shared result stream and records its own lowest-3-clean.
  One extra search call per scan versus the 11-series days; both new series
  stay used-only.

### CPUs - category 164, pick-lists REJECTED (v3.1)

The search keeps `category_ids=164` and the shared single-token exclusions.
**v3.1: a title naming several catalog models is a pick-list - rejected**
(owner spec, replacing the v2.4 per-selection expansion): the listing's search
price is only the cheapest selectable CPU, and the owner's verdict is that the
big multi listings are never the deal they look like.

## 3. The shipping policy (v3.2 - the settlement)

History: the old pipeline flagged every listing whose shipping cost the search
endpoint does not expose - 4,397 good listings parked in the review queue, many
of them local-pickup-AND-ship listings. v3.0 let them through as
clean-with-`+?ship`... and they clogged every clean list. v3.1 demoted the
unknowns to review. v3.2 settles it - the owner: *"figure out how to filter out
local shipping and keep listings that have both, and just shipping once and for
all."*

**The live research (2026-12-04, 8 API calls, the owner's keys):**

- `filter=deliveryCountry:US` (and `deliveryPostalCode`) do **NOT** exclude
  local-pickup-only listings - the reported listing itself still returned. No
  server-side filter does this job.
- The search summary carries **`pickupOptions`** (`[{pickupLocationType:
  "ARRANGED_LOCATION"}]`) exactly on listings offering seller-arranged local
  pickup - the shippable listings in the same probe carried none. Pickup-only
  listings have **no `shippingOptions` at all** in the summary.
- The single-item response carries the authoritative
  **`estimatedAvailabilities[].deliveryOptions`**: `["SELLER_ARRANGED_LOCAL_PICKUP"]`
  only = local pickup ONLY (no shipping service exists - the reported listing's
  exact shape, with no shippingOptions array either); a `SHIP_TO_HOME` entry
  means a real shipping service exists. A $0 "Local Pickup" row inside
  `shippingOptions` never counts as the shipping cost.
- The probes are checked in: `scripts/ebay_shipping_probe.py` (the item dump),
  `scripts/ebay_shipping_probe2.py` (the deliveryCountry negative result),
  `scripts/ebay_shipping_probe3.py` (deliveryPostalCode + the shippable shapes).
  Keys come from the EBAY_APP_ID / EBAY_CERT_ID environment variables only.

**The policy:**

1. **Search-consume gate (zero API cost):** `pickupOptions` present AND no parsable
   shipping cost in the summary -> local-pickup-only -> the listing never enters
   any list (every pipeline: GPUs, CPUs, RAM, drives, PSUs, boards - tallied in
   the scan log as "local pickup only - no shipping"). `pickupOptions` WITH a
   cost = ships-and-pickup ("both") - kept, priced with the real cost.
   Trade-off, stated: the rare pickup+calculated-unpriced "both" listing rides
   the same reject - keeping the deep-verify budget capped was worth more.
2. **Deep-verify gate (authoritative, cached):** the single-item response's
   deliveryOptions - if every option is `SELLER_ARRANGED_LOCAL_PICKUP`, the
   listing is rejected with "local pickup only - no shipping (verified)" and
   the verdict is cached forever, so later scans never re-fetch it.
3. The deep-verify pass resolves shipping for the **price leaders only**
   (5 cheapest clean + top review candidates per target) - cached per item in
   the DB forever, with the owner's ZIP so calculated shipping resolves to
   where the owner actually lives.
4. A listing whose cost is exposed **nowhere** (genuinely calculated-unknown)
   is demoted to the review queue with the stated reason "shipping cost
   unknown (calculated shipping)" - visible with `+?ship`, never counted. The
   local-pickup share of that queue never gets there anymore - it was rejected
   at the gate.

## 4. How to add a filter (the cookbook)

1. **Decide the layer.** Can eBay express it as a single unambiguous token,
   category, condition or price range? -> query/operator layer (Gate 1). Is it
   a nuance (phrase, negation, regex, routing)? -> local layer. When in doubt,
   keep it local - a local filter costs a parse, an eBay-side one costs the
   listing if you are wrong.
2. **Ground it in data.** Every new rule must cite a real listing (kicked DB,
   flagged snapshot, or a probe search). The owner's databases are the corpus:
   `kicked.db` = confirmed junk, `listing_snapshots` = what the searches
   actually return.
3. **Replay** the changed filter over a real database before shipping (the
   empirical validation loop in FILTERING.md).
4. **Add the exclusion token to this file's tables** above so the next change
   starts from the current picture.

## 5. Efficiency accounting (the owner's 200x math)

Filtering at search time multiplies: one search call returning 100 usable
listings replaces ~5-10 paginated calls of raw junk (each 100-slot page was
~50-70% rejected). With categories + keyword operators the per-target page
count drops, the verification cache amortizes to near-zero, and the RAM gap
sweep collapses 134 targeted searches into ~26 OR-grouped ones. That is the
path from "1-2 scans a day" toward the 10-minute cadence the owner wants -
the quota scheduler (docs/API_QUOTA.md) already paces by budget, so cheaper
scans automatically become more frequent scans.

### v3.1 measured call anatomy (the 2026-12-03 scan, 1,791 calls)

| Cost | v3.0 (the 1,791-call scan) | v3.1 | Why |
| --- | --- | --- | --- |
| Search pages | ~270 (1-3 pages x target) | ~270, **max 1-2 pages**, break at 3-6 clean | page 1 is price-sorted; the leaders the stats need are always there |
| Shipping resolutions | up to 16 per target (8 clean + 8 flagged) | **0 extra** - only the 5+3 price leaders get verified | the v3.0 loop was the dominant burner |
| Variation group calls | 1 per variation root found | **0** - variation roots are rejected, not expanded | owner spec; also saves the group call |
| 429 retries | 3 per failed search | **2, and the scan aborts after 3 consecutive 429s** | eBay errorId 2001 means the day is over on eBay's side |
| **Typical cold target** | ~6.7 calls | **~1 search + up to 8 verifications** (decaying to ~1-2 as the cache fills) | |

The verification cache is the long game: every item fetched once is a call the
next hundred scans never spend again. A v3.1 warm scan trends toward
~1 call per target - the shape the 10-minute cadence needs.

### Available-but-unused filter tools (documented so the next change starts here)

Everything the Browse API exposes that we already use is in section 1. What we
deliberately do NOT use yet: `aspect_filter` (e.g. `Brand:` inside a category)
which could merge the two PSU brand chunks into one search per wattage -
**needs a live probe first** (same class of risk as the 12023 OR-group limit);
`freeShipping:true` (wrong economics - we track the cost, not only free);
`returnsAccepted`/`excludeSellers`/`soldItems` (quality gates we have not needed).
