# v3.1.0 - quota discipline, multi-listings out, clean means known

The owner's 2026-12-03 reports, all fixed at the root:

1. *"Two scans, including the failed one, burned through basically the whole API
   limit... although I am not sure that any of that is really accurate."*
2. *"Also this nonsense got through everything"* (a multi-variation listing -
   its URL carried `?var=`).
3. *"Listings that had unknown shipping prices... you just let them through, and
   now they are clogging up a bunch of stuff."*
4. *"New nvme gen live filtering doesnt seem right."*

## The live evidence behind the fixes

- A **single fresh API call from a new IP** returned HTTP 429 with `errorId 2001`
  ("The request limit has been reached for the resource") while the app's own
  counter read ~4,019/5,000: **eBay's ledger can run ahead of the app's counter**
  (retried and fallback-rung requests are real quota even when the response is an
  error), and bursts of ~3+ calls/sec trip a short-window limit long before the
  daily 5,000.
- The uploaded scan database (13,898 snapshots) confirmed the v3.0 cost shape:
  one scan at 1,791 calls, dominated by the loop that resolved shipping for up
  to 16 unknown-shipping listings per target.

## The fixes

- **Multi-variation ("drop-down") listings are REJECTED in every category**
  (owner spec: "kick out the big multi listings, they are never worth it").
  GPU listings are caught via `primaryItemGroup` in the single-item response
  (the search response never exposes it); CPU multi-model pick-lists at the
  title gate; RAM/drive/PSU multi-option titles carry a RejectReason from the
  filter. The v2.4/v3.0 per-selection expansion is gone - it cost one extra
  group call per variation root and still leaked (the reported listing).
- **Unknown shipping demoted, not clogged.** Clean now means fully known: a
  listing whose cost not even the single-item endpoint exposes goes to the
  review queue with "shipping cost unknown (local pickup / calculated)" -
  visible with `+?ship`, never in the clean list, never in the stats.
- **The single-item call uses the owner's ZIP** (was hard-coded 10001): calculated
  shipping now resolves to the right destination, so more unknowns become known
  without any extra call.
- **Scan cost compressed:** deep-verify budget is the 5 clean + 3-5 flagged price
  leaders per target (the v3.0 "resolve every unknown-shipping listing" loop is
  gone), pagination stops as soon as the stats are fed (max 2 pages, and RAM went
  3 -> 2), and no group expansions at all. The 1,791-call scan shape becomes
  ~300-500 cold and trends toward ~1 call per target as the verification cache
  fills.
- **429 discipline:** requests are spaced at least 600 ms apart (~1.7/sec),
  429'd searches retry twice (was 3) with longer waits, and **three consecutive
  429'd targets abort the scan** with a note instead of burning quota on doomed
  retries.
- **The tracker is verifiable now.** Every call is counted WITH its kind
  (search / item lookup / group / token, persisted in `api_call_log.kind`), the
  Scan page usage line and the scan-end log show the day's breakdown, and every
  scan logs its own anatomy: "N API calls (X searches, Y item lookups, Z group,
  R retries, T token)" plus a "Local checker this scan: ..." readout of what the
  local gates rejected or demoted.
- **NVMe generation / PSU modular list filters fixed:** the best-listing picker
  applied the gen/modular filters only to LIVE snapshots and fell back to the
  cheapest snapshot of ANY generation - now the filters apply to the whole pool
  (live preferred), and a filter that matches nothing leaves the row unpriced
  instead of showing a wrong-gen listing.
- **Old GPU verdict rows learn the variation flag once.** `item_verifications`
  gained a `variation_group` column; pre-v3.1 rows are refetched a single time
  when the item next surfaces as a price leader, then never again ('' = verified
  not a variation).

Data migration: one additive column on `api_call_log` (kind, defaults 'search')
and one on `item_verifications` (variation_group). No history is rewritten.

Tests: 1,672 (from 1,658) covering the pick-list rejection in all four
pipelines, the unknown-shipping demotion, the pre-v3.1 cache refetch, the 429
abort, the per-kind tracker, and the pagination caps.
