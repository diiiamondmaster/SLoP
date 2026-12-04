# v3.3.0 - linear performance scores with a mid-range anchor + metric explanation buttons

The owner's 2026-12-04 direction: change how GPUs and CPUs are scored, update the app
accordingly, and put a small explanation button next to every performance category
header so the metrics explain themselves.

## The scales

Both scales are anchored to a ubiquitous mid-range standard equal to **100.0** with
**no upper ceiling** - 100 = mainstream baseline, 200 = twice it. New hardware climbs;
historical scores never recalculate. Full design record: **docs/PERF_SCORES.md**.

- **GPU score** - GTX 1080 Ti = 100. A dynamic sigmoid blend of Time Spy graphics
  (accurate at the budget end) and 4K Steel Nomad graphics (accurate at the high
  end), the authority weight crossing over exactly at the 1080 Ti anchor. Verified
  outputs: RTX 3080 ~198, RTX 4090 ~415 (uncapped), GTX 1060 6GB ~41, GT 1030 ~11.
  A zero-trap guard keeps cards without a Steel Nomad median on Time Spy alone
  instead of collapsing them to 0.
- **CPU gaming score (CGS)** - Ryzen 5 3600 = 100. Two equal halves: a Throughput
  half (multi-core speed for average FPS) and a Consistency half (single-thread +
  per-core L3, the 3D V-Cache effect, for 1% lows), gated by a parallelism factor
  that stops legacy 4-cores from outranking their modern feed rate (Xeon E3-1230 v5
  = 52.3, exactly the owner sheet's reference). Multi-chiplet Ryzen/Threadripper
  over 8 cores take the 0.97 cross-CCD penalty.
- **CPU multi-tasking score (MTS)** - the same 3600 = 100 anchor, 80% multi-thread
  + 20% single-thread, no cache heuristics. Reading the two columns against each
  other tells you instantly whether a chip is built for gaming (CGS > MTS) or
  productivity (MTS > CGS).

## The data behind it

- **Steel Nomad medians for 69 of 78 GPUs**: the official UL Solutions medians
  (benchmarks.ul.com), fetched with `scripts/fetch_steel_nomad.py` (checked in for
  provenance). UL publishes one page per base model: VRAM variants within ~6% Time
  Spy share the family median; cut-down variants (1060 3GB, 3050 6GB, 3060 8GB) and
  page-less models deliberately carry 0 = no median and score on Time Spy alone.
- **CPU spec columns for all 173 models** - cores (P+E on hybrids), L3, memory
  type, TDP (PL2/MTP on modern Intel), chiplet count - from Intel ARK / AMD product
  pages cross-checked against cpubenchmark.net, added by
  `scripts/update_catalogs_v33.py` (checked in). The TDP column is also the input
  the v4.0 build wizard's PSU sizing needs.

## The app updates

- **GPU list:** new anchored **Score** column (colored, with the Steel Nomad share
  shown in the details pane), **Score/$** now on the anchored scale (still the
  default sort), a **Score min** filter (the raw Time Spy min/max moved to More
  filters), Time Spy kept as the raw secondary column.
- **CPU list:** **Gaming** and **Work** columns replace Multi/Single pts/$;
  **Gaming/$** is the new default sort; **Min gaming** filter replaces Min
  PassMark; the details pane shows the spec breakdown (cores / LLC / memory / TDP).
- **Explanation buttons:** every performance category header (Score/$, Score,
  Time Spy, Gaming/$, Gaming, Work) carries a small round **?** button that opens
  a flyout with the metric's user-facing explanation - the same copy the owner's
  sheet specifies (the "How the GPU Score Works" / CGS / MTS paragraphs).
- Scan log lines now report `gaming {CGS}/work {MTS}` per CPU instead of raw
  PassMark pts/$.

## One documented deviation

The score sheet states CGS normalizers T_ref = 1.188 / C_ref = 1.377, but those
constants are not the 3600's own raw sub-scores under the sheet's formula - they
drift the anchor to 94.7. `PerfScores.cs` derives the normalizers from the anchor's
reference inputs instead, pinning the 3600 at exactly 100 and reproducing the
sheet's own reference outputs to the decimal. Details in docs/PERF_SCORES.md.

## Tests

31 new cases (V33Tests): the anchor equations, the sigmoid crossover, the zero-trap
guard, the tier table, catalog coverage + data quality for the new columns, the
parallelism clamp, V-Cache/CCD effects, the workload weightings, and source-level
checks that every performance header carries its explanation button. 1,708 passing
in total (from 1,677).
