# GPUScout v1.5.0 - full UI redesign, searchable lists, $/TB

## The entire app got a redesign

Every page was rebuilt around the same anatomy - toolbar, summary strip,
content, details drawer - with a proper design system behind it:

- **New navigation rail** with icons and sections: GPU, Memory, Storage,
  System - and **reserved sections for the upcoming CPU and PSU trackers**
  (visible but disabled, so the layout is settled before they ship).
- **Page header** now carries the page title, a live one-line market summary,
  scan status with inline progress, and the primary Scan Now action. The rail
  footer shows last/next scan at a glance.
- Consistent dark theme: deeper background, layered surfaces, one accent
  color used sparingly, tabular numerals right-aligned in tables, hover and
  selection states everywhere, labeled filters instead of bare min/max boxes.
- Charts got a high-contrast 12-color palette, decluttered end-of-line value
  labels, and legend chips that double as show/hide toggles.
- Fixed a real Avalonia gotcha: the Fluent DataGrid header template reserves
  32px for the sort arrow next to every label, which was starving narrow
  columns ("TDP" rendered as "T"). Overridden to the arrow's actual width.

## RAM and drives: searchable, filterable, $/TB

- Both trackers now have **searchable, filterable lists** matching the GPU
  Deal List: free-text search across series, brand and listing titles; type,
  speed/capacity, kit-size (RAM) and max $/TB filters; live summary strip
  with the current best value.
- **The value metric is now $/TB** (1 TB = 1000 GB) everywhere - lists,
  charts and details. RAM values stay speed-weighted (DDR3 +2.5%, DDR4 +5%,
  DDR5 +7.5% of the relative speed gain); stored history stays $/GB
  internally so nothing is migrated or lost.
- **256GB tier added** for SATA SSDs, M.2 SATA, NVMe Gen3 and Gen4.
  NVMe Gen5 deliberately keeps starting at 512GB - no 256GB Gen5 drive
  exists, and an always-empty bucket is noise.
- Table columns relabeled for clarity (Best deal / Trend avg / Listings /
  Last seen), numerics right-aligned, tooltips on the cryptic ones.

## Also

- Scan & activity page: the two cards sit side by side (the schedule card
  was overlapping the run card), the active schedule preset is highlighted,
  and the log always has startup content plus an empty-state watermark.
- Settings: helper texts wrap instead of clipping, category counts are
  computed from the live catalog (78 GPU models / 31 RAM series / 25 drive
  buckets), save actions show a timestamped confirmation.
- The app logs its startup (version, mode, database stats) so the activity
  log is never mysteriously empty.
- 1,465 tests passing (new: 256GB tier queries and bucket matching, $/TB
  conversion).
