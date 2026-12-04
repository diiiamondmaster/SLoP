# v4.1.0 - the run-through wizard, readable price-to-performance

The owner's 2026-12-05 review of the v4.0 prototype: the wizard put everything on
one page, the results were too spread out, the owned selection exposed internal
ids, the resolution/refresh selectors were wired to the monitor part instead of
the CPU-GPU pairing, the tips looked like errors, and the price-to-performance
numbers (0.4 per dollar) meant nothing. v4.1.0 rebuilds the wizard as a
run-through flow and makes the value metric readable.

## The run-through wizard

- **Goal -> Owned -> Requirements -> Results.** Each step is its own screen with
  a compact step header and a Back button. The results are a separate screen,
  not a section below the form. Opening the wizard from the navigation always
  starts a fresh run.
- **Compact title cards first.** Every solved build is a glanceable card: price,
  system score, pts/$100, the parts on one line, and how far under (or over)
  budget it is. Clicking a card opens the full build detail.
- **Part peek.** Every part row in the detail has a **Peek** button that opens a
  mini parts list: similar parts on the left (searchable), the live listing
  backups on the right (scrollable, with Open and Exclude), and a Back button
  that returns to the build. It is deliberately not the full parts list.
- **Target display, not a monitor option.** Resolution and refresh are required
  whenever a GPU or CPU is in the build, because they set the CPU-GPU pairing
  target. The monitor purchase (size, display count, secondary-display matching,
  the minor-defect toggle) is a compact popup that only appears when the Monitor
  slot is NEED.
- **Owned parts by the detail that matters.** GPU/CPU are picked by name from a
  searchable list; the motherboard by socket chips; RAM by type + capacity
  chips; storage by type + size chips; the PSU by wattage chips. No internal ids.
- **More popups, less page.** Owned pickers, the monitor setup and the secondary
  display setup live in small flyouts that close when they are not needed.
- **Tips are not warnings.** The amber tip banners are now neutral blue; amber is
  reserved for real warnings (missing coolers, untracked slots, over-budget
  cards).

## Solver: minimum price, then best value

- The default **Balanced sweet spot** card is now the **best price-to-performance
  build strictly inside the budget**, not the most expensive build that still
  fits. The budget is a ceiling, not a target: the solver tries to hit the
  minimum price that satisfies the selected specs, and when it can go below the
  budget it takes the best value instead of spending to the budget number.
- The cards show the amount left under budget, so it is obvious when a build is
  not trying to hit the ceiling.

## Price-to-performance you can read

- The GPU list's **Score/$** column and the CPU list's **Gaming/$** column were
  raw score-per-dollar (0.4, 1.05) - numbers with no intuitive meaning. They are
  now **pts/$100**: performance points delivered per $100 of live price, on the
  same anchored scales (GTX 1080 Ti = 100, Ryzen 5 3600 = 100). A 1080 Ti at
  $260 reads 38.5; a 3060 Ti at $281 reads 62. The wizard's value score uses the
  same scale.
- The metric stays inside the performance system's bounds: it is a pure ratio of
  the anchored score to the live price, with no new weights or anchors.

## Fixes

- **Listing scrolling fixed.** The details pane under every parts list (GPU,
  RAM, storage, PSU, CPU, motherboards) had an unbounded ScrollViewer inside a
  MaxHeight border, so rows were clipped with no scrollbar. The listing viewport
  is now bounded and scrolls.
- The GPU list's pts/$100 filter box no longer clips its placeholder.
- The wizard hides any open picker popup when the step changes.

## Tests

New cases pin the v4.1 behaviour: Balanced is the best-value build and stays
under the budget instead of hitting it, the target display still drives the
pairing when no monitor is purchased, the pts/$100 formula (38.46 for 100 points
at $260, 0 at a zero price), the monitor size fields in the request clone, the
separate step/results/peek UI structure, and the fresh-on-navigation rule.
**1,762 passing** (from 1,756).

## Docs

- README: "New in v4.1" section with the new wizard screenshots.
- docs/BUILD_WIZARD.md: the run-through flow, the best-value objective, the
  target-display rule, the owned-part chips and the pts/$100 scale.
