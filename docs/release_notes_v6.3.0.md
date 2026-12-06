# v6.3.0 - search quality, laptop value columns, chargers and panel/case splits

## Why the prices were 25% over a quick search

The category searches were asking eBay for words that real titles do not use,
then the local filter was flagging or rejecting the cheap survivors. Three
concrete causes, all fixed:

- **The gaming-laptop search required the phrase "gaming laptop".** A Dell G15,
  Omen or Ideapad title that says "RTX 3060" but never says "gaming" never
  returned at all - the cheapest working RTX 3060 machine was invisible. The
  query is now the GPU token alone; the PC Laptops & Netbooks category (177)
  already means "laptop", and accessories/parts machines are rejected locally.
  Live probe after the change: the $512 Dell G15 5511 is now found (it was
  missing before).
- **The monitor search required the word "monitor".** The category id already
  means monitors, so titles such as "24\" FHD 75Hz" were excluded. Dropping the
  word lowered the clean 24" 1080p floor from $40 to $25 and the 27" 1440p floor
  from $79.95 to $79.95 (the $25 ViewSonic is now found).
- **The cooler search required "CPU air cooler" and negated "bracket",
  "backplate", "mounting" and "screws".** Real cooler titles say "mounting
  hardware included" and "bracket for AM4". Those negations are gone; the local
  accessory filter is the gate. The case search likewise no longer requires the
  word "case" or negates screw/thumbscrew wording.

Floors were also lowered to the real market (monitor 24" $35 -> $22, laptop
$150 -> $100, cooler $10 -> $8) and the deep-verify budget now spends its two
clean slots per series on **the cheapest known-shipping listing and the
cheapest unknown-shipping listing**, instead of three calculated-shipping
listings that could eat the whole budget and leave the free-shipping deal
unverified.

## Gaming laptops: the columns you asked for

The laptop list now has dedicated, sortable columns:

- **GPU** - the anchored GPU score (GTX 1080 Ti = 100).
- **CPU** - the CPU score (CGS scale).
- **Pts/$100** - GPU score per $100 of the best live listing's landed total.
  This is the price-to-performance sort, calculated from the GPU score as
  requested.
- **Charger** - "Included", "No - needs 180W barrel 7.4mm", or "? - needs ...".
  The title is parsed for "with charger", "charger included", "no charger",
  "without charger" and the like.

A **Completeness** filter (Complete / Incomplete / All) lets you look at working
machines that are missing RAM, storage, battery or charger. Those listings are
flagged with their state and kept out of the clean price stats; switch to
Incomplete to shop the project machines.

## Laptop chargers are now their own market

The laptop rows say which brick the machine needs (brand + GPU class -> wattage
and connector family: Dell/HP barrel 7.4mm, Lenovo slim tip, MSI/Acer barrel
5.5mm, USB-C for modern machines). A new **Laptop chargers** page scans eBay's
Laptop Power Adapters/Chargers category (31510) at 65/90/120/150/170/180/230/
280/330W, with brand and connector parsed from each title. A laptop that ships
without its charger now points at the exact wattage series to buy.

## Monitors: minor-defect panels are separate

Dead-pixel, scratch and backlight-bleed panels used to sit in the same series as
clean panels (flagged, but mixed into the same price history). Every size/
resolution now has a `-defect` twin series, searched with a defect-specific
query and hidden by default. Tick **Show minor-defect panels** to add them.
"For parts", "not working" and cracked-screen titles are rejected outright.

## CPU coolers: socket detection that actually reads real titles

The old parser only accepted a socket when it had "LGA" or "socket" in front of
it. Real titles write "1700/1200/115X" and "AM4/AM5" with no prefix, so most
coolers looked "universal" and the wizard could pair an AM4 cooler with an Intel
board. The parser now accepts bare socket tokens (outside RPM/mm/W context),
reads slash lists, and the wizard keeps the physical mount-family match. OEM
laptop/server heatsinks (Dell OptiPlex/Latitude/PowerEdge, HP, Lenovo pulls) and
buckle/clip accessories are rejected.

## Cases: glass vs sheet metal, and the stats that matter

- **Glass and solid cases are separate series**: `ATX case` / `mATX case`
  (tempered glass or unstated) and `ATX case (solid side panel)` /
  `mATX case (solid side panel)` (explicit solid/steel/no-window wording).
- **Recorded stats**: largest radiator (mm), maximum GPU length (mm) and CPU
  cooler height clearance (mm) are parsed from the title and, when the title is
  silent, from the item aspects at deep verify.
- **Junk out**: test benches, open-frame/bench cases, "accessories only",
  replacement bezels/lids/power buttons, barebones and whole-PC listings are
  rejected.

## Motherboards: RAM slots, used by the wizard

"4x DDR4", "4 DIMM", "4 memory slots" and "dual channel" now parse into a RAM
slot count. The board pick shows it ("Socket AM4 - 4 RAM slots") and the wizard
will not put a 4-stick kit on a 2-slot board.

## ECC: only LGA 2011 / 2011-3 Xeons

Registered ECC is now allowed only for Xeon parts on LGA 2011 and LGA 2011-3.
The LGA 3647 Scalables are out of the wizard's candidate pool entirely (they
physically require registered memory, which would violate the rule). i7
Extremes on x79/x99, consumer boards and every other socket get normal
unbuffered DIMMs only.

## Also in this release

- Deep-verify target selection is smarter (see above).
- Laptop "PARTS / REPAIR" titles are rejected (a clean $250 parts machine was
  reaching the list).
- Monitor "for parts / not working / cracked screen" titles are rejected.
- The app still launches with the proven multi-file package; the publish script
  verifies the native DLLs are inside the zip.
