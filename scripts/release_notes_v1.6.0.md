# GPUScout v1.6.0

The "give each thing its own list AND its own graph" release.

## Every category now has a list page + a separate chart page

GPUs already worked that way (Deal list + Price history). v1.6 gives RAM and drives
the same split, instead of cramming the list, the chart and the filters into one page:

- **RAM list** and **RAM price history**
- **Drive list** and **Drive price history**

The lists are clean, searchable mega lists that use the whole window height (the
listings drawer behind each best price is still there and can be collapsed). The chart
pages are just a chart: series picker on the left, one big plot on the right - finally
comfortable to read full-screen.

## $/TB is drives-only now

- RAM is priced in **plain dollars** everywhere (list, chart, details).
- Drives keep **$/TB** - it only makes sense when capacity is fixed per bucket.
- The speed-weighted "Adj $/TB" metric and its RAM filters are gone.

## The lists show the lowest price, full stop

The best-of-3 "Trend avg" column was removed from every list - the list shows the
**lowest clean listing** (item + shipping), nothing else. The best-of-3 average is a
chart metric now (and still feeds the 7-day change column and Score/$). The RAM chart
plots the average price of the 3 best clean kits in dollars (new `avg_low3_total`
column; pre-v1.6 points fall back to the lowest listing's total).

## No more freezes / force-crashes while browsing

v1.5 did every database read on the UI thread - one query per row, for all pages at
once, re-run on every keystroke of a search box. On a large database that meant
seconds of "Not responding" after every scan and while typing. v1.6:

- loads all list/chart data on **background threads**, in **batched queries** (the
  parts lists went from 56 database round trips per refresh to 1);
- refreshes **only the page you are looking at** after a scan - other pages reload
  when you open them;
- **debounces** search boxes (240 ms);
- logs **every unhandled exception with its full stack trace** to the daily log file,
  so crash reports are finally diagnosable.

## Updater hardening (for the machine where updates half-applied)

- The app folder is checked for **writability before the 45 MB download** starts, with
  a clear explanation instead of a silent half-copied swap (Program Files without
  admin, policy-locked or sync-locked folders are caught up front).
- The downloaded package's exe version is verified before installing.
- The apply script now **logs every step** to `%APPDATA%\GPUScout\logs\update.log`,
  uses a delay primitive that works on every machine (`timeout` can fail when cmd is
  started hidden), **force-kills a stuck GPUScout after 90 s**, retries the file copy
  once in Windows backup mode when robocopy reports a real failure, and
  **refreshes the shell icon cache** so the new exe icon actually replaces the old
  one (a stale cache is why an update can work while the icon still looks old).

## Also

- Chart Y axis no longer dips below $0 on cheap series.
- RAM/drive chart selections are remembered separately per page.
- New screenshots for all ten pages; tests grew to 1,468.

**Update path:** in-app Check for Updates, or grab the zip from the Releases page.
All data in `%APPDATA%\GPUScout` is untouched.
