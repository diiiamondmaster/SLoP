# v3.0.0 - the eBay-native search revamp

The owner's round-5 report, distilled: *"You are not going to write a better filter
than eBay writes on its own API, ever."* This release moves the filtering onto
eBay's side first. **docs/SEARCH_METHODOLOGY.md** is the new design home for the
whole search methodology and the cookbook for future filters.

## The eBay-side search layer (all categories)

- **Category restriction** on every search: GPUs -> Graphics/Video Cards (27386),
  RAM -> Computer Memory (RAM) (170083), SSDs -> 175669, HDDs -> 56083,
  PSUs -> 42017, motherboards -> 1244, CPUs -> 164. Receivers, LEGO sets,
  PC2-6400 memory and PC desktops never enter a GPU search's result slots again.
- **Keyword-operator exclusions** per category (`-(broken,bracket,read,...)`) -
  single unambiguous tokens only; every phrase and ambiguous word stays local
  (the safety rules are documented in SEARCH_METHODOLOGY.md).
- **OR groups**: the PSU brand allow-list rides in the query; RAM fast-bucket
  searches are one query per family.
- Defensive fallback ladder for HTTP 400s (condition ids -> exclude filter ->
  category restriction), never a lost scan.

## RAM (the owner's requested shape)

- **Speed is a BUCKET**: standard / fast per family (DDR4 at 2933/3000, DDR5 at
  5600/6000, DDR3 at 1866). Entries read **"DDR4 64GB (4x16) fast"** - capacity
  first, kit composition in parentheses; every listing shows its exact MT/s.
- One base search per (family x per-stick) + **one OR-grouped fast-bucket gap
  search** ("(3000,3200,3600,4000) 8GB DDR4 RAM") - the ~134 per-speed gap
  searches of v2.4 collapse into ~26.
- SODIMM routing now reads OEM part numbers (Samsung M471*, Hynix ..S6, Crucial
  CT..G4S, HMT..S6) - the kicked laptop pulls whose titles had no laptop word.

## Storage

- All NVMe generations are ONE type with a **PCIe-gen filter** (Gen3/4/5 parsed
  from the title or the known-model table).
- HDD **era badges** (best effort: "c.2012-2016" for Ultrastar 7K4000 families,
  WD Caviar codes and other well-known model families).

## PSUs

- Brand OR-group in the query (single-token spellings; the multi-word brands stay
  local), **modular type (full/semi/non) is a filter**.
- **"UNIT ONLY" / "NO CABLES" / "No Cords Included" / "(Missing Cables)" reject**
  - each phrasing was a hand-kicked listing before.

## Motherboards

- **x79/x99 include NEW-condition listings** (the new Chinese-board market);
  every other socket stays used-only.

## The shipping fix (the local-pickup report)

4,397 good listings in the owner's database sat in the review queue purely because
the search endpoint exposed no shipping cost. Unknown shipping is no longer a
flag: those listings are clean, visible rows with a `+?ship` marker, the
deep-verify pass resolves shipping for every unknown (budget-capped, cached per
item forever), and only known-shipping listings enter the statistics.

## Data migration (automatic)

The epoch-8 migration remaps old RAM series ids to the bucket ids and merges the
NVMe gen types, summing scan accounting for collapsed targets - verified against
the owner's real database (69 old RAM ids -> 38 bucket ids, 9 NVMe gen types -> 4
merged, zero leftovers, once-only).

## Tests

1,658 cases green (49 new for v3.0: the search-spec builders, bucket attribution
and labels, the SODIMM part-number routing, PSU cable/modular rules, NVMe gen
attributes, x79/x99 new-condition acceptance, the shipping-visible semantics,
and the database migration - including the collision-merge case).
