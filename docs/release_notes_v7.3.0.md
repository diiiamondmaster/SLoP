# v7.3.0 - the build wizard grows up: Guided and Pro modes

Released 2026-12-08.

## Guided mode - "just tell me what to buy"

The wizard now opens in **Guided** mode. It asks four questions:

1. **What do you play?** - pick up to three games (Fortnite, Valorant, CS2,
   Apex, GTA V, Cyberpunk 2077, Elden Ring, Baldur's Gate 3, Minecraft,
   Warzone, Rocket League, Starfield).
2. **Your monitor** - 1080p 60Hz, 1080p 144Hz, 1440p 60Hz, 1440p 144Hz or
   4K 60Hz.
3. **Budget** - a ceiling, not a target.
4. **Condition** - used parts (the only prices the app has today; new-part
   pricing is not tracked yet).

It returns **three builds** - Good, Better and Best - and each card explains
itself:

- the price and the performance-per-dollar figure;
- "Why this build" - the GPU is the frame-rate ceiling, the CPU keeps it fed,
  the PSU has headroom, the RAM is enough for the games plus a browser;
- "What you give up" - what the next tier costs and how much performance it
  adds;
- the used-part risk - how many priced parts have a clean live listing versus
  only a review-queue listing;
- a short parts list and a button that opens the full detail with the live
  listing backups.

No sockets, no DDR generations, no slot states. The Classic flow is still one
click away.

## Pro mode - the performance map

**Pro** keeps the full slot/owned/requirements control and replaces the results
page with a **performance map**:

- every dot is a complete, compatible build priced from live listings;
- the dashed line is the **Pareto frontier** - the cheapest build at every
  performance level (a build is removed as soon as another is both cheaper and
  faster);
- hover a dot for the build and its cost; click it to open the component cost
  breakdown, the "why this build" notes, the compatibility checks and the
  used-part risk;
- the **performance target matrix** lists the cheapest build inside each
  performance band (60, 90, 120, 150, 200, 260, 330, 420, 550, 700). When
  nothing lands exactly in a band, the nearest build above it is shown and
  labelled;
- the **cost over time** chart reconstructs the selected build's landed cost
  weekly from the stored price history, so you can see whether now is a good
  time to buy.

The map is generated from the same live market snapshot as the Classic solver;
it does not call any API and runs locally.

## Explaining itself

The new `BuildExplainer` layer is used by both modes:

- **Why this build** - the GPU is the main performance driver, the CPU keeps it
  fed, the PSU has N watts of headroom, the RAM is enough for the workload.
- **What you give up** - the next tier's price and performance delta.
- **Compatibility** - CPU socket vs board, RAM generation vs CPU, PSU wattage
  vs the GPU+CPU minimum.
- **Used risk** - clean vs review-queue listing counts for the priced parts.

## Other changes

- `WizardRequest.Mode` and `Games` carry the mode into the solver; the Classic
  flow is unchanged.
- New `WizardMatrix`, `WizardMatrixRow`, `GuidedBuildResult` and
  `BuildExplainer` types in `Core/BuildWizard.cs`.
- New `BuildScatterChart` control (cost vs performance, hover + click).
- New `Db.BuildCostHistory` reconstructs a build's cost from `price_points`.
- The dev screenshot walk now captures the Pro map (`34-wizard-pro-results`).

## Tests

1,952 tests pass (was 1,949): Guided returns three labelled tiers, the matrix
returns a strictly increasing Pareto list and target rows, and the explainer
produces why/compatibility/risk copy.
