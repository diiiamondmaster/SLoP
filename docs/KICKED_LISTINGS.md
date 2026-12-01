# Kicked listings (kicked.db)

The **Kick** button next to every listing (GPU deals drawer, RAM/drive/PSU/board
list drawers, CPU list drawer) is the owner's manual override for listings the
filters should have caught but didn't - or that are simply bad deals the user wants
gone ("add a feature to manually kick a listing, so that it is removed from both the
calculations, and the list, and put into a database that I can package and upload
so [the maintainer] can analyze them later to fix").

## What a kick does

1. **Recorded** in `kicked.db` - its own SQLite file in the data folder
   (`%APPDATA%\GPUScout\kicked.db`; the demo mode uses its separate demo folder),
   deliberately separate from the main price database so it can be shared on its
   own, without any price history or settings.
2. **Removed everywhere** in the main database: every snapshot row for that item
   (any category, any scan) and every price point whose lowest listing it anchored.
   The next scan re-records those series from clean listings only.
3. **Skipped forever**: scans consult the kicked set before judging a listing, so a
   kicked item is never searched, recorded, counted or shown again.

Clearing the list (Settings -> Data -> "Clear kicked list") makes future scans see
those items again; nothing else changes.

## Packaging it for analysis

The file is standalone SQLite. Zip it and upload it alongside a bug report - no
other file is needed (no personal data, no settings, no credentials are stored):

```
kicked_listings(item_id TEXT PRIMARY KEY, model_id, model_name, category,
  title, url, price, ship, total, seller, condition, end_time,
  lot_count, flag, capacity_gb, sticks, speed_mt, per_gb, form_factor,
  kick_reason, kicked_at_utc, app_version)
```

Every row carries the full listing as the scan saw it - including the review-flag
reason (`flag`, empty when the scan judged it clean) and the category/series it
appeared under - so offline analysis can replay exactly what the filter rules let
through and tighten them. `docs/FILTERING.md` describes the filter framework those
verdicts come from; the empirical-validation loop section there is the intended
consumer of this file.
