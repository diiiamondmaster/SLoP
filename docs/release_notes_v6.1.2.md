# v6.1.2 - The four owner reports, root-caused and fixed

Four bugs reported against v6.1.1, each reproduced on a synthetic market first,
then fixed and pinned by a regression test (14 new tests; 1,835 total passing).

## 1. Coolers, cases, monitors and laptops invisible in the listing browser and the graph

**Root cause:** `MainWindow.RefreshIfShown()` refreshed only the v2-era pages.
The eight v6.x pages (Cooler/Case/Monitor/Laptop list + history) were marked
dirty after a scan but never refreshed - opening them consumed the dirty flag
and showed NOTHING, while the build wizard (which WAS in the chain) happily
picked parts from the same database.

**Fix:** the full 21-page chain, subtitles and DataLoaded wiring for all ten
categories, plus the four new categories added to the `--shots` automation walk
and its `report.txt`, so a silently-empty page can never hide again. The demo
seeder now also seeds real cooler/case/monitor/laptop data (laptops were never
seeded at all - 95 series, 0 rows).

**Verified (demo walk report):** cooler-list 4/4, case-list 2/2,
monitor-list 15/15, laptop-list 95/95 - all shown, all priced.

## 2. The what-if drawer: empty boilerplate instead of answers

**Root cause:** the refresh-trade-off pivot only fired at the 240Hz+ tier (a
0.9 gate vs the actual 0.92 Hz step), the Xeon pivot only looked at the
Platform archetype, and there was nothing to say when no stretch build existed.

**Fix:** the refresh trade-off is quantified at every tier; the Xeon pivot
fires whenever a SHOWN build uses an E5; a new pivot quantifies the next real
GPU tier past the 8% grace ("what would a bit more budget buy"); a new pivot
spends the leftover budget with live RAM prices. Up to 4 pivots, every one a
concrete "What if:" line with numbers.

## 3. ECC RAM with non-Xeon x79/x99 CPUs

**Root cause:** the RDIMM gate keyed off the SOCKET - but LGA 2011/2011-3
hosts both Xeons and consumer i7 Extremes. An i7-5820K build was served cheap
DDR4 Reg ECC, which cannot work in a consumer i7.

**Fix:** the gate is CPU-aware (`WizardSolver.IsXeon`). i7 Extremes get
consumer unbuffered DIMMs only; X99 Xeons (E5 v3/v4, which officially take
registered DDR4) prefer RDIMM with an explicit warning when falling back to
unbuffered; X79 Xeons accept both, as before.

## 4. AM4 coolers stuck onto other sockets + ended listings priced

**Root cause (cooler):** the pick's price came from the socket-matched listing,
but the card LINKED and offered as backups the cheapest listing of the whole
series - an AM4-only cooler on an Intel build, "and vice versa".

**Fix:** the price, the linked listing and every backup are the socket-fitting
ones (same treatment for monitor refresh/defect, case bays, RAM kit
composition). Socket matching now applies physical mount families (AM4=AM5,
115x=1200, 2011=2011-3, 1700=1851) while an AMD bracket never fits Intel.

**Root cause (ended listings):** the wizard market loaded ANY clean snapshot,
ended or not - a 2TB HDD that had sold days ago was priced and linked while
the browser (live-only) showed nothing.

**Fix:** one shared `ListingSnapshotRow.IsLive` definition now gates the
wizard market, the solver, the peek, the parts lists and the drawer. The
wizard can no longer price a part that does not exist.

## Notes

- Best-price columns keep showing the shipping-inclusive total (v6.1.1 rule).
- No eBay API calls were consumed by this release - all verification ran on
  the offline test suite and the demo database.
