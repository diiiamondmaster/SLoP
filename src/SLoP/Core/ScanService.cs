using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core;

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

    // v3.1 scan bookkeeping - the "verbose local checker" readout the owner asked for:
    // every reject/demotion the local gates make is tallied by reason and summarized
    // in the scan-end log line, so a bad filter is visible in the log, not silent.
    private readonly Dictionary<string, int> _localCheckerTally = new();
    private void Tally(string reason, int n = 1)
    {
        lock (_localCheckerTally) _localCheckerTally[reason] = _localCheckerTally.GetValueOrDefault(reason) + n;
    }

    /// <summary>Consecutive targets that failed with eBay 429. Three in a row means
    /// eBay is refusing the app for real (burst or daily limit) - the scan stops
    /// instead of burning more quota on doomed retries (v3.1).</summary>
    private int _consecutive429;
    private const int AbortAfterConsecutive429 = 3;
    private bool RateLimitedAbort => _consecutive429 >= AbortAfterConsecutive429;

    public bool IsRunning { get; private set; }
    public event Action<ScanProgress>? Progress;
    public event Action? ScanFinished;

    /// <summary>When set (demo mode), replaces the eBay scan with a synthetic one.</summary>
    public static Func<IEnumerable<GpuModel>, (int ok, int empty, int err)>? DemoScanOverride;
    /// <summary>When set (demo mode), replaces the parts scan with a synthetic one.</summary>
    public static Func<IEnumerable<PartSeries>, (int ok, int empty, int err)>? DemoPartsScanOverride;
    /// <summary>When set (demo mode), replaces the RAM group scan with a synthetic one.</summary>
    public static Func<IEnumerable<RamScanGroup>, (int ok, int empty, int err)>? DemoRamScanOverride;
    /// <summary>When set (demo mode), replaces the drive GROUP scan with a synthetic one (v3.2).</summary>
    public static Func<IEnumerable<DriveScanGroup>, (int ok, int empty, int err)>? DemoDriveScanOverride;
    /// <summary>When set (demo mode), replaces the CPU scan with a synthetic one.</summary>
    public static Func<IEnumerable<CpuModel>, (int ok, int empty, int err)>? DemoCpuScanOverride;

    /// <summary>Set by AppServices: tells the scan whether an item id was kicked by
    /// the user (v2.3). Kicked items are skipped outright - never recorded, never
    /// counted, never shown again.</summary>
    public Func<string, bool>? IsKicked { get; set; }

    public ScanService(GpuCatalog catalog, Db db, Func<AppSettings> settingsProvider, ApiQuota? quota = null)
    {
        _catalog = catalog;
        _db = db;
        _settingsProvider = settingsProvider;
        Quota = quota;
    }

    /// <summary>Shared API quota tracker (call counting). Null in demo mode and unit
    /// tests - scanning runs unpaced.</summary>
    public ApiQuota? Quota { get; }

    /// <summary>Funnel every eBay request the scan makes into the quota tracker
    /// (call counting only since v2.1.1 - the day budget is the sole gate; the old
    /// rolling-hour pacing waits were removed with the burst cap). v3.1: the kind
    /// (search/item/group/token) rides along so the tracker can break the day down.</summary>
    private void HookQuota(EbayClient client)
    {
        if (Quota == null) return;
        Quota.DailyLimit = _settingsProvider().ApiDailyLimit;
        client.ApiCallObserver = Quota.CountCall;
    }

    /// <summary>Hard stop: true when the day budget is fully spent - aborts the sweep.
    /// v2.3: a MANUAL scan runs every enabled category regardless of the pacing
    /// target (the user asked for complete manual sweeps - the soft budget stop was
    /// what left blank categories); it only stops at the eBay hard daily limit itself,
    /// where every further call would error anyway. Scheduled and partial scans keep
    /// the soft 97% gate.</summary>
    private bool DayBudgetOut(bool manual)
        => Quota == null
            ? false
            : manual ? Quota.UsedToday >= Quota.DailyLimit
                     : Quota.RemainingToTarget(0.97) <= 0;

    public void Cancel() => _cts?.Cancel();

    public bool RunIfIdle(string trigger, IEnumerable<GpuModel>? onlyModels = null)
        => RunIfIdle(new ScanRequest { Trigger = trigger, GpuModels = onlyModels?.ToList() });

    /// <summary>Launches any scan (full or partial subset) when idle.</summary>
    public bool RunIfIdle(ScanRequest request)
    {
        lock (_runLock)
        {
            if (IsRunning) return false;
            IsRunning = true;
        }
        _ = Task.Run(async () =>
        {
            try { await RunScanAsync(request, CancellationTokenSourceFactory()); }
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

    /// <summary>Legacy entry (tests): a full scan, optionally restricted to GPU models.</summary>
    public Task<ScanSummary> RunScanAsync(string trigger, IEnumerable<GpuModel>? onlyModels, CancellationTokenSource cts)
        => RunScanAsync(new ScanRequest { Trigger = trigger, GpuModels = onlyModels?.ToList() }, cts);

    /// <summary>Runs the request's targets (null list = every enabled target of that
    /// kind; a partial request carries explicit subsets chosen by the scan planner).
    /// Call via RunIfIdle.</summary>
    public async Task<ScanSummary> RunScanAsync(ScanRequest request, CancellationTokenSource cts)
    {
        var settings = _settingsProvider();
        var models = request.GpuModels ?? (settings.ScanGpus ? EnabledModels(settings).ToList() : new List<GpuModel>());
        var scanGpus = models.Count > 0;
        // v2.2: RAM sweeps by scan GROUP (family x per-stick GB) - the search unit -
        // and every other part kind by series as before. v3.2: drives sweep by
        // GROUP too (type x capacity) - the NVMe gen series ride inside the group.
        var ramGroups = request.RamGroups ?? (settings.ScanRam ? PartsCatalog.RamGroups.ToList() : new List<RamScanGroup>());
        var driveGroups = request.DriveGroups ?? (settings.ScanDrives ? PartsCatalog.DriveGroups.ToList() : new List<DriveScanGroup>());
        var series = request.PartSeries ?? EnabledNonDrivePartSeries(settings).ToList();
        // v6.0: gaming laptops sweep by GPU-family group (one search per family, the
        // title attributes each listing to its catalog model).
        var laptopGroups = request.LaptopGroups ?? (settings.ScanLaptops ? PartsCatalog.LaptopGroups.ToList() : new List<LaptopScanGroup>());
        // v3.2 fix (found while profiling): the ScanCpus toggle was IGNORED here -
        // request.CpuModels null + ScanCpus=false still swept EVERY CPU target
        // (a full search + 250 ms pause per model), burning quota on a disabled
        // category. Every other kind already honored its toggle.
        var cpus = request.CpuModels ?? (settings.ScanCpus ? EnabledCpuModels(settings).ToList() : new List<CpuModel>());
        var scanCpus = cpus.Count > 0;
        var summary = new ScanSummary();
        if (models.Count == 0 && series.Count == 0 && cpus.Count == 0 && ramGroups.Count == 0 && driveGroups.Count == 0 && laptopGroups.Count == 0)
        {
            Log.Warn("Scan requested but no models, part series or CPUs are enabled.");
            return summary;
        }

        // Demo mode: no network, synthesize results so the whole flow is testable offline.
        if (DemoScanOverride != null)
        {
            var totalTargets = models.Count + ramGroups.Count + driveGroups.Count + series.Count + cpus.Count + laptopGroups.Count;
            Report(0, totalTargets, "demo scan", "searching");
            var (ok, empty, _) = DemoScanOverride(models);
            summary.ModelsOk = ok;
            summary.ModelsEmpty = empty;
            if (DemoRamScanOverride != null && ramGroups.Count > 0)
            {
                var (rok, rempty, _) = DemoRamScanOverride(ramGroups);
                summary.ModelsOk += rok;
                summary.ModelsEmpty += rempty;
            }
            if (DemoDriveScanOverride != null && driveGroups.Count > 0)
            {
                var (dok, dempty, _) = DemoDriveScanOverride(driveGroups);
                summary.ModelsOk += dok;
                summary.ModelsEmpty += dempty;
            }
            if (DemoPartsScanOverride != null && series.Count > 0)
            {
                var (pok, pempty, _) = DemoPartsScanOverride(series);
                summary.ModelsOk += pok;
                summary.ModelsEmpty += pempty;
            }
            if (DemoCpuScanOverride != null && cpus.Count > 0)
            {
                var (cok, cempty, _) = DemoCpuScanOverride(cpus);
                summary.ModelsOk += cok;
                summary.ModelsEmpty += cempty;
            }
            Report(totalTargets, totalTargets, "", "finished", isFinished: true);
            return summary;
        }

        if (string.IsNullOrWhiteSpace(settings.EbayAppId) || string.IsNullOrWhiteSpace(settings.EbayCertId))
        {
            Log.Warn("Scan aborted: eBay API keys are not configured (see Settings).");
            throw new EbayApiException(0, "eBay API keys are not configured. Open Settings and enter your App ID and Cert ID.");
        }

        var ct = cts.Token;
        using var client = new EbayClient(settings.EbayAppId, settings.EbayCertId, settings.ApiBaseUrl);
        HookQuota(client);
        var filter = new ListingFilter(_catalog, BuildFilterOptions(settings));
        var partFilter = new PartListingFilter(BuildPartFilterOptions(settings));
        var cpuFilter = new CpuListingFilter(CpuCatalog.LoadDefault(), BuildCpuFilterOptions(settings));

        var runId = _db.BeginRun(request.Trigger, request.IsPartial);
        var total = models.Count + ramGroups.Count + driveGroups.Count + series.Count + cpus.Count + laptopGroups.Count;
        var manual = string.Equals(request.Trigger, "manual", StringComparison.OrdinalIgnoreCase);
        Log.Info($"Scan started ({request.Trigger}){(request.IsPartial ? " [PRIORITY PARTIAL]" : "")}{(manual ? " [FULL: manual scans bypass the soft budget]" : "")}: {models.Count} GPU models, {ramGroups.Count} RAM groups, {driveGroups.Count} drive groups, {series.Count} part series, {cpus.Count} CPUs.");
        _localCheckerTally.Clear();
        _partRun.Clear();   // v5.0: per-run part accumulator
        _partVerifyCalls = 0;
        _aiCallsThisRun = 0;   // v6.4: AI tie-breaker budget (cached verdicts are free)
        _aiBudget = settings.AiBudgetPerScan;
        _consecutive429 = 0;
        int done = 0;
        string? note = null;
        foreach (var model in models)
        {
            if (ct.IsCancellationRequested) break;
            if (RateLimitedAbort) { note = "rate-limited"; break; }
            if (DayBudgetOut(manual)) { Log.Warn("Scan stopped early: eBay API day budget is exhausted."); note = "quota"; break; }
            Report(done, total, model.Name, "searching");
            var callsBefore = client.ApiCallCount;
            var prev = PreviousCleanTotals(new[] { model.Id });
            try
            {
            var (clean, flagged, rawCount) = await FetchAndFilterAsync(client, filter, model, settings, ct);
                await ApplyAiGpuAsync(clean, flagged, model.Name, ct);
                Record(runId, model, clean, flagged, rawCount);
                _db.UpdateTargetStats(model.Id, "gpu", (int)(client.ApiCallCount - callsBefore),
                    CountChanged(clean.Select(c => (c.ItemId, (double)c.Total)), prev));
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
                if (RecordTargetError(model.Name, ex, summary)) { note = "rate-limited"; break; }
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

        // ---- RAM (v5.0): one search per (family x capacity chunk). The chunk's
        // OR-grouped query returns every kit in that capacity band, and the filter
        // cross-routes each listing into its matching (family, form factor, ECC,
        // total GB) series - including capacities from the other chunk. ----
        foreach (var g in ramGroups)
        {
            if (ct.IsCancellationRequested) break;
            if (RateLimitedAbort) { note = "rate-limited"; break; }
            if (DayBudgetOut(manual)) { Log.Warn("Scan stopped early: eBay API day budget is exhausted."); note = "quota"; break; }
            Report(done, total, g.Name, "searching");
            var callsBefore = client.ApiCallCount;
            var prev = PreviousCleanTotals(g.Series.Select(s => s.Id));
            try
            {
                var (clean, flagged, rawCount) = await FetchAndFilterRamAsync(client, partFilter, g, settings, ct);
                await ApplyAiPartsAsync(clean, flagged, ct);
                RecordPartList(runId, clean, flagged, rawCount);
                _db.UpdateTargetStats(g.Id, "ram-group", (int)(client.ApiCallCount - callsBefore),
                    CountChanged(clean.Select(p => (p.Candidate.ItemId, (double)p.Total)), prev));
                if (clean.Count == 0 && flagged.Count == 0)
                {
                    summary.ModelsEmpty++;
                }
                else summary.ModelsOk++;
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                if (RecordTargetError(g.Name, ex, summary)) { note = "rate-limited"; break; }
            }
            done++;
            Report(done, total, g.Name, "done");
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
        }

        // ---- Drives (v3.2): one search per (type x capacity) GROUP; each search's
        // listings are attributed to the NVMe generation series inside the group
        // (explicit gen token > known model > Gen3 default), exactly like RAM groups
        // attribute listings to (sticks x speed) series. The search count is identical
        // to the pre-v3.2 per-series drive scans - the gen split adds ZERO calls. ----
        foreach (var g in driveGroups)
        {
            if (ct.IsCancellationRequested) break;
            if (RateLimitedAbort) { note = "rate-limited"; break; }
            if (DayBudgetOut(manual)) { Log.Warn("Scan stopped early: eBay API day budget is exhausted."); note = "quota"; break; }
            Report(done, total, g.Name, "searching");
            var callsBefore = client.ApiCallCount;
            var prev = PreviousCleanTotals(g.Series.Select(s => s.Id));
            try
            {
                var (clean, flagged, rawCount) = await FetchAndFilterDriveGroupAsync(client, partFilter, g, settings, ct);
                await ApplyAiPartsAsync(clean, flagged, ct);
                RecordPartList(runId, clean, flagged, rawCount);
                _db.UpdateTargetStats(g.Id, "drive-group", (int)(client.ApiCallCount - callsBefore),
                    CountChanged(clean.Select(p => (p.Candidate.ItemId, (double)p.Total)), prev));
                if (clean.Count == 0 && flagged.Count == 0)
                {
                    summary.ModelsEmpty++;
                    Log.Info($"  {g.Name}: no valid listings found.");
                }
                else summary.ModelsOk++;
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                if (RecordTargetError(g.Name, ex, summary)) { note = "rate-limited"; break; }
            }
            done++;
            Report(done, total, g.Name, "done");
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
        }

        // ---- Gaming laptops (v6.0): one search per GPU family; each search's
        // listings are attributed to the catalog model the title names (the RAM
        // group pattern), with the completeness state ("no ram", "no charger"...)
        // captured as listing attributes. ----
        foreach (var g in laptopGroups)
        {
            if (ct.IsCancellationRequested) break;
            if (RateLimitedAbort) { note = "rate-limited"; break; }
            if (DayBudgetOut(manual)) { Log.Warn("Scan stopped early: eBay API day budget is exhausted."); note = "quota"; break; }
            Report(done, total, g.Name, "searching");
            var callsBefore = client.ApiCallCount;
            var prev = PreviousCleanTotals(g.Series.Select(s => s.Id));
            try
            {
                var (clean, flagged, rawCount) = await FetchAndFilterLaptopGroupAsync(client, partFilter, g, settings, ct);
                await ApplyAiPartsAsync(clean, flagged, ct);
                RecordPartList(runId, clean, flagged, rawCount);
                _db.UpdateTargetStats(g.Id, "laptop-group", (int)(client.ApiCallCount - callsBefore),
                    CountChanged(clean.Select(p => (p.Candidate.ItemId, (double)p.Total)), prev));
                if (clean.Count == 0 && flagged.Count == 0)
                {
                    summary.ModelsEmpty++;
                    Log.Info($"  {g.Name}: no valid listings found.");
                }
                else summary.ModelsOk++;
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                if (RecordTargetError(g.Name, ex, summary)) { note = "rate-limited"; break; }
            }
            done++;
            Report(done, total, g.Name, "done");
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
        }

        foreach (var s in series)
        {
            if (ct.IsCancellationRequested) break;
            if (RateLimitedAbort) { note = "rate-limited"; break; }
            if (DayBudgetOut(manual)) { Log.Warn("Scan stopped early: eBay API day budget is exhausted."); note = "quota"; break; }
            Report(done, total, s.Name, "searching");
            var callsBefore = client.ApiCallCount;
            var prev = PreviousCleanTotals(new[] { s.Id });
            try
            {
                var (clean, flagged, rawCount) = await FetchAndFilterPartAsync(client, partFilter, s, settings, ct);
                await ApplyAiPartsAsync(clean, flagged, ct);
                RecordPartList(runId, clean, flagged, rawCount);
                _db.UpdateTargetStats(s.Id, "part", (int)(client.ApiCallCount - callsBefore),
                    CountChanged(clean.Select(p => (p.Candidate.ItemId, (double)p.Total)), prev));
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
                if (RecordTargetError(s.Name, ex, summary)) { note = "rate-limited"; break; }
            }
            done++;
            Report(done, total, s.Name, "done");
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
        }

        if (scanCpus && !ct.IsCancellationRequested)
        {
            try { await Task.Delay(400, ct); } catch (OperationCanceledException) { }
        }
        foreach (var cpu in cpus)
        {
            if (ct.IsCancellationRequested) break;
            if (RateLimitedAbort) { note = "rate-limited"; break; }
            if (DayBudgetOut(manual)) { Log.Warn("Scan stopped early: eBay API day budget is exhausted."); note = "quota"; break; }
            Report(done, total, cpu.Name, "searching");
            var callsBefore = client.ApiCallCount;
            var prev = PreviousCleanTotals(new[] { cpu.Id });
            try
            {
                var (clean, flagged, rawCount) = await FetchAndFilterCpuAsync(client, cpuFilter, cpu, settings, ct);
                RecordCpu(runId, cpu, clean, flagged, rawCount);
                _db.UpdateTargetStats(cpu.Id, "cpu", (int)(client.ApiCallCount - callsBefore),
                    CountChanged(clean.Select(c => (c.ItemId, (double)c.Total)), prev));
                if (clean.Count == 0 && flagged.Count == 0)
                {
                    summary.ModelsEmpty++;
                    Log.Info($"  {cpu.Name}: no valid listings found.");
                }
                else summary.ModelsOk++;
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                if (RecordTargetError(cpu.Name, ex, summary)) { note = "rate-limited"; break; }
            }
            done++;
            Report(done, total, cpu.Name, "done");
            try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; }
        }

        if (ct.IsCancellationRequested) note = "cancelled";
        Quota?.Flush();
        _db.FinishRun(runId, summary.ModelsOk, summary.ModelsErr, summary.ModelsEmpty, note, (int)client.ApiCallCount);
        Log.Info($"Scan finished: {summary.ModelsOk} ok");
        Log.Info($"Scan finished: {summary.ModelsOk} ok, {summary.ModelsEmpty} empty, {summary.ModelsErr} errors, {client.ApiCallCount} API calls " +
                 $"({client.SearchCalls} searches, {client.ItemCalls} item lookups, {client.GroupCalls} group calls, {client.RetriedCalls} retries, {client.TokenCalls} token).");
        lock (_localCheckerTally)
        {
            var tally = _localCheckerTally.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value} {kv.Key}").ToList();
            if (tally.Count > 0)
                Log.Info($"Local checker this scan: {string.Join(" | ", tally)}.");
        }
        if (Quota != null)
        {
            var kinds = Quota.KindTotalsToday();
            Log.Info($"API usage today: {Quota.UsedToday}/{Quota.DailyLimit} calls ({100.0 * Quota.UsedToday / Quota.DailyLimit:0.#}% of the daily limit; " +
                     $"{kinds.GetValueOrDefault("search")} searches, {kinds.GetValueOrDefault("item")} item lookups, {kinds.GetValueOrDefault("group")} group calls, {kinds.GetValueOrDefault("token")} token).");
        }
        // v6.4: deal watcher pass - compare every series' new best against the
        // previous scan's and record the 20%-below alerts for the Scan page.
        try
        {
            var alerts = DealWatcher.Evaluate(_db);
            if (alerts > 0)
                Log.Info($"Deal watcher: {alerts} new deal alert(s) recorded (Scan page shows them).");
        }
        catch (Exception wex) { Log.Error("Deal watcher failed", wex); }

        Report(total, total, "", "finished", isFinished: true);
        return summary;
    }

    /// <summary>Records a failed target and decides whether the whole scan should
    /// stop: three consecutive 429s mean eBay is refusing the application for
    /// real (burst or daily limit reached), and every further call only burns
    /// quota for nothing (v3.1).</summary>
    private bool RecordTargetError(string name, Exception ex, ScanSummary summary)
    {
        summary.ModelsErr++;
        var msg = $"{name}: {ex.Message}";
        summary.Errors.Add(msg);
        Log.Error($"  {msg}");
        if (ex is EbayApiException { HttpStatus: 429 })
        {
            _consecutive429++;
            if (RateLimitedAbort)
            {
                Log.Warn($"  {AbortAfterConsecutive429} consecutive targets rate-limited by eBay (429) - stopping the scan to save the remaining quota. Today's counter: {Quota?.UsedToday ?? 0}/{Quota?.DailyLimit ?? 0}.");
                return true;
            }
        }
        else _consecutive429 = 0;
        return false;
    }

    private IEnumerable<GpuModel> EnabledModels(AppSettings settings) =>
        _catalog.Models.Where(m => !settings.DisabledModels.Contains(m.Id));

    /// <summary>The target's latest clean listing totals (itemId -> total), captured
    /// BEFORE the scan overwrites them - the "previous results" the per-target
    /// change accounting compares against.</summary>
    private Dictionary<string, double> PreviousCleanTotals(IEnumerable<string> targetIds)
    {
        var snap = _db.LatestSnapshotsBatch(targetIds, 10, "ebay");
        return snap.Values.SelectMany(v => v)
            .Where(s => !s.IsFlagged)
            .GroupBy(s => s.ItemId)
            .ToDictionary(g => g.Key, g => g.First().Total);
    }

    /// <summary>How many of the current clean results CHANGED vs the previous scan:
    /// a new listing counts, and so does a listing whose total moved (by more than 2%
    /// or a dollar - rounding noise doesn't count). This is the numerator of the
    /// priority yield (changes per API call) that ranks partial scans.</summary>
    private static int CountChanged(IEnumerable<(string itemId, double total)> current, Dictionary<string, double> previous)
    {
        int changes = 0;
        foreach (var (itemId, total) in current)
        {
            if (!previous.TryGetValue(itemId, out var prevTotal)) changes++;
            else if (Math.Abs(total - prevTotal) > Math.Max(1.0, prevTotal * 0.02)) changes++;
        }
        return changes;
    }

    private static IEnumerable<CpuModel> EnabledCpuModels(AppSettings settings) =>
        CpuCatalog.LoadDefault().Models.Where(m => !settings.DisabledModels.Contains(m.Id));

    /// <summary>Non-drive part series enabled for scanning (PSUs, boards).
    /// RAM is swept by <see cref="PartsCatalog.RamGroups"/> and drives by
    /// <see cref="PartsCatalog.DriveGroups"/> (v3.2), not by series.</summary>
    private static IEnumerable<PartSeries> EnabledNonDrivePartSeries(AppSettings settings) =>
        PartsCatalog.All.Where(s => s.Kind switch
        {
            PartKind.Cooler => settings.ScanCoolers,
            PartKind.Case => settings.ScanCases,
            PartKind.Monitor => settings.ScanMonitors,
            PartKind.Charger => settings.ScanChargers,
            PartKind.Psu => settings.ScanPsus,
            PartKind.Motherboard => settings.ScanMotherboards,
            // v7.4.4: Wi-Fi adapters and case fans are local-store series. They are
            // not eBay scan targets (their category ids are Newegg's), so the eBay
            // scan must never spend quota on them.
            _ => false,
        });

    public static PartFilterOptions BuildPartFilterOptions(AppSettings settings) => new()
    {
        // v6.4 owner spec: unrated sellers stay clean; only bad review percentages flag.
        MinSellerFeedbackPct = settings.MinSellerPositivePct,
    };

    /// <summary>The filter options implied by the user's settings (shared by scans and the
    /// startup history scrub, so stored rows are judged by exactly the rules live rows are).</summary>
    public static FilterOptions BuildFilterOptions(AppSettings settings) => new()
    {
        MinSellerPositivePct = settings.MinSellerPositivePct,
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
            var results = await client.SearchAsync(PartsCatalog.SpecFor(model), settings.ZipCode,
                settings.UsOnlyItems ? "US" : null, limit: 100, offset: offset, ct: ct);
            rawCount += results.Count;
            var seenIds = clean.Concat(flagged).Select(c => c.ItemId).ToHashSet();
            foreach (var l in results)
            {
                if (seenIds.Contains(l.ItemId)) continue;
                seenIds.Add(l.ItemId);
                if (IsKicked != null && IsKicked(l.ItemId)) continue;   // v2.3: user-kicked listing
                if (l.LocalPickup && l.Shipping is null) { Tally("local pickup only - no shipping"); continue; }   // v3.2
                l.CardCount = ListingFilter.DetectCardCount(l.Title);
                l.RejectReason = filter.Evaluate(model, l, MarketMedian(model));
                if (l.RejectReason != null) { Tally("title junk"); continue; }   // certain junk: gone
                if (l.FlagReason.Length == 0) clean.Add(l);          // counts toward stats
                else
                {
                    l.FlagReason = TruncFlags(l.FlagReason);
                    flagged.Add(l);                                  // review queue: visible, not counted
                }
            }
            // v3.1 compression: the stats need three clean listings and page 1 is
            // price-sorted - a second page is only bought when page 1 genuinely
            // starved (rare, and never worth the extra call otherwise).
            if (clean.Count >= 3 || results.Count < 100) break;
            if (ct.IsCancellationRequested) break;
        }
        clean.Sort((a, b) => a.PerCardTotal.CompareTo(b.PerCardTotal));
        flagged.Sort((a, b) => a.PerCardTotal.CompareTo(b.PerCardTotal));

        await DeepVerifyCheapestAsync(client, filter, model, clean, flagged, settings, ct);
        return (clean, flagged, rawCount);
    }

    /// <summary>
    /// Third defense layer, shipping authority AND the variation gate. The cheapest
    /// listings that would enter price statistics (plus the top review candidates) are
    /// verified against their own single-item details - category path and eBay item
    /// specifics. A cooling part that slipped past the title filter (card-like title,
    /// listed under Graphics/Video Cards) still exposes itself here: its own specifics
    /// say "Cooling Component Type: Fan". The same call yields the item's real shipping
    /// cost, which the search endpoint omits for many listings: the listing is patched
    /// and re-evaluated, promoting it from the review queue back to clean when the cost
    /// turns out to be known. The SAME call detects a multi-variation ("drop-down")
    /// listing via primaryItemGroup - v3.1 owner spec: those are rejected outright
    /// ("kick out the big multi listings, they are never worth it"), because the
    /// search-side price of such a listing is only its CHEAPEST variant and can never
    /// be attributed to this model honestly.
    /// Verified verdicts and shipping costs are cached in the database, so an item is only
    /// fetched once across scans. A verification hiccup (ended item, network error, rate
    /// limit) NEVER hides a listing - unverified items are kept as-is.
    /// </summary>
    private async Task DeepVerifyCheapestAsync(EbayClient client, ListingFilter filter, GpuModel model,
        List<ListingCandidate> clean, List<ListingCandidate> flagged, AppSettings settings, CancellationToken ct)
    {
        var median = MarketMedian(model);
        var toRemove = new List<ListingCandidate>();
        var toPromote = new List<ListingCandidate>();

        // Verify the 5 cheapest clean (enough headroom to still have a low-3 if some fail)
        // plus the 5 cheapest review candidates (keeps the review queue free of junk and
        // patches unknown shipping on the exact listings the user will look at first).
        // v3.1: that is the whole budget - the v3.0 "also resolve every unknown-shipping
        // listing" loop is what put a full scan at ~1,800 calls; shipping resolution now
        // happens naturally for the price leaders (the only rows that feed statistics).
        var targets = clean.Take(5).Concat(flagged.Take(5)).ToList();
        foreach (var l in targets.Distinct())
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrEmpty(l.ItemId)) continue;

            string? reason;
            // Ship cache semantics: >= 0 real cost, -1 = fetched but eBay exposes none,
            // null = never fetched for shipping (includes pre-v1.2 cache rows).
            double? shipInfo = null;
            string? variationGroup = null;
            var cached = _db.GetVerification(l.ItemId);
            var needFetch = cached is null;
            if (cached is { } v)
            {
                reason = v.ok ? null : v.reason;              // junk verdict already known
                shipInfo = v.shipCost;
                variationGroup = v.variationGroup;
                if (l.Shipping is null && v.shipCost is null)
                    needFetch = true;                          // old cache row: refetch once to learn shipping
                // v3.1: rows written before the variation column existed carry NULL -
                // refetch once (only price leaders reach this loop) so the pick-list
                // gate can see the group; '' means "verified not a variation".
                if (v.variationGroup is null) needFetch = true;
            }
            else reason = null;

            if (needFetch)
            {
                // v3.1: the user's zip, so calculated shipping resolves to where the
                // owner actually lives (a hard-coded 10001 left real costs "unknown").
                var details = await client.GetItemAsync(l.ItemId, settings.ZipCode, ct);
                if (details != null)
                {
                    reason = ListingFilter.VerifyItemDetails(details.CategoryPath, details.Aspects);
                    shipInfo = details.ShippingCost is { } s ? (double)s : -1.0;
                    variationGroup = details.VariationGroupId;
                    // v3.2: the single-item response's deliveryOptions are the
                    // authoritative local-pickup-only signal - cache it as a reject.
                    if (details.LocalPickupOnly)
                        reason = "local pickup only - no shipping (verified)";
                    _db.SaveVerification(l.ItemId, reason == null, reason ?? "", shipInfo, details.VariationGroupId ?? "");
                }
                // details == null: unverifiable (ended item, hiccup) - keep the listing as-is
            }

            // v3.1 owner spec: multi-variation ("drop-down") listings are never priced
            // honestly by the search response - kick them out entirely.
            if (variationGroup is { Length: > 0 })
            {
                l.RejectReason = "multi-variation pick-list (price is only the cheapest variant)";
                toRemove.Add(l);
                Tally("multi-variation pick-list");
                Log.Info($"  variation-listing reject: {TruncTitle(l.Title)}");
                continue;
            }

            // v3.2 owner spec: a listing the single-item endpoint exposes as
            // local-pickup-ONLY (every delivery option is seller-arranged pickup -
            // it cannot be shipped at all) is rejected outright, not parked in the
            // review queue; the verdict is cached forever.
            if (reason == "local pickup only - no shipping (verified)")
            {
                l.RejectReason = "local pickup only - no shipping (verified)";
                toRemove.Add(l);
                Tally("local pickup only (verified)");
                Log.Info($"  local-pickup-only reject: {TruncTitle(l.Title)}");
                continue;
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
                Tally("deep-verified junk");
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

        // v3.1 owner spec: a clean listing whose shipping cost not even the single-item
        // endpoint exposes (local-pickup-only / exotic calculated setups) does not belong
        // in the clean list - it was clogging every category. Demote it to the review
        // queue with a stated reason; only fully-known listings stay clean.
        foreach (var l in clean.Where(l => l.Shipping is null).ToList())
        {
            clean.Remove(l);
            l.FlagReason = TruncFlags("shipping cost unknown (calculated shipping) - visible but not counted");
            flagged.Add(l);
            Tally("unknown shipping -> review");
        }
        clean.Sort((a, b) => a.PerCardTotal.CompareTo(b.PerCardTotal));
        flagged.Sort((a, b) => a.PerCardTotal.CompareTo(b.PerCardTotal));
    }


    /// <summary>Median of any tracked id's recent clean averages (30 days) - works for
    /// GPUs, CPUs and part series alike (the price_points table is id-keyed).</summary>
    private decimal? MarketMedian(string modelId)
    {
        var recent = _db.RecentAverages(modelId, 30, 8);
        if (recent.Count < 3) return null;
        var ordered = recent.OrderBy(x => x).ToList();
        var mid = ordered.Count / 2;
        var median = ordered.Count % 2 == 1 ? ordered[mid] : (ordered[mid - 1] + ordered[mid]) / 2.0;
        return median > 0 ? (decimal)median : null;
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

    // ---------------- parts (RAM groups / drives / PSUs / boards) ----------------

    /// <summary>Value order within a part list: RAM ranks by plain $/GB (v2.2: speed
    /// is a series dimension now, so $/GB inside one series is apples-to-apples - the
    /// old speed-weighted adjustment is gone), drives/PSUs/boards by total price.</summary>
    private static void SortPartList(List<PartListing> list)
    {
        if (list.Count > 0 && list[0].Series.Kind == PartKind.Ram)
            list.Sort((a, b) => a.PerGb.CompareTo(b.PerGb));
        else
            list.Sort((a, b) => a.Total.CompareTo(b.Total));
    }
    /// <summary>Median of the series' recent clean averages (30 days), or null without history.</summary>
    private double? PartMarketMedian(PartSeries? series)
    {
        if (series == null) return null;
        var recent = _db.RecentAverages(series.Id, 30, 8);
        if (recent.Count < 3) return null;
        var ordered = recent.OrderBy(x => x).ToList();
        var mid = ordered.Count / 2;
        var median = ordered.Count % 2 == 1 ? ordered[mid] : (ordered[mid - 1] + ordered[mid]) / 2.0;
        return median > 0 ? median : null;
    }

    /// <summary>RAM sweep (v2.2): one search per (family x per-stick GB) group; each
    /// result is attributed to the exact (sticks x speed) series inside the group, so
    /// one search feeds every kit built from that stick size. Market medians for the
    /// suspicious-price flag resolve lazily per attributed series. v3.1: multi-option
    /// ("drop-down") titles are REJECTED by the filter - the owner spec says kick out
    /// the big multi listings; they are never priced honestly by a search response.</summary>
    private async Task<(List<PartListing> clean, List<PartListing> flagged, int rawCount)> FetchAndFilterRamAsync(
        EbayClient client, PartListingFilter filter, RamScanGroup group, AppSettings settings, CancellationToken ct)
    {
        var clean = new List<PartListing>();
        var flagged = new List<PartListing>();
        var seen = new HashSet<string>();
        int rawCount = 0;

        var medians = new Dictionary<string, double?>();
        double? MedianOf(string seriesId)
        {
            if (medians.TryGetValue(seriesId, out var m)) return m;
            medians[seriesId] = PartMarketMedian(PartsCatalog.Find(seriesId) ?? group.Series[0]);
            return medians[seriesId];
        }

        // v5.0: ONE page at the API's maximum size (limit=200 costs the same single
        // call as a smaller page) - the OR-grouped chunk query needs the depth to
        // cover every capacity band it asks for.
        var batch = await client.SearchAsync(PartsCatalog.SpecFor(group), settings.ZipCode,
            settings.UsOnlyItems ? "US" : null, limit: 200, offset: 0, ct: ct);
        rawCount += batch.Count;
        foreach (var l in batch)
        {
            if (string.IsNullOrEmpty(l.ItemId) || !seen.Add(l.ItemId)) continue;
            if (IsKicked != null && IsKicked(l.ItemId)) continue;   // v2.3: user-kicked listing
            if (l.LocalPickup && l.Shipping is null) { Tally("local pickup only - no shipping"); continue; }   // v3.2
            var part = filter.Evaluate(group, l, MedianOf);
            if (part == null || part.RejectReason != null) { Tally("title junk"); continue; }   // other series / certain junk
            if (part.FlagReason.Length == 0) clean.Add(part);
            else { part.FlagReason = TruncFlags(part.FlagReason); flagged.Add(part); }
        }
        SortPartList(clean);
        SortPartList(flagged);

        await DeepVerifyPartsAsync(client, c => filter.Evaluate(group, c, MedianOf), clean, flagged, settings, ct);
        return (clean, flagged, rawCount);
    }

    /// <summary>Drive sweep (v3.2): one search per (type x capacity) group; each
    /// result is attributed to the exact generation series inside the group. Market
    /// medians for the suspicious-price flag resolve lazily per attributed series.
    /// v3.2 shipping gate: local-pickup-only listings (search summary carries
    /// pickupOptions but no parsable shipping cost - live-verified shape) never even
    /// reach the filter; the rare pickup+calculated-unpriced "both" listing rides
    /// the same reject (documented trade-off: the deep-verify budget stays intact).
    /// pickupOptions WITH a shipping cost = ships-and-pickup - kept.</summary>
    private async Task<(List<PartListing> clean, List<PartListing> flagged, int rawCount)> FetchAndFilterLaptopGroupAsync(
        EbayClient client, PartListingFilter filter, LaptopScanGroup group, AppSettings settings, CancellationToken ct)
    {
        var clean = new List<PartListing>();
        var flagged = new List<PartListing>();
        var seen = new HashSet<string>();
        int rawCount = 0;

        var medians = new Dictionary<string, double?>();
        double? MedianOf(string seriesId)
        {
            if (medians.TryGetValue(seriesId, out var m)) return m;
            medians[seriesId] = PartMarketMedian(LaptopCatalog.AllSeries.FirstOrDefault(x => x.Id == seriesId));
            return medians[seriesId];
        }

        var batch = await client.SearchAsync(PartsCatalog.SpecFor(group), settings.ZipCode,
            settings.UsOnlyItems ? "US" : null, limit: 200, offset: 0, ct: ct);
        rawCount += batch.Count;
        foreach (var l in batch)
        {
            if (string.IsNullOrEmpty(l.ItemId) || !seen.Add(l.ItemId)) continue;
            if (IsKicked != null && IsKicked(l.ItemId)) continue;
            if (l.LocalPickup && l.Shipping is null) { Tally("local pickup only - no shipping"); continue; }
            var part = filter.Evaluate(group, l, MedianOf);
            if (part == null || part.RejectReason != null) { Tally("title junk"); continue; }
            if (part.FlagReason.Length == 0) clean.Add(part);
            else { part.FlagReason = TruncFlags(part.FlagReason); flagged.Add(part); }
        }
        SortPartList(clean);
        SortPartList(flagged);

        await DeepVerifyPartsAsync(client, c => filter.Evaluate(group, c, MedianOf), clean, flagged, settings, ct);
        return (clean, flagged, rawCount);
    }

    private async Task<(List<PartListing> clean, List<PartListing> flagged, int rawCount)> FetchAndFilterDriveGroupAsync(
        EbayClient client, PartListingFilter filter, DriveScanGroup group, AppSettings settings, CancellationToken ct)
    {
        var clean = new List<PartListing>();
        var flagged = new List<PartListing>();
        var seen = new HashSet<string>();
        int rawCount = 0;

        var medians = new Dictionary<string, double?>();
        double? MedianOf(string seriesId)
        {
            if (medians.TryGetValue(seriesId, out var m)) return m;
            medians[seriesId] = PartMarketMedian(PartsCatalog.Find(seriesId) ?? group.Series[0]);
            return m;
        }

        // v7.2: NVMe groups run gen-specific queries after the base one (the base
        // page is sorted by price and is nearly all Gen3). `seen` dedupes item ids
        // across every query and page.
        var specs = PartsCatalog.SpecsFor(group);
        for (int page = 0; page < 2; page++)
        {
            int pageRaw = 0;
            foreach (var spec in specs)
            {
                var batch = await client.SearchAsync(spec, settings.ZipCode,
                    settings.UsOnlyItems ? "US" : null, limit: 100, offset: page * 100, ct: ct);
                pageRaw += batch.Count;
                foreach (var l in batch)
                {
                    if (string.IsNullOrEmpty(l.ItemId) || !seen.Add(l.ItemId)) continue;
                    if (IsKicked != null && IsKicked(l.ItemId)) continue;   // v2.3: user-kicked listing
                    if (l.LocalPickup && l.Shipping is null) { Tally("local pickup only - no shipping"); continue; }
                    var part = filter.Evaluate(group, l, MedianOf);
                    if (part == null || part.RejectReason != null) { Tally("title junk"); continue; }   // other series / certain junk
                    if (part.FlagReason.Length == 0) clean.Add(part);
                    else { part.FlagReason = TruncFlags(part.FlagReason); flagged.Add(part); }
                }
            }
            rawCount += pageRaw;
            // Same compression as the RAM groups: 8 clean listings feed every
            // generation series of the group; a third page is almost never worth it.
            if (clean.Count >= 8 || pageRaw < 100 * specs.Count) break;
            if (ct.IsCancellationRequested) break;
        }
        SortPartList(clean);
        SortPartList(flagged);

        await DeepVerifyPartsAsync(client, c => filter.Evaluate(group, c, MedianOf), clean, flagged, settings, ct);
        return (clean, flagged, rawCount);
    }

    private async Task<(List<PartListing> clean, List<PartListing> flagged, int rawCount)> FetchAndFilterPartAsync(
        EbayClient client, PartListingFilter filter, PartSeries series, AppSettings settings, CancellationToken ct)
    {
        var median = PartMarketMedian(series);
        var clean = new List<PartListing>();
        var flagged = new List<PartListing>();
        var seen = new HashSet<string>();
        int rawCount = 0;
        // v3.0.1: a series can carry MULTIPLE eBay queries (PSU: one per brand
        // chunk - a single 22-brand OR group is rejected by eBay with error
        // 12023). `seen` dedups item ids across queries and pages.
        var specs = PartsCatalog.SpecsFor(series);

        // v3.1 compression: two pages max, and page 1 already carries the cheapest
        // 100 per query - the price leaders the stats need are always there.
        for (int page = 0; page < 2; page++)
        {
            int pageRaw = 0;
            foreach (var spec in specs)
            {
                var batch = await client.SearchAsync(spec, settings.ZipCode,
                    settings.UsOnlyItems ? "US" : null, limit: 100, offset: page * 100, ct: ct);
                pageRaw += batch.Count;
                foreach (var l in batch)
                {
                    if (string.IsNullOrEmpty(l.ItemId) || !seen.Add(l.ItemId)) continue;
                    if (IsKicked != null && IsKicked(l.ItemId)) continue;   // v2.3: user-kicked listing
                    if (l.LocalPickup && l.Shipping is null) { Tally("local pickup only - no shipping"); continue; }   // v3.2
                    var part = filter.Evaluate(series, l, median);
                    if (part == null || part.RejectReason != null) { Tally("title junk"); continue; }   // other series / certain junk
                    if (part.FlagReason.Length == 0) clean.Add(part);
                    else { part.FlagReason = TruncFlags(part.FlagReason); flagged.Add(part); }
                }
            }
            rawCount += pageRaw;
            if (clean.Count >= 6 || pageRaw < 100 * specs.Count) break;
            if (ct.IsCancellationRequested) break;
        }
        SortPartList(clean);
        SortPartList(flagged);

        await DeepVerifyPartsAsync(client, c => filter.Evaluate(series, c, median), clean, flagged, settings, ct);
        return (clean, flagged, rawCount);
    }

    /// <summary>Upper bound on single-item verification calls per part scan
    /// (v5.0). Warm caches cost zero; this only bounds a cold-cache scan. The cap is
    /// GLOBAL for the run, not per search: one RAM search feeds many series, and a
    /// per-search budget multiplied by 20 groups could spike the day's quota.</summary>
    public const int MaxPartVerificationsPerScan = 160;

    /// <summary>Single-item part verifications spent in the current run.</summary>
    private int _partVerifyCalls;

    // ---------------- v6.4: local-AI tie-breaker (owner spec) ----------------
    //
    // The AI NEVER replaces the rule engine - it only adjudicates the listings the
    // rules were unsure about, and only when the owner has switched it on:
    //   - flagged titles can be PROMOTED to clean when the model is confident the
    //     listing is the real working part (unrated-seller "gamers selling old
    //     gear" listings are exactly the deals worth rescuing);
    //   - the cheapest clean listing can be DEMOTED to the review queue when the
    //     model is confident it is junk (accessory, parts machine, bundle);
    //   - everything else is left alone, every failure is silent, and cached
    //     verdicts cost nothing - the budget only counts network calls.
    // Per-run budget keeps an old CPU server responsive: default 40 calls/scan.

    /// <summary>The AI reviewer (set by AppServices; null = AI off / not built).</summary>
    public AiReviewer? Ai;
    /// <summary>The shared thumbnail cache (set by AppServices; used for image checks).</summary>
    public ThumbnailCache? Thumbs;
    private int _aiCallsThisRun;
    private int _aiBudget;

    /// <summary>Flags that are facts, not judgments - the AI has no business
    /// overriding them (a listing with unknown shipping stays flagged; a working
    /// laptop that is missing its charger stays out of the clean stats).</summary>
    private static readonly string[] AiNonJudgmentFlags =
    {
        "shipping cost unknown",
        "local pickup",
        "state:",
        "form factor not stated",
        "side panel not stated",
        "no stand included",
    };

    private bool AiJudgmentFlag(string flag) =>
        flag.Length > 0 && !AiNonJudgmentFlags.Any(f => flag.Contains(f, StringComparison.OrdinalIgnoreCase));

    private async Task ApplyAiPartsAsync(List<PartListing> clean, List<PartListing> flagged, CancellationToken ct)
    {
        if (Ai == null || !Ai.IsEnabled) return;
        var toReview = flagged
            .Where(p => p.RejectReason == null && AiJudgmentFlag(p.FlagReason))
            .OrderBy(p => p.Total)
            .Take(2)
            .ToList();
        // Guard the price leaders too: the cheapest clean listing is the one that
        // anchors the whole series, so a confident junk call demotes just that one.
        var guard = clean.OrderBy(p => p.Total).Take(1).ToList();

        foreach (var p in toReview)
        {
            if (_aiCallsThisRun >= _aiBudget || ct.IsCancellationRequested) return;
            var v = await ReviewWithThumbAsync(Ai, Thumbs, p.Candidate, p.Series.Name, ct);
            if (v == null) continue;
            if (v.IsThePart && v.Confidence >= 0.85)
            {
                p.FlagReason = "";
                flagged.Remove(p);
                clean.Add(p);
                SortPartList(clean);
                Tally("AI promoted a flagged listing to clean");
                Log.Info($"  AI promote: {TruncTitle(p.Candidate.Title)} ({v.Reason})");
            }
            else if (v.PlaceholderImage && p.FlagReason.Length > 0)
            {
                p.FlagReason = TruncFlags(p.FlagReason + "; stock image");
            }
        }
        foreach (var p in guard)
        {
            if (_aiCallsThisRun >= _aiBudget || ct.IsCancellationRequested) return;
            var v = await ReviewWithThumbAsync(Ai, Thumbs, p.Candidate, p.Series.Name, ct);
            if (v == null) continue;
            if (!v.IsThePart && v.Confidence >= 0.90)
            {
                p.FlagReason = TruncFlags($"AI review: {v.Reason}");
                clean.Remove(p);
                flagged.Add(p);
                SortPartList(flagged);
                Tally("AI demoted a clean listing to review");
                Log.Info($"  AI demote: {TruncTitle(p.Candidate.Title)} ({v.Reason})");
            }
        }
    }

    private async Task ApplyAiGpuAsync(List<ListingCandidate> clean, List<ListingCandidate> flagged, string modelName, CancellationToken ct)
    {
        if (Ai == null || !Ai.IsEnabled) return;
        var toReview = flagged
            .Where(l => AiJudgmentFlag(l.FlagReason))
            .OrderBy(l => l.Total)
            .Take(2)
            .ToList();
        var guard = clean.OrderBy(l => l.Total).Take(1).ToList();

        foreach (var l in toReview)
        {
            if (_aiCallsThisRun >= _aiBudget || ct.IsCancellationRequested) return;
            var v = await ReviewWithThumbAsync(Ai, Thumbs, l, modelName, ct);
            if (v == null) continue;
            if (v.IsThePart && v.Confidence >= 0.85)
            {
                l.FlagReason = "";
                flagged.Remove(l);
                clean.Add(l);
                clean.Sort((a, b) => a.Total.CompareTo(b.Total));
                Log.Info($"  AI promote: {TruncTitle(l.Title)} ({v.Reason})");
            }
            else if (v.PlaceholderImage && l.FlagReason.Length > 0)
            {
                l.FlagReason = TruncFlags(l.FlagReason + "; stock image");
            }
        }
        foreach (var l in guard)
        {
            if (_aiCallsThisRun >= _aiBudget || ct.IsCancellationRequested) return;
            var v = await ReviewWithThumbAsync(Ai, Thumbs, l, modelName, ct);
            if (v == null) continue;
            if (!v.IsThePart && v.Confidence >= 0.90)
            {
                l.FlagReason = TruncFlags($"AI review: {v.Reason}");
                clean.Remove(l);
                flagged.Add(l);
                flagged.Sort((a, b) => a.Total.CompareTo(b.Total));
                Log.Info($"  AI demote: {TruncTitle(l.Title)} ({v.Reason})");
            }
        }
    }

    /// <summary>One AI review with the thumbnail attached when the vision model is
    /// configured. Counts a budget call whether or not an image was available.</summary>
    private async Task<AiVerdict?> ReviewWithThumbAsync(AiReviewer ai, ThumbnailCache? thumbs,
        ListingCandidate l, string seriesName, CancellationToken ct)
    {
        byte[]? thumb = null;
        if (thumbs != null && _settingsProvider().AiImageCheckEnabled &&
            !string.IsNullOrWhiteSpace(_settingsProvider().AiVisionModel) &&
            !string.IsNullOrWhiteSpace(l.ImageUrl))
            thumb = await thumbs.GetBytesAsync(l.ImageUrl, ct);
        _aiCallsThisRun++;
        return await ai.ReviewAsync(l.ItemId, l.Title, seriesName, l.ImageUrl, thumb, ct);
    }

    /// <summary>Same deep verification as GPUs, with a separate verdict cache (a RAM
    /// stick listed under "Memory (RAM)" is junk for a GPU search but exactly right
    /// for a RAM search). Also patches the authoritative shipping cost onto the
    /// cheapest listings, promoting unknown-shipping listings back to clean.
    ///
    /// v3.1 - the variation gate (owner spec): a listing the single-item endpoint
    /// exposes as a multi-variation ("drop-down") group, or whose title lists several
    /// capacities/wattages, is REJECTED outright. The per-selection expansion of
    /// v2.4/v3.0 is gone: each expansion was an extra API call and the owner's verdict
    /// is that the big multi listings are "never worth it" - the search price is only
    /// the cheapest variant and can never be attributed honestly. Listings whose
    /// shipping cost not even the single-item endpoint exposes are demoted to the
    /// review queue instead of clogging the clean list.</summary>
    private async Task DeepVerifyPartsAsync(EbayClient client, Func<ListingCandidate, PartListing?> evaluate,
        List<PartListing> clean, List<PartListing> flagged, AppSettings settings, CancellationToken ct)
    {
        var toRemove = new List<PartListing>();
        var toPromote = new List<PartListing>();

        // v5.0: the verification budget is PER SERIES, not per search. One RAM search
        // feeds every capacity of a family, and the old flat "5 clean + 3 flagged per
        // group" budget starved most of those series of a known shipping cost - which
        // is exactly how a series ended up with listings in the table and no price
        // point on its chart. The global cap keeps a cold-cache scan bounded.
        var budget = Math.Max(0, MaxPartVerificationsPerScan - _partVerifyCalls);
        // v6.3: two clean slots per series instead of three identical ones - the
        // cheapest KNOWN-shipping listing and the cheapest UNKNOWN-shipping one.
        // The old rule took the three cheapest by item price, which meant three
        // calculated-shipping listings ate the whole budget and the free-shipping
        // deal behind them never learned its shipping cost (the "our lowest price
        // is 25% over a quick search" report).
        var targets = clean.GroupBy(p => p.Series.Id)
            .SelectMany(g => new[]
            {
                g.Where(p => p.Candidate.Shipping != null).OrderBy(p => p.Total).FirstOrDefault(),
                g.Where(p => p.Candidate.Shipping == null).OrderBy(p => p.Total).FirstOrDefault(),
            }.Where(p => p != null).Select(p => p!))
            .Concat(flagged.GroupBy(p => p.Series.Id).SelectMany(g => g.OrderBy(p => p.Total).Take(1)))
            .Distinct()
            .OrderBy(p => p.Total)
            .Take(budget)
            .ToList();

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
                // v5.0: a cached "-1" (no shipping exposed) is retried once the row is a
                // week old - calculated-shipping listings can resolve later, and this is
                // what keeps the cheapest listings from being demoted forever.
                if (l.Shipping is null && v.shipCost < 0 && v.verifiedAt is { } at &&
                    DateTime.UtcNow - at > TimeSpan.FromDays(7))
                    needFetch = true;
            }
            else reason = null;

            if (needFetch)
            {
                // v3.1: the user's zip, so calculated shipping resolves correctly.
                var details = await client.GetItemAsync(l.ItemId, settings.ZipCode, ct);
                _partVerifyCalls++;
                if (details != null)
                {
                    reason = PartListingFilter.VerifyItemDetails(details.CategoryPath);
                    shipInfo = details.ShippingCost is { } s ? (double)s : -1.0;
                    // v3.2: local-pickup-only (verified) - cached as a reject verdict.
                    if (details.LocalPickupOnly)
                        reason = "local pickup only - no shipping (verified)";
                    _db.SavePartVerification(l.ItemId, reason == null, reason ?? "", shipInfo, details.VariationGroupId);
                    cachedGroup = details.VariationGroupId;
                    // v6.0: capture the item's own aspects when the title was silent -
                    // a motherboard's Form Factor and a case's drive bays are exactly
                    // the data the wizard needs and titles rarely state.
                    CaptureAspects(p, details.Aspects);
                }
                // details == null: unverifiable (ended item, hiccup) - keep the listing as-is
            }

            // v3.1 owner spec: multi-variation ("drop-down") listings are never priced
            // honestly by the search response - kick them out entirely. v6.0
            // EXEMPTION: coolers - the market is overwhelmingly NEW listings with a
            // color drop-down; the search price is the cheapest color of the same
            // product, which is an honest price point.
            if (cachedGroup is { Length: > 0 } && p.Series.Kind != PartKind.Cooler)
            {
                p.RejectReason = "multi-variation pick-list (price is only the cheapest variant)";
                toRemove.Add(p);
                Tally("multi-variation pick-list");
                Log.Info($"  variation-listing reject: {TruncTitle(l.Title)}");
                continue;
            }

            // v3.2 owner spec: local-pickup-ONLY listings (verified via the
            // single-item deliveryOptions) are rejected outright - they cannot be
            // shipped at all and were the review-queue clog.
            if (reason == "local pickup only - no shipping (verified)")
            {
                p.RejectReason = "local pickup only - no shipping (verified)";
                toRemove.Add(p);
                Tally("local pickup only (verified)");
                Log.Info($"  local-pickup-only reject: {TruncTitle(l.Title)}");
                continue;
            }

            // Authoritative shipping patch.
            if (l.Shipping is null && shipInfo is >= 0 and double ship)
            {
                l.Shipping = (decimal)ship;
                var again = evaluate(l);
                if (again == null || again.RejectReason != null) { toRemove.Add(p); continue; }
                p.FlagReason = TruncFlags(again.FlagReason);
                if (again.FlagReason.Length == 0) { toPromote.Add(p); continue; }
            }

            if (reason != null)
            {
                p.RejectReason = $"verified junk: {reason}";
                toRemove.Add(p);
                Tally("deep-verified junk");
                Log.Info($"  deep-verified reject: {TruncTitle(l.Title)} ({reason})");
            }
        }

        foreach (var p in toRemove) { clean.Remove(p); flagged.Remove(p); }
        foreach (var p in toPromote) if (flagged.Remove(p)) clean.Add(p);

        // v3.1 owner spec: clean means fully known - a listing whose shipping cost not
        // even the single-item endpoint exposes goes to the review queue with a stated
        // reason instead of clogging the clean list. v3.2 note: the pickup-only share
        // of these never gets here anymore - the search-time pickupOptions gate or the
        // verified rejection above removed them; what remains is genuinely unknown
        // (calculated) and the deep-verify of the price leaders resolves or demotes it.
        foreach (var p in clean.Where(p => p.Candidate.Shipping is null).ToList())
        {
            clean.Remove(p);
            p.FlagReason = TruncFlags("shipping cost unknown (calculated shipping) - visible but not counted");
            flagged.Add(p);
            Tally("unknown shipping -> review");
        }
        SortPartList(clean);
        SortPartList(flagged);
    }

    /// <summary>Per-run part accumulator (v5.0). Cross-routing means one series can be
    /// touched by several searches in the same run; the pools are merged here and
    /// written once per series, so a run never records duplicate price points or
    /// partial snapshot pools for the same series.</summary>
    private sealed class PartRunAccumulator
    {
        public readonly List<PartListing> Clean = new();
        public readonly List<PartListing> Flagged = new();
        public readonly HashSet<string> Seen = new();
        public int Found;
    }

    private readonly Dictionary<string, PartRunAccumulator> _partRun = new();

    /// <summary>Records the scan results for one search (RAM group or part series).
    /// The lists are merged into the run's per-series pools and the series' snapshots
    /// and price point are rewritten from the merged pool (idempotent per run).</summary>
    private void RecordPartList(long runId, List<PartListing> clean, List<PartListing> flagged, int rawCount)
    {
        var now = DateTime.UtcNow;
        var touched = clean.Select(p => p.Series).Concat(flagged.Select(p => p.Series)).Distinct().ToList();
        foreach (var series in touched)
        {
            if (!_partRun.TryGetValue(series.Id, out var acc))
            {
                acc = new PartRunAccumulator();
                _partRun[series.Id] = acc;
            }
            acc.Found = Math.Max(acc.Found, rawCount);
            foreach (var p in clean.Where(p => p.Series == series))
                if (p.Candidate.ItemId is { } id && acc.Seen.Add(id)) acc.Clean.Add(p);
            foreach (var p in flagged.Where(p => p.Series == series))
                if (p.Candidate.ItemId is { } id && acc.Seen.Add(id)) acc.Flagged.Add(p);
            WritePartSeries(runId, series, acc, now);
        }
    }

    private void WritePartSeries(long runId, PartSeries series, PartRunAccumulator acc, DateTime now)
    {
        var cleanS = acc.Clean.ToList();
        var flaggedS = acc.Flagged.ToList();
        SortPartList(cleanS);
        SortPartList(flaggedS);

        // 6 clean snapshots per series is plenty now that a series IS one exact
        // kit config (v1.7 kept 12 because speed/sticks were pool sub-filters).
        // v5.1: 12 clean + 8 flagged per series - the RAM drawer is the backup
        // picker, and the owner asked for "a few options" with visible $/GB.
        var snapshotRows = cleanS.Take(12).Select((p, i) => PartRow(p, i + 1, "")).ToList();
        snapshotRows.AddRange(flaggedS.Take(8).Select((p, i) => PartRow(p, 100 + i + 1, p.FlagReason)));
        _db.ReplaceSnapshots(runId, series.Id, now, snapshotRows);

        if (cleanS.Count == 0) return;

        // RAM charts track $/GB (kit totals vary across series); drive charts
        // track total price. Both average the lowest 3 clean listings, exactly
        // like the GPU pipeline; RAM rows also carry the dollar average
        // (avg_low3_total) so the price history chart can plot dollars.
        // v3.0: listings without an exposed shipping cost stay visible but do
        // not enter the stats.
        var top = cleanS.Where(p => p.Candidate.Shipping != null).Take(3).ToList();
        if (top.Count == 0) return;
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
            ListingsFound = acc.Found,
            ListingsValid = cleanS.Count,
            Low1PerGb = series.Kind is PartKind.Ram or PartKind.Drive ? low1.PerGb : null,
            AvgLow3Total = avgLow3Total,
        });
        Log.Info($"  {series.Name}: avg(lowest {top.Count}) {(series.Kind == PartKind.Ram ? $"${avgLow3:F3}/GB" : $"${avgLow3:F2}")} | lowest {BestText(low1)}" +
                 (flaggedS.Count > 0 ? $" | {flaggedS.Count} flagged" : ""));
    }

    /// <summary>v6.0: reads the single-item endpoint's aspects into the listing
    /// when the title was silent - the motherboard Form Factor and the case drive
    /// bays are exactly the data the wizard needs.</summary>
    private static void CaptureAspects(PartListing p, IReadOnlyDictionary<string, string> aspects)
    {
        if (aspects.Count == 0) return;
        string? Get(string key) => aspects.TryGetValue(key, out var v) ? v : null;
        if (p.Series.Kind == PartKind.Motherboard && string.IsNullOrEmpty(p.FormFactor))
        {
            var ff = Get("Form Factor");
            if (!string.IsNullOrEmpty(ff)) p.FormFactor = ff;
        }
        if (p.Series.Kind == PartKind.Case)
        {
            if (p.Bays35 < 0 && Get("3.5\" Bays") is { Length: > 0 } b35 && int.TryParse(new string(b35.TakeWhile(char.IsDigit).ToArray()), out var n35))
                p.Bays35 = n35;
            if (p.Bays25 < 0 && Get("2.5\" Bays") is { Length: > 0 } b25 && int.TryParse(new string(b25.TakeWhile(char.IsDigit).ToArray()), out var n25))
                p.Bays25 = n25;
            if (p.Fans < 0 && Get("Cooling Fans") is { Length: > 0 } fansText &&
                int.TryParse(new string(fansText.TakeWhile(char.IsDigit).ToArray()), out var fans))
                p.Fans = fans;
            // v6.3: the case stats the owner asked for - side-panel class, the
            // radiator it mounts, GPU length and CPU-cooler clearance.
            if (p.SidePanel.Length == 0)
            {
                var sp = Get("Side Panel") ?? Get("Side Panel Type") ?? Get("Window");
                if (!string.IsNullOrWhiteSpace(sp))
                {
                    var s = sp.ToLowerInvariant();
                    p.SidePanel = s.Contains("solid") || s.Contains("steel") || s.Contains("none")
                        ? "solid" : s.Contains("glass") || s.Contains("acrylic") || s.Contains("window") ? "glass" : "";
                }
            }
            if (p.RadiatorMm == 0 && Get("Radiator Support") is { Length: > 0 } rad)
                p.RadiatorMm = FirstMm(rad);
            if (p.GpuLengthMm == 0 && Get("Max GPU Length") is { Length: > 0 } gpu)
                p.GpuLengthMm = FirstMm(gpu);
            if (p.CpuCoolerHeightMm == 0 && Get("CPU Cooler Height") is { Length: > 0 } cpu)
                p.CpuCoolerHeightMm = FirstMm(cpu);
        }
        if (p.Series.Kind == PartKind.Motherboard && p.RamSlots == 0)
        {
            // v7.2: eBay's motherboard aspects name the slot count several ways
            // ("Number of Memory Slots", "Memory Slots", "RAM Slots", "DIMM Slots",
            // "Memory Slot(s)"). Try all of them before giving up.
            var slots = Get("Number of Memory Slots") ?? Get("Memory Slots") ?? Get("RAM Slots")
                        ?? Get("DIMM Slots") ?? Get("Memory Slot(s)") ?? Get("Number of RAM Slots");
            if (!string.IsNullOrWhiteSpace(slots))
            {
                var digits = new string(slots.TakeWhile(char.IsDigit).ToArray());
                if (digits.Length > 0 && int.TryParse(digits, out var n)) p.RamSlots = n;
                else
                {
                    // "4 x DDR4" / "4x DIMM" - the first standalone memory count.
                    var m = System.Text.RegularExpressions.Regex.Match(slots, @"(?<!\d)([2468])\s*(?:x\s*)?(?:dimm|ddr|slot)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success && int.TryParse(m.Groups[1].Value, out var n2)) p.RamSlots = n2;
                }
            }
        }
    }

    private static int FirstMm(string text)
    {
        var digits = new string(text.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var mm) ? mm : 0;
    }

    private static string BestText(PartListing p) => p.Series.Kind switch
    {
        PartKind.Ram => $"${p.PerGb:F2}/GB (${p.Total:F2})",
        PartKind.Drive => $"${p.Total:F2} (${p.PerGb:F3}/GB)",
        _ => $"${p.Total:F2}",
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
        AdjPerGb = null,
        PcieGen = p.PcieGen > 0 ? p.PcieGen : null,
        ModularType = p.Series.Kind == PartKind.Psu && p.ModularType.Length > 0 ? p.ModularType : null,
        DriveEra = p.Series.Kind == PartKind.Drive && p.DriveEra is { Length: > 0 } era ? era : null,
        // v6.0: cases carry their own board form factor too, and every new-kind
        // attribute rides the compact attrs string.
        FormFactor = p.Series.Kind is PartKind.Motherboard or PartKind.Case && p.BoardForm.Length > 0 ? p.BoardForm
            : p.Series.Kind == PartKind.Motherboard && p.FormFactor.Length > 0 ? p.FormFactor : null,
        Attrs = p.AttrsString.Length > 0 ? p.AttrsString : null,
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

        // Price point: averages come from CLEAN listings only - junk never touches the
        // stats. v3.0: listings without an exposed shipping cost stay clean and visible
        // but do not enter the stats (assuming free shipping would fabricate data).
        var top = clean.Where(l => l.Shipping != null).Take(3).ToList();
        if (top.Count == 0)
        {
            Log.Info($"  {model.Name}: {clean.Count} clean listings but none with a known shipping cost - no price point this run (the deep-verify pass resolves more every scan).");
            return;
        }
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

    // ---------------- CPUs (v1.9) ----------------

    public static CpuFilterOptions BuildCpuFilterOptions(AppSettings settings) => new()
    {
        MinSellerFeedbackPct = 90.0,
    };

    /// <summary>How many catalog models a title refers to - more than one means a
    /// "you pick" listing whose price is only the cheapest variant (the classic
    /// multi-model eBay pick-list). v3.1 owner spec: pick-lists are REJECTED outright
    /// ("kick out the big multi listings, they are never worth it") - the v2.4
    /// per-selection expansion is gone (each expansion was an extra API call, and
    /// the owner's verdict is that these listings are never the deal they look like).
    /// v2.4 note kept for history: counts with FULL match semantics (strict OR
    /// loose-with-context, minus excludes) via <see cref="CpuCatalog.CountMatchedModels"/>.</summary>
    private int MatchedModelCount(CpuCatalog catalog, string title) =>
        catalog.CountMatchedModels(title);

    private async Task<(List<ListingCandidate> clean, List<ListingCandidate> flagged, int rawCount)> FetchAndFilterCpuAsync(
        EbayClient client, CpuListingFilter filter, CpuModel cpu, AppSettings settings, CancellationToken ct)
    {
        var median = MarketMedian(cpu.Id);
        var clean = new List<ListingCandidate>();
        var flagged = new List<ListingCandidate>();
        var seen = new HashSet<string>();
        int rawCount = 0;
        var catalog = CpuCatalog.LoadDefault();

        for (int page = 0; page < 2; page++)
        {
            var results = await client.SearchAsync(PartsCatalog.SpecFor(cpu), settings.ZipCode,
                settings.UsOnlyItems ? "US" : null, limit: 100, offset: page * 100, ct: ct);
            rawCount += results.Count;
            foreach (var l in results)
            {
                if (string.IsNullOrEmpty(l.ItemId) || !seen.Add(l.ItemId)) continue;
                if (IsKicked != null && IsKicked(l.ItemId)) continue;   // v2.3: user-kicked listing
                if (l.LocalPickup && l.Shipping is null) { Tally("local pickup only - no shipping"); continue; }   // v3.2
                l.CardCount = DetectCpuCount(l.Title);
                // v3.1: a title naming several models is a pick-list - kick it out
                // (owner spec; was per-selection expansion).
                if (!string.IsNullOrEmpty(l.Title) && MatchedModelCount(catalog, l.Title) > 1)
                {
                    Tally("multi-model pick-list");
                    continue;
                }
                l.RejectReason = filter.Evaluate(cpu, l, median is { } dm ? (double)dm : null);
                if (l.RejectReason != null) { Tally("title junk"); continue; }
                if (l.FlagReason.Length == 0) clean.Add(l);
                else { l.FlagReason = TruncFlags(l.FlagReason); flagged.Add(l); }
            }
            // v3.1 compression: three clean listings is all the stats need.
            if (clean.Count >= 3 || results.Count < 100) break;
            if (ct.IsCancellationRequested) break;
        }
        clean.Sort((a, b) => a.Total.CompareTo(b.Total));
        flagged.Sort((a, b) => a.Total.CompareTo(b.Total));

        await DeepVerifyCpuAsync(client, filter, cpu, clean, flagged, settings, ct);
        return (clean, flagged, rawCount);
    }

    /// <summary>How many CPUs the listing sells ("pair of Xeons", "2x 3600", "10x
    /// Ryzen", "lot of 12"). 1 = single. v2.3: two-digit counts are detected too -
    /// "10x AMD Ryzen CPUs" lots used to slip through as single-CPU listings and
    /// anchor a whole-lot price onto one chip (the AM4 bug the user reported).</summary>
    public static int DetectCpuCount(string title)
    {
        var t = (title ?? "").ToLowerInvariant();
        // "Nx ..." (2x, 10x) - the lookbehind keeps model numbers like "1060" from
        // matching their tail, and the CPU-word lookahead keeps bare "x" suffixes
        // (Ryzen 3600X) out.
        var m = System.Text.RegularExpressions.Regex.Match(t,
            @"(?<![0-9a-z])(\d{1,2})\s*x\s*(?=xeon|ryzen|i[3579]-?\d|cpu|processor|threadripper|intel|amd)");
        if (m.Success) return int.Parse(m.Groups[1].Value);
        // "xN ..." ("x10 CPUs", "x12 lot") - digit AFTER the x, guarded the same way
        // (CPU/lot words right behind, model numbers never match).
        m = System.Text.RegularExpressions.Regex.Match(t,
            @"\bx\s*(\d{1,2})\b(?=\s*(?:cpus?|processors?|chips?|lots?|sets?))");
        if (m.Success) return int.Parse(m.Groups[1].Value);
        if (t.Contains("pair of") || t.Contains("matched pair")) return 2;
        m = System.Text.RegularExpressions.Regex.Match(t, @"\blot of (\d{1,2})\b");
        if (m.Success) return int.Parse(m.Groups[1].Value);
        return 1;
    }

    /// <summary>Deep verification for CPU listings: category check via the
    /// single-item endpoint, authoritative shipping, and the v3.1 variation gate -
    /// any multi-variation ("drop-down") listing is REJECTED outright (owner spec:
    /// kick out the big multi listings, they are never worth it).</summary>
    private async Task DeepVerifyCpuAsync(EbayClient client, CpuListingFilter filter, CpuModel cpu,
        List<ListingCandidate> clean, List<ListingCandidate> flagged, AppSettings settings, CancellationToken ct)
    {
        var median = MarketMedian(cpu.Id);
        var toRemove = new List<ListingCandidate>();
        var toPromote = new List<ListingCandidate>();

        // v3.1: the verification budget is the price leaders plus the top review
        // candidates - no more pick-list expansion fetches.
        var targets = clean.Take(5).ToList();
        targets.AddRange(flagged.Take(5));

        foreach (var l in targets)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrEmpty(l.ItemId)) continue;

            string? reason;
            double? shipInfo = null;
            string? cachedGroup = null;
            var cached = _db.GetCpuVerification(l.ItemId);
            var needFetch = cached is null;
            if (cached is { } v)
            {
                reason = v.ok ? null : v.reason;
                shipInfo = v.shipCost;
                cachedGroup = v.variationGroup;
                if (l.Shipping is null && v.shipCost is null) needFetch = true;
            }
            else reason = null;

            if (needFetch)
            {
                // v3.1: the user's zip, so calculated shipping resolves correctly.
                var details = await client.GetItemAsync(l.ItemId, settings.ZipCode, ct);
                if (details != null)
                {
                    reason = VerifyCpuItemDetails(details.CategoryPath);
                    shipInfo = details.ShippingCost is { } s ? (double)s : -1.0;
                    // v3.2: local-pickup-only (verified) - cached as a reject verdict.
                    if (details.LocalPickupOnly)
                        reason = "local pickup only - no shipping (verified)";
                    _db.SaveCpuVerification(l.ItemId, reason == null, reason ?? "", shipInfo, details.VariationGroupId);
                    cachedGroup = details.VariationGroupId;
                }
                // details == null: unverifiable (ended item, hiccup) - keep the listing as-is
            }

            // v3.1 owner spec: multi-variation ("drop-down") listings are never priced
            // honestly by the search response - kick them out entirely.
            if (cachedGroup is { Length: > 0 })
            {
                l.RejectReason = "multi-variation pick-list (price is only the cheapest variant)";
                toRemove.Add(l);
                Tally("multi-variation pick-list");
                Log.Info($"  variation-listing reject: {TruncTitle(l.Title)}");
                continue;
            }

            // v3.2 owner spec: local-pickup-ONLY listings (verified) are rejected
            // outright - they cannot be shipped at all.
            if (reason == "local pickup only - no shipping (verified)")
            {
                l.RejectReason = "local pickup only - no shipping (verified)";
                toRemove.Add(l);
                Tally("local pickup only (verified)");
                Log.Info($"  local-pickup-only reject: {TruncTitle(l.Title)}");
                continue;
            }

            // Authoritative shipping patch.
            if (l.Shipping is null && shipInfo is >= 0 and double ship)
            {
                l.Shipping = (decimal)ship;
                var again = filter.Evaluate(cpu, l, median is { } dm2 ? (double)dm2 : null);
                if (again != null) { toRemove.Add(l); continue; }
                l.FlagReason = TruncFlags(l.FlagReason);
                if (l.FlagReason.Length == 0) { toPromote.Add(l); continue; }
            }

            if (reason != null)
            {
                l.RejectReason = $"verified junk: {reason}";
                toRemove.Add(l);
                Tally("deep-verified junk");
                Log.Info($"  deep-verified reject: {TruncTitle(l.Title)} ({reason})");
            }
        }

        foreach (var l in toRemove) { clean.Remove(l); flagged.Remove(l); }
        foreach (var l in toPromote) if (flagged.Remove(l)) clean.Add(l);

        // v3.1 owner spec: clean means fully known - unknown-shipping listings are
        // demoted to the review queue, not clogging the clean list.
        foreach (var l in clean.Where(l => l.Shipping is null).ToList())
        {
            clean.Remove(l);
            l.FlagReason = TruncFlags("shipping cost unknown (calculated shipping) - visible but not counted");
            flagged.Add(l);
            Tally("unknown shipping -> review");
        }
        clean.Sort((a, b) => a.Total.CompareTo(b.Total));
        flagged.Sort((a, b) => a.Total.CompareTo(b.Total));
    }

    /// <summary>eBay categories that are certainly not a working CPU.</summary>
    private static readonly string[] CpuJunkCategories =
    {
        "fan", "heat sink", "heatsink", "cooling", "motherboard", "memory (ram)", "power suppl",
        "graphics/video cards", "laptop", "desktops & all-in-one", "video games", "cable",
        "batteries", "cases & accessories", "computer case",
    };

    /// <summary>Category gate for CPUs: "CPUs/Processors", "Server CPUs/Processors",
    /// "Computer Components & Parts" and unknown-but-plausible categories pass.
    /// Junk markers are checked FIRST - "CPU Fans & Heat Sinks" contains "cpu" but
    /// is a cooler category, not a CPU category.</summary>
    public static string? VerifyCpuItemDetails(string categoryPath)
    {
        if (string.IsNullOrWhiteSpace(categoryPath)) return null;
        var c = categoryPath.ToLowerInvariant();
        if (CpuJunkCategories.Any(k => c.Contains(k)))
            return $"verified category: {categoryPath.Split('|').Last().Trim()}";
        if (c.Contains("cpu") || c.Contains("processor")) return null;
        return null;
    }

    private void RecordCpu(long runId, CpuModel cpu, List<ListingCandidate> clean, List<ListingCandidate> flagged, int rawCount)
    {
        var now = DateTime.UtcNow;
        var snapshotRows = clean.Take(5).Select((l, i) => Row(l, i + 1, "")).ToList();
        snapshotRows.AddRange(flagged.Take(5).Select((l, i) => Row(l, 100 + i + 1, l.FlagReason)));
        if (snapshotRows.Count > 0)
            _db.InsertSnapshots(runId, cpu.Id, now, snapshotRows);

        if (clean.Count == 0)
        {
            if (flagged.Count > 0)
                Log.Info($"  {cpu.Name}: 0 clean, {flagged.Count} flagged for review (cheapest ${flagged[0].Total:F2}: {TruncFlags(flagged[0].FlagReason)}).");
            return;
        }

        // v3.0: listings without an exposed shipping cost stay visible but do not
        // enter the stats (see Record's note).
        var top = clean.Where(l => l.Shipping != null).Take(3).ToList();
        if (top.Count == 0) return;
        var avgLow3 = top.Average(l => (double)l.PerCardTotal);
        var low1 = top[0];
        _db.InsertPricePoint(runId, new PricePoint
        {
            RunId = runId,
            ModelId = cpu.Id,
            Ts = now,
            AvgLow3 = avgLow3,
            Low1Price = (double)low1.Price,
            Low1Ship = (double)(low1.Shipping ?? 0m),
            Low1Total = (double)low1.PerCardTotal,
            Low1ItemId = low1.ItemId,
            Low1Title = low1.Title,
            Low1Url = low1.Url,
            Low1Seller = low1.Seller,
            Low1Condition = low1.Condition,
            Low1End = low1.ItemEndDate,
            Low1IsLot = low1.CardCount > 1,
            ListingsFound = rawCount,
            ListingsValid = clean.Count,
        });
        Log.Info($"  {cpu.Name} [{cpu.Socket}]: avg(lowest {top.Count}) ${avgLow3:F2} | gaming {cpu.Cgs:F0}/work {cpu.Mts:F0} = {cpu.Cgs / avgLow3:F2} pts/$" +
                 (flagged.Count > 0 ? $" | {flagged.Count} flagged" : "") +
                 $" ({TruncTitle(low1.Title)})");
    }

    private static string TruncTitle(string t) => t.Length <= 70 ? t : t[..70] + "...";

    private void Report(int done, int total, string model, string phase, bool isFinished = false) =>
        Progress?.Invoke(new ScanProgress { Done = done, Total = total, CurrentModel = model, Phase = phase, IsFinished = isFinished });
}
