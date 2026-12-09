# v7.7.0 - lowest-price searches, all-source prices, no verification stalls

Released 2026-12-09.

## Searches are requested lowest-price first

- Newegg search URLs now carry `Order=1` (Newegg's "Lowest Price" sort), so the
  cheapest listings are on the first page the scraper reads. Local sorting still
  decides the final order, so a store that ignores the sort cannot hide a cheap
  listing.
- AliExpress search URLs now carry `SortType=price_asc` instead of
  `SortType=orders_desc` (best-selling order). AliExpress treats this as a hint,
  so every listing is still sorted locally by **item price + shipping**.
- Broad searches read **two pages** instead of one: cases, monitors, CPU coolers,
  motherboards, PSUs, chargers, accessories, drives and memory on Newegg; the
  same broad families on AliExpress. Narrow searches that have no second page
  stop on the empty page, so the extra coverage costs almost nothing.
- The plan version is bumped, so a saved checkpoint from the old plan starts the
  new plan from its first search instead of resuming a different list.

## Lowest price + shipping is the only order

- Every store listing is ranked by **total price + shipping**, with packs ranked
  per piece and unknown shipping placed **after** every listing with a known
  total.
- A listing whose shipping cannot be read is now flagged "shipping cost unknown"
  and goes to the review queue. It can no longer become a series' best price, a
  price point, or a wizard pick, while still being visible with "?ship" in the
  drawer.
- The drawer, the series' best-price column and the price point all use the same
  total, so the list no longer disagrees with the drawer.

## AliExpress never scans storage or GPUs

The AliExpress plan is explicitly limited to cases, monitors, motherboards, CPU
coolers, PSUs, chargers and accessories. Drives, RAM and GPUs are Newegg-only
(the owner's rule), and a test asserts the AliExpress plan never contains them.

## Store prices are integrated everywhere

- The parts list, the deals page, the CPU list, the price-history charts and the
  build wizard now read **all sources**, not only eBay. A Newegg or AliExpress
  price point is visible in the list, in the history and as a wizard pick.
- The wizard's live market reads store snapshots and store price points; a store
  listing can be the cheapest live part in a build.
- `LatestPoints(null)` and `PointsAtOrBefore(..., null)` are the all-source
  queries used by the UI; the default eBay-only query remains for the scan
  statistics.

## No more stalling on Newegg's verification page

- Cloudflare's turnstile checkbox is clicked automatically every two seconds for
  the 20-second grace period. If the check still stands, the search is **held
  over** and the pass carries on - it no longer waits five minutes for a person
  on a Newegg challenge.
- A challenge on a **later page** is not treated as a store block: the first
  page already delivered the search's cheapest results, the rest is left for the
  next pass, and the store is not rested.
- AliExpress's slider still waits for a person, but only once per search and for
  a bounded time.

## Tests

2,023 tests pass, including new tests for the lowest-price search URLs, the
rank order (known shipping before unknown, then total), the unknown-shipping
flag, and store price points/listings being visible to the wizard.
