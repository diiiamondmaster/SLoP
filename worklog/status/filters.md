# Status: filters

Updated: session 3 (2026-12-11), after goal F1.

## Done

- F1 - the saved v7.9 filter patch (3a563a0) is green: 26 failing tests -> 0. Full suite 2063 passed / 0 failed / 0 skipped (one test row added). Commit: the one that carries this file ("filters: v7.9 filter patch made green (F1)").

## In progress

Nothing half-done.

## Not started

- F2 (goal B11): P1, P2, P5, P6, P7, P8, P9, P10 (findings 01) and PR-2 (findings 02) - check each against the tree, add what is missing, with tests using real evidence titles.
- F3 (goal A2): `tests/SLoP.Tests/V79CatalogDataTests.cs` (unique ids, required fields, no zero/negative MSRP or scores, every model reachable) and the judgement of the four reported anomalies.

## Known failing tests

None in this worktree. Seen once in a full run and green on the re-run: `V32PickupPipelineTests.Deep_Verify_Rejects_Verified_LocalPickupOnly` (timing; not touched by this package). On the untouched base `PartPipelineTests.MultiVariation_Listing_Is_Rejected_Not_Expanded` is intermittent; package "scan" fixes it.

## Needs another package

- `tests/SLoP.Tests/PartsTests.cs` (owned by another package): with the coordinator's permission ONE test changed - `Parts_Scan_Records_AvgLow3_And_Snapshots` now expects (62+69+70)/3 = 67, because its KingSpec fixture is flagged as an off-list drive brand. Whoever else edits that file: keep that test's drive comment and number as they are here.

## Decisions

- Paste gram snap: a stated size belongs to a row only within 15% of it (the saved patch said 10%, which its own test contradicted: Noctua NT-H1 3.5 g is 12.5% under 4 g). 5.5 / 6 / 11 / 20 / 150 g stay untracked -> named reject.
- The v7.5 paste gate (a paste title must say paste / grease / compound ...) is kept. The saved test row "Thermal Grizzly Kryonaut Extreme" (no paste word) was replaced by the real stored title; every Kryonaut title in the owner's data carries "Thermal Paste".
- A test that pinned a silent (null) reject now accepts "null OR named reject" (`V72Tests`, `V61CategoryTests`, `V63CategoryTests`, `MoboTests`): a clean listing still fails, so the intent "never enters the list" is unchanged.
- Laptop scan groups stay per GPU family; the named model series only carry their own query (`LaptopCatalog.ModelQuery`) and add no search.
- A fan splitter / hub is asked before "is it an extension cable", so the log names the product.
- "Replacement for <CPU>" board titles are flagged (never counted) on the eBay path too.
- Open for phase C: 3 g, 10 g, 12 g, 20 g and 50 g paste sizes have no row and are rejected with a named reason.

## How to continue

1. F2: compare P1..P10 / PR-2 with `src/SLoP/Core/PartListingFilter.cs` and `src/SLoP/Core/Scraping/SeriesMapper.cs`; add missing rules and tests (`V79<Area>Tests.cs`, titles from `worklog/appdata_mining3.txt`).
2. Run the suite: `/home/z/my-project/scripts/dt.sh test tests/SLoP.Tests/SLoP.Tests.csproj -c Release --nologo -v q`
3. Commit and push: `git -c user.name="diiiamondmaster" -c user.email="diiiamondmaster@users.noreply.github.com" commit -am "filters: <what> (B11)"` then `/home/z/my-project/scripts/git_push.sh /home/z/my-project/work/wt-filters wip-filters`
