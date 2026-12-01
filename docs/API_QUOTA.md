# eBay API quota management (v2.1)

GPUScout makes every eBay request against the Browse API, whose limits are published
by eBay's "API Call Limits" documentation and verified against live behavior:

| Limit | Value | Applies to |
|-------|-------|-----------|
| Daily calls | **5,000 per day, per application** (default keyset) | all Browse API calls combined (search, item, item-group) |
| Burst cap | **10% of the daily limit within any hour** (500 calls / rolling hour by default) | the same combined count |
| Reset | midnight **US Pacific** | the daily counter |

The limits are per *application* (your App ID), not per user or per machine - two
copies of the app running on the same keyset share one budget, and a day of
development testing eats the same quota production scans do. This is why the app
tracks usage in one place.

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
3. **In-scan pacing.** A scan that would blow the hourly burst cap (the cold-cache
   first scan is the usual suspect) pauses between models until the rolling-hour
   window drains, instead of collecting HTTP 429 retries (which burn quota twice).
   If the day budget is fully spent, a scan in flight stops early with a log note.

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
new), which is exactly what the in-scan pacing absorbs.

## Estimating scan cost

The scheduler predicts the next scan's cost as the **median of the last five
recorded scans** (`scan_runs.api_calls`); with no history yet it estimates from the
enabled model/series count (targets x ~1.25). Every finished scan writes its real
call count, so the prediction converges after the first day.

## Practical notes

- Keep the app running in the tray; quota pacing only works while it runs.
- Development and testing share the budget with the same keyset: when testing,
  pause scheduled scans so the quota is yours.
- If a scan is mid-flight at midnight Pacific, the new quota day simply starts; the
  in-flight scan keeps its old pacing decisions but all counting switches to the new
  day.
