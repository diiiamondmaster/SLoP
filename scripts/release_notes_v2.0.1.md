# v2.0.1 - "the new categories show nothing" fix

## What was broken

On v2.0.0, the PSU, CPU and motherboard pages showed **nothing** - not even a grid -
while the scans behind them worked perfectly (all data was collected and stored; the
price history charts had it). Three separate wiring bugs, all UI-only, all invisible
to the logic-level test suite:

1. **The pages were never displayed.** `ShowPage` only flipped `IsVisible` for the
   six v1.6-era pages (GPU / RAM / drives lists + charts) plus Scan and Settings.
   The six pages added later - PSU list/chart, CPU list/chart, board list/chart -
   were declared `IsVisible="False"` in the window XAML and **nothing ever turned
   them on**: clicking their nav entries hid the current page and showed a blank
   content area.
2. **They were never loaded either.** The dirty-page set that drives first-open and
   post-scan refreshes (`AllDataPages()`) also only listed the six v1.6-era pages,
   so even if the pages had been visible they would have stayed empty.
3. **And even then, the board list would have filtered itself empty.**
   `PartsListPage.Init` routed motherboards into the *drive* branch, filling the
   Category combo with drive families ("NVMe Gen4" selected), and the type filter
   then rejected every board series - 0 of 11 rows on a fully scanned database.

If you ran scans on v2.0.0: **nothing was lost** - every price point, snapshot and
chart series the scans collected is in your database and simply displays now.

## The fixes

- `ShowPage` is now driven by a single **page registry** (page control + nav button +
  header title for all 14 pages). Visibility, active-nav state and page titles all
  come from the same list, so a page cannot ship "missing from the visibility flip"
  again.
- `AllDataPages()` (the dirty-page set) covers **all twelve data pages**, so every
  page loads on first open and refreshes after each scan.
- The motherboard branch of `PartsListPage.Init` fills the Category combo with the
  actual board category instead of the drive families.
- The `--shots` automation walk now visits **every page** (not just the v1.6-era
  ones), exercises the production refresh path (`ShowPage` -> dirty-page set, never
  explicit data loads) and writes a **`report.txt`** with every list page's
  shown-state and visible/total/priced row counts. Verified against a real fully
  scanned database: every page `shown=True`, PSU 10/10, CPU 126/126, boards 11/11.
  Documented in TROUBLESHOOTING.md as the ground-truth check for "a page shows
  nothing".

## New tests

4 source-level wiring tests (verified to FAIL on the v2.0.0 sources): every page
declared in the window XAML must be in the navigation registry, every `ShowPage`
call must page through the registry, every data page must be in the dirty-page set,
and `PartsListPage.Init` must have an explicit combo branch per part kind. Total
suite: 1,571 cases.
