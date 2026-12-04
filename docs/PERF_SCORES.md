# Performance scores - the linear mid-range-anchored scales (v3.3)

This is the design home for how GPUScout scores hardware. Both scales are anchored
to a ubiquitous mid-range standard equal to **100.0** with **no upper ceiling**: 100 =
mainstream baseline, 200 = twice it, 50 = half of it. New hardware simply climbs
higher (300, 600, 1000+) without any historical score ever needing recalculation.

- **GPU anchor:** GTX 1080 Ti - Time Spy graphics 9,965 + Steel Nomad graphics 2,225.
- **CPU anchor:** AMD Ryzen 5 3600 - PassMark ST 2,580 / MT 17,800, 6 cores, 32 MB L3,
  DDR4. Both CPU scores (gaming and multi-tasking) use the same anchor.

The scores measure pure hardware capability, independent of resolution, game settings
and price. Budget allocation, CPU/GPU pairing and bottleneck math live in the Build
Wizard (never here), so the catalog never needs altering when those tools change.

The code is `src/GPUScout/Core/PerfScores.cs`; the tests that pin the reference
outputs are `tests/GPUScout.Tests/V33Tests.cs`.

## GPU score - the dynamic sigmoid blend

No single synthetic benchmark measures GPUs accurately across a 50x performance
spread (GT 1030 to RTX 4090):

- Heavy 4K tests (**3DMark Steel Nomad**) choke on 2-4GB VRAM buffers and narrow
  memory buses, artificially crushing entry-level cards below their real 1080p speed.
- Lighter 1440p tests (**3DMark Time Spy graphics**) hit engine/geometry/overhead
  ceilings on flagships, compressing top-end scores.

The score hands authority from Time Spy to Steel Nomad with a logistic sigmoid:

```
Norm_TS = (TS / 9965) * 100          # GTX 1080 Ti anchors both norms at 100
Norm_SN = (SN / 2225) * 100
W_SN    = 1 / (1 + exp(-0.03 * (Norm_TS - 100)))    # k = 0.03: exact 50/50 at the anchor
Score   = Norm_TS ^ (1 - W_SN) * Norm_SN ^ W_SN     # weighted geometric mean
```

**Zero-trap guard:** if Steel Nomad is null/<= 0/invalid, the score is `Norm_TS`
alone. Legacy DX11 / 2GB cards (GT 1030) have no SN median at all; without the guard,
`0^W_SN` would collapse a valid budget card to 0.

How it behaves across the range (verified outputs):

| Tier | Card | W_SN | Score |
| --- | --- | --- | --- |
| Ultra-low | GT 1030 (TS only) | 0.065 | ~11 |
| Budget 1080p | GTX 1060 6GB | 0.15 | ~41 |
| Anchor | GTX 1080 Ti / RTX 3060 12GB | 0.50 | 100 |
| High-end 1440p | RTX 3080 | 0.91 | ~198 |
| Flagship | RTX 4090 | 1.000 | ~415 |

## CPU Combined Gaming Score (CGS)

Gaming is governed by two distinct physical behaviors:

- **Average FPS (Throughput):** raw speed + multi-core thread capacity.
- **1% lows / frame-time consistency (Consistency):** single-thread responsiveness
  and how much game data fits in the last-level cache (L3/L2 - the 3D V-Cache effect).

```
ST_rel = ST / 2580                          # normalize PassMark inputs FIRST
MT_rel = sqrt(MT / 17800)                   # sqrt compresses 16C-vs-8C scaling
PR     = MT / ST;  PF = clamp(PR / 5, 0.70, 1.00)     # parallelism gate
T_L3m  = min(1.18, 1 + 0.05 * log2(1 + LLC/Cores))    # throughput cache effect
C_L3m  = min(1.36, 1 + 0.11 * log2(1 + LLC/Cores))    # consistency cache effect
Mem    = 1.01 on DDR5-only platforms, else 1.00
CCD    = 0.97 when >1 chiplet AND >8 cores (cross-CCD latency), else 1.00

T_raw  = (0.45*ST_rel + 0.55*MT_rel) * PF * T_L3m * Mem * CCD
C_raw  = (0.75*ST_rel + 0.25*MT_rel) * PF * C_L3m * Mem * CCD
CGS    = 100 * (0.50 * T_raw/T_ref + 0.50 * C_raw/C_ref)
```

- **Parallelism gate:** legacy 2-core/4-core chips with decent single-thread speed
  still choke when modern engines spawn background threads - E3-1230 v5 (PR 3.62)
  is gated to PF 0.72 and lands at ~52 despite solid ST.
- **ST missing = the model is excluded entirely** (score 0, never ranked).
- **MT missing:** PF = 1.0, flagged low-confidence.
- **LLC missing:** both cache multipliers 1.0, flagged low-confidence.
- **Hybrid Intel parts (12th gen+):** Cores = physical P+E count.
- **Dual-capable DDR4/DDR5 platforms (12th-14th gen):** Mem = 1.00 - the common
  used-market pairing - while DDR5-only platforms (AM5, LGA 1851) take the 1.01.

Verified reference outputs (the anchor's catalog PassMark values drift the anchor
itself to 99.3/99.1 - PassMark updates its charts continuously; the constants stay):

| CPU | CGS | MTS |
| --- | --- | --- |
| Ryzen 5 3600 (anchor) | ~100 | ~100 |
| Ryzen 7 9800X3D | ~172 | ~214 |
| Xeon E5-2680 v4 (14C) | 79.4 | ~92 |
| Ryzen 5 1600 | 77.0 | ~71 |
| Xeon E5-2670 v2 (10C) | 65.4 | ~63 |
| Xeon E3-1230 v5 (4C, gated) | 52.3 | ~53 |

## CPU Multi-Tasking Score (MTS)

Rendering, encoding and workstation loads scale with total core throughput - no
cache heuristics, no parallelism gate. The same 3600 = 100 anchor lets you read the
two columns against each other: `CGS > MTS` = a gaming chip, `MTS > CGS` = a
productivity chip (a 22-core E5-2699 v4 towers in MTS over its own CGS).

```
MTS = 100 * (0.80 * MT/17800 + 0.20 * ST/2580)
```

## The catalog data and where it comes from

- **Time Spy graphics:** the existing curated values (docs/TIME_SPY.md - 3DMark
  global averages, ratio-checked consensus for post-2022 cards).
- **Steel Nomad graphics:** the **official UL Solutions medians** from
  benchmarks.ul.com (the "3DMark Steel Nomad DX12 Graphics Score" on each GPU's
  review page), fetched 2026-12-04 via `scripts/fetch_steel_nomad.py`. 69 of 78
  models carry one. Merge policy:
  - UL publishes one page per base model. VRAM variants within ~6% Time Spy of each
    other share the family median (RX 570 4/8GB, RX 580 4/8GB, RX 5500 XT 4/8GB,
    RTX 3080 10/12GB).
  - Cut-down variants well below the family median get **0 = no median** (GTX 1060
    3GB, RTX 3050 6GB, RTX 3060 8GB) - applying the family's 8GB/12GB median to a
    cut-down chip would overrate it.
  - Models with no UL page or no published SN median (GT 1030, Titan X Maxwell,
    GTX 1630, both RTX 4060 Tis, RX 6400) score on Time Spy alone per the zero-trap
    guard. As 3DMark's SN pool fills, the medians can be added without touching the
    formula.
- **CPU spec columns** (cores, L3, memory type, TDP, CCD count): Intel ARK / AMD
  product pages, cross-checked against cpubenchmark.net - the same fact-check
  standard as the v3.2 catalog pass. TDP on 12th-14th gen Intel and Arrow Lake is
  the maximum turbo power (PL2/MTP), which is what the wizard's PSU sizing needs.

## One documented deviation from the owner's score sheet

The sheet states CGS normalizers `T_ref = 1.188 / C_ref = 1.377`, but those two
numbers are not the anchor's own raw sub-scores under the sheet's formula
(LLC 32MB / 6 cores gives T_raw = 1.1332, C_raw = 1.2930). Normalizing by the sheet's
constants drifts the Ryzen 5 3600 to 94.7 and breaks the "3600 = 100" anchor that
the whole scale's meaning rests on. `PerfScores.cs` therefore **derives the
normalizers from the anchor's reference inputs** (same formula, pinned at exactly
100.0), which also reproduces the sheet's own reference outputs to the decimal
(E3-1230 v5 = 52.3, E5-2680 v4 = 79.4, Ryzen 5 1600 = 77.0, E5-2670 v2 = 65.4).
The sheet's flagship-tier claims (7800X3D ~167, 12400F ~124-126) are not reachable
by any ST/MT-anchored linear formula and are treated as aspirational copy.

## Where the scores surface in the app

- **GPU list (Deals):** the Score column (anchored score), Score/$ (score per
  dollar of the trend average - the default sort), Time Spy as the raw secondary
  column, and a Score min filter. Every performance header carries a small **?**
  explanation button with the metric's user-facing copy.
- **CPU list:** Gaming (CGS), Work (MTS), Gaming/$ (default sort), Min gaming
  filter; PassMark multi/single stay as raw secondary columns; the details pane
  shows the spec breakdown (cores / LLC / memory / TDP).
- **Build wizard (v4.0):** the pairing engine consumes the same scores - never
  re-derives them.
