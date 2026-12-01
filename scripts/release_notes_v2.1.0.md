# v2.1.0 - Filter overhaul (second pass) + eBay API quota management

Two fixes the roadmap promised after v2.0: every category's filter re-validated
against a real scanned database, and the API budget turned into a managed resource.

## A. Filter fixes (validated by replaying a real v2.0 scan database)

Every rule below maps to a listing that actually leaked into a clean list.

- **Registered ECC is back** (user request - v1.7 removed it entirely, which was
  wrong): **DDR3 Reg ECC 4/8/16GB, DDR4 Reg ECC 8/16/32/64GB and DDR5 Reg ECC
  16/32/64GB** are tracked as their own series. ECC wording (`ECC`,
  `PC4-21300R`-style speed codes), seller shorthands (`D-R`, `Reg Memory`,
  `RDIMM`) and server part-number prefixes (Samsung **M393**, Hynix
  **HMT4xGR**) now **route** listings to the registered sections instead of
  polluting the consumer buckets (or vanishing). Unbuffered ECC ("ECC UDIMM",
  `PC4-21300E`) belongs to neither side and is the only RAM rejected outright.
  Replay proof: an HP "D-R x4 ... Reg Memory" pull was anchoring consumer
  DDR3-8GB at $9.79; a Samsung M393 32GB kit sat in consumer DDR4-32GB.
- **SATA buckets stay SATA**: NL-SAS / near-line drives ("Dell 4TB 7.2K NLSAS")
  are rejected alongside regular SAS. The replay's rank-1 4TB HDD data point was
  an NLSAS pull.
- **Drive health matters**: listings that state a health percentage below 40%
  ("39% Health") or use bad-health wording are rejected as too worn to price;
  40-70% stays visible but out of the stats. Laptop-size 2.5" HDDs in the 3.5"
  buckets are flagged.
- **PCIe generations can no longer be hijacked by laptop names**: "X1 Carbon
  Gen 5" is the laptop's generation - PCIe gen tokens now require storage
  context ("PCIe Gen4", "5.0 x4", "Gen4 x4", "NVMe Gen3"). A $155 Gen3 pull
  was anchoring the Gen5 bucket before.
- **Pick-list leak closed (GPUs)**: "RTX 3060 3080 3070" in one title is now
  correctly three model mentions - the pick-list gate rejects it instead of
  recording the soup as a single 3080. The old +/-2-character slop merged all
  adjacent mentions into one "reference" and let the listing pass clean.
- **CPU lots and system listings out**: "matching pair", "lot of 2", "4x",
  "no processor included" now reject. "Tray CPU"/"OEM chip"/"pulled" flags were
  removed - a tray pull is the same working silicon and the flags excluded
  ~36 listings per scan for no reason.
- **Motherboard combos caught by component NAME**: "+ Celeron G1820",
  "with Intel Xeon E5-2687V2", "w/ CPU i3-2100" reject (the old pattern only
  knew the literal words cpu/ram/psu). OEM additions: ThinkServer/ThinkSystem,
  Shuttle XPC, Oracle x-series, HPE ProLiant/Dell PowerEdge system boards.
  "DEFECTIVE", "missing pin" and RAM listings wearing board names ("32GB ...
  for Asus P9X79 WS") reject too. Spec phrasing ("8*DDR3 64G", "Core i7 V3V4
  supported") deliberately passes - that is a board describing itself.
- **Dell mobile-GPU modules out of the GPU lists** ("DGFF", "Precision 7670
  mobile workstation RTX 3080 Ti"), plus shroud-damage and repaired-fan
  wording.
- **RAM oddities**: Intel Optane / DCPMM persistent-memory modules rejected
  (they are not RAM and dragged DDR4-128GB down ~3x); OS-preinstalled drives
  ("Win 10/11 Pro") rejected by their shorthand forms too.
- **PSU filtering is untouched** - it was already good.

The corpus grew to 1,338 hand-labeled live listings and the test suite to
1,579 cases; **docs/FILTERING.md** now documents the five-layer framework and
the empirical validation loop (replay a real database, eyeball every verdict,
every rejection rule must cite a listing that actually leaked) for adding
future categories.

## B. eBay API quota management

The verified numbers (eBay "API Call Limits" documentation): **5,000 calls per
day per application** on the default keyset, **up to 10% of the daily limit
within any hour** (the burst cap that a day of dev/testing can blow through in
minutes), reset at **US-Pacific midnight**, raiseable via eBay's free
Application Growth Check.

- **Quota-paced scheduling is the new default**: the remaining budget is
  divided evenly over the remaining quota-day - `scansLeft = budget / scanCost`,
  `next = now + (reset - now) / scansLeft` - re-evaluated every 20 seconds, so
  it self-corrects around manual scans. **Default target: 80%** of the daily
  limit (recommended band 75-85%), leaving roughly two full manual scans of
  headroom.
- **Per-scan cost is predicted, not guessed**: the median of the last five
  finished scans (each run now records its actual call count in the database);
  first-day estimate from the enabled model/series count.
- **Every call counts, everywhere**: search pages, single-item verifications,
  variation-group expansions, retries, and the Settings-page Test Connection all
  funnel into one tracker persisted in the database - a restart (or a second
  copy of the app) never loses count.
- **In-scan pacing**: a cold-cache scan that would blow the hourly burst cap
  pauses between models until the rolling hour drains, instead of collecting
  HTTP 429s (which burn quota twice). When the day budget is spent, a scan in
  flight stops early with a log note.
- **Pause switch on the Scan page**: "Scheduled scans on/paused" - paused means
  nothing fires automatically and the whole quota stays available for manual
  scanning and testing.
- **Scan page quota panel**: live usage bar (calls today / limit / last hour),
  reset countdown, pacing summary, the 50-95% target slider and the daily-limit
  field (for post-growth-check keysets). The legacy fixed-times schedule mode
  is still available next to it.

Full documentation: **docs/API_QUOTA.md**.
