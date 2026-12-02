# GPUScout v2.4.0

The multi-variation listing fix, the READ title rule, and RAM searches that cover
every filterable option.

## Multi-variation listings are priced per selection (the AM4 fix)

One eBay listing with several selectable CPUs (the "Ryzen 5 5500 / 5600 / 5600X /
5700X / 5800 / 5900 / 5950" dropdown pick-lists) exposes only the **cheapest
variant's price** to search. The app used to attribute that cheapest-variant price
to every chip named in the title - a $29 Ryzen 3 anchoring the 5600X, 5700X, 5900X
and 5950X stats, inflating AM4 price-to-performance scores by 200-400 points.

Now a title matching two or more catalog models is classified as a pick-list and
routed to the per-selection expansion: eBay's item-group endpoint returns every
selection with its **own price, its own link and its own model label**, and each
selection is matched and priced on its own.

- every pick-list found in a search gets expanded (previously only the first three)
- selections without a readable model label are dropped rather than guessed
- a pick-list whose expansion is unavailable is held out of the stats (visible in
  the review queue) - never recorded at the parent's cheapest-variant price
- the multi-variation handling applies to the parts pipelines too (RAM capacity
  dropdowns, drive/PSU listings), as before
- the polluted CPU history is scrubbed once on upgrade (epoch 7): rows anchored to
  multi-model or READ titles are deleted and re-recorded from the expansion

## "READ" titles are treated as for-parts

A standalone **READ** in the title - "FOR READ", "***READ***", "READ ONLY",
"(READ DESCRIPTION)" - is eBay shorthand for "read the description, this thing has
issues". It is now rejected in every category: GPUs, CPUs, RAM, drives, PSUs and
motherboards. The legitimate hardware phrasing survives: read/write, read speeds,
read errors and "READ 3500MB/s" (a number right behind) stay clean, and word
boundaries keep THREADRIPPER, "ready" and "threaded" safe.

## Every RAM speed actually gets searched

The plain per-stick searches sort by price, so their first pages are the cheapest
kits - the family's base speeds. Premium speeds (DDR4 3600/4000, DDR5 6400+) sit
pages deeper, so their series never received listings and showed up as blank
options in the RAM list.

The scan now runs a speed-targeted "gap search" ("3200 8GB DDR4 RAM") for every
(family x stick size x speed) combination that still has no recorded price point:

- up to 12 gap searches per full scan, budget-gated like every other target
- never on priority partial scans
- a gap stops searching once its series have data, and gives up entirely after
  four fruitless searches (eBay simply has no such kits)
- so the extra API spend decays to zero as the options fill in

## Upgrade notes

Extract over your existing folder (your database, settings and kicked.db are kept).
The first launch re-runs the history scrub (epoch 7) in the background; the first
couple of scans spend a little extra quota on the RAM gap searches while the
missing options fill in.
