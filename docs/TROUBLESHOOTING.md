# Troubleshooting

## A page (PSU / CPU / board / RAM / drive list) shows nothing
First check the scan actually covered that category (Settings -> category toggles),
and remember the very first full sweep takes a while - the CPU section alone scans
126 chips with deep verification. If the data IS there (prices appear on the price
history pages) but a list page stays empty, that is a UI bug: update to v2.0.1 or
later - v2.0.0 shipped with a wiring bug where the PSU, CPU and motherboard pages
never became visible at all (everything else about them worked).

For a ground-truth check, run the built-in page walk against your own database:

```
GPUScout.exe --shots C:\temp\shots
```

It walks every page, writes a screenshot per page and, when it finishes, a
`report.txt` listing every list page's visible/total row counts. On a healthy
install with a full scan, every `shown=` must be `True` - if a page reads
`shown=False` or `rows=0 of 0`, report it with the log lines (below).

## My price history is full of junk from an older version
Nothing to do: on first launch, v1.1.0 automatically re-runs the current filter over
your stored price points and snapshots and deletes every row that would now be rejected
(heatsinks, laptop parts, receivers, printer boards, RAM that collided with model
numbers...). Clean history is untouched, and the market-median check re-learns from
clean data only. A full reset is still available under **Settings -> Data -> Reset
price history** if you ever want to start over.

## "eBay rejected the App ID / Cert ID (401)"
You pasted Sandbox keys, typo'd, or copied extra spaces. Re-copy the **Production**
App ID and Cert ID from https://developer.ebay.com/my/keys (the Cert ID needs a
*Show* click first).

## "Scan aborted: eBay API keys are not configured"
Settings -> eBay API credentials -> paste keys -> Save credentials.

## Scan log shows "The JSON value could not be converted to ... ConditionDto" for every model
This was a bug in **v1.0.0**: the search parser expected eBay's `condition` field to be an
object, but the Browse API returns it as a plain string (`"Used"`). Fixed in **v1.0.1** -
use Settings -> Check for Updates (or download the latest zip from the
[Releases](https://github.com/diiiamondmaster/gpuscout/releases) page). Your keys and
database are kept.

## Scan log shows "no valid used listings found" for everything
- Check that your zip code is set (Settings) - some markets return odd results without
  a buyer location.
- If you enabled *Only items located in the US*, try disabling it.
- Rare: eBay's `conditionIds` filter can act up for brand-new key sets; the client
  already retries with the classic Used condition automatically.

## "Update check failed" / GitHub rate limit
GitHub allows 60 anonymous API requests per hour per IP. Wait a few minutes and click
Check for Updates again. The updater only *checks* GitHub - scans never touch it.

## The app disappeared! (tray)
Closing the window keeps GPUScout running in the tray so scheduled scans keep working
(disable in Settings -> Windows integration). Look for the GPUScout icon in the system
tray; double-click it to reopen. To quit entirely: tray icon -> Exit.

## Automatic update failed / "only works for the packaged Windows build"
You are probably running from a build output folder without `GPUScout.exe`, or the app
folder is not writable (e.g. `Program Files`). Download the latest zip from the
[Releases](https://github.com/diiiamondmaster/gpuscout/releases) page and extract to a
writable folder. Your data in `%APPDATA%\GPUScout` is never affected.

Since **v1.6.0** the updater checks folder writability *before* downloading and writes
every step of the swap to `%APPDATA%\GPUScout\logs\update.log` - if an update ever
half-applies again, that file says exactly which step failed (wait / robocopy /
restart). It also force-kills a stuck GPUScout process after 90 s, retries the file
copy once in Windows backup mode, and refreshes the shell icon cache so the new
executable icon actually replaces the old one (a stale icon cache is why an update can
*work* while the icon still looks old).

## The app froze while I clicked around / after a scan
v1.5 and earlier did all database work on the UI thread, one query per row, for every
page at once - on a big database that was seconds of unresponsiveness after every scan
and while typing in search boxes. v1.6 loads all list/chart data on background threads
in batched queries, refreshes only the page you are looking at, and debounces search
boxes. If you still see a freeze or a crash, the full stack trace is in
`%APPDATA%\GPUScout\logs\gpuscout-YYYYMMDD.log` (every unhandled exception is logged
since v1.6) - please attach it to an issue.

## Where is my data?
`%APPDATA%\GPUScout` (Win+R, paste that). `gpuscout.db` is the database,
`settings.json` your configuration, `logs/` the scan logs, `backups/` automatic
pre-update backups. Settings -> Data can open it and make manual backups.

## API quota
One call per model per page, two pages max. 78 models every 3 hours is well within the
free 5,000/day. Check usage at https://developer.ebay.com/my/keys (Usage). If you hit
the cap, reduce scan frequency or disable models you don't care about in
Settings -> Tracked GPU models.

## Demo data won't go away
Demo mode (`--demo`) uses a separate database under `%APPDATA%\GPUScout\demo` and
launching the app normally never reads it. Delete that folder to remove demo data.

## Found a bug?
Open an issue at https://github.com/diiiamondmaster/gpuscout/issues with the log lines
from Settings -> (data folder) -> `logs`.
