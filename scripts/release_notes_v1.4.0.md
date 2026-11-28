# GPUScout v1.4.0 - RAM Tracker, Drives Tracker, Titan X fix, Score/$

Two brand-new trackers join the GPU hunt, a long-standing Titan X mixup is fixed,
and the value metric now reads the way every benchmark site reads it.

## New: RAM Tracker

- 31 series: DDR3 (1066-2133), DDR3 Registered ECC (1066-1866), DDR4 (2133-4000),
  DDR4 Registered ECC (2133-3200) and DDR5 (4800-8000), each tracked by speed.
- The mega list shows the best listing per series ranked by **$/GB**, with single
  sticks, 2-stick kits and 4-stick kits recorded (kit size shown per listing; a
  toggle turns 4-stick kits off entirely).
- The value is speed-weighted exactly as requested: 2.5% of the speed difference
  for DDR3, 5% for DDR4, 7.5% for DDR5 (vs each family's base speed), so a faster
  kit needs slightly fewer dollars per GB to win. Raw $/GB is always shown too.
- Charts track the average $/GB of the lowest 3 clean listings per series.
- Filter by type first, then by speed - same average-of-3 chart, lowest-listing
  mega list as the GPU pages.

## New: Drives Tracker

- 21 buckets: SATA HDD (500GB, 1TB, 2TB, 3TB, 4TB, 6TB), 2.5" SATA SSD, M.2 SATA,
  NVMe Gen3, Gen4 and Gen5 (512GB / 1TB / 2TB each).
- PCIe generation is detected from explicit "Gen4"/"PCIe 5.0"/"4.0 x4" tokens plus
  a built-in table of known SSD models (SN850X = Gen4, 980 = Gen3, P3 Plus = Gen3,
  T700 = Gen5 ...); titles with conflicting tokens are rejected, and an unmarked
  unknown model files under Gen3.
- Rankings are $/GB within each capacity bucket; charts track the average total
  price of the lowest 3 clean listings.

## Same meticulous filtering, now for parts

Built against a corpus of ~2,700 live eBay listings (46 probe queries): box-only,
trays/caddies, PCBs, enclosures, SAS/SCSI/U.2 drives, Apple blade SSDs, SSHDs,
"Windows installed" drives, multi-capacity pick lists, multi-packs, GPUs caught by
DDR queries, motherboards, whole systems, LPDDR, ambiguous speeds, wrong buckets,
scam prices - all rejected. Unknown shipping, untested, as-is, new sellers and
below-median prices land in the review queue, visible but never counted, and the
cheapest listings are deep-verified against their own item page for category and
authoritative shipping cost.

## Titan X split fixed

Plain "Titan X" listings are the **2015 Maxwell card** (Time Spy ~5,900) - the old
catalog filed them under a Pascal entry worth nearly double, which is why a Titan X
was polluting the value ranking. "Titan Xp" and "Titan X (Pascal)" now share one
~10,500-point entry, Maxwell has its own, and stored history recorded under the old
id is cleaned up automatically on first launch.

## Value metric: Score/$

The Deal List now sorts by **Time Spy points per dollar** (higher = better) instead
of $ per 1,000 points - the same direction every benchmark site uses. The filter
box follows ("Min score/$").

## Also in this release

- Scan categories: turn GPUs / RAM / drives on or off in Settings (saves API quota).
- The price chart's y-axis now hugs sub-$1 ($/GB) series properly and labels cents.
- Column layout fixes on the new pages; the GPU Deal List columns are untouched.
- 1,463 test cases (up from ~1,300), including live-API probe tests for RAM and
  drive series that run when eBay credentials are set.

**Upgrade path:** data in `%APPDATA%\GPUScout` survives; Check for Updates swaps
the app in place.
