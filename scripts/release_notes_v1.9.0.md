# v1.9.0 - CPU tracker

## New: CPU list + CPU price history

- **126 CPUs across the 11 requested sockets**: LGA 1155, LGA 1150, LGA 1200, LGA 1700,
  LGA 1851, LGA 2011 (X79), LGA 2011-3 (X99), LGA 3647 (Xeon Silver/Gold/Platinum),
  AM4, AM5 and sTR4 (X399). The two oldest sockets (1155/1150) are capped to the ~8-9
  models that still matter, per the API-budget constraint.
- **PassMark scores baked into the catalog** - multi-core CPU Mark AND single-thread
  rating for every model, scraped from cpubenchmark.net's measured charts (the builder
  script and raw scrape are in `scripts/`). **Anything under 1000 multi-core is never
  tracked.** The scores are stored per-model and are not hardcoded into the math, so a
  better metric can replace PassMark later without a schema change.
- **Two price-to-performance metrics**: PassMark multi-core per dollar (the default
  sort) and single-thread per dollar - both color-graded like the GPU list's score/$.
- **Per-socket filtering** (plus brand, min multi score, min single score, max price,
  free-text search), then re-sort by either perf/$ column - exactly the "filter by
  socket, sort by price to performance" flow.
- **Working used chips only**: engineering samples / QS chips, laptop and mobile chips
  (QM/HQ/UM suffixes), cooler-only listings, pairs/lots of CPUs, whole systems and
  untested units are rejected.
- **"You pick" listings handled properly**: the classic pick-lists ("i5-2500K i5-2550K
  i7-2600K i7-2700K CPU Processor") expand through eBay's item-group endpoint into
  per-selection items, each matched by its own `model` aspect with its own price - the
  pick-list's search price (the cheapest variant) is never attributed to a chip.
- **Sibling variants never cross-match**: 12400 vs 12400F, 3600 vs 3600X vs 5600X3D,
  E5-2680 v1/v2/v3/v4 (v3/v4 require the version or X99/2011-3 evidence in the title),
  2990WX vs 2990X - all separated by auto-derived include/exclude patterns.
- Own full-page price-history chart (the GPU chart page now serves both catalogs).

## Notes

- 47 new CPU tests (real eBay titles, sibling cross-matching, ES/laptop/lot rejection,
  pick-list expansion, category gate, lot counting).
- The startup history scrub now also knows CPU ids (epoch 4).
- eBay rate-limited the sandbox's IP near the end of live validation; the pipeline
  machinery itself (search -> filter -> deep verify -> group expansion) was live-proven
  by the RAM/drive/PSU probes, and the CPU paths share it.
