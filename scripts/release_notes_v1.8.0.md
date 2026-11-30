# v1.8.0 - PSU tracker

**Live-API validated**: the brand gate, wattage attribution, cable rules and drop-down
expansion were all verified against real "650W/850W ATX power supply" search results
before shipping.

## New: PSU list + PSU price history

- **Ten common wattage buckets**: 400 / 450 / 500 / 550 / 600 / 650 / 750 / 850 / 1000 /
  1200W - each its own series with a full-page price-history chart (best-of-3 trend,
  dollars, like every other category).
- **Reliability gate = name-brand allow-list** (22 brands: Corsair, EVGA, Seasonic,
  be quiet!, Thermaltake, Cooler Master, SilverStone, FSP, XFX, NZXT, Antec, Phanteks,
  Fractal, Lian Li, Super Flower, Enermax, ASUS, Gigabyte, MSI, ARCTIC, Rosewill).
  Anything else - Cisco/Delta/AcBel server-switch supplies, HP/Dell proprietary units,
  GAMEMAX/OMEGA no-names - is rejected outright.
- **Working ones only**: untested units are a REJECT for PSUs (a bad PSU can take the
  whole build with it); dead/blown/burnt units and for-parts listings never show.
- **No modular-without-cables**: "fully modular - no cables included" / "cables not
  included" are rejected (replacement OEM cable sets cost as much as the unit);
  "with cables" and non-modular units pass.
- **No accessory products**: modular cable kits, replacement fans, dust covers/grills.
- **SFX / TFX / Flex ATX / redundant server form factors rejected** (unstated form
  factor - most listings - passes).
- **Multi-wattage "drop-down" listings** ("650W 750W 850W - choose") expand into
  per-selection items with their own prices, exactly like RAM/drive variations.
- Sanity floor: a name-brand 650W unit must be within $0.02-$1.20 per watt.

## Other

- The drop-down detection signal was made explicit (`IsVariantCandidate`) - PSU
  listings legitimately carry no capacity, so the old capacity-based signal would
  have misfiled every clean PSU as a variation candidate (caught by the live probe
  before it ever shipped).
- New scan toggle in Settings (PSUs, on by default); PSU nav section with list +
  history pages.
- 1,486 tests pass (14 new PSU filter tests).
