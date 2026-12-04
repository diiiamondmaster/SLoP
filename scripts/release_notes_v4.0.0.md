# v4.0.0 - the build wizard + the LGA 1151 generation split

The owner's 2026-12-04 direction: implement the build wizard (the magnum opus,
"extremely detailed instructions"), split LGA 1151 into its two parts for the CPU
list and its filters, add both variants to the motherboards, and follow the filter
doctrine throughout.

## The build wizard

Full design record: **docs/BUILD_WIZARD.md**. One adaptive wizard (not separate
apps) handles full builds, partial upgrades and component combos through a
**slot-state dictionary** - every slot (GPU, CPU, motherboard, RAM, storage, PSU,
case, cooler, monitor, extras) is NEED / OWNED / IGNORE:

- **Step 1 - goal presets** (Full PC build, Upgrade existing PC, CPU + mobo + RAM
  combo, GPU + PSU upgrade) plus an Advanced toggle flipping any individual slot.
- **Step 2 - the owned-hardware picker**: a searchable list over the catalogs
  locks in your existing parts at $0 - and they still enforce their hard rules
  (socket, DDR generation, PSU wattage, monitor resolution/refresh).
- **Step 3 - branching requirements**: budget (the solver searches up to +8%, the
  grace slack), workload + the unified settings/priority slider (-2 max eye-candy
  to +2 competitive, bias 0.80-1.25), the RAM capacity slider with the sheet's
  beginner-friendly tooltips and graceful step-down, the cooling preference
  (air-only default, opt-in used AIO), the full monitor configuration
  (resolution, refresh with tooltips, the minor-defect toggle, multi-monitor
  match modes and the thrift-store tip banner) and the storage tier.

**The solver** (Core/BuildWizard.cs) is synchronous and in-memory over the live
market snapshot (measured ~65-100 ms per full solve on the 470-target demo
database on a throttled sandbox VM; the Exclude-button re-solve is the same
in-memory path, comfortably under the sheet's 50 ms on real hardware):

- **CPU-GPU pairing** (the constant-floor linear slope): Target CPU CGS =
  `35 + Slope_res x GPU_Score x M_hz x B_slider`, with the ultra-budget cushion
  (+10% for weak GPUs at 1080p/1440p).
- **Dynamic tolerance**: ±25% around the target, ±32% below $450 platform cost
  (the deep Xeon/legacy deals), ±18% above $1,500.
- **Anti-downgrade guard**: a weaker CPU inside the band must save >= $20 or
  >= 12% of platform cost (or unlock a +15% GPU tier) - trivial downgrades are
  dropped from the candidate set.
- **Hard binary constraints** (never mixed into the scoring math): socket
  matching, the LGA 1151 v1/v2 generation split, DDR generation, RDIMM
  (allowed on the Xeon server platforms, required on LGA 3647, never consumer),
  PSU wattage (450W floor, GPU_TDP + CPU_TDP + 150W, the 650-850W smart upsize
  within $5/+8%), null-safe physical fit hooks.
- **RAM**: dual-channel priority (2x kits, then 4x, then two matching 1x
  listings - DDR3/DDR4 only, never DDR5), the 128->64->32->16->8 step-down
  with a warning badge.
- **Never-invent-prices**: coolers/cases/monitors are untracked categories, so
  those NEED slots stay empty with clear warnings (the sheet's exact cooler
  copy); the monitor configuration still drives the pairing.
- **Outputs**: the four archetypes (Balanced sweet spot / Max FPS / Platform
  longevity / Smart stretch +5-8% with the >= +15% GPU tier rule), an
  expandable what-if drawer (refresh trade-off, Xeon E5 pivot, minor-defect
  panels, the quantified stretch), per-part cards with the top-3 live listings
  and per-listing Exclude buttons that re-solve instantly, and the session
  compare tray (+ Compare pins builds across runs).
- **Future laptop hook**: BuildCandidate is polymorphic (BuildType
  "desktop" | "laptop") so the planned laptop mini-wizard plugs into the same
  System Score / Value Score / compare tray.

## LGA 1151 split (both parts, everywhere)

- **CPU list + filters**: the catalog's 21 LGA 1151 models split into
  **LGA 1151 v1** (11 models - 6th/7th gen Skylake/Kaby Lake, Xeon E3 v5/v6) and
  **LGA 1151 v2** (10 models - 8th/9th gen Coffee Lake); the socket filter is
  catalog-driven, so it splits automatically.
- **Motherboards**: two new series (13 total) with their own price histories and
  own rows in the board list. Both share the one established "LGA 1151
  motherboard" query - deliberately NOT chipset OR-groups, which are exposed to
  eBay keyword-tokenization quirks ("H110M" is a different token than "H110" and
  most budget boards carry the M suffix). The generation is routed locally by
  the MoboParser's chipset tokens: H110/B150/H170/Z170/B250/H270/Z270/C232/C236
  route to v1; H310(C)/B360/B365/H370/Z370/Z390/C242/C246 route to v2; a bare
  "LGA 1151" title with no chipset names no generation and is rejected (filter
  doctrine layer 4: route look-alikes, reject what belongs to none).
- **Bug fixes the split surfaced**: C246 was wrongly listed under LGA 3647 (it
  is a Coffee Lake Xeon E chipset - now v2), and the short 1155/1150 chipset
  tokens h61/h67/h77/h81/b85 were matching INSIDE H610M/H670/H770/H810/B850
  (LGA 1700/1851/AM5 boards), making those boards "ambiguous" and rejected -
  digit boundaries added.

## Tests

48 new cases (V40WizardTests + the wizard UI wiring tests + the LGA 1151
mobo/parser cases): the preset maps, the pairing formula (slopes, Hz factors,
slider biases, the ultra-budget cushion), tolerance bands, the LGA 1151 v1/v2
board routing and the owned-board hard fails, RAM kit priority / 1x combining /
DDR5 non-combining / step-down, RDIMM routing, PSU minimums and smart upsize,
the anti-downgrade guard (trivial vs legitimate savings), the four archetypes
and the stretch rules, exclusion re-solve speed, owned-part constraints (PSU
wattage hard fail, RAM family mismatch), the compare tray model, and
source-level checks that the wizard page carries the sheet's UI structure and
user-facing copy. **1,756 passing** (from 1,708).

## Docs

- New: **docs/BUILD_WIZARD.md** (the wizard's design record - principles, slot
  states, solver math, rules, documented interpretations).
- FILTERING.md and SEARCH_METHODOLOGY.md: the LGA 1151 generation split, the
  shared-query + local-routing design and why chipset OR-groups were rejected,
  the C246 and chipset-token fixes.
- README: "New in v4.0" section + wizard screenshots; ROADMAP: v4.0 recorded as
  shipped (direction item 4, the magnum opus).
- All 18 screenshots re-captured (the two new wizard shots + the 13-series
  board list).
