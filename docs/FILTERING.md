# How GPUScout filters eBay listings

The goal: for each GPU model, find the **lowest-priced, actually-working, actually-the-card**
used Buy-It-Now listings - and never let junk distort the price data. A listing passes
through five gates:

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

Ambiguity policies: bare "GTX 1060" -> 6GB, bare "RX 580" -> 8GB, bare "RTX 3060" ->
12GB, bare "RTX 3080" -> 10GB, bare "RX 570" -> 4GB (the most common configurations).
A few rare OEM-only numbers (bare "RX 6700") are deliberately not counted anywhere.

## Gate 3 - the junk title filter

One case-insensitive regex per line (editable in **Settings -> Listing title filters**).
A match rejects the listing. The built-in list covers:

- **Dead/damaged**: broken, bricked, untested, as-is, for parts, parts only, for
  spares, for repair, needs repair, repairable, faulty, defective, defects, damaged
  (except "damaged box/packaging"), cracked, bent, artifacts/artefacts (unless "no
  artifacts"), no display output/signal, dead, died, overheating, runs hot, thermal
  throttling, shuts down, BSOD, driver crash/timeout, crashes, fan not
  working/dead/broken/missing/fail, no fans, missing fan/heatsink, modded/flashed
  BIOS, reball, reflow, baked.
- **Not the actual product**: bracket only, backplate only, box only, empty box, no
  card, card not included, GPU not included, shroud only, cooler only, heatsink only,
  fans only, fan assembly, fan shroud, replacement fan(s), fan kit, IO shield/plate,
  case badge, driver CD, manual only, sticker, keychain, lanyard, water block,
  riser, 3D printed, dummy, replica, fake, paperweight, display model/unit.
- **Wrong hardware**: laptop, notebook, MXM, mobile, gaming laptop, P102/P104/P106
  (mining cards without display outputs).
- **Problem words with negation handling**: "issues"/"problems" are rejected *unless*
  preceded by "no", "zero" or "without" - so "no issues, runs great" passes while
  "fan issues" does not.

Deliberately **allowed**: mining history ("used for mining"), coil whine, scratched
cosmetics, "open box" phrasing, "pulled from working system", "no box" (card-only
sales). These are normal used-card conditions, not defects.

## Gate 4 - multi-card lots

"2x RTX 3080", "3080 x2", "lot of 3", "pair of", "2 cards" are detected as lots and
**excluded by default** (a cheap bundle can hide one dead card). Enable
*Include multi-card lots* in Settings to count them at per-card price
($700 lot / 2 = $350/card). Lot detection is deliberately conservative:
"Ventus **3X**", "Gaming **2X**", "**2x** 8pin", "**3x** fans", "PCIe **x16**" are all
recognized as card features, not lots.

## Gate 5 - client-side scam floor

`max(absolute floor, MSRP %)` applied to **price + shipping**: default $20 minimum and
10% of MSRP. A $55 "RTX 3080" is either a scam, a broken card, or a typo - it never
pollutes your price history. Both values are configurable, and legit bargain outliers
still pass (a real $150 3080 would be 30% of MSRP).

## What gets recorded

For each model the **lowest 3 distinct-item listings** (by price + shipping) are
averaged into a price point with a timestamp; the top 5 listings are snapshotted for
the details pane. Fewer than 3 valid listings -> the average is over what exists;
zero -> no data point that run (the previous price stays visible, marked with age).
