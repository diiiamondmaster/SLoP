# v3.2.0 - shipping settled, NVMe generations as separate entries, CPU catalog filled

The owner's 2026-12-04 direction, verbatim:

1. *"I know what messed up the nvmes now, I still wanted sperate entrys for all the
   speeds and capacities, I just wanted to be able to see them all at once and then
   be able to filter by them, not just have them all on the same bucket."*
2. *"Also listings like this one https://www.ebay.com/itm/206744296463 are being
   picked up even though they only have local shipping, do some research on filtering
   shipping via the api, and figure out how to filter out local shipping and keep
   listings that have both, and just shipping once and for all."*
3. *"Also go and find some of the cpu models that we are missing for these sockets,
   dont worry also add lga 1151 cpus as well, remember, dont include any cpus with a
   passmark score of less then 1k ... particularly in the x79 range, make sure to
   fact check all of your numbers."*

## The shipping settlement (live-verified against the owner's keys, 8 API calls)

The research ran the owner's reported listing (`v1|206744296463|0`, "Kingston 16GB
2RX4 PC4-2133P... local pickup only") and its search-mates through both endpoints:

- **`filter=deliveryCountry:US` does NOT exclude local-pickup-only listings.** The
  docs promise "only items that can be shipped to the specified country are
  returned"; the live API still returned the pickup-only listing (24 total before
  and after). `deliveryPostalCode` does not help either. There is **no server-side
  filter for local pickup exclusion** - the probes are checked in as
  `scripts/ebay_shipping_probe*.py`.
- **The real markers live in the responses themselves**: the SEARCH summary carries
  `pickupOptions` (`[{"pickupLocationType": "ARRANGED_LOCATION"}]`) exactly on
  listings offering seller-arranged local pickup - the shippable listings in the
  same probe carried none. The single-item response carries the authoritative
  `estimatedAvailabilities[].deliveryOptions`: `["SELLER_ARRANGED_LOCAL_PICKUP"]`
  only = local pickup ONLY (no shipping service at all; the owner's listing had
  exactly this shape and NO shippingOptions array); `SHIP_TO_HOME` present = it ships.

So the v3.2 policy, per the owner's spec ("filter out local shipping and keep
listings that have both"):

- **Local-pickup-only listings never enter the lists.** At search-consume time:
  `pickupOptions` present + no parsable shipping cost = the live-verified
  pickup-only shape -> rejected outright (zero extra API calls - the marker rides
  the search response we already paid for). The rare pickup+calculated-unpriced
  "both" listing rides the same reject (documented trade-off: the deep-verify
  budget stays capped).
- **Listings that ship AND offer pickup stay**, priced with their real shipping
  cost (the `both` shape: marker + cost).
- **Deep-verify gets the authoritative gate**: if the single-item endpoint shows
  every delivery option as `SELLER_ARRANGED_LOCAL_PICKUP`, the listing is rejected
  with "local pickup only - no shipping (verified)" and the verdict is cached
  forever.
- Truly-unknown shipping (calculated, no marker) still demotes to review - but
  the local-pickup share of that queue is gone at the source.

## NVMe: separate entries per generation AND per capacity

One series per (PCIe generation x capacity) - **"NVMe SSD Gen4 1TB" is its own
entry with its own price history** - all visible at once (Category: NVMe SSD +
Capacity: All) and filterable (the PCIe-gen combo now filters whole ROWS; the
chart gained per-generation pills + a gen filter row). The database migrates
itself (epoch 9): each snapshot splits by its parsed `pcie_gen`, each price point
follows its low-1 item's generation, and the old capacity rows' accounting moves
onto the new scan-group ids.

The scan is UNCHANGED in cost: one search per capacity ("1TB NVMe SSD"), with the
parsed generation attributing each result to its gen series - the RAM-group
pattern, so 12 tracked series still cost 4 searches.

## The CPU catalog grew to 173 models across 12 sockets (all fact-checked)

Every score was re-scraped from PassMark's own published charts on 2026-12-03/04
(`scripts/build_passmark_json.py` + `scripts/make_cpu_catalog.py`; validated against
the shipped v3.1 values - all drift is 1-4 points of PassMark's daily recalibration,
and spot-checked against third-party mirrors):

- **x79 doubled (12 -> 30):** the v1 staples that were missing (E5-2620/2630/2640/
  2667/2687W), the **entire missing Ivy Bridge-E v2 line** (E5-1620 v2, 1650 v2,
  2620 v2, 2650 v2, 2660 v2, 2667 v2, 2670 v2, 2680 v2, 2687W v2, 2690 v2,
  2695 v2, 2697 v2) and the missing i7-4960X flagship. (E5-2698/2699 v2 are
  OEM-only chips PassMark does not even list - not tracked.)
- **LGA 1151 added (21 models):** i3-8100, i5-6500/6600K/7400/7500/7600K/8400/
  8600K/9400F/9600K, i7-6700/6700K/7700/7700K/8700/8700K/9700/9700K, i9-9900K,
  Xeon E3-1230 v5/v6. 8th/9th gen ride LGA 1151 v2 - the market, the listings and
  the searches all say "1151", so one bucket.
- **LGA 1200 filled with 11th gen:** i5-11400, i5-11400F, i7-11700K, i9-11900K.
- **LGA 1155 + AM4:** i5-3570, i5-3570K, Ryzen 7 2700X, Ryzen 5 3600X.

Two long-standing matching bugs surfaced and got fixed while wiring the new
models: a bare "Intel Xeon E5-2680 ... LGA 2011" (the v1 - THE most common x79
listing) would have matched BOTH v1 and v2 models and died as a multi-model
pick-list; and X-suffix models (i7-3960X, i7-4960X) could never match their own
titles at all (the token pattern had a word-boundary that "3960X" never satisfies).

## The quota discovery: the CPU toggle did nothing

Profiling why a single-target test scan took 72 seconds found a REAL production
bug: `RunScanAsync` ignored `settings.ScanCpus` - with CPU scanning **disabled**,
every scan still swept all 173 CPU targets (a full search + 250 ms pause each).
Turning CPUs off in Settings now actually turns them off (same fix class as the
other toggles, which were all honored). Full scans with CPUs disabled drop by
~173 searches + ~43 seconds of pauses.

## Tests

1,697 passing (from 1,672): 13 new v3.2 cases (search-summary pickupOptions parse
against the captured live payload shapes, single-item deliveryOptions detection,
pipeline rejection of pickup-only + keeping of "both" listings, the verified
pickup-only reject with its cache, NVMe gen groups + per-gen attribution, the
epoch-9 migration, the CPU catalog additions and the v1/v2 + suffix pattern
fixes). The suite also stopped being a 20-minute affair: the same ScanCpus fix
plus GPU-pipeline test settings scoped to GPUs cut a full run to ~3 minutes.
