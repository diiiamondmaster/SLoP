using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GPUScout.Core;

public sealed class ScanProgress
{
    public int Done { get; init; }
    public int Total { get; init; }
    public string CurrentModel { get; init; } = "";
    public string Phase { get; init; } = "";   // "searching", "done", "error"
    public bool IsFinished { get; init; }
}

public sealed class ScanSummary
{
    public int ModelsOk { get; set; }
    public int ModelsEmpty { get; set; }
    public int ModelsErr { get; set; }
    public List<string> Errors { get; set; } = new();
}

/// <summary>Runs a full or partial sweep across GPU models, filters listings and records price points.</summary>
public sealed class ScanService
{
    private readonly GpuCatalog _catalog;
    private readonly Db _db;
    private readonly Func<AppSettings> _settingsProvider;
    private CancellationTokenSource? _cts;
    private readonly object _runLock = new();
    /// <summary>In-memory cache for this scan run: item-group id -> expanded variants.
    /// A variation listing found by several series' searches is expanded once.</summary>
    private Dictionary<string, List<EbayClient.GroupVariant>> _groupCache = new();

    public bool IsRunning { get; private set; }
    public event Action<ScanProgress>? Progress;
    public event Action? ScanFinished;

    /// <summary>When set (demo mode), replaces the eBay scan with a synthetic one.</summary>
    public static Func<IEnumerable<GpuModel>, (int ok, int empty, int err)>? DemoScanOverride;
    /// <summary>When set (demo mode), replaces the parts scan with a synthetic one.</summary>
    public static Func<IEnumerable<PartSeries>, (int ok, int empty, int err)>? DemoPartsScanOverride;

    public ScanService(GpuCatalog catalog, Db db, Func<AppSettings> settingsProvider)
    {
        _catalog = catalog;
        _db = db;
        _settingsProvider = settingsProvider;
    }

    public void Cancel() => _cts?.Cancel();

    public bool RunIfIdle(string trigger, IEnumerable<GpuModel>? onlyModels = null)
    {
        lock (_runLock)
        {
            if (IsRunning) return false;
            IsRunning = true;
        }
        _ = Task.Run(async () =>
        {
            try { await RunScanAsync(trigger, onlyModels, CancellationTokenSourceFactory()); }
            catch (Exception ex) { Log.Error("Scan crashed", ex); }
            finally
            {
                lock (_runLock) IsRunning = false;
                ScanFinished?.Invoke();
            }
        });
        return true;
    }

    private CancellationTokenSource CancellationTokenSourceFactory() => _cts = new CancellationTokenSource();

    /// <summary>Scans the given models (or all enabled models when null). Call via RunIfIdle.</summary>
    public async Task<ScanSummary> RunScanAsync(string trigger, IEnumerable<GpuModel>? onlyModels, CancellationTokenSource cts)
    {
        var settings = _settingsProvider();
        var models = onlyModels != null
            ? onlyModels.ToList()
            : settings.ScanGpus ? EnabledModels(settings).ToList() : new List<GpuModel>();
        var scanGpus = models.Count > 0;
        var series = EnabledPartSeries(settings).ToList();
        var summary = new ScanSummary();
        if (models.Count == 0 && series.Count == 0)
        {
            Log.Warn("Scan requested but no models or part series are enabled.");
            return summary;
        }

        // Demo mode: no network, synthesize results so the whole flow is testable offline.
        if (DemoScanOverride != null)
        {
            Report(0, models.Count + series.Count, "demo scan", "searching");
            var (ok, empty, _) = DemoScanOverride(models);
            summary.ModelsOk = ok;
            summary.ModelsEmpty = empty;
            if (DemoPartsScanOverride != null && series.Count > 0)
            {
                var (pok, pempty, _) = DemoPartsScanOverride(series);
                summary.ModelsOk += pok;
                summary.ModelsEmpty += pempty;
            }
            Report(models.Count + series.Count, models.Count + series.Count, "", "finished", isFinished: true);
            return summary;
        }

        if (string.IsNullOrWhiteSpace(settings.EbayAppId) || string.IsNullOrWhiteSpace(settings.EbayCertId))
        {
            Log.Warn("Scan aborted: eBay API keys are not configured (see Settings).");
            throw new EbayApiException(0, "eBay API keys are not configured. Open Settings and enter your App ID and Cert ID.");
        }

        var ct = cts.Token;
        using var client = new EbayClient(settings.EbayAppId, settings.EbayCertId, settings.ApiBaseUrl);
        var filter = new ListingFilter(_catalog, BuildFilterOptions(settings));
        var partFilter = new PartListingFilter(BuildPartFilterOptions(settings));

        var runId = _db.BeginRun(trigger);
        var total = models.Count + series.Count;
        Log.Info($"Scan started ({trigger}): {models.Count} models, {series.Count} part series.");
        int done = 0;
        foreach (var model in models)
        {
            if (ct.IsCancellationRequested) break;
            Report(done, total, model.Name, "searching");
            try
            {
                var (clean, flagged, rawCount) = await FetchAndFilterAsync(client, filter, model, settings, ct);
                Record(runId, model, clean, flagged, rawCount);
                if (clean.Count == 0 && flagged.Count == 0)
                {
                    summary.ModelsEmpty++;
                    Log.Info($"  {model.Name}: no valid used listings found.");
                }
                else summary.ModelsOk++;
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                summary.ModelsErr++;
                var msg = $"{model.Name}: {ex.Message}";
                summary.Errors.Add(msg);
                Log.Error($"  {msg}");
            }
            done++;
            Report(done, total, model.Name, "done");
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
        }

        if (scanGpus && !ct.IsCancellationRequested)
        {
            // a small pause between the GPU sweep and the parts sweep keeps the API happy
            try { await Task.Delay(400, ct); } catch (OperationCanceledException) { }
        }

        foreach (var s in series)
        {
            if (ct.IsCancellationRequested) break;
            Report(done, total, s.Name, "searching");
            try
            {
                var (clean, flagged, _, rawCount) = await FetchAndFilterPartAsync(client, partFilter, s, settings, ct);
                RecordPart(runId, s, clean, flagged, rawCount);
                if (clean.Count == 0 && flagged.Count == 0)
                {
                    summary.ModelsEmpty++;
                    Log.Info($"  {s.Name}: no valid listings found.");
                }
                else summary.ModelsOk++;
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                summary.ModelsErr++;
                var msg = $"{s.Name}: {ex.Message}";
                summary.Errors.Add(msg);
                Log.Error($"  {msg}");
            }
            done++;
            Report(done, total, s.Name, "done");
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
        }

        var note = ct.IsCancellationRequested ? "cancelled" : null;
        _db.FinishRun(runId, summary.ModelsOk, summary.ModelsErr, summary.ModelsEmpty, note);
        Log.Info($"Scan finished: {summary.ModelsOk} ok, {summary.ModelsEmpty} empty, {summary.ModelsErr} errors, {client.ApiCallCount} API calls.");
        Report(total, total, "", "finished", isFinished: true);
        return summary;
    }

    private IEnumerable<GpuModel> EnabledModels(AppSettings settings) =>
        _catalog.Models.Where(m => !settings.DisabledModels.Contains(m.Id));

    private static IEnumerable<PartSeries> EnabledPartSeries(AppSettings settings) =>
        PartsCatalog.All.Where(s => s.Kind switch
        {
            PartKind.Ram => settings.ScanRam,
            PartKind.Drive => settings.ScanDrives,
            PartKind.Psu => settings.ScanPsus,
            _ => false,
        });

    public static PartFilterOptions BuildPartFilterOptions(AppSettings settings) => new()
    {
        MinSellerFeedbackPct = 50.0,
    };

    /// <summary>The filter options implied by the user's settings (shared by scans and the
    /// startup history scrub, so stored rows are judged by exactly the rules live rows are).</summary>
    public static FilterOptions BuildFilterOptions(AppSettings settings) => new()
    {
        IncludeMultiCardLots = settings.IncludeMultiCardLots,
        MinTotalFloorUsd = settings.MinTotalFloorUsd,
        MsrpFloorFraction = settings.MsrpFloorFraction,
        GenericExclusions = settings.GenericExclusions,
        ExtraExclusions = settings.ExtraExclusions,
    };

    private async Task<(List<ListingCandidate> clean, List<ListingCandidate> flagged, int rawCount)> FetchAndFilterAsync(
        EbayClient client, ListingFilter filter, GpuModel model, AppSettings settings, CancellationToken ct)
    {
        var clean = new List<ListingCandidate>();
        var flagged = new List<ListingCandidate>();
        int rawCount = 0;
        for (int page = 0; page < 2; page++)
        {
            var offset = page * 100;
            var results = await client.SearchAsync(model.SearchQuery, model.ApiPriceFloor, settings.ZipCode,
                settings.UsOnlyItems ? "US" : null, limit: 100, offset: offset, ct: ct);
            rawCount += results.Count;
            var seenIds = clean.Concat(flagged).Select(c => c.ItemId).ToHashSet();
            foreach (var l in results)
            {
                if (seenIds.Contains(l.ItemId)) continue;
                seenIds.Add(l.ItemId);
                l.CardCount = ListingFilter.DetectCardCount(l.Title);
                l.RejectReason = filter.Evaluate(model, l, MarketMedian(model));
                if (l.RejectReason != null) continue;               // certain junk: gone
                if (l.FlagReason.Length == 0) clean.Add(l);          // counts toward stats
                else
                {
                    l.FlagReason = TruncFlags(l.FlagReason);
                    flagged.Add(l);                                  // review queue: visible, not counted
                }
            }
            // Enough clean listings and some review candidates -> stop paginating.
            if (clean.Count >= 3 && flagged.Count >= 3 || results.Count < 100) break;
            if (ct.IsCancellationRequested) break;
        }
        clean.Sort((a, b) => a.PerCardTotal.CompareTo(b.PerCardTotal));
        flagged.Sort((a, b) => a.PerCardTotal.CompareTo(b.PerCardTotal));

        await DeepVerifyCheapestAsync(client, filter, model, clean, flagged, ct);
        return (clean, flagged, rawCount);
    }

    /// <summary>
    /// Third defense layer AND shipping authority. The cheapest listings that would enter
    /// price statistics (plus the top review candidates) are verified against their own
    /// single-item details - category path and eBay item specifics. A cooling part that
    /// slipped past the title filter (card-like title, listed under Graphics/Video Cards)
    /// still exposes itself here: its own specifics say "Cooling Component Type: Fan".
    /// The same call yields the item's real shipping cost, which the search endpoint omits
    /// for many listings: the listing is patched and re-evaluated, promoting it from the
    /// review queue back to clean when the cost turns out to be known.
    /// Verified verdicts and shipping costs are cached in the database, so an item is only
    /// fetched once across scans. A verification hiccup (ended item, network error, rate
    /// limit) NEVER hides a listing - unverified items are kept as-is.
    /// </summary>
    private async Task DeepVerifyCheapestAsync(EbayClient client, ListingFilter filter, GpuModel model,
        List<ListingCandidate> clean, List<ListingCandidate> flagged, CancellationToken ct)
    {
        var median = MarketMedian(model);
        var toRemove = new List<ListingCandidate>();
        var toPromote = new List<ListingCandidate>();

        // Verify the 5 cheapest clean (enough headroom to still have a low-3 if some fail)
        // plus the 5 cheapest review candidates (keeps the review queue free of junk and
        // patches unknown shipping on the exact listings the user will look at first).
        foreach (var l in clean.Take(5).Concat(flagged.Take(5)).ToList())
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrEmpty(l.ItemId)) continue;

            string? reason;
            // Ship cache semantics: >= 0 real cost, -1 = fetched but eBay exposes none,
            // null = never fetched for shipping (includes pre-v1.2 cache rows).
            double? shipInfo = null;
            var cached = _db.GetVerification(l.ItemId);
            var needFetch = cached is null;
            if (cached is { } v)
            {
                reason = v.ok ? null : v.reason;              // junk verdict already known
                shipInfo = v.shipCost;
                if (l.Shipping is null && v.shipCost is null)
                    needFetch = true;                          // old cache row: refetch once to learn shipping
            }
            else reason = null;

            if (needFetch)
            {
                var details = await client.GetItemAsync(l.ItemId, ct);
                if (details != null)
                {
                    reason = ListingFilter.VerifyItemDetails(details.CategoryPath, details.Aspects);
                    shipInfo = details.ShippingCost is { } s ? (double)s : -1.0;
                    _db.SaveVerification(l.ItemId, reason == null, reason ?? "", shipInfo);
                }
                // details == null: unverifiable (ended item, hiccup) - keep the listing as-is
            }

            // Authoritative shipping: patch when the search response lacked it.
            if (l.Shipping is null && shipInfo is >= 0 and double ship)
            {
                l.Shipping = (decimal)ship;
                // Re-run the whole verdict with the real total (scam floors, market-median
                // suspicion and the unknown-shipping flag all depend on the total).
                l.RejectReason = filter.Evaluate(model, l, median);
                l.FlagReason = TruncFlags(l.FlagReason);
                if (l.RejectReason == null && l.FlagReason.Length == 0)
                {
                    toPromote.Add(l);      // now a fully-known clean listing
                    continue;
                }
                if (l.RejectReason != null)
                {
                    toRemove.Add(l);
                    continue;
                }
                // still flagged (other reasons) - stays where it is with updated reason
            }

            if (reason != null)
            {
                l.RejectReason = $"verified junk: {reason}";
                toRemove.Add(l);
                Log.Info($"  deep-verified reject: {TruncTitle(l.Title)} ({reason})");
            }
        }

        foreach (var l in toRemove)
        {
            clean.Remove(l);
            flagged.Remove(l);
        }
        foreach (var l in toPromote)
        {
            if (flagged.Remove(l)) clean.Add(l);
        }
        clean.Sort((a, b) => a.PerCardTotal.CompareTo(b.PerCardTotal));
        flagged.Sort((a, b) => a.PerCardTotal.CompareTo(b.PerCardTotal));
    }

    /// <summary>Median of the model's recent clean averages (30 days), or null without history.</summary>
    private decimal? MarketMedian(GpuModel model)
    {
        var recent = _db.RecentAverages(model.Id, 30, 8);
        if (recent.Count < 3) return null;
        var ordered = recent.OrderBy(x => x).ToList();
        var mid = ordered.Count / 2;
        var median = ordered.Count % 2 == 1 ? ordered[mid] : (ordered[mid - 1] + ordered[mid]) / 2.0;
        return median > 0 ? (decimal)median : null;
    }

    private static string TruncFlags(string f) => f.Length <= 160 ? f : f[..157] + "...";

    // ---------------- parts (RAM / drives) ----------------

    /// <summary>Value order within a part series: RAM ranks by speed-weighted $/GB
    /// (capacity per dollar dominates), drives by total price (same capacity bucket).</summary>
    private static void SortParts(PartSeries series, List<PartListing> list)
    {
        if (series.Kind == PartKind.Ram) list.Sort((a, b) => a.AdjustedPerGb.CompareTo(b.AdjustedPerGb));
        else list.Sort((a, b) => a.Total.CompareTo(b.Total));
    }
    /// <summary>Median of the series' recent clean averages (30 days), or null without history.</summary>
    private double? PartMarketMedian(PartSeries series)
    {
        var recent = _db.RecentAverages(series.Id, 30, 8);
        if (recent.Count < 3) return null;
        var ordered = recent.OrderBy(x => x).ToList();
        var mid = ordered.Count / 2;
        var median = ordered.Count % 2 == 1 ? ordered[mid] : (ordered[mid - 1] + ordered[mid]) / 2.0;
        return median > 0 ? median : null;
    }

    private async Task<(List<PartListing> clean, List<PartListing> flagged, List<PartListing> variants, int rawCount)> FetchAndFilterPartAsync(
        EbayClient client, PartListingFilter filter, PartSeries series, AppSettings settings, CancellationToken ct)
    {
        var median = PartMarketMedian(series);
        var clean = new List<PartListing>();
        var flagged = new List<PartListing>();
        var variants = new List<PartListing>();   // multi-capacity titles -> expansion candidates
        var seen = new HashSet<string>();
        int rawCount = 0;

        // Up to three pages (v1.7): capacity-based RAM queries ("32GB DDR4 RAM") return a
        // lot of fuzzy-matched wrong-capacity noise before the real kits appear, so the
        // sweep needs more depth than the old speed-based queries did.
        for (int page = 0; page < 3; page++)
        {
            var batch = await client.SearchAsync(series.SearchQuery, series.SearchFloorUsd, settings.ZipCode,
                settings.UsOnlyItems ? "US" : null, limit: 100, offset: page * 100, ct: ct);
            rawCount += batch.Count;
            foreach (var l in batch)
            {
                if (string.IsNullOrEmpty(l.ItemId) || !seen.Add(l.ItemId)) continue;
                var part = filter.Evaluate(series, l, median);
                if (part == null || part.RejectReason != null) continue;   // other series / certain junk
                if (part.IsVariantCandidate) { variants.Add(part); continue; }  // drop-down listing
                if (part.FlagReason.Length == 0) clean.Add(part);
                else { part.FlagReason = TruncFlags(part.FlagReason); flagged.Add(part); }
            }
            if (clean.Count >= 8 && flagged.Count >= 2 || batch.Count < 100) break;
            if (ct.IsCancellationRequested) break;
        }
        SortParts(series, clean);
        SortParts(series, flagged);

        await DeepVerifyPartsAsync(client, filter, series, clean, flagged, variants, ct);
        return (clean, flagged, variants, rawCount);
    }

    /// <summary>Same deep verification as GPUs, with a separate verdict cache (a RAM
    /// stick listed under "Memory (RAM)" is junk for a GPU search but exactly right
    /// for a RAM search). Also patches the authoritative shipping cost onto the
    /// cheapest listings, promoting unknown-shipping listings back to clean.
    ///
    /// v1.7 - multi-variation ("drop-down") listings: the single-item response exposes
    /// primaryItemGroup, and the item-group endpoint returns EVERY selection with its
    /// own price, shipping and ?var= URL. The parent listing (whose search price is
    /// only the cheapest variant) is removed and replaced by its per-selection items -
    /// each selection counts as its own item that links to the same listing. Group
    /// expansions are cached per scan run; the per-item verdict cache also remembers
    /// which items ARE variation roots so later scans skip straight to the expansion.</summary>
    private async Task DeepVerifyPartsAsync(EbayClient client, PartListingFilter filter, PartSeries series,
        List<PartListing> clean, List<PartListing> flagged, List<PartListing> variants, CancellationToken ct)
    {
        var median = PartMarketMedian(series);
        var toRemove = new List<PartListing>();
        var toPromote = new List<PartListing>();

        // Process order: cheapest clean (the price leaders), the drop-down suspects
        // (expansion candidates), then the top flagged ones.
        var targets = clean.Take(5).ToList();
        targets.AddRange(variants.Take(3));
        targets.AddRange(flagged.Take(3));

        foreach (var p in targets)
        {
            if (ct.IsCancellationRequested) break;
            var l = p.Candidate;
            if (string.IsNullOrEmpty(l.ItemId)) continue;

            string? reason;
            double? shipInfo = null;
            string? cachedGroup = null;
            var cached = _db.GetPartVerification(l.ItemId);
            var needFetch = cached is null;
            if (cached is { } v)
            {
                reason = v.ok ? null : v.reason;
                shipInfo = v.shipCost;
                cachedGroup = v.variationGroup;
                if (l.Shipping is null && v.shipCost is null) needFetch = true;
            }
            else reason = null;

            EbayClient.ItemDetails? details = null;
            if (needFetch)
            {
                details = await client.GetItemAsync(l.ItemId, ct);
                if (details != null)
                {
                    reason = PartListingFilter.VerifyItemDetails(details.CategoryPath);
                    shipInfo = details.ShippingCost is { } s ? (double)s : -1.0;
                    _db.SavePartVerification(l.ItemId, reason == null, reason ?? "", shipInfo, details.VariationGroupId);
                    cachedGroup = details.VariationGroupId;
                }
                // details == null: unverifiable (ended item, hiccup) - keep the listing as-is
            }

            // ---- multi-variation expansion ----
            if (cachedGroup is { Length: > 0 } gid)
            {
                if (!_groupCache.TryGetValue(gid, out var groupVariants))
                {
                    groupVariants = await client.GetItemGroupAsync(gid, ct);
                    _groupCache[gid] = groupVariants;
                }
                if (groupVariants.Count > 0)
                {
                    // The parent's price is only the cheapest variant - never attributable.
                    toRemove.Add(p);
                    foreach (var g in groupVariants)
                    {
                        var vc = VariantCandidate(l, g);
                        var vp = filter.Evaluate(series, vc, median);
                        if (vp == null || vp.RejectReason != null) continue;   // other capacity / junk variant
                        if (vp.IsVariantCandidate) continue;                     // label still ambiguous
                        if (vp.FlagReason.Length == 0) clean.Add(vp);
                        else { vp.FlagReason = TruncFlags(vp.FlagReason); flagged.Add(vp); }
                    }
                    continue;
                }
                // Expansion returned nothing (hiccup): the parent cannot be priced per
                // selection - keep it OUT of the stats but visible.
                if (p.IsVariantCandidate)
                {
                    toRemove.Add(p);
                    p.FlagReason = TruncFlags("multi-variation listing - per-selection prices unavailable");
                    flagged.Add(p);
                }
                continue;
            }

            // Not a variation: an unattributable multi-option title (options in the
            // title, but the item has no drop-down) can never be priced - drop it.
            // (PSU listings legitimately carry no capacity, so the variant flag - not
            // the capacity - decides this.)
            if (p.IsVariantCandidate) continue;

            // Authoritative shipping patch.
            if (l.Shipping is null && shipInfo is >= 0 and double ship)
            {
                l.Shipping = (decimal)ship;
                var again = filter.Evaluate(series, l, median);
                if (again == null || again.RejectReason != null) { toRemove.Add(p); continue; }
                p.FlagReason = TruncFlags(again.FlagReason);
                p.AdjustedPerGb = again.AdjustedPerGb;   // re-ranked with the real total
                if (again.FlagReason.Length == 0) { toPromote.Add(p); continue; }
            }

            if (reason != null)
            {
                p.RejectReason = $"verified junk: {reason}";
                toRemove.Add(p);
                Log.Info($"  deep-verified reject: {TruncTitle(l.Title)} ({reason})");
            }
        }

        foreach (var p in toRemove) { clean.Remove(p); flagged.Remove(p); }
        foreach (var p in toPromote) if (flagged.Remove(p)) clean.Add(p);
        SortParts(series, clean);
        SortParts(series, flagged);
    }

    /// <summary>Builds a ListingCandidate for one selection of a multi-variation
    /// listing: its own itemId, its own price/shipping, a URL that links straight to
    /// this exact selection, and the selection's label ("256GB", "i7-2600K") so the
    /// parser can attribute it correctly despite the ambiguous parent title.</summary>
    private static ListingCandidate VariantCandidate(ListingCandidate parent, EbayClient.GroupVariant g) => new()
    {
        ItemId = g.ItemId,
        Title = g.Title,
        Url = g.Url,
        Price = g.Price,
        Shipping = g.Shipping,
        Currency = g.Currency,
        Condition = g.Condition,
        Seller = parent.Seller,
        SellerFeedbackScore = parent.SellerFeedbackScore,
        SellerFeedbackPct = parent.SellerFeedbackPct,
        PrimaryCategory = parent.PrimaryCategory,
        ItemEndDate = parent.ItemEndDate,
        VariantLabel = g.VariantLabel,
        IsVariant = true,
    };

    private void RecordPart(long runId, PartSeries series, List<PartListing> clean, List<PartListing> flagged, int rawCount)
    {
        var now = DateTime.UtcNow;
        // RAM keeps 12 clean snapshots: the max-sticks and speed sub-filters pick the
        // best listing that matches from this pool, and the cheapest 5 alone can be
        // all 4-stick kits (or all single sticks) - not enough to filter on.
        var cleanKeep = series.Kind == PartKind.Ram ? 12 : 6;
        var snapshotRows = clean.Take(cleanKeep).Select((p, i) => PartRow(p, i + 1, "")).ToList();
        snapshotRows.AddRange(flagged.Take(5).Select((p, i) => PartRow(p, 100 + i + 1, p.FlagReason)));
        if (snapshotRows.Count > 0)
            _db.InsertSnapshots(runId, series.Id, now, snapshotRows);

        if (clean.Count == 0)
        {
            if (flagged.Count > 0)
                Log.Info($"  {series.Name}: 0 clean, {flagged.Count} flagged for review (best ${BestText(flagged[0])}: {TruncFlags(flagged[0].FlagReason)}).");
            return;
        }

        // RAM charts track $/GB (capacities vary inside a speed series); drive charts
        // track total price (capacity is fixed inside a bucket). Both average the
        // lowest 3 clean listings, exactly like the GPU pipeline. Since v1.6 RAM rows
        // also carry that average in plain dollars (avg_low3_total) so the price
        // history chart can plot it without the $/TB unit the lists no longer use.
        var top = clean.Take(3).ToList();
        var avgLow3 = series.Kind == PartKind.Ram
            ? top.Average(p => p.PerGb)
            : top.Average(p => (double)p.Total);
        var avgLow3Total = series.Kind == PartKind.Ram ? (double?)top.Average(p => p.Total) : null;
        var low1 = top[0];
        _db.InsertPricePoint(runId, new PricePoint
        {
            RunId = runId,
            ModelId = series.Id,
            Ts = now,
            AvgLow3 = avgLow3,
            Low1Price = (double)low1.Candidate.Price,
            Low1Ship = (double)(low1.Candidate.Shipping ?? 0m),
            Low1Total = (double)low1.Candidate.Total,
            Low1ItemId = low1.Candidate.ItemId,
            Low1Title = low1.Candidate.Title,
            Low1Url = low1.Candidate.Url,
            Low1Seller = low1.Candidate.Seller,
            Low1Condition = low1.Candidate.Condition,
            Low1End = low1.Candidate.ItemEndDate,
            ListingsFound = rawCount,
            ListingsValid = clean.Count,
            Low1PerGb = series.Kind is PartKind.Ram or PartKind.Drive ? low1.PerGb : null,
            AvgLow3Total = avgLow3Total,
        });
        Log.Info($"  {series.Name}: avg(lowest {top.Count}) {(series.Kind == PartKind.Ram ? $"${avgLow3:F3}/GB" : $"${avgLow3:F2}")} | lowest {BestText(low1)}" +
                 (flagged.Count > 0 ? $" | {flagged.Count} flagged" : "") +
                 $" ({TruncTitle(low1.Candidate.Title)})");
    }

    private static string BestText(PartListing p) => p.Series.Kind switch
    {
        PartKind.Ram => $"${p.PerGb:F2}/GB (${p.Total:F2})",
        PartKind.Psu => $"${p.Total:F2}",
        _ => $"${p.Total:F2} (${p.PerGb:F3}/GB)",
    };

    private static ListingSnapshotRow PartRow(PartListing p, int rank, string flag) => new()
    {
        ModelId = "", Ts = default, Rank = rank,
        ItemId = p.Candidate.ItemId, Title = p.Candidate.Title,
        Price = (double)p.Candidate.Price,
        Ship = p.Candidate.Shipping is null ? -1 : (double)p.Candidate.Shipping,
        Total = p.Candidate.Shipping is null ? (double)p.Candidate.Price : (double)p.Candidate.Total,
        Seller = p.Candidate.Seller, Url = p.Candidate.Url, Condition = p.Candidate.Condition,
        EndTime = p.Candidate.ItemEndDate, LotCount = p.Series.Kind == PartKind.Ram ? p.Sticks : 1,
        Flag = flag,
        CapacityGb = p.CapacityGb > 0 ? p.CapacityGb : null,
        Sticks = p.Series.Kind == PartKind.Ram ? p.Sticks : null,
        SpeedMt = p.Series.Kind == PartKind.Ram ? p.SpeedMt : null,
        PerGb = p.Series.Kind is PartKind.Ram or PartKind.Drive ? p.PerGb : null,
        AdjPerGb = p.Series.Kind == PartKind.Ram ? p.AdjustedPerGb : null,
    };

    private void Record(long runId, GpuModel model, List<ListingCandidate> clean, List<ListingCandidate> flagged, int rawCount)
    {
        var now = DateTime.UtcNow;

        // Snapshots: clean listings first (rank 1..N), then flagged ones for review (rank 100+).
        var snapshotRows = clean.Take(5).Select((l, i) => Row(l, i + 1, "")).ToList();
        snapshotRows.AddRange(flagged.Take(5).Select((l, i) => Row(l, 100 + i + 1, l.FlagReason)));
        if (snapshotRows.Count > 0)
            _db.InsertSnapshots(runId, model.Id, now, snapshotRows);

        if (clean.Count == 0)
        {
            if (flagged.Count > 0)
                Log.Info($"  {model.Name}: 0 clean, {flagged.Count} flagged for review (cheapest ${flagged[0].PerCardTotal:F2}: {TruncFlags(flagged[0].FlagReason)}).");
            return;
        }

        // Price point: averages come from CLEAN listings only - junk never touches the stats.
        var top = clean.Take(3).ToList();
        var avgLow3 = top.Average(l => (double)l.PerCardTotal);
        var low1 = top[0];
        var point = new PricePoint
        {
            RunId = runId,
            ModelId = model.Id,
            Ts = now,
            AvgLow3 = avgLow3,
            Low1Price = (double)low1.Price,
            Low1Ship = (double)(low1.Shipping ?? 0m),
            Low1Total = (double)low1.Total,
            Low1ItemId = low1.ItemId,
            Low1Title = low1.Title,
            Low1Url = low1.Url,
            Low1Seller = low1.Seller,
            Low1Condition = low1.Condition,
            Low1End = low1.ItemEndDate,
            Low1IsLot = low1.CardCount > 1,
            ListingsFound = rawCount,
            ListingsValid = clean.Count,
        };
        _db.InsertPricePoint(runId, point);
        Log.Info($"  {model.Name}: avg(lowest {top.Count}) ${avgLow3:F2} | lowest ${low1.Total:F2}" +
                 (flagged.Count > 0 ? $" | {flagged.Count} flagged for review" : "") +
                 $" ({TruncTitle(low1.Title)})");
    }

    private static ListingSnapshotRow Row(ListingCandidate l, int rank, string flag) => new()
    {
        ModelId = "", Ts = default, Rank = rank, ItemId = l.ItemId, Title = l.Title,
        Price = (double)l.Price,
        // -1 marks "shipping unknown" (flagged rows only) so the UI can render it
        // distinctly from genuinely free shipping.
        Ship = l.Shipping is null ? -1 : (double)l.Shipping,
        Total = l.Shipping is null ? (double)l.Price : (double)l.Total,
        Seller = l.Seller, Url = l.Url, Condition = l.Condition, EndTime = l.ItemEndDate,
        LotCount = l.CardCount, Flag = flag,
    };

    private static string TruncTitle(string t) => t.Length <= 70 ? t : t[..70] + "...";

    private void Report(int done, int total, string model, string phase, bool isFinished = false) =>
        Progress?.Invoke(new ScanProgress { Done = done, Total = total, CurrentModel = model, Phase = phase, IsFinished = isFinished });
}
