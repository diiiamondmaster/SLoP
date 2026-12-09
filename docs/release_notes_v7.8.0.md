# v7.8.0 - named small-part categories, audit and cleanup

Released 2026-12-09.

## The new scrape categories are visible

The old navigation entry "Wi-Fi & fans" is now **Small parts & accessories**, and
its category picker names the family of every accessory series:

- **Wi-Fi** - USB dongles and PCIe cards
- **Fans** - 120 mm and 140 mm, ARGB and non-ARGB
- **Thermal paste** - every grams bucket x W/mK tier row
- **Zip ties**
- **Cable extensions** - plain and ARGB
- **RAM heatsinks** - plain and ARGB
- **ARGB controllers with a remote**

The scraped products are no longer hidden behind one generic "accessory" label; the
family is part of the category name in the picker.

## All-source cost history

The build-wizard cost-over-time chart reads store price points as well as eBay.
A build whose cheapest part is a Newegg or AliExpress listing now has a real
historical line instead of a gap or a false eBay-only curve.

## Audit and cleanup

- Removed the unused cooler/case/monitor junk arrays in `PartListingFilter`.
- Removed the obsolete `GameStorageTypes` option (replaced by
  `GameStorageAllowSsd` / `AllowHdd`).
- Removed the unused `ScanAccessories` setting (accessories are local-store only).
- Removed the dead `CableSolidRx` regex and the unused `_maxSticksCombo` field.
- The default GPU and CPU catalogs are built once per process instead of being
  re-deserialized on every `LoadDefault()` call.
- The nav/page titles and the Settings scraping description now describe the
  current store set (no affiliate API, no stale "Wi-Fi only" label).

## Tests

2,025 tests pass, including new tests that every accessory series has a named
category and that store price points feed the build cost history.

## Install

Download `SLoP-v7.8.0-win-x64.zip`, extract it and run `SLoP.exe`. The package
includes the Chromium build the scraper uses; nothing else needs to be installed.
