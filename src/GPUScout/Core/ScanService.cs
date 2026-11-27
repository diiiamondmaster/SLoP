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

    public bool IsRunning { get; private set; }
    public event Action<ScanProgress>? Progress;
    public event Action? ScanFinished;

    /// <summary>When set (demo mode), replaces the eBay scan with a synthetic one.</summary>
    public static Func<IEnumerable<GpuModel>, (int ok, int empty, int err)>? DemoScanOverride;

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
        var models = (onlyModels ?? EnabledModels(settings)).ToList();
        var summary = new ScanSummary();
        if (models.Count == 0)
        {
            Log.Warn("Scan requested but no models are enabled.");
            return summary;
        }

        // Demo mode: no network, synthesize results so the whole flow is testable offline.
        if (DemoScanOverride != null)
        {
            Report(0, models.Count, "demo scan", "searching");
            var (ok, empty, _) = DemoScanOverride(models);
            summary.ModelsOk = ok;
            summary.ModelsEmpty = empty;
            Report(models.Count, models.Count, "", "finished", isFinished: true);
            return summary;
        }

        if (string.IsNullOrWhiteSpace(settings.EbayAppId) || string.IsNullOrWhiteSpace(settings.EbayCertId))
        {
            Log.Warn("Scan aborted: eBay API keys are not configured (see Settings).");
            throw new EbayApiException(0, "eBay API keys are not configured. Open Settings and enter your App ID and Cert ID.");
        }

        var ct = cts.Token;
        using var client = new EbayClient(settings.EbayAppId, settings.EbayCertId, settings.ApiBaseUrl);
        var filterOpts = new FilterOptions
        {
            IncludeMultiCardLots = settings.IncludeMultiCardLots,
            MinTotalFloorUsd = settings.MinTotalFloorUsd,
            MsrpFloorFraction = settings.MsrpFloorFraction,
            GenericExclusions = settings.GenericExclusions,
            ExtraExclusions = settings.ExtraExclusions,
        };
        var filter = new ListingFilter(_catalog, filterOpts);

        var runId = _db.BeginRun(trigger);
        Log.Info($"Scan started ({trigger}): {models.Count} models.");
        int done = 0;
        foreach (var model in models)
        {
            if (ct.IsCancellationRequested) break;
            Report(done, models.Count, model.Name, "searching");
            try
            {
                var listings = await FetchAndFilterAsync(client, filter, model, settings, ct);
                Record(runId, model, listings);
                if (listings.Count == 0) { summary.ModelsEmpty++; Log.Info($"  {model.Name}: no valid used listings found."); }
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
            Report(done, models.Count, model.Name, "done");
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
        }

        var note = ct.IsCancellationRequested ? "cancelled" : null;
        _db.FinishRun(runId, summary.ModelsOk, summary.ModelsErr, summary.ModelsEmpty, note);
        Log.Info($"Scan finished: {summary.ModelsOk} ok, {summary.ModelsEmpty} empty, {summary.ModelsErr} errors, {client.ApiCallCount} API calls.");
        Report(models.Count, models.Count, "", "finished", isFinished: true);
        return summary;
    }

    private IEnumerable<GpuModel> EnabledModels(AppSettings settings) =>
        _catalog.Models.Where(m => !settings.DisabledModels.Contains(m.Id));

    private async Task<List<ListingCandidate>> FetchAndFilterAsync(EbayClient client, ListingFilter filter,
        GpuModel model, AppSettings settings, CancellationToken ct)
    {
        var collected = new List<ListingCandidate>();
        for (int page = 0; page < 2; page++)
        {
            var offset = page * 100;
            var results = await client.SearchAsync(model.SearchQuery, model.ApiPriceFloor, settings.ZipCode,
                settings.UsOnlyItems ? "US" : null, limit: 100, offset: offset, ct: ct);
            var seen = collected.Select(c => c.ItemId).ToHashSet();
            foreach (var l in results)
            {
                if (seen.Contains(l.ItemId)) continue;
                seen.Add(l.ItemId);
                l.CardCount = ListingFilter.DetectCardCount(l.Title);
                l.RejectReason = filter.Evaluate(model, l);
                if (l.RejectReason == null) collected.Add(l);
            }
            if (collected.Count >= 3 || results.Count < 100) break; // enough valid listings, or no more pages
            if (ct.IsCancellationRequested) break;
        }
        return collected
            .OrderBy(l => l.PerCardTotal)
            .ToList();
    }

    private void Record(long runId, GpuModel model, List<ListingCandidate> valid)
    {
        if (valid.Count == 0) return;
        var top = valid.Take(3).ToList();
        var avgLow3 = top.Average(l => (double)l.PerCardTotal);
        var now = DateTime.UtcNow;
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
            ListingsFound = valid.Count,
            ListingsValid = valid.Count,
        };
        _db.InsertPricePoint(runId, point);
        _db.InsertSnapshots(runId, model.Id, now, valid.Take(5).Select((l, i) => new ListingSnapshotRow
        {
            ModelId = model.Id, Ts = now, Rank = i + 1, ItemId = l.ItemId, Title = l.Title,
            Price = (double)l.Price, Ship = (double)(l.Shipping ?? 0m), Total = (double)l.Total,
            Seller = l.Seller, Url = l.Url, Condition = l.Condition, EndTime = l.ItemEndDate,
            LotCount = l.CardCount,
        }));
        Log.Info($"  {model.Name}: avg(lowest {top.Count}) ${avgLow3:F2} | lowest ${low1.Total:F2} ({TruncTitle(low1.Title)})");
    }

    private static string TruncTitle(string t) => t.Length <= 70 ? t : t[..70] + "...";

    private void Report(int done, int total, string model, string phase, bool isFinished = false) =>
        Progress?.Invoke(new ScanProgress { Done = done, Total = total, CurrentModel = model, Phase = phase, IsFinished = isFinished });
}
