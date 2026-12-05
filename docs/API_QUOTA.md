# eBay API quota management (v3.2)

GPUScout makes every eBay request against the Browse API, whose limits are published
by eBay's "API Call Limits" documentation and verified against live behavior:

| Limit | Value | Applies to |
|-------|-------|------------|
| Daily calls | **5,000 per day, per application** (default keyset) | all Browse API calls combined (search, item, item-group) |
| Short-window / burst | **enforced before the daily counter is reached** (live-verified - see the incident box) | every request the keyset makes |
| Reset | midnight **US Pacific** | the daily counter |

The limits are per *application* (your App ID), not per user or per machine - two
copies of the app running on the same keyset share one budget, and a day of
development testing eats the same quota production scans do. This is why the app
tracks usage in one place.

Raises to 25,000/50,000+ per day are available via eBay's free **Application Growth
Check** (developer.ebay.com -> support). If you get one, raise the limit on the
Scan page and the pacing adapts automatically.

### The 2026-12-03 incident (live-verified - why v3.1 paces and aborts)

Two scans (including the all-400 failed one) burned the whole day's quota. A single
fresh probe call from a new IP then received HTTP 429 with `errorId 2001` -
*"Too many requests. The request limit has been reached for the resource"* - while
the app's own counter read ~4,019/5,000. Two conclusions are now load-bearing
design facts:

1. **eBay's ledger can run ahead of the app's counter.** Every retried request and
   every fallback rung is real quota to eBay even when the response is an error,
   and 429-storm retries multiplied the damage (each 429'd search used to cost 3
   calls). The scan therefore **aborts after 3 consecutive 429'd targets** and logs
   how much the app *thought* was left, so the mismatch is visible instead of
   silent. The tracker itself counts exactly what the app sends - the per-kind
   readout (below) makes that auditable - but eBay's ledger is the authority.
2. **A burst of ~3+ calls/sec trips a short-window limit long before 5,000/day.**
   Every request is now spaced at least **600 ms** apart (~1.7/sec max) - slow
   enough to keep the burst limiter quiet, fast enough that a compressed scan
   finishes in minutes. (The v2.1.1 removal of the *app-side* hourly cap was about
   scans taking hours; v3.1 instead compressed the scan cost - below - so a small
   spacing no longer stretches anything.)

## The ScanCpus toggle leak (v3.2 - found and fixed)

Profiling a single-target scan that took 72 seconds found a real quota leak: the
scan driver read the enabled-CPU list **without checking `settings.ScanCpus`** -
with CPU scanning disabled in Settings, every full scan still swept all 173 CPU
targets anyway (a search + a 250 ms pause each: ~173 wasted calls + ~43 s of
pauses per scan). The v3.2 fix honors the toggle like every other category. If
you had CPUs off to save quota, your scans just got ~173 calls cheaper.

## How the app spends the budget

Three cooperating pieces:

1. **The quota tracker** (`Core/ApiQuota.cs`). Every eBay request - including retries
   and the settings-page Test Connection - is counted the moment it is made, **with
   its kind** (search page / item lookup / group call / token request). The Scan
   page line and the scan-end log both break the day down by kind, so "is the
   tracker accurate?" is answered by reading *what the calls went to* instead of
   trusting one opaque number (v3.1, the owner's request). The count is persisted
   in the database in small bursts (~25 rows/day), so restarting the app (or the
   machine) never loses track; the day rolls over at US-Pacific midnight, matching
   eBay.
2. **The quota-paced scheduler** (`Core/Scheduler.cs`). Instead of firing at fixed
   clock times, it divides the remaining budget evenly over the remaining quota day:

   ```
   budget     = dailyLimit x targetFraction - usedToday
   scansLeft  = budget / estimatedScanCost        (median of your last 5 scans)
   nextScan   = now + (resetUtc - now) / scansLeft
   ```

   The math is re-evaluated every 20 seconds, so it self-corrects: a manual scan you
   run yourself reduces `scansLeft` and stretches the remaining schedule; scans that
   come in cheaper than estimated squeeze an extra one in. The **default target is
   80%** of the daily limit (recommended band 75-85%): with the default 5,000-call
   keyset and a typical ~550-call full scan, that leaves roughly two full manual scans
   of headroom at the end of the day.
3. **The day-budget stop.** The only hard gate: while budget remains, a scan runs at
   full speed. When the day budget is fully spent, a scan in flight stops early with a
   log note, and the scheduler waits for the US-Pacific reset. A 429 streak is treated
   the same way (v3.1) - see the incident box.

## The controls (Scan page)

- **eBay API usage today** - live counter, percent of the limit, calls in the last
  hour, the countdown to reset, and the per-kind breakdown (v3.1):
  "4,019 / 5,000 calls (80.4%) - ~380 in the last hour - 269 searches,
  1,480 item lookups, 0 group, 2 token".
- **"Scheduled scans on/paused"** - the off-switch. Paused means *nothing* fires
  automatically; the quota stays untouched for manual scans and testing. Manual scans
  always work and always count.
- **Quota-paced / Fixed times** - quota pacing is the default; the legacy fixed
  clock-time schedule is still available.
- **Daily target (50-95%)** - how much of the daily limit automatic scans may spend
  (default 80%).
- **Daily limit** - your keyset's real limit; 5,000 unless eBay approved a growth
  check.

## Where the calls actually go

A steady-state full scan (all categories enabled) is roughly:

| Call type | Count (v3.1) |
|-----------|--------------|
| Search pages (1 per model/series/group; a 2nd page only when page 1 was thin) | ~270-300 |
| Single-item deep verifications (price leaders only: 5 clean + 3-5 flagged per target; new items only, cached per item forever) | ~40-90 |
| Item-group expansions | **0** - multi-variation listings are rejected, not expanded (v3.1) |
| Token requests | 1 per scan (cached ~2h) |

Verification caching in the database is what keeps the steady state near the search
count: an item is single-item-fetched once in its lifetime, not once per scan. The
first-ever scan on a fresh database is the expensive one (every cheapest listing is
new). The 2026-12-03 1,791-call scan was dominated by the v3.0 loop that resolved
shipping for up to 16 unknown-shipping listings per target - v3.1 verifies only the
price leaders, and every scan logs its own anatomy (below).

## The scan-end readout (v3.1)

Every finished scan logs three verifiable lines:

```
Scan finished: 245 ok, 4 empty, 20 errors, 1791 API calls (269 searches, 1480 item lookups, 0 group, 42 retries, 1 token).
Local checker this scan: 84 multi-variation pick-list | 61 unknown shipping -> review | 12 deep-verified junk.
API usage today: 4019/5000 calls (80.4% of the daily limit; 269 searches, 1480 item lookups, 0 group, 2 token).
```

The "Local checker" line is the verbose readout of what the local gates rejected or
demoted that scan - the owner's request after the leaked-listing report: a filter
that silently eats listings is visible in the log, not invisible.

## Priority partial scans (v2.2, gated in v2.3)

A full scan costs a good slice of the daily budget, so after one scheduled full scan
the leftover cannot fit another full one. Since v2.2 the app does not idle until
reset: every scan records, **per target** (GPU model, RAM search group, drive/PSU/
board series, CPU), how many API calls it spent and how many **results changed** -
new listings plus price moves over 2%, measured against the previous scan's
snapshots (`target_stats` table). That gives every target a **yield** (changes per
call). When the leftover budget can't fit a full scan, the scheduler asks the
`ScanPlanner` to pack the highest-yield targets into it and fires **partial scans,
one at a time** (20-minute floor between fires), until even a single worthwhile
slice no longer fits. Never-scanned targets carry a modest explore bonus; quiet
targets resurface through a staleness multiplier. The %-of-day usage target is
untouched - partials only spend the leftover that previously went to waste.

**The learning gate (v2.3, owner's spec):** the smart scanner is deliberately *not*
allowed to act on thin data. Priority partials only engage after **10 or more
complete whole scans** have been recorded (`scan_runs.is_partial = 0`, finished
without an early-stop note). Before that the leftover budget simply waits for the
quota reset, and the Scan page says so ("Priority partials activate after 10 whole
scans (N so far)"). Partials themselves never count toward the 10 - only full,
clean sweeps do. A run that stopped early on quota or was cancelled is not a whole
scan either.

## Manual scans always cover every category (v2.3)

A manual "Run scan" (Scan page or the header button) sweeps **every enabled
category regardless of the soft budget stop** - it only stops if the eBay hard
daily limit itself is exhausted (every further call would error anyway). This is
the fix for manual scans that came back with blank categories: they used to obey
the same 97% soft stop as scheduled scans, so a manual run late in the quota day
aborted partway and the categories after the stop were never scanned. Calls still
count against the quota exactly the same; only the early-stop rule differs.

## RAM capacity-chunk searches (v5.0)

RAM is swept by 25 OR-grouped capacity-chunk and hotspot searches (down from 26 groups plus
12 speed-gap searches): each family runs 2-3 queries such as
`(4GB,8GB) DDR4 RAM`, `(16GB,32GB) DDR4 RAM` and `(64GB,128GB) DDR4 RAM`, each at
the API's maximum page size (200 results - the same single call as a smaller
page). Every group carries the whole family and cross-routes its results into the
matching total-capacity series, so the chunk that finds a listing does not have
to be the chunk that owns its series. There are no gap searches and no
per-exact-speed searches any more.

**v3.0 also made every result slot count more**: searches are category-restricted
and keyword-excluded on eBay's side, so a page of results is nearly all usable
listings instead of ~50-70% junk - fewer pages per target, fewer junk listings to
verify, and the whole sweep costs less for the same coverage. **v3.1 finished that
job** (pagination caps, verification budget, no group expansions, 429 discipline -
see SEARCH_METHODOLOGY.md section 5 for the before/after table).

## Estimating scan cost

The scheduler predicts the next scan's cost as the **median of the last five
recorded scans** (`scan_runs.api_calls`); with no history yet it estimates from the
enabled model/series count (targets x ~1.25). Every finished scan writes its real
call count, so the prediction converges after the first day. A v3.1 full scan is
far below half the default daily budget, so scheduled cadence tightens on its own
as the verification cache fills.

## Practical notes

- Keep the app running in the tray; quota pacing only works while it runs.
- Development and testing share the budget with the same keyset: when testing,
  pause scheduled scans so the quota is yours.
- If a scan is mid-flight at midnight Pacific, the new quota day simply starts; the
  in-flight scan keeps its old pacing decisions but all counting switches to the new
  day.
- A 429 streak means the day is over **on eBay's ledger** even if the app's counter
  disagrees - v3.1 stops the scan and waits for reset instead of burning retries.
- The 600 ms request spacing is a constant in `EbayClient.MinRequestSpacing`; the
  test suite zeroes it in `TestAssemblySetup` (mock servers answer instantly).
