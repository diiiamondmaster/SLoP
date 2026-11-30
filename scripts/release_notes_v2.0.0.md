# v2.0.0 - Motherboard tracker

The fifth and final category of the v1.7-v2.0 roadmap. Every CPU socket GPUScout
tracks now has its own motherboard section.

## New: Board list + Board price history

- **One series per tracked socket** - all 11: LGA 1155, 1150, 1200, 1700, 1851,
  2011 (X79), 2011-3 (X99), 3647 (Xeon Scalable), AM4, AM5 and sTR4 (X399). Each
  socket gets its own list page and its own full-page best-of-3 price-history
  chart, exactly like GPUs, RAM, drives, PSUs and CPUs.
- **Socket attribution is chipset-confirmed, never guesswork**: a "Z690", "B550"
  or "X99" token pins the socket (chipsets are unique to sockets), so an X79 board
  never files under X99 and a bare "LGA 2011-3" board beats the generic "2011"
  token. Boards whose title names more than one socket are rejected as ambiguous.
- **Working boards only, and they must have their I/O shield** - the user spec.
  "No I/O shield" / "missing IO shield" rejects at the title level, and the item
  specifics ("I/O Shield: Not Included") reject again at deep verification, so a
  clean title cannot smuggle a shield-less board into the stats.
- **Form factor: ATX and mATX today** (the common cases), with the schema already
  carrying a `form_factor` column so ITX/EATX tracking - and eventually a full
  spec database - can be layered on without another schema break. ITX/EATX boards
  are parsed but filtered out for now.
- **Rejected**: dead/untested/bent-pin boards, Dell/HP/Lenovo OEM and laptop/AIO
  boards, CPU/RAM/GPU combo bundles (price can't be attributed to the board alone),
  accessories (replacement shields, brackets, cables, CMOS batteries, fan kits),
  and refurbished/renewed units.
- **At least 5 live boards collected per scan, 10 kept** in the snapshot pool -
  the roadmap requirement - so there is always a choice of runners-up behind the
  best-of-3 that charts the trend. Click a row to see the pool and open any board
  on eBay.
- Search by brand or listing text, filter by socket; Settings has its own scan
  toggle (a full sweep of all 273 series costs roughly 500 API calls/day at the
  default 4-hour schedule).

## Notes

- `listing_snapshots` gains a `form_factor` column (auto-migrated; old databases
  keep working).
- 34 new motherboard test cases: socket chipset attribution, the 2011/2011-3 overlap,
  I/O-shield title phrasing ("shield not included" vs "with I/O shield"), OEM and
  combo rejection, accessory products, category gates and the form-factor parse.
- Demo mode seeds all 11 socket series so the pages can be browsed without keys.
- Total test suite: 1,567 cases.

## Roadmap complete

v1.7.0 (GPU laptop lockout, RAM capacity rework, drive floors), v1.8.0 (PSU
tracker), v1.9.0 (PassMark CPU tracker), v2.0.0 (motherboard tracker) - all
four releases shipped. Next up (post-reset): another pass on the GPU/RAM
filtering rules based on live-listing feedback.
