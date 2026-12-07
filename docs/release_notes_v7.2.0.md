# v7.2.0 - RTX 50 / RX 9000 / Intel Arc, clean case & cooler lists, background AI re-check

Released 2026-12-08.

## New GPU support (78 -> 98 models)

- **NVIDIA GeForce RTX 50**: 5050, 5060, 5060 Ti 8GB, 5060 Ti 16GB, 5070,
  5070 Ti, 5080, 5090.
- **AMD Radeon RX 9000**: 9060 XT 8GB, 9060 XT 16GB, 9070, 9070 XT, 9070 GRE.
- **Intel Arc**: A380, A580, A750, A770 8GB, A770 16GB, B570, B580.

Each model carries strict include patterns, sibling excludes (a 5070 Ti never
feeds the plain 5070; an 8GB card never feeds its 16GB sibling), a GPU-context
requirement for bare Arc model numbers, a search query, VRAM/TDP/bandwidth and
a Time Spy score. The new cards' scores are review-derived estimates (the
catalog's older cards use UL medians); they are used for relative ranking and
pairing, not as a benchmark claim. The Deals page has an **Intel** brand
segment.

## Cases: open-air junk and the empty solid-panel sections

- `CaseAccessoryRx` now catches a bare "open air", "open structure",
  "exposed frame/build", mining/rack frames, wall mounts, "no side panels",
  "case frame", and the "alloy steel gaming case for ATX/Micro/ITX" shape from
  the owner's kick list. Test benches were already rejected; the new patterns
  close the wording gaps that let open-air cases into the mATX section.
- The solid-side-panel series (`case-atx-solid`, `case-matx-solid`) used a
  negated query (`ATX mid tower -glass -tempered -window`) that returned zero
  results on ten live scans. Both the glass and solid series now run the same
  base query, and the local parser routes each listing: explicit
  solid/steel/no-window wording -> solid, glass or unstated -> glass. The
  sections fill from the same results instead of relying on eBay negation.

## CPU coolers

- Laptop/OEM heatsinks are rejected by laptop model names (Satellite, ENVY
  x360, ThinkPad, EliteBook, ...), "genuine"/OEM phrasing, graphics/chipset
  cooling words and part-number-shaped tokens. The old air list was entirely
  "$8 Toshiba Satellite heatsink / CPU cooling fan" pulls.
- A desktop cooler that only says "cooling fan" must also carry a desktop
  marker: a socket, a 120/140 mm fan, heatpipes, a TDP rating or a known cooler
  family (Noctua, Thermalright, Cooler Master, be quiet!, ...).
- The air-cooler search query changed from `CPU (cooler,heatsink)` to
  `CPU cooler`; the old query surfaced the laptop heatsink pool first.
- AIO lists reject custom-loop components (G1/4 fittings, reservoirs, water
  tanks, tubing, coolant, CPU blocks, bare heat exchangers), radiator fan packs
  ("for AIO radiators"), untested/as-is/parts-only units, and radiators with no
  AIO/liquid-cooler noun.

## Motherboards

- RAM-slot parsing handles `4 x DIMM`, `DDR4 4x`, `4-DIMM`,
  `memory slots: 4`, `dual channel` (2) and `quad channel` (4).
- The deep verify tries more eBay aspect names: Number of Memory Slots, Memory
  Slots, RAM Slots, DIMM Slots, Memory Slot(s), Number of RAM Slots, and
  parses non-numeric values such as "4 x DDR4".
- `X99 ... DDR3` is rejected (X99 is DDR4-only).
- `*BOARD ONLY*`, `board only` and `repaired` boards are rejected.
- "Motherboard & CPU" bundles are caught (the `&` form was missing).
- "E3-1200 v5" (a Xeon model) no longer matches the LGA 1200 socket token.
- The "'for <system>' upgrade phrasing" flag no longer fires on motherboard
  listings - "for Intel X399 socket TR4" is compatibility talk, not an
  accessory.

## NVMe Gen4 / Gen5

- NVMe scan groups run four extra queries after the base one:
  `Gen4 NVMe SSD <cap>`, `PCIe 4.0 NVMe SSD <cap>`, `Gen5 NVMe SSD <cap>`,
  `PCIe 5.0 NVMe SSD <cap>`. Results are deduped by item id and routed by the
  existing generation parser, so the Gen5 series no longer depends on a Gen5
  drive happening to be among the 100 cheapest "1TB NVMe SSD" results.
- Known-model table additions: Crucial T705, Samsung 9100 Pro, WD SN8100,
  Corsair MP700, Crucial Legend 970, Sabrent Rocket 5, Seagate FireCuda 540,
  Gen5 12000/14000, plus Platinum P41 and 990 Evo Plus on Gen4.
- Fixed a regex collision: `sn810` (Gen4) matched inside `SN8100` (Gen5),
  making the parser see conflicting generations and reject the drive.

## CPUs

- "Empty box", "Box Only", "packaging only", "retail box only",
  "box and cooler only", "without CPU" and "CPU not included" are rejected.
  The three box-only listings in the owner's kick list had all reached the
  clean list. "Boxed" and "original box" remain allowed.

## Background AI re-check (toggle)

Settings -> AI listing review -> **Re-check scanned listings in the background**.
Off by default. When both AI switches are on:

- a timer (default every 20 minutes) walks the most recent rows of every
  listing seen in the last 30 days, cheapest clean rows first;
- items with an existing AI verdict are skipped (cached verdicts are free);
- each remaining listing gets a **two-pass** review: the normal strict
  classifier, then an adversarial "find the catch" reviewer with the same JSON
  contract;
- both must agree. Two "not the part" answers with confidence >= 0.80 move the
  row into the review queue with an `AI recheck: ...` note; two "is the part"
  answers with confidence >= 0.85 clear a judgment-only flag. A split verdict
  returns confidence 0.49 - below every action threshold - and the listing is
  left for a human;
- nothing is deleted. Every action is written to `ai_recheck_log` with the
  reason, and the original flag is preserved when the action is a demotion.
- Scan-time AI thresholds were raised: promote at 0.85 (was 0.75), demote at
  0.90 (was 0.80).

## Tests

1949 tests pass (was 1885): new coverage for every new GPU family and its
sibling excludes, CPU box-only rejection, laptop/custom-loop cooler rejection,
open-air case rejection, solid-case routing, motherboard slot parsing and
socket fixes, Gen5 model routing and gen-targeted queries, the two-pass AI
verdict merge/split, and the background re-check database methods.
