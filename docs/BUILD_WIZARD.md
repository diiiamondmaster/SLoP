# The build wizard (v4.0)

SLoP's build wizard is a **real-time, market-adaptive PC hardware recommendation
engine** built directly on the live scraped listings: every part price in every
build is the **cheapest clean live listing** (item price + shipping) from your own
database at solve time. Nothing is estimated, no category ever gets a fixed dollar
carve-out, and no missing part ever gets a fabricated price.

Core engine: `src/SLoP/Core/BuildWizard.cs` (the domain, the solver, the rules).
UI: `src/SLoP/Views/WizardPage.axaml(.cs)`.

## v7.3: Guided and Pro modes

The wizard now has three entry modes, selected on the first screen.

**Guided** is the plain-language flow. It asks what you play (up to three
games), the monitor target, the budget and the condition, then returns three
builds - Good (the cheapest build that clears the target), Better (the best
value inside the budget) and Best (the strongest build inside the 8% grace).
`WizardSolver.SolveGuided` produces them; `BuildExplainer` writes the "why this
build", "what you give up", compatibility and used-risk copy on each card.

**Pro** keeps the slot/owned/requirements controls and adds the performance
map. `WizardSolver.SolveMatrix` enumerates every complete build up to a high
budget cap, keeps the Pareto frontier (cheapest build at each performance
level) and fills a matrix of performance bands (60, 90, 120, 150, 200, 260,
330, 420, 550, 700). `BuildScatterChart` draws cost vs performance; clicking a
point opens the component cost breakdown. `Db.BuildCostHistory` reconstructs
the selected build's landed cost weekly from `price_points` for the
cost-over-time chart.

**Classic** is the original four-archetype flow, unchanged.

## The four core principles (the design contract)

1. **Zero arbitrary dollar carve-outs.** Used market prices shift rapidly, so no
   budget is ever reserved per category ("$150 for a monitor" never happens). The
   solver allocates purely by live prices.
2. **Uncapped, mid-range-anchored scoring.** GPU score (GTX 1080 Ti = 100) and CPU
   CGS/MTS (Ryzen 5 3600 = 100) come from **[PERF_SCORES.md](PERF_SCORES.md)** - no
   ceiling, no recalibration.
3. **Hard binary constraints vs. soft optimization.** Socket, LGA 1151 generation,
   DDR generation, RDIMM rules and PSU wattage are strict pass/fail filters -
   never mixed into the performance math.
4. **Never invent prices for missing parts.** If a component has no valid live
   listing, the wizard either steps down gracefully (RAM) or leaves the slot empty
   with a clear warning (coolers, cases, monitors).

## The slot-state dictionary

Every slot - `GPU, CPU, Motherboard, RAM, Storage, PSU, Case, Cooler, Monitor,
Extras` - holds one of three states:

| State | Meaning |
|---|---|
| **NEED** | The solver selects and price-optimizes this slot from live listings |
| **OWNED** | You lock in existing hardware ($0; still enforces compatibility) |
| **IGNORE** | Excluded from the build and the budget |

The four quick presets set default slot maps:

| Preset | NEED | OWNED |
|---|---|---|
| Full PC build | every slot (Extras IGNORE) | - |
| Upgrade existing PC | GPU, Storage, PSU | CPU, board, RAM, case, cooler, monitor |
| CPU + mobo + RAM combo | CPU, board, RAM, cooler | GPU, storage, PSU, case, monitor |
| GPU + PSU upgrade | GPU, PSU | everything else |

**Advanced mode** flips any individual slot between the three states, and Step 2
(owned-hardware picker) appears the moment any slot is OWNED - a searchable list
over the catalogs locks the part in.

## The solver

**Budget & grace slack.** The solver searches up to `Budget x 1.08` so one great
listing slightly over budget is never hidden. The Balanced archetype must fit
strictly inside the budget; the Smart Stretch archetype lives in the +5-8% band.

**CPU-GPU pairing (the constant-floor linear slope):**

```
Target_CPU (CGS) = 35.0 + Slope_res * GPU_Score * M_hz * B_slider
```

- `Slope_res`: 1080p = 0.65 | 1440p = 0.40 | 4K = 0.28 (higher resolutions need
  less CPU per point of GPU power)
- `M_hz`: 60-75Hz = 0.82 | 90-120Hz = 0.92 | 144-180Hz = 1.00 | 240Hz+ = 1.22
- `B_slider`: -2 (max eye-candy) = 0.80 ... +2 (competitive) = 1.25
- **Ultra-budget cushion**: GPU score < 60 at 1080p or < 110 at 1440p adds +10% to
  the target (budget users drop settings to Low/Medium, keeping CPU load high).

**Tolerance band:** ±25% around the target, widened to **±32%** when the platform
(CPU + board + RAM) is under $450 - that is where the deep Xeon/legacy deals live -
and tightened to **±18%** above $1,500.

**Anti-downgrade guard:** inside the band, a weaker CPU is only acceptable when it
saves **≥ $20 OR ≥ 12% of the platform cost** (or its freed budget unlocks a GPU
tier jump of +15% or more). Trivial downgrades are dropped from the candidate set
outright.

**RAM rules (dual-channel priority + step-down):**
- 2-stick kits are preferred, then 4-stick kits, then (DDR3/DDR4 only, matching
  generation / ECC type / speed bucket) two separate 1x listings - **never two 1x
  DDR5 listings**.
- If the requested capacity cannot be built from live listings, the wizard steps
  down 128 -> 64 -> 32 -> 16 -> 8 GB and shows a warning badge - no price is ever
  invented.
- RDIMM is allowed only on the Xeon server platforms (LGA 2011 / 2011-3, plus LGA
  3647 where it is required); every consumer platform - AM4, AM5, LGA 115x v1/v2,
  LGA 1700, 1851, Xeon E3 - takes normal DIMMs only.

**PSU rules:** 450W floor, `PSU_W >= GPU_TDP + CPU_TDP + 150W`, and the smart
upsize - a 650-850W unit within **$5 or +8%** of the minimum qualifying PSU becomes
the default pick.

**Missing parts policy:** coolers and cases are not tracked by any scan yet, so a
NEED cooler is an empty slot carrying the warning *"No compatible cooler found in
current listings - remember to source one separately."* (the sheet's exact copy) -
never a guessed price. The monitor's resolution/refresh still drive the pairing
targets; the monitor purchase itself stays untracked until a monitor scanner ships.

**Physical fit hooks are null-safe:** motherboard form factor, GPU length, cooler
height and case limits pass automatically whenever the field is null in the data.

## The four build archetypes

1. **Balanced sweet spot** - the **best price-to-performance build** strictly
   inside the budget. v4.1 owner direction: the budget is a ceiling, not a
   target - the solver tries to hit the minimum price that satisfies the
   selected specs, and when it can go below the budget it takes the best value
   instead of spending to the budget number. (It does not show a literal
   cheapest-possible card: a $174 GT 1030 build is the price floor but not a
   build that satisfies a 1440p/144Hz target.)
2. **Max FPS / GPU-heavy** - pushes the pairing window toward maximum GPU power.
3. **Platform / CPU longevity** - the stronger CPU/motherboard/RAM base.
4. **Smart stretch (+5-8%)** - major tier jumps (≥ +15% GPU score over the best
   in-budget GPU) just outside budget.

Below them, the expandable **What-If drawer** lists 2-3 contextual pivots - the
monitor refresh trade-off, the Xeon E5 server-bundle route, minor-defect panels,
or the quantified stretch.

## The v4.1 run-through flow

The wizard is a sequence of screens, not one long form:

1. **Goal** - the four preset cards, plus a *Customize slots* toggle that flips
   any slot between NEED / OWNED / IGNORE.
2. **Owned hardware** - only when at least one slot is OWNED. Each owned slot is
   a compact card with a *Choose* button that opens a small popup: a searchable
   name list for the GPU/CPU, **socket chips** for the motherboard, **type +
   capacity chips** for RAM, **type + size chips** for storage, and **wattage
   chips** for the PSU - the details the solver actually needs, never internal
   ids.
3. **Requirements** - budget (a ceiling), workload, the settings slider, RAM,
   cooling, storage, and the **target display**. Resolution and refresh are
   required whenever a GPU or CPU is in the build because they set the pairing
   target; they are **not** a monitor-only choice. The monitor purchase itself
   (size, display count, secondary-display matching, minor-defect toggle) lives
   in a compact popup that only appears when the Monitor slot is NEED.
4. **Results** - a separate screen with compact title cards. Clicking a card
   opens the full build detail; every part row has a **Peek** button that opens
   a mini parts list (similar parts on the left, the live listing backups on the
   right, scrollable) with a Back button.

Opening the wizard from the navigation always starts a fresh run; the session
compare tray is the only state that survives.

## System metrics (from PERF_SCORES.md)

- `Effective_CPU = W_game * CGS + W_work * MTS` (Gaming 1.0/0.0, Hybrid 0.7/0.3,
  Workstation 0.3/0.7)
- `System_Performance_Score = 0.65 * GPU_Score + 0.35 * Effective_CPU`
  (Workstation flips to 0.40/0.60)
- `Value_Score = System_Performance_Score / Total_Price * 100` - points of
  system performance per $100, the same readable scale as the list columns'
  **pts/$100** (a GTX 1080 Ti at $260 reads 38.5).

## Live exclude & the compare tray

Every part card shows the **top 3 lowest valid listings** as backups. The
**Exclude** button bans a listing id in-session and immediately promotes backup #2
by re-solving - the market snapshot stays in memory, so a re-solve is an in-memory
computation (measured ~65-100 ms on the full 470-target demo database on a throttled
sandbox VM; comfortably under the 50 ms target on real hardware).

The **+ Compare** button pins a build to the session compare tray: pinned builds
survive page switches and multiple wizard runs, showing archetype, total, system
score, value score and the parts summary side by side.

`BuildCandidate` is polymorphic (`BuildType` "desktop" | "laptop") so the planned
laptop mini-wizard - a scraped laptop module attaching SODIMM RAM, drives and
chargers - plugs into the same System Score, Value Score and compare tray.

## Documented interpretations

The implementation sheet leaves three details open; these are the choices made,
all visible in the UI and pinned by tests:

1. **Storage input** - Step 3 shows a storage tier picker (256GB-2TB NVMe /
   256GB-1TB SATA SSD / 256GB-1TB M.2 SATA / 2-4TB HDD) when Storage is NEED: the
   solver cannot price "storage" abstractly, and the sheet names no input for it.
   v5.0 adds 256GB tiers, an HDD performance warning, an M.2 SATA compatibility
   warning, and a legacy-socket guard: on LGA 1150 / 1151 v1 / 1155 the boot drive
   steps down to a 2.5" SATA SSD unless "My board has an M.2 slot" is ticked.
2. **Additional game storage (v5.0)** - a target of 1-16TB, 1-4 drives, and
   SSD + HDD / SSD only / HDD only. The solver enumerates combinations of the
   cheapest live 2.5" SATA SSD and HDD listings, picks the lowest total cost, and
   among combinations within 10% of the cheapest prefers the most SSD capacity
   ("lower priority than the main performance, but still balanced"). The bundle is
   a priced part row with its own peek and warnings; it never blocks the build
   when the target cannot be reached.
3. **CPU value scale (v5.0)** - the CPU list's price-to-performance column reads
   gaming points per $50 (the GPU column stays per $100), so a typical $80-$120
   CPU lands on a readable 40-80.
4. **RAM backups (v5.1)** - the wizard's RAM pick ranks the live backup pool
   (2-stick kits first, then 4-stick, then two 1x listings), and the part peek
   shows up to 12 clean backups with the item price, the shipping cost and the
   $/GB on separate lines. The RAM list's Backups column shows the same pool
   size before you open the wizard.
2. **Tolerance thresholds** ("below $450 / above $1,500") are read as the platform
   cost (CPU + board + RAM) - the reading that matches "capture deep Xeon/legacy
   deals".
3. **Monitor mode while untracked** - the multi-monitor match modes and the defect
   toggle are captured in the request state and shown in the UI, ready for the
   future monitor category; with no monitor listings the NEED slot stays empty
   with a warning per the never-invent-prices rule.
