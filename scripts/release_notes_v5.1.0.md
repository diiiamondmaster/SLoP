# v5.1.0 - RAM backups, form-factor filtering, and honest shipping

The owner's 2026-12-05 scan review: RAM is looking good, but the backup pool is
the point - there should always be a few options with visible $/GB. 32GB DDR4
laptop memory was missing, laptop sticks were leaking into the desktop section,
CAMM modules were leaking into DDR5, and the shipping-inflated total in the list
column was confusing.

## RAM: form factor is filtered by eBay, not by the title

- **Every RAM search now carries eBay's item-aspect filter.** Desktop families
  ask for `Form Factor: DIMM`, laptop families for `Form Factor: SO-DIMM`. A
  laptop pull whose title never says "laptop" or "SODIMM" can no longer land in
  a desktop series, because the item's own aspect says what it is. Reg ECC
  families stay unfiltered - server RDIMM wording does not map cleanly onto the
  aspect.
- **CAMM / CAMM2 is rejected** from DDR5. It is a laptop-only module format,
  not a DIMM or SO-DIMM.

## RAM: the coverage holes are filled

- **25 RAM groups** (20 capacity chunks + 5 targeted hotspot queries). The
  capacity chunks split the cheapest-200 problem - one combined
  `(4GB,8GB,16GB)` query returned 193 4GB sticks and only 2 16GB kits - so each
  family searches 2-3 capacity bands.
- **DDR4 gains three hotspot queries:** `(2x8GB) DDR4 RAM` for the 16GB kit
  hotspot, `(2x16GB) DDR4 RAM` for 32GB kits, and `(64GB) DDR4 RAM`.
- **Laptop DDR4 gains `(32GB) DDR4 SODIMM`**, the missing 32GB laptop option;
  the old `(16GB,32GB)` chunk returned 16GB listings almost exclusively.
- **DDR5 gains `(48GB) DDR5 RAM`** for the 2x24GB kits.

## RAM: backups are the point

- **12 clean + 8 flagged snapshots per series** (was 6 + 5), so the drawer and
  the wizard's part peek always have a pool of fallbacks.
- **A Backups column** on the RAM list shows how many live clean listings the
  last scan left for each series.
- **$/GB is shown on every RAM listing** in the details drawer and in the
  wizard's part peek, next to the item price and the shipping cost.

## Shipping is out of the list column

- The main list's **Best price** column shows the **item price only** for every
  category (GPUs, CPUs, RAM, drives, PSUs, boards).
- **Shipping is broken out per listing** in the details drawer as
  `item price + shipping = total`, where it can be compared. Sorting and the
  recorded averages still use item + shipping, exactly as before.

## Verification

- 1,771 tests passing (from 1,768), including the aspect filter, the hotspot
  queries, CAMM rejection and the 32GB laptop series.
- Live eBay probes confirmed the aspect filter and the hotspot query
  distributions (`scripts/probe_ram_aspects.py`,
  `scripts/probe_ram_formfactor.py`, `scripts/probe_ram_chunks_final.py`).
