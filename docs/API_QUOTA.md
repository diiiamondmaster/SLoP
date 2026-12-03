# eBay API quota management (v2.1.1)

GPUScout makes every eBay request against the Browse API, whose limits are published
by eBay's "API Call Limits" documentation and verified against live behavior:

| Limit | Value | Applies to |
|-------|-------|-----------|
| Daily calls | **5,000 per day, per application** (default keyset) | all Browse API calls combined (search, item, item-group) |
| Reset | midnight **US Pacific** | the daily counter |

The limits are per *application* (your App ID), not per user or per machine - two
copies of the app running on the same keyset share one budget, and a day of
development testing eats the same quota production scans do. This is why the app
tracks usage in one place.

**v2.1.1 change: the hourly burst cap is no longer enforced.** A full scan costs
just over half the daily budget, and honoring a "10% per hour" rule stretched one
scan across ~5 hours while its actual API time is ~10 minutes. The app now gates on
the **daily budget only**: scans run at full speed, and the rolling-hour counter on
the Scan page is informational. If eBay ever throttles the keyset anyway, the client's
retry-with-backoff on HTTP 429 absorbs it.

Raises to 25,000/50,000+ per day are available via eBay's free **Application Growth
Check** (developer.ebay.com -> support). If you get one, raise the limit on the
Scan page and the pacing adapts automatically.

## How the app spends the budget

Three cooperating pieces:

1. **The quota tracker** (`Core/ApiQuota.cs`). Every eBay request - including retries
   and the settings-page Test Connection - is counted the moment it is made. The
   count is persisted in the database in small bursts (~25 rows/day), so restarting
   the app (or the machine) never loses track; the day rolls over at US-Pacific
   midnight, matching eBay.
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
   log note, and the scheduler waits for the US-Pacific reset.

   (v2.1 and earlier also paced scans under a "10% per rolling hour" burst cap with
   multi-minute waits between targets; v2.1.1 removed it - see the note above.)

## The controls (Scan page)

- **eBay API usage today** - live counter, percent of the limit, calls in the last
  hour, and the countdown to reset.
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

| Call type | Count |
|-----------|-------|
| Search pages (1 per model/series, 2nd page only when page 1 was thin) | ~270-400 |
| Single-item deep verifications (new items only; cached per item) | ~50-150 |
| Item-group expansions (new variation listings; cached) | a handful |

Verification caching in the database is what keeps the steady state near the search
count: an item is single-item-fetched once in its lifetime, not once per scan. The
first-ever scan on a fresh database is the expensive one (every cheapest listing is
new).

## Priority partial scans (v2.2, gated in v2.3)

A full scan costs just over half the daily budget, so after one scheduled full scan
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

## RAM fast-bucket gap searches (v3.0)

Full scans also run ONE OR-grouped "gap" search per RAM family whose fast bucket
still has no data (up to 12 per scan, budget-gated, never on priority partials -
see docs/SEARCH_METHODOLOGY.md). v2.4 needed ~134 per-exact-speed gap searches;
the OR-grouped buckets collapsed that to ~26 total, one per family. Their cost is
transient: each gap stops searching once its bucket has data and gives up after
four fruitless tries, so the first scans after upgrading pay the most and the
extra spend decays to zero as the options fill in.

**v3.0 also made every result slot count more**: searches are category-restricted
and keyword-excluded on eBay's side, so a page of results is nearly all usable
listings instead of ~50-70% junk - fewer pages per target, fewer junk listings to
verify, and the whole sweep costs less for the same coverage.

## Estimating scan cost

The scheduler predicts the next scan's cost as the **median of the last five
recorded scans** (`scan_runs.api_calls`); with no history yet it estimates from the
enabled model/series count (targets x ~1.25). Every finished scan writes its real
call count, so the prediction converges after the first day. A single full scan is
just over 50% of the default daily budget, so expect roughly one full scheduled scan
per day, then priority partials on the leftover.

## Practical notes

- Keep the app running in the tray; quota pacing only works while it runs.
- Development and testing share the budget with the same keyset: when testing,
  pause scheduled scans so the quota is yours.
- If a scan is mid-flight at midnight Pacific, the new quota day simply starts; the
  in-flight scan keeps its old pacing decisions but all counting switches to the new
  day.
