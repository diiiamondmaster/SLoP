# SLoP - SMART goals cut from the audit

Written 2026-12-10 from the findings in `findings/` (216 findings: C1-C9 and P1-P10 in 01, PR-1..9 in 02,
DOC-01..82 in 10, T-01..24 in 11, UI-01..54 in 12, S-01..28 in 13).

## Rules for every goal

- "Time bound" means: no clock limit per goal, but every goal ends with a commit pushed to the
  `ai-worklog` branch of `diiiamondmaster/SLoP`, so a stopped run resumes at the last finished goal.
  `main` receives only finished, fully tested code.
- A finding written by a helper pass (files 10-13) is a LEAD until I have re-read the quoted code
  myself. Order of work is always: re-read the code at the cited line, confirm, fix, add a test.
- The owner's own filter doctrine applies to every filter change (docs/FILTERING.md:416, 475-476;
  docs/SEARCH_METHODOLOGY.md:90): "a missing price always beats a wrong one"; "A filter that hides
  real products is worse than one that leaks junk - rejection rules must cite a listing that actually
  leaked"; "Never exclude a word that a good listing could legitimately contain." Every new or
  changed rule gets a regression test with the real title it was written for.
- Target release for all of this: v7.9.0 (new categories + fixes), published by the procedure in
  `scripts/publish_v780.sh` (copy it to `publish_v790.sh`), keeping exactly one live release.

## Baseline (untouched v7.8.0, commit 88e79cb)

- Full test suite: 2,025 tests. Run 1: 2,024 passed, 1 failed
  (`PartPipelineTests.MultiVariation_Listing_Is_Rejected_Not_Expanded`); run 2: 2,025 passed.
  The suite is green with one intermittent test (goal B3).
- Toolchain: .NET SDK 8.0.428 at `/home/z/my-project/tools/dotnet` (see PROGRESS.md for the run commands).
- Blocker: the owner's real app-data zip (storage.to) could not be downloaded - the host's
  "Verify you are human" check refuses automated browsers. Until the owner supplies the zip another
  way, real-listing evidence comes from the test corpora and the release package.

## Phase A - finish the examination (nothing in B-F may skip this)

| ID | Goal | Done when |
| --- | --- | --- |
| A1 | Read and note findings for the files no pass has covered yet: `Core/ListingFilter.cs`, `Core/CpuListingFilter.cs`, `Core/MoboParser.cs`, `Core/EbayClient.cs`, all of `Core/ScanService.cs`, `Core/Scraping/*` (SeriesMapper, LocalScrapeService, NeweggScraper, AliExpressScraper, ScrapeBrowser, ScrapePlan, ScrapedListing, LocalScrapeScheduler), all of `Core/Db.cs`, `Core/BuildWizard.cs`, `Core/ScanPlanner.cs`, the four catalog loader classes. | Findings files `03_...` to `08_...` exist with file:line evidence for every row; PROGRESS.md lists them. |
| A2 | Check the catalog data for quality: `gpu_catalog.json` (98 models), `cpu_catalog.json` (173), `laptop_catalog.json`: duplicate ids, missing or zero fields, models that are popular on used markets but absent, stale MSRPs, scores that disagree with `docs/PERF_SCORES.md`. | A script under `scripts/` prints every anomaly; a findings file records each one with the JSON path. |
| A3 | Build a labelled corpus for parts (RAM, drives, PSUs, boards, coolers, cases, monitors, laptops, chargers) in the same shape as `realworld_corpus.json`, from the titles already in the test files and the HTML fixtures (T-17). | At least 300 labelled part titles replay through the real filter in one theory; every row passes. |
| A4 | Get the owner's real app data. | The zip is available in the workspace (owner attaches it to the chat or puts it on GitHub); then mine the real `listing_snapshots`, `price_points` and `kicked.db` for junk that passed and real deals that were rejected, and record findings. |

## Phase B - reliability: a recorded price is a real, live, clean deal

| ID | Goal | Findings | Done when |
| --- | --- | --- | --- |
| B1 | The AI reviewer can never override the deterministic price-safety flags, and its verdicts are not frozen. | S-01, S-02, S-03, S-07, S-13, S-22, S-24 | Tests prove: a listing flagged for scam floor, market median or seller feedback stays flagged whatever the AI says; the verdict cache key contains model id and prompt version; a split verdict does not block later demotion; scan and background paths share one threshold table; cached verdicts do not use the per-scan budget; the engine restarts when it has died and stops when AI is switched off. |
| B2 | The below-market flag works for drives. | T-18 | A drive priced at 20% of its series median is flagged; the helper at ScanService.cs:912-917 returns the median it just computed. |
| B3 | The intermittent test is fixed and the test doubles are hardened. | T-01, T-02, T-03, T-04, T-05, T-06, T-08, T-09 | The variation test reaches the variation gate (asserts exactly one item fetch); scans in tests sweep only the category under test; the eBay token request retries once like searches do; mock servers survive a failed accept, send Content-Length and bind port 0; test databases are deleted. Five consecutive full runs: 2,025+ passed, 0 failed. |
| B4 | The scheduler spends the daily quota as the settings promise. | S-04, S-05, S-06, S-10, S-11, S-12, S-17, S-18, S-28 | Tests prove: "daily budget spent" is logged once per quota day; the cost estimate uses whole, finished scans only; a scheduled scan stops at the configured target fraction; the tray "Run scan now" counts as manual; a priority partial runs when the remaining budget cannot fit a full scan; a 429 with eBay's daily-limit code pauses scans until the quota reset; the start-up scan obeys the staleness settings (or those two dead settings are removed from Settings). |
| B5 | Settings cannot be lost silently. | S-09, S-27, UI-25 | A test corrupts `settings.json` and the last good copy is restored with a log line; saves are atomic (temp file + replace) and safe from two threads; number boxes are parsed with the invariant culture and an invalid entry is shown in red instead of being replaced by a default. |
| B6 | The updater refuses a damaged package and cannot leave a broken install. | S-08, UI-34 | The release publishes a SHA-256 for the zip and the updater checks it before extracting; an unreadable package version fails the check; the pre-update backup checkpoints the database first; a failed copy keeps a rollback copy and shows a message on screen; the "rate limit" hint appears only for HTTP 403/429. |
| B7 | Kicking behaves the same everywhere and can always be undone. | S-15, UI-06, UI-09, UI-23 | The CPU page opens the same reason dialog; "Undo last kick" exists on every list page and survives a restart; an older kick row is really deleted on unkick; the kicked-id set is thread-safe; kicking one deal alert removes only that alert and records the real shipping and condition; "Clear kicked list" asks for a second click. |
| B8 | Deal alerts are right and reachable. | S-14, UI-13 | The baseline only follows the market down; a price cut on the same item alerts; AI-promoted listings cannot raise an alert; lists can sort or badge "new since last scan" and "price dropped". |
| B9 | "Live" means live. | UI-05, UI-53 | "Has live listing" keeps only models with at least one unended listing; end times are parsed with the invariant culture. |
| B10 | App data stops growing without limit. | S-16, S-20, S-21, S-23 | Logs older than 30 days are pruned at start-up; the thumbnail cache is capped; model files no longer selected are deleted after a successful switch; old update packages and backups are kept for the last 3 only; snapshots older than the chart horizon are pruned; the legacy-folder copy runs once; shutdown cancels a running scan. |
| B11 | Part-filter defects that mis-flag or drop real deals. | P1, P2, P5, P6, P7, P8, P9, P10 | "Read 3500MB/s" is not flagged as "read the description" while a standalone READ still is; "for Dell/HP/Lenovo" suffix is excused for drives as it is for RAM; junk category markers match whole words; cooler rejects name their reason; every monitor rejection is counted with a reason in the scan log; accessory price bounds are per family; `EvaluateAccessory` handles every accessory type. Corpus replay (A3) shows no real listing lost. |
| B12 | The build wizard does what its controls say. | UI-01, UI-02, UI-03, UI-14, UI-15, UI-16, UI-17, UI-19, UI-21, UI-22, UI-39, UI-52, S-26 | "What do you play?" changes the performance target or the question is removed; the condition toggle is wired or replaced by a sentence; a monitor chip is selected by default; an unreadable budget blocks the solve with a message; the over-budget label prints the real percentage; "Start over" and "Change answers" do what their labels say; an excluded listing can be restored; solve errors are shown in the wizard; the Classic solve runs off the UI thread; wizard text has no developer wording; every priced slot is listed on a build card; a CPU missing one PassMark score is handled as the spec says. |

## Phase C - coverage: find the lowest-priced deals in more of the market

Every catalog goal has the same shape and the same done-when list: (1) the series exist in
`PartsCatalog` with a search query, a price floor and bounds; (2) the parser routes the title to the
series; (3) the filter accepts a normal listing and rejects the junk wording named in the goal;
(4) the scan plan and the store mapper know the series; (5) the list page, the history chart and the
wizard's market handle it; (6) a parse-filter-series test exists for each new series; (7) a test pins
the complete list of series ids; (8) `docs/FILTERING.md`, `docs/SEARCH_METHODOLOGY.md` and the README
counts are updated.

| ID | Goal | Findings | Done when (beyond the list above) |
| --- | --- | --- | --- |
| C1 | HDD series up to 20 TB, and the parser reads them. | C1, PR-1 | Series for 8, 10, 12, 14, 16, 18 and 20 TB exist; a 20 TB title parses to 20,000 GB; $/TB is shown; the wizard's game storage can use them. |
| C2 | SSD series up to 4 TB and a clear rule for 120/128 GB and 240/250 GB drives. | C2 | 4 TB rows for SATA SSD, M.2 SATA and NVMe; 128 GB and 250 GB titles land in a defined series (new 128 GB and 250 GB rows or a documented snap) with a test for each. |
| C3 | Monitor series for the 21.5-23" class and for ultrawides. | C4, PR-3, PR-4, PR-8 | Series for 22" 1080p and 34" 1440p (and a decision recorded for 38"/45"); 5120x2160 and 3440x1440 classify correctly; PR-2 has a test. |
| C4 | A 120 mm AIO series. | C5 | `cooler-aio-120` exists end to end. |
| C5 | Mini-ITX motherboards are tracked so an ITX build can be solved. | C6 | `mobo-itx` series per socket family that has ITX supply (at least LGA 1200, LGA 1700, AM4, AM5), and the wizard can pair them with ITX cases. |
| C6 | Charger series cover the common wattages and USB-C. | P3, PR-5 | 45, 60, 75, 95, 100, 135, 200, 240 and 300 W are matched to a series by a stated band rule; wattages 18-29 W parse; a USB-C PD charger is a distinguishable listing attribute. |
| C7 | PSU series accept the wattages between the buckets. | P4 | 700, 800, 900, 1100, 1300 and 1600 W units are matched to the nearest series by a stated rule; the wizard may use a higher-wattage listing for a lower need. |
| C8 | Small parts and paste lists are not padded. | C7, C8 | Paste rows that cannot realistically fill are merged or hidden until they have data; the accessory eBay category ids are verified live or the eBay accessory path is documented as off. |
| C9 | Socket coverage decision. | PR-6 | After A2: either LGA 1366 (X58), LGA 2066 (X299) and AM3/AM3+ series are added for the CPUs the catalog lists, or the finding is closed with the reason written here. |
| C10 | DDR3 laptop memory (low demand). | C3 | `ram-ddr3-sodimm-*` exists, or the finding is closed as not worth the quota with the reason recorded. |
| C11 | Every scanned category can be switched off. | UI-04, S-19, DOC-10 | Settings has a tick for coolers, cases, monitors, laptops and chargers, saved and honoured by the scan and by the first-run cost estimate. |

## Phase D - presentation: show the deals in the best way

| ID | Goal | Findings | Done when |
| --- | --- | --- | --- |
| D1 | The lists answer "what is new, is it live, what does it really cost". | UI-11, UI-12, UI-13, UI-29, UI-30, UI-31, UI-41, UI-42, UI-43 | Column sort survives a refresh; the displayed price and the rank use the same number, or both are shown and labelled; listing rows show time left, store, condition and seller feedback; a store filter (eBay / Newegg / AliExpress) exists; the title has a tooltip and wraps, and the total sits on its own line; at 1100 px window width the name column keeps at least 170 px; one count column per page; drive filter starts on "All types"; readable names replace series ids; all three drawers offer the same actions. |
| D2 | The charts show the lowest price and the average, per store. | UI-10, UI-35, UI-36, UI-37, UI-46 | Each series draws the lowest-listing line and the 3-lowest average, with a legend that tells them apart; points are marked by store; hover always names the series under the cursor; the palette has no near-identical colours; history pages have their own titles and their own saved selection per category; the charger history page has a subtitle. |
| D3 | Navigation and wording are consistent. | UI-07, UI-08, UI-44, UI-45, DOC-27, DOC-73, DOC-82 | The "Every 2h (8-22)" preset writes 08:00-22:00; the List/Chart switch is hidden outside list and chart pages; one product name in window title, About and docs; the "On the roadmap" rail box lists only what is still planned; the data folder text prints the real path. |
| D4 | Settings and scan pages give clear feedback. | UI-24, UI-26, UI-27, UI-28, UI-47, UI-48, UI-49, UI-50, UI-51 | One save flow with an "unsaved changes" marker; the AI model download can be cancelled; Escape closes dialogs and overlays; a failed backup or reset shows a message; closing to the tray says so once; the status text is not cut; the scan page shows the current target and a cancel button and its log can be filtered and copied; the App ID is visible when typed. |
| D5 | The demo mode looks like the real app. | UI-32 | Demo listings for coolers, cases, monitors and chargers carry titles and prices of their own kind, and their links do not open eBay's home page. |

## Phase E - documentation

| ID | Goal | Findings | Done when |
| --- | --- | --- | --- |
| E1 | README describes the app as it is. | DOC-01 to DOC-28 | "What it does" and the introduction are rewritten for 12 categories, three stores, the wizard and AI review; the numbers (tests, series, CPUs, sockets, seller bar, verification counts) come from a script; one gallery; a docs index links every guide. |
| E2 | The guides match the code. | DOC-29 to DOC-71, DOC-74, DOC-76 to DOC-79 | Each stale sentence listed in `10_docs_and_readme.md` is corrected or marked as history; FILTERING gains one section per newer category and one for store listings. |
| E3 | Roadmap and housekeeping. | DOC-72, DOC-75, DOC-80, DOC-81 | ROADMAP.md is one status table per direction item; old release notes sit in `docs/`; `.gitignore` ignores `SLoP-v*.zip`; in-app text that repeats stale claims is fixed with the docs. |
| E4 | Release notes for v7.9.0. | all | `docs/release_notes_v7.9.0.md` lists every change by owner-visible effect and quotes the owner's rules it fulfils; README gets a "New in v7.9.0" section. |

## Phase F - release

| ID | Goal | Done when |
| --- | --- | --- |
| F1 | Code complete | Full suite green three times in a row; version is 7.9.0 in `SLoP.csproj`; no placeholder text anywhere (`grep` for TODO, XXX, "see above"). |
| F2 | Package | `dotnet publish -r win-x64 --self-contained`, Chromium build 1148 bundled under `chromium/`, zip without pdbs; the invariants hold (`SLoP.exe`, `libSkiaSharp.dll`, `libHarfBuzzSharp.dll`, `e_sqlite3.dll`, `av_libglesv2.dll`, `System.Formats.Tar.dll`, `chromium/chrome-win/chrome.exe`); SHA-256 recorded. |
| F3 | Publish | Exactly one live release (v7.9.0 replaces v7.8.0 and its tag); asset re-downloaded and hash compared; README link still points to `/releases`. |
| F4 | Hand-over | Deliverables and notes copied to `/home/z/my-project/download/`; summary written. |

## Order of work

A1, A2, A3 (examination) then B1-B12, C1-C11, D1-D5, E1-E4, F1-F4. Within each phase, smallest
certain fixes first (B2, B3, UI-07, UI-08), then the ones that need design decisions (B1, C3, C5, D2).
