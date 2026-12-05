# v6.1.0 - the four new categories actually scan

The owner's 2026-12-05 scan log: every cooler, case, monitor and gaming-laptop
target either returned "no valid listings found" or threw
`NullReferenceException`, while the GPU/RAM/drive/CPU scans kept working. The
v6.0 UI was there, but the search and filter layer behind it was not.

## What was actually broken

1. **The query negations removed the product itself.**
   - Cases negated `-fan -panel -psu -hdd -ssd` - "4 fans", "tempered glass
     side panel" and "PSU shroud" are in almost every real case title.
   - Monitors negated `-stand -cable -power -glass -board` - "with stand",
     "HDMI cable", "power cord" and "glass panel" are normal monitor wording.
   - Coolers negated `-radiator -pump -block -tube -mount -kit` - "240mm
     radiator", "pump" and "mounting hardware" are normal AIO/cooler wording.
   - Laptops negated `-ram -ssd -cpu -gpu -display -screen` - "16GB RAM 512GB
     SSD" is in virtually every gaming-laptop title.
   The negations now contain only unambiguous accessory tokens (lots, brackets,
   thermal paste, cooling pads, shells), and the accessory trade is rejected by
   the local title filter, which can see the whole title.
2. **A `NullReferenceException` in the price sanity check.** Cooler, case,
   monitor and laptop listings went through `Bounds()`, which returned
   `DriveType(typeId)!` - null for those kinds - and crashed the target. They
   now use absolute-dollar sanity bounds.
3. **The monitor parser only understood the word "inch".** `24"`, `24.5"`,
   `24in` and `24-inch` all parsed as size 0, so every monitor was rejected as
   "not a monitor size". Resolution synonyms (QHD/WQHD/FHD/UHD/2160p) and the
   24-25" band were also missing.
4. **The case parser defaulted every unmarked case to ATX**, so the mATX series
   could never be attributed, and open-frame test benches were counted as
   cases.
5. **The laptop filter required a catalog model with every match token** and
   then rejected the title for containing RAM/SSD/CPU/GPU. Nothing survived.

## What v6.1 does

- **Coolers:** `CPU air cooler` (131486) and `240/280/360mm AIO liquid cooler`
  (131503), floors $10/$20, NEW + used conditions. Sockets need `LGA`/`socket`
  in front (`1200RPM` is no longer LGA1200), `115X` is a family, TDP and ARGB
  parse from the title. "Radiator pump no fans", heatsink-only, laptop
  heatsinks, brackets and thermal paste are rejected locally.
- **Cases:** `ATX mid tower case` and `micro ATX case` (42014), floors $20/$18.
  Form factor is parsed in priority order (E-ATX / ITX / mATX / ATX), unknown
  stays unknown (the ATX series flags it, the mATX series rejects it), and
  3.5"/2.5" bays, tempered glass, fan count and ARGB fans are listing
  attributes. Front/side panels, slot covers, dust filters, fan packs and
  open-frame test benches are rejected.
- **Monitors:** 15 series (3 size bands x 3 resolutions + 6 OLED trackers),
  floors $35/$45/$55 and $120 for OLED. The 24-25" band is one search
  (`(24,24.5,25) inch`), resolutions ride OR groups
  (`(1440p,QHD,WQHD)`), refresh/panel/no-stand/scratch/dead-pixel are listing
  attributes, and multi-size listings ("22/23/24 inch") are rejected.
- **Gaming laptops:** 17 GPU-family searches (GTX 1650/1660 Ti, RTX
  2060/2070/2080, 3050/3060/3070/3070 Ti, 4050/4060/4070/4080, 5060/5070/5080,
  RX 6600M), $150 floor. A title that names a catalog line lands in that model;
  anything else lands in the GPU family's generic series, so a search never
  comes back empty because the exact line is missing. A CPU mismatch routes to
  the generic series instead of the wrong model. "No RAM/SSD/OS/charger/
  battery" states (including slash lists like "No RAM/SSD/OS/Batt") are parsed
  and flagged; accessory and for-parts titles are rejected.
- **Wizard:** the cooler pick now respects the cooler class's TDP ceiling and
  socket family (LGA115X covers 1150/1151/1155/1156), the monitor pick warns
  when the refresh rate is not stated, and the case pick still requires the
  case to fit the board.
- **List pages:** laptop rows sort by GPU points per $100 and show the GPU
  score, CPU and state; monitor rows show inches/Hz/panel/resolution plus
  no-stand and cosmetic-wear notes; the free-text search also matches the
  listing attributes (type "AM5", "165Hz", "OLED").

## Verification

- 1,815 tests passing (1,771 before, +44 new covering the query layer, the
  four parsers, the filter gates and the regression cases).
- Live probe against the production Browse API (2026-12-05): air cooler 52
  clean / 1 flagged, AIO 240 54 clean, AIO 360 54 clean, ATX case 49 clean,
  mATX case 40 clean, 24" 1080p 42 clean, 27" 1440p 49 clean, 27" 1440p OLED
  8 clean, 32" 4K 36 clean, RTX 3060 laptops 58 clean, RTX 4050 44 clean,
  RTX 5070 20 clean.
- End-to-end production scan through `ScanService` (search -> filter -> deep
  verify -> price points): 10 targets, 10 ok, 0 empty, 0 errors, with a price
  point written for every category including OLED and both laptop families.

## Quota

The new categories add 4 cooler searches, 2 case searches, 15 monitor searches
and 17 laptop searches to a full sweep - about 38 searches, under 10% of the
5,000-call daily budget, with the existing per-scan verification cap (160 item
calls) unchanged.
