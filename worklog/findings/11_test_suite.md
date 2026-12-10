# SLoP test suite audit (tests/SLoP.Tests, v7.8.0)

## Summary

- The suite has 34 test files plus one setup file (`TestAssemblySetup.cs`), 11,787 lines. It contains 458 `[Fact]` and 48 `[Theory]`; 45 theories use 410 `[InlineData]` rows and 3 use `[MemberData]` (952 junk rows, 386 real/flag/clean rows, 15 series ids).
- No test uses `Skip=`. But 19 test cases pass without testing anything on every run without eBay credentials: `LiveApiProbeTests` (1), `LiveJunkProbeTests` (1), `LivePartsProbeTests` (15 rows) and `V61LiveProbeTests` (2) return early when `EBAY_APP_ID`/`EBAY_CERT_ID` are unset, and the two parts probes contain no assertion at all.
- 15 more tests pass silently when the source tree is not reachable: 12 bare `return;` sites in `UiWiringTests.cs` and one each in `V23Tests.cs:358`, `V611PriceDisplayTests.cs:31`, `V612UiWiringTests.cs:69`. These tests read source text; they do not run the views.
- The "2,025 tests" figure only adds up if repeated corpus rows are not counted: 458 + 410 + 15 + 1,338 = 2,221 data rows, but 195 of the 1,338 corpus rows repeat an earlier (modelId, title, label) triple, leaving 1,143 distinct ones, and 458 + 410 + 15 + 1,143 = 2,026.
- Flaky test: I found no shared static state, shared file, shared port or culture/timezone change that could make `PartPipelineTests.MultiVariation_Listing_Is_Rejected_Not_Expanded` order-dependent. Its only order-sensitive assertion is `summary.ModelsErr == 0`, which fails on any non-cancellation exception from any of the 80+ scan targets the test accidentally sweeps. The exact trigger cannot be proven from source alone and is marked [unverified] below.
- Separately and certainly: that test never reaches the variation gate it is named after. Its "variation" listing is already rejected by the title filter because its title names two capacities.
- Verified by reading every line: `PartsTests.cs`, `EbayAndPipelineTests.cs`, `RealWorldCorpusTests.cs`, `LivePartsProbeTests.cs`, `TestAssemblySetup.cs`, the csproj, and the production files `ScanService.cs`, `EbayClient.cs`, `PartListingFilter.cs`, `ApiQuota.cs`, `Log.cs`, `AppSettings.cs`, `PartsCatalog.cs` (to line 1256), `Db.cs` (to line 849). The other 29 test files were checked by pattern searches (assertion counts per file, tests without a direct `Assert`, silent returns, credential gates, temp-file names), not line by line; anything about them beyond those searches is marked [unverified].
- Outside the repo I only listed file names in `/tmp` and read system limits (2 CPUs, file-descriptor limit 100000, local port range 32768-60999) to rule out resource collisions. I did not read `/home/z/my-project/upload/` or any other project.

## Flaky test root cause

Test: `tests/SLoP.Tests/PartsTests.cs:944-980`, `PartPipelineTests.MultiVariation_Listing_Is_Rejected_Not_Expanded`.

### What is certain

1. The test does not exercise the variation gate. The listing `g1` has the title `"OEM NVMe Gen4 M.2 SSD 1TB 2TB - choose capacity"` (PartsTests.cs:948). `PartListingParser.ParseDrive` collects every capacity token and sets the flag when there is more than one (src/SLoP/Core/PartListingParser.cs:432-433):
   ```csharp
   var distinct = caps.Distinct().ToList();
   if (distinct.Count > 1) d.CapacityAmbiguous = true;
   ```
   `PartListingFilter.EvaluateDriveCore` turns that flag into a rejection (src/SLoP/Core/PartListingFilter.cs:1227-1238):
   ```csharp
   if (p.CapacityGb <= 0)
   {
       if (p.CapacityAmbiguous)
       {
           return new PartListing { ..., RejectReason = "multi-capacity pick-list (price is only the cheapest option)" };
   ```
   and the scan drops rejected listings before any single-item call (src/SLoP/Core/ScanService.cs:937):
   ```csharp
   if (part == null || part.RejectReason != null) { Tally("title junk"); continue; }
   ```
   So `_server.ItemVariationGroup["g1"] = "777";` (PartsTests.cs:961) is never read, and the gate at ScanService.cs:1247 (`if (cachedGroup is { Length: > 0 } && p.Series.Kind != PartKind.Cooler)`) is never reached. The test repeats `Drive_MultiCapacity_Title_Is_Rejected_As_A_Pick_List` (PartsTests.cs:586-596) with a full scan attached. No test in the suite drives the parts-side variation gate; only the GPU side is covered (`EbayAndPipelineTests.cs:880-900`).

2. The test sweeps far more than it intends. Its settings helper (PartsTests.cs:851-856) switches off only GPUs, RAM and CPUs:
   ```csharp
   ScanGpus = false, ScanRam = ram, ScanDrives = drives, ScanCpus = false,
   ```
   `ScanLaptops`, `ScanCoolers`, `ScanCases`, `ScanMonitors`, `ScanChargers`, `ScanPsus` and `ScanMotherboards` keep their default `true` (src/SLoP/Core/AppSettings.cs:63-76). With `drives: true` the scan therefore runs 18 drive groups (34 searches, because each NVMe group runs five queries, ScanService.cs:922-947), every laptop GPU family, plus the cooler, case (6), monitor (24), charger (9), PSU (10 series, 20 queries) and motherboard (13) series: at least 80 targets. Each is followed by a pause under a 60-second cancellation token (PartsTests.cs:964):
   ```csharp
   try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
   ```
   (ScanService.cs:336, 372, 404).

3. The only assertion that depends on order or timing is the first one (PartsTests.cs:966):
   ```csharp
   Assert.True(summary.ModelsErr == 0, string.Join("; ", summary.Errors));
   ```
   Every target is wrapped in `catch (Exception ex) { if (RecordTargetError(g.Name, ex, summary)) ... }` (ScanService.cs:330-333), which adds one to `ModelsErr` for any exception that is not a cancellation (ScanService.cs:478-482). Cancellations and HttpClient timeouts end the sweep silently (`catch (OperationCanceledException) { break; }`, ScanService.cs:329). The drive assertions themselves are deterministic: the point for `drv-nvme4-1tb` is written about a quarter of the way into the sweep, well inside 60 seconds.

4. There is no shared state between test classes. Mutable statics in production are only `AppServices.*`, `App.MainWindowInstance`, `ScanService.Demo*Override`, `EbayClient.MinRequestSpacing` and `Log.LineAdded`; no test writes any of them except the module initializer that sets `EbayClient.MinRequestSpacing = TimeSpan.Zero` (`TestAssemblySetup.cs`). `ApiQuota` is per instance and reads only its own database (src/SLoP/Core/ApiQuota.cs:47-51, 145-160); tests pass no quota, so the day-budget stop is off (ScanService.cs:100-104). Each scan test uses its own GUID-named database. The three mock servers use disjoint port ranges (18000-18899, 21000-21899, 23000-23899), all outside the machine's outgoing port range. No test changes culture, timezone or environment variables.

### What is most likely, but not proven [unverified]

The failure must be an exception, and the only exceptions a healthy local mock can produce are transport errors. The scan's first request is the OAuth token request, and unlike searches it has no retry (src/SLoP/Core/EbayClient.cs:136-172 has no loop; searches retry once after 8 seconds, EbayClient.cs:299-349). One transient failure there fails the first drive group, sets `ModelsErr` to 1 and fails the test at line 966 while leaving all drive data correct.

The `PartsMockServer` makes that request fragile in three ways. Its token handler never reads the request body (PartsTests.cs:721-725), so the connection is closed with unread data. It sets no `Content-Length` (PartsTests.cs:781-787), so the client must read until the connection closes; `MockEbayServer` does set it (`EbayAndPipelineTests.cs:238`). And its accept loop ends for good on one exception (PartsTests.cs:704-715):
```csharp
try
{
    while (_listener.IsListening)
    {
        var ctx = _listener.GetContext();
        _ = Handle(ctx);
    }
}
catch { }
```
Whether closing with an unread request body sends a reset on this platform's HttpListener, and whether `GetContext()` can throw while the listener is healthy, I could not check without running code.

### How to settle it

The failure text decides between the candidates:
- `Assert.True() Failure` followed by a drive-group name and a transport message (for example "Connection reset by peer" or "The response ended prematurely") confirms the token-request/transport hypothesis.
- "Sequence contains no matching element" means the sweep stopped inside the first ten drive groups (accept loop dead or a 30-second timeout).
- "Address already in use" from the constructor is the random-port collision (1 in 900 per server instance).

I did not read the baseline run logs because they are outside the repository I was told to look at.

### Concrete minimal fix

1. Make `g1` a single-capacity title so it survives the title filter and is the cheapest clean listing, which is the one deep verification fetches:
   ```csharp
   Item("g1", "OEM NVMe Gen4 M.2 SSD 1TB", "58.00", "0.00", "...|Solid State Drives"),
   ```
   The mock then returns `primaryItemGroup` for it, ScanService.cs:1247 rejects it, and the existing assertions (`v2` at 66.00, average 69.50) keep their values. Add `Assert.Equal(1, _server.ItemFetchCount);` (the counter at PartsTests.cs:696 is incremented but never read) so the test proves the item endpoint was called.
2. Limit the sweep to the one group under test, or switch the other seven categories off in `Settings(...)`. `ScanRequest` already carries `DriveGroups` and `LaptopGroups` (ScanService.cs:150, 154); whether they have public setters is [unverified].
3. Give `GetTokenAsync` the same two-attempt retry the searches have (EbayClient.cs:299-349).
4. Move the `try` inside the `while` loop of both mock servers so one failed accept does not stop all serving, and set `ctx.Response.ContentLength64` in `PartsMockServer.WriteJson`.

### Tests exposed to the same causes

- `Assert.True(summary.ModelsErr == 0, ...)`: `PartsTests.cs:896`, `PartsTests.cs:966`, `V32Tests.cs:254`, `V32Tests.cs:286`, and the credential-gated `V61LiveProbeTests.cs:159`.
- 60- or 120-second cancellation tokens around full scans: `PartsTests.cs:893, 935, 964, 991`, `PriorityScanTests.cs:216, 241`, `V23Tests.cs:294, 318, 326`, `V24Tests.cs:384, 410, 442`, `V32Tests.cs:252, 284, 295`, `EbayAndPipelineTests.cs:913`.
- All 26 `RunScanAsync` call sites in the tests go through a mock token request with no retry: `EbayAndPipelineTests.cs` (10), `PartsTests.cs` (4), `PriorityScanTests.cs` (2), `V23Tests.cs` (3), `V24Tests.cs` (3), `V32Tests.cs` (3), `V61LiveProbeTests.cs` (1).
- Tests that leave unrelated categories enabled and so sweep dozens of empty targets: every scan test in `PartPipelineTests` and `DeepVerificationPipelineTests` (see T-09).

## Findings

| ID | Where | Finding | Evidence | Why it matters | Suggested fix |
|---|---|---|---|---|---|
| T-01 | PartsTests.cs:944-980 | The test named for the multi-variation rejection never reaches the variation gate. | Title `"1TB 2TB"` sets `CapacityAmbiguous` (PartListingParser.cs:432-433); rejected at PartListingFilter.cs:1227-1238; skipped at ScanService.cs:937; gate at ScanService.cs:1247 not reached. | A regression in the parts-side gate would pass the suite. | Use a single-capacity title for `g1` and assert `ItemFetchCount`. |
| T-02 | PartsTests.cs:966 (also 896, V32Tests.cs:254, 286) | `ModelsErr == 0` is asserted over 80+ unrelated, unprogrammed targets under a 60-second token. | `Settings(...)` at PartsTests.cs:851-856 leaves seven categories at their default `true`. | Any transport exception in any target fails the test; this is the order-sensitive assertion in the flaky test. | Sweep only the group under test; assert on the expected errors instead of zero. |
| T-03 | PartsTests.cs:704-715; EbayAndPipelineTests.cs:49-60 (same pattern, read earlier) | The mock's accept loop exits on the first exception and never serves again while `IsListening` stays true. | `try { while (...) { var ctx = _listener.GetContext(); ... } } catch { }` | Later requests wait for the 30-second client timeout and the scan ends silently. | Put `try`/`catch` around each `GetContext()` call. |
| T-04 | PartsTests.cs:718-725, 781-787 | The token handler never reads the request body and responses carry no `Content-Length`. | `WriteJson` writes `bytes` and calls `ctx.Response.Close()`; no `ContentLength64` (compare EbayAndPipelineTests.cs:238). | Adds transport fragility to the one request that has no retry. [unverified effect] | Read or drain `ctx.Request.InputStream`; set `ContentLength64`. |
| T-05 | src/SLoP/Core/EbayClient.cs:136-172 | The token request has no retry, while searches get two attempts. | `using var resp = await _http.SendAsync(req, ct);` with no loop; searches use `for (int attempt = 0; attempt < 2; attempt++)` (line 299). | One transient failure fails the first target of every real scan. | Reuse the two-attempt loop for the token request. |
| T-06 | PartsTests.cs:700; EbayAndPipelineTests.cs:45; V64AiFeedbackTests.cs:41 | Mock ports are chosen at random from a fixed range. | `var port = 21000 + new Random().Next(0, 900);` | A collision with a port already in use fails the test constructor (1 in 900 per instance). | Bind port 0 and read the assigned port, as `V70AiEngineTests.cs:272-275` does. |
| T-07 | src/SLoP/Core/Log.cs:15, 42-43 | Every scan test appends to the real application log in the user's profile. | `LogDir => Path.Combine(AppSettings.SettingsDir, "logs")` and `File.AppendAllText(Path.Combine(LogDir, $"slop-{DateTime.Now:yyyyMMdd}.log"), ...)` | Test output lands in `%APPDATA%/SLoP/logs`; a shared file is written by parallel tests. | Let `Log.LogDir` be overridable and point it at a temp folder in the module initializer. |
| T-08 | src/SLoP/Core/Db.cs:2339, 967-972; PartsTests.cs:809-814 | `Db.Dispose()` is empty, pooled connections keep the file open, and most scan tests never delete their database. | `public void Dispose() { }`; `PartsTests.Dispose` deletes only `_dbPath`, not `-wal`/`-shm`; `EbayAndPipelineTests.cs:442/560, 655/681, 761/953, 959/1017` never delete. | `/tmp` on this machine holds 414 leftover test database files (123.5 MB), for example 58 `slop-v24-<guid>.db-wal` and 12 `gdh-verify-<guid>.db`. | Delete the three files and call `SqliteConnection.ClearAllPools()` in test cleanup, or use a shared temp-directory fixture. |
| T-09 | EbayAndPipelineTests.cs:763-772 | The `SettingsFor` comment says the other categories are not swept, but only RAM, drives, PSUs, CPUs and motherboards are switched off. | Comment: "sweeping the other ~240 targets ... would only burn minutes"; cooler, case, monitor, laptop and charger toggles are not set. [quote from an earlier read] | Each GPU verification test also sweeps dozens of empty targets. | Set every other category to `false`. |
| T-10 | EbayAndPipelineTests.cs:310 | Any exception passes. | `await Assert.ThrowsAnyAsync<Exception>(() => client.TestConnectionAsync(CancellationToken.None));` | A crash unrelated to the bad key also passes. | Assert the specific `EbayApiException` and its message. |
| T-11 | EbayAndPipelineTests.cs:671-675 | Assertions run only when rows exist. | `if (snaps.Count > 0) { Assert.Equal(1, snaps[0].Rank); ... }` | An empty result passes silently. | Assert the count first, then the values. |
| T-12 | EbayAndPipelineTests.cs:568 | The pipeline test re-implements the production loop by hand. | `// Simulates the core of ScanService.FetchAndFilterAsync without HTTP.` | It tests the test's copy, not `ScanService`. | Drive `FetchAndFilterAsync` through the mock server instead. |
| T-13 | EbayAndPipelineTests.cs:90-93 | The mock records the last query on its handler thread and tests read it on the test thread, with no synchronisation. [lines from an earlier read] | Fields such as `LastQuery` are plain properties written in `Handle`. | A read can see the previous request's value. | Store the values under a lock and return snapshots. |
| T-14 | LivePartsProbeTests.cs:51-57; LiveJunkProbeTests.cs:21-23; LiveApiProbeTests.cs:24-25; V61LiveProbeTests.cs:22-23, 105-106 | Credential-gated probes pass silently without credentials, and the two parts probes assert nothing even with credentials. | `if (string.IsNullOrEmpty(AppId) \|\| string.IsNullOrEmpty(CertId)) { _out.WriteLine("EBAY_APP_ID / EBAY_CERT_ID not set - skipping live parts probe."); return; }` | 19 green test cases per run prove nothing. | Use `Skip` with a reason, or fail when the variables are set but the probe cannot run. |
| T-15 | UiWiringTests.cs:82, 98, 113, 132, 175, 205, 231, 251, 260, 274, 289, 311; V23Tests.cs:358; V611PriceDisplayTests.cs:31; V612UiWiringTests.cs:69 | UI tests return silently when a source file is not found. | `if (files == null) return; // source tree not reachable - skip` | A moved file turns the check into a pass. | Fail with a message naming the missing file. |
| T-16 | RealWorldCorpusTests.cs:95, 104; Data/realworld_corpus.json | 195 of the 1,338 corpus rows repeat an earlier (modelId, title, label) triple, and each test always evaluates the first match. | `var row = Rows.First(r => r.ModelId == modelId && r.Title == title && r.Label == "junk");` | Repeated rows are tested once and counted as more. | Remove the 195 repeats; the suite total will then be an honest 2,026 or fewer. |
| T-17 | Data/realworld_corpus.json | The corpus covers GPUs only. | 77 distinct `modelId` values, all passed to `ListingFilter` (RealWorldCorpusTests.cs:57-70). | No labelled corpus backs the part parsers and filters that most of the suite tests with hand-written titles. | Add a parts corpus in the same shape. |
| T-18 | src/SLoP/Core/ScanService.cs:912-917 | The drive market-median helper returns the value fetched before it was computed, so it is always null on first use. | `if (medians.TryGetValue(seriesId, out var m)) return m; medians[seriesId] = PartMarketMedian(...); return m;` | The below-market price flag can never fire for drives; no test covers it. | Return `medians[seriesId]`, as the RAM helper does (ScanService.cs:829-834). |
| T-19 | PartsTests.cs:598-605 | The tail of the capacity-bucket test computes a parse result and only checks it is not null. [from an earlier read] | `var p = Eval(...); Assert.NotNull(p);` | The bucket decision is not asserted. | Assert the chosen series id and the reject reason. |
| T-20 | PartsTests.cs:687, 694, 835 | Dead mock members: `GroupVariants` and `ItemJson` are never filled in this file and `Variant(...)` is never called. | `GroupVariants.TryGetValue(gid, out var variants);` (line 738) with no assignment anywhere in `PartsTests.cs`. | Misleading surface; suggests group-expansion tests that do not exist. | Remove them or add the group test. |
| T-21 | src/SLoP/Core/Db.cs:392-509, 521-647, 653-781 | The three data migrations (`v3_series_remap`, `v3_nvme_gen_split`, `v5_ram_total_remap`) and the `is_partial` column are not named by any test. | Search for each name in `tests/SLoP.Tests/*.cs` returns nothing; only `migration_log` appears (V30Tests.cs, V32Tests.cs), and which migrations those tests cover is [unverified]. | A wrong rewrite of stored price history would not be caught. | Build an old-schema database per migration and compare the rewritten ids and statistics. |
| T-22 | src/SLoP/Core/ScanService.cs:1214-1216 | The weekly re-verification of cached "no shipping" verdicts is time-based; no test sets an old verification date or names a 7-day age. [search-based] | `if (l.Shipping is null && v.shipCost < 0 && v.verifiedAt is { } at && DateTime.UtcNow - at > TimeSpan.FromDays(7)) needFetch = true;` | The path that keeps cheap calculated-shipping listings visible is untested. | Write a cache row with an old `verified_at` through `Db.OpenPublic()` and assert the refetch. |
| T-23 | 20 of 34 test files | Files are named after release versions, and one probe method name is used twice. | `V23Tests` ... `V76StoreRecoveryTests`; `Live_Parts_Series_Filter_Review` appears in `LivePartsProbeTests.cs:51` and in `MoboTests.cs`. | Behaviour for one feature is spread across version files and cannot be found by feature name. | Rename files by feature over time; keep version files for regression locks only. |
| T-24 | Data/ai_eval_corpus.json; Data/live_cheap_flagships.json | Two corpora are each read by a single test file, and the flagship capture has no label field. | `ai_eval_corpus.json` only at `V71AiModelPickerTests.cs:35`; `live_cheap_flagships.json` only at `GuttedCardTests.cs:94`. | Labelled data for 85 series is used for one purpose. | Reuse the labelled rows in filter tests. |

## Coverage map

"Names it" counts test files that contain the file's class name as a whole word. "Not named by any test" lists public methods whose name appears in no test file; a method sharing a name with other code may be missed, so treat this as an upper bound on coverage. It is a name search, not an execution trace.

| Production file | Test files naming it | Not named by any test |
|---|---|---|
| Core/BuildWizard.cs | 2 | 25 of 39 public methods, including `BuildsBeyondBudget`, `CasePick`, `CheapestMobo`, `CoolerPick`, `CpuCand`, `GameStoragePick`, `GpuCand`, `ListingsFor`, `LongevityScore`, `MoboPickForCpu` (list cut at 14 of 25) |
| Core/Db.cs | 15 | 16 of 43: `ClearDealAlerts`, `GetAiVerdict`, `GetScrapeSpecs`, `HasRecentPoint`, `InsertPricePoints`, `LastSuccessfulScanUtc`, `LogApiCalls`, `PutScrapeSpecs`, `RecordDealAlert`, `SaveAiVerdict`, `SaveCpuVerification`, `SaveVerification`, `SetWatchState`, `SumApiCallsByKindSince` (list cut at 14 of 16) |
| Core/PartListingParser.cs | 5 | `ParseCharger`, `CaseBoardSize` |
| Core/PartListingFilter.cs | 13 | `Attr` |
| Core/PartsCatalog.cs | 17 | None by name; series ids are exercised indirectly. No test pins the complete set of ids. [unverified] |
| Core/ScanService.cs | 10 | `RunIfIdle` |
| Core/EbayClient.cs | 9 | `ParseGroup` |
| Core/AppSettings.cs | 15 | `SanitizeTimes`, `UpgradeSavedExclusions` |
| Core/LaptopCatalog.cs | 0 | All four public methods: `BuildGenericSeries`, `BuildSeries`, `CpuScoreOf`, `GpuScoreOf` |
| Core/Scraping/SeriesMapper.cs | 3 | 6 of 12: `FanSizeMm`, `FormFactorOfBoards`, `FormFactorOfWords`, `IsArgb`, `LengthOf`, `ResolutionOf` |
| Core/Scraping/NeweggScraper.cs | 3 | 6 of 9: `EnsureShipToAsync`, `FetchCategoryAsync`, `FetchProductAsync`, `ParseProductShipping`, `ParseProductSpecs`, `ParseShipToZip` |
| Core/Scraping/AliExpressScraper.cs | 2 | `FetchSearchAsync`, `IsSearchPage`, `ParseSold` |
| Core/Scraping/ScrapeBrowser.cs | 1 | 17 of 24, including `AcquirePageAsync`, `EndRun`, `FetchAsync`, `IsCaptchaWall`, `ReleasePage`, `ResolveBrowserPath` |
| Core/Scraping/LocalScrapeService.cs | 3 | `LocalScrapeProgress` |
| Core/Scraping/LocalScrapeScheduler.cs | 1 | `RunNowAsync` |
| Core/AutoStart.cs, Core/Log.cs, Core/ThumbnailCache.cs | 0 | `SetEnabled`, `GetTail`, `GetBytesAsync` |
| Core/UpdaterService.cs | 2 | `CheckAsync`, `DownloadAsync`, `Install`, `UpdateBlocker` |
| Views (PriceChart, BuildScatterChart, KickDialog, UpdateDialog, ScrapePreview, ScrapePreviewWindow) | 0 | All public methods |
| Views (WizardPage, PartsListPage, CpuListPage, DealsPage, SettingsPage, ScanPage, PartsHistoryPage, PriceHistoryPage) | 1 to 3 each | Mostly `RefreshData`, `SelectFirstRow`, `SummaryText`; `WizardPage` has 8 of 10 not named. The tests that mention these files read their source text (T-15). |
| App.axaml.cs, Program.cs, AppServices.cs, DemoDataSeeder.cs, MainWindow.axaml.cs | 0 to 5 | `App` 3 of 3; `Program` 1 of 2 (`BuildAvaloniaApp`); `AppServices` 3 of 4; `DemoDataSeeder` 3 of 4 (`SeedCpuHistory`, `SeedLaptopHistory`, `SeedPartsHistory`); `MainWindow` 3 of 4 |

Notes on the areas asked about:
- `PartsCatalog` series ids: 17 test files use the catalog. I found no test that enumerates every series id and checks it against a stored list [unverified].
- `PartListingParser`: `ParseRam`, `ParseDrive`, `ParsePsu`, `ParseCooler`, `ParseCase`, `ParseMonitor` and `ParseLaptop` are all named by tests; `ParseCharger` is not.
- `Db` migrations: see T-21.
- `AppSettings` defaults: the file is named in 15 test files; `SanitizeTimes`, which parses time strings in the current culture (AppSettings.cs:297-391), is not.
- View code-behind: no test constructs a view. Coverage is source-text matching plus tests of the classes the views call.
- HTML fixtures: `newegg_motherboards.html` is loaded at `V75ScraperTests.cs:19-20`; the 15 `ali_*.html` files are loaded by a helper that builds the name (`"ali_" + name + ".html"`, `V75ScraperTests.cs:23`). Which of the 15 are loaded I did not check [unverified].

## Corpus data quality

| File | Entries | Shape | Labels | Used by |
|---|---|---|---|---|
| realworld_corpus.json | 1,338 | `source`, `modelId`, `title`, `price`, `ship`, `condition`, `categories`, `label` on every entry | Every entry labelled: 952 junk, 319 real, 55 clean, 12 flag | `RealWorldCorpusTests.cs` (two theories) |
| ai_eval_corpus.json | 227 | `id`, `series`, `title`, `label`, `source`, `cat` on every entry | Every entry labelled: 119 true, 108 false; 85 distinct series | `V71AiModelPickerTests.cs` only |
| live_cheap_flagships.json | 396 | `itemId`, `title`, `price`, `shipping`, `condition`, `conditionId`, `categories`, `seller`, `feedback`, `url` | No label field | `GuttedCardTests.cs` only |

- realworld_corpus.json: 960 entries come from live searches and 378 from a user database; 77 distinct model ids. 181 titles occur more than once, covering 459 rows; 195 rows are exact repeats of an earlier row with the same label.
- Junk and real rows are the two sides of the filter test, so a row labelled the opposite of the current filter would make a test fail; none can exist while the suite is green. Whether any label is wrong in itself I did not check row by row.
- ai_eval_corpus.json: 16 repeated titles. Its `label` is a boolean for the AI reviewer, not a filter verdict. It is also read by `scripts/ai_eval.py` and described in `docs/AI_MODEL_EVAL.md`.
- live_cheap_flagships.json: 29 repeated titles. It has no label field, so any expectation must come from the test code.
- The test `Corpus_Is_Loaded_And_Sized` (RealWorldCorpusTests.cs:80-89) checks only lower bounds: at least 1,300 rows, 900 junk, 380 real, and 170 junk rows from the database.

## Good and worth keeping

- `RealWorldCorpusTests`: 952 junk listings must be rejected and 386 real ones must never be; a large, labelled, data-driven check of the GPU filter.
- `GuttedCardTests` with `live_cheap_flagships.json`: real captured listings for the cheapest high-end cards.
- `V75ScraperTests` and `V76ScraperTests`: 19 and 14 facts with 153 and 49 assertions, mostly driven by captured Newegg and AliExpress pages.
- `V70AiEngineTests.cs:272-275`: binds port 0 and reads the assigned port; the right pattern for a mock server.
- `MockEbayServer` sets `ContentLength64` (EbayAndPipelineTests.cs:238), and the AI mock reads the request and sets the length (V64AiFeedbackTests.cs:53-57).
- `PartsMockServer.ResultsByQuery`: programming search results per query is a clean way to drive one scan path.
- `Pre_V31_Cache_Rows_Are_Refetched_Once_For_The_Variation_Flag` and `Gpu_Variation_Listing_Is_Rejected_Outright` (EbayAndPipelineTests.cs:841-900): the GPU variation gate is properly tested through `Db.OpenPublic()`.
- `Old_Database_Without_Flag_Column_Is_Migrated` (EbayAndPipelineTests.cs:520-558) and `DbV16Tests` (PartsTests.cs:1001-1070): real migration checks that also clean up their files.
- `Drive_MultiCapacity_Title_Is_Rejected_As_A_Pick_List` (PartsTests.cs:586-596): a direct, cheap test of the rule the flaky test duplicates.
- `ApiQuotaTests`: 10 facts with 30 assertions on the quota accounting.
