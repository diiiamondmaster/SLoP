# v5.0.0 - the RAM rebuild, the storage wizard, and a new look

The owner's 2026-12-05 review: RAM was "failing pretty consistently" and the
whole RAM system felt "kinda busted"; the graphs lost RAM series after a rescan;
the wizard needed 256GB boot drives, boot-drive warnings, extra game storage, a
legacy-socket M.2 guard, and a $50 CPU value scale; and the UI needed a complete
overhaul. v5.0.0 addresses all of it.

## RAM: one series per total capacity

- **The series is the total capacity.** "DDR4 32GB" is one series whether the kit
  is 2x16GB, 4x8GB or a single 32GB stick; kit composition and MT/s are listing
  attributes shown on each row. The old model split every capacity into
  (per-stick x sticks x speed bucket) - 174 series for 8 families, with the same
  memory counted several times and a series' history fragmenting across kit
  shapes. The new model tracks 43 capacities.
- **The DDR4 16GB hole is fixed.** The old `ramgrp-ddr4-16gb` search returned
  almost nothing because it demanded a 16GB *stick*, while the market lists
  "16GB (2x8GB)" kits. Total-capacity attribution puts those kits in DDR4 16GB;
  on the owner's real database the migrated series now has 11 valid listings
  where it had none.
- **Searches are OR-grouped capacity chunks, 20 groups total** (down from 26
  groups + 12 gap searches). Each family runs 2-3 queries such as
  `(4GB,8GB) DDR4 RAM`, `(16GB,32GB) DDR4 RAM`, `(64GB,128GB) DDR4 RAM`; every
  group carries the whole family and cross-routes each listing into its matching
  total-capacity series. A series therefore keeps its history even when its own
  search comes back empty one day - the "RAM disappeared from the graph" bug.
- **Speed is no longer required.** A "16GB DDR4" title with no MT/s token is
  still 16GB of DDR4 and is attributed; before, the speed requirement silently
  dropped a large share of used listings.
- **SODIMM routing covers DDR5 part numbers** (Samsung M425*, SK hynix HMCG*,
  Crucial CT..G..C..S*, Corsair CMSX*/CMSO*, Kingston Fury KF5..S*) in addition
  to the DDR3/DDR4 patterns.
- **"for DELL HP Lenovo" OEM pulls are no longer flagged** when the title also
  carries a memory-form marker (DIMM/UDIMM/SODIMM/PC-code/MT/s). The database
  replay showed every one of these was a valid OEM pull.
- **Open Box (condition 1500) is accepted as clean** alongside the used grades.
- **Empty series are hidden by default** in the RAM list; a "Show empty series"
  toggle brings them back. "All types" shows every family at once.

## Graphs and price history

- **One price point per (scan run, model).** The old plain `INSERT` wrote
  duplicate points when a series was touched by two searches; the table now has
  a unique index and an upsert, and the old duplicates collapse during migration.
- **Deep verification is per series**, not a flat 5+3 budget per search. One RAM
  search feeds many capacities; the old budget left most of them with no known
  shipping cost, so they had listings but no price point. The new budget verifies
  the cheapest 3 clean + 1 flagged listing per series, capped globally at 160
  calls per scan (warm caches cost zero).
- **Cached "no shipping exposed" verdicts retry after a week**, so calculated
  shipping listings are not demoted forever.
- **PSU and motherboard items are no longer verified as junk.** Their own leaf
  category ("Power Supplies", "Motherboards") was in the junk marker list, so the
  single-item check rejected every PSU/board (131 cached false verdicts in the
  owner's database). The migration deletes those verdicts.
- **CPU price-to-performance now reads gaming points per $50** (GPU stays per
  $100), so a typical $80-$120 CPU lands on a readable 40-80.

## Wizard storage

- **256GB boot tiers** for NVMe, 2.5" SATA SSD and M.2 SATA.
- **Boot-drive warnings:** an HDD boot drive warns about boot/load performance;
  an M.2 SATA boot drive warns that many M.2 slots are NVMe-only.
- **Legacy M.2 guard:** on LGA 1150, LGA 1151 v1 or LGA 1155 the wizard boots
  from a 2.5" SATA SSD by default and says why. "My board has an M.2 slot"
  overrides it. LGA 1151 v2 and newer are unaffected.
- **Additional game storage:** pick a target from 1TB to 16TB, 1-4 drives, and
  SSD + HDD / SSD only / HDD only. The solver fills the target from the cheapest
  live 2.5" SATA SSD and HDD listings; among combinations within 10% of the
  cheapest it prefers the most SSD capacity ("lower priority than performance,
  but still balanced"). The bundle has its own part row, price and peek.

## UI overhaul

- **One accent.** Fluent's default blue is overridden with the brand blue, so
  checkboxes, toggles, sliders and combo selections match the app.
- **Refreshed palette and a single type scale**, with every inline colour in the
  shell and list pages moved to theme tokens.
- **The navigation rail stretches** to its full width with a 2px active bar.
- **List drawers collapse** to a slim guidance line until a row is selected,
  returning about 140px to the table; the GPU toolbar fits on one row.
- **The chart** draws horizontal gridlines only, uses theme colours, thicker
  lines and cleaner end labels.
- **The scan page** shows what one full scan covers (78 GPUs, 20 RAM groups,
  26 drive buckets, 10 PSU wattages, 13 board sockets, 173 CPUs).
- **The wizard** gains a how-it-works strip, a sticky Back/Solve footer on the
  requirements step, three-up build cards with a priced parts list, a scrollable
  build detail with a pinned footer, and rendered pick-level warnings.

## Verification

- 1,768 tests passing (from 1,762), including the new RAM model, chunk queries,
  migration, storage tiers, game storage, legacy M.2 gate and CPU $50 scale.
- The migration was replayed against the owner's real database: 317 price points
  survive, 29 RAM series carry points, zero orphan RAM ids, zero gap targets.
- Live eBay probes confirmed the OR-grouped chunk queries (see
  `scripts/verify_ram_chunks.py`).
