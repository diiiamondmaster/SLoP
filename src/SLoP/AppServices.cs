using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP;

/// <summary>Central composition root: loads settings, catalog, database and wires services.</summary>
public static class AppServices
{
    public static Core.AppSettings Settings { get; private set; } = new();
    public static Core.GpuCatalog Catalog { get; private set; } = new(new List<Core.GpuModel>());
    public static Core.Db Database { get; private set; } = null!;
    public static Core.ScanService Scanner { get; private set; } = null!;
    public static Core.Scheduler Schedule { get; private set; } = null!;
    /// <summary>The user-kicked listings database (v2.3) - its own SQLite file next to
    /// the main database, packaged/uploadable on its own for offline filter analysis.</summary>
    public static Core.KickedListings Kicked { get; private set; } = null!;
    /// <summary>v6.4: the optional local-AI listing reviewer (null-safe everywhere;
    /// inert until the owner switches it on in Settings).</summary>
    public static Core.AiReviewer Ai { get; private set; } = null!;
    /// <summary>v7.2: the optional background re-check of previously scanned
    /// listings. Inert unless both AI switches are on; null-safe everywhere.</summary>
    public static Core.AiBackgroundReviewer AiBackground { get; private set; } = null!;
    /// <summary>v7.4/v7.5: the Newegg/AliExpress web-store scraper. Rebuilt when
    /// the browser path setting changes.</summary>
    public static Core.Scraping.LocalScrapeService LocalScraper { get; private set; } = null!;
    /// <summary>v7.5: the web stores' own time-based schedule, independent of
    /// the eBay scan's quota-paced one.</summary>
    public static Core.Scraping.LocalScrapeScheduler WebScrapeSchedule { get; private set; } = null!;
    /// <summary>v7.5: what the last web-store pass did (null before the first).</summary>
    public static Core.Scraping.LocalScrapeSummary? WebStoresLastSummary { get; private set; }
    /// <summary>Raised on the UI thread's scheduler after each web-store pass and
    /// whenever the next due time changes.</summary>
    public static event Action? WebScrapeChanged;
    /// <summary>v7.0: the built-in llama.cpp engine - downloads the runtime and
    /// models, then runs the text/vision servers on 127.0.0.1. Null-safe: the app
    /// is fully usable without it.</summary>
    public static Core.Ai.AiEngine AiEngine { get; private set; } = null!;
    /// <summary>v6.4: the shared listing-thumbnail cache (lists + AI image checks).</summary>
    public static Core.ThumbnailCache Thumbs { get; private set; } = null!;
    public static bool DemoMode { get; private set; }

    public static string DatabasePath => Path.Combine(Core.AppSettings.SettingsDir, DemoMode ? Path.Combine("demo", "slop.db") : "slop.db");
    /// <summary>kicked.db lives in its own file so it can be shared without the price history.</summary>
    public static string KickedDbPath => Path.Combine(Core.AppSettings.SettingsDir, DemoMode ? Path.Combine("demo", "kicked.db") : "kicked.db");

    public static void Init(bool demoMode)
    {
        DemoMode = demoMode;
        // v6.2.0 rename (GPUScout -> SLoP): first run of the renamed app moves the
        // pre-rename %APPDATA% data folder over (settings, price history, kicked
        // listings) BEFORE anything opens the database or reads settings.json.
        var migration = Core.AppSettings.MigrateLegacyData();
        if (migration.Count > 0)
            Core.Log.Info("Rename migration: " + string.Join("; ", migration));
        Settings = Core.AppSettings.Load();
        if (demoMode) Settings.DemoData = true;
        Catalog = Core.GpuCatalog.LoadDefault();
        Database = new Core.Db(DatabasePath);
        if (demoMode)
        {
            Core.ScanService.DemoScanOverride = models => DemoDataSeeder.SimulateScan(Database, Catalog, models.ToList());
            Core.ScanService.DemoRamScanOverride = groups => DemoDataSeeder.SimulateRamGroupScan(Database, groups.ToList());
            Core.ScanService.DemoPartsScanOverride = series => DemoDataSeeder.SimulatePartsScan(Database, series.ToList());
            Core.ScanService.DemoCpuScanOverride = cpus => DemoDataSeeder.SimulateCpuScan(Database, cpus.ToList());
            DemoDataSeeder.SeedHistoryIfNeeded(Database, Catalog);
        }
        Core.Log.Info($"SLoP v{Core.UpdaterService.CurrentVersion} started ({(demoMode ? "demo mode" : "live mode")}).");
        var stats = Database.Stats();
        Core.Log.Info($"Database: {stats.points:N0} price points across {stats.runs:N0} scans.");

        Quota = new Core.ApiQuota(Database);
        Quota.DailyLimit = Settings.ApiDailyLimit;
        Kicked = new Core.KickedListings(KickedDbPath);
        if (Kicked.Count > 0)
            Core.Log.Info($"Kicked listings: {Kicked.Count} items on the permanent skip list (kicked.db).");
        Scanner = new Core.ScanService(Catalog, Database, () => Settings, Quota)
        {
            // v2.3: kicked items never enter a scan again.
            IsKicked = Kicked.IsKicked,
        };
        // v6.4/v7.0: the local-AI tie-breaker and the shared thumbnail cache. Both
        // are optional everywhere they are used; a missing endpoint or a failed
        // download degrades to the plain rule engine / no image, never to an error.
        Thumbs = new Core.ThumbnailCache(Core.ThumbnailCache.DefaultDir(Core.AppSettings.SettingsDir));
        AiEngine = new Core.Ai.AiEngine(() => Settings);
        try { AiEngine.KillOrphanedServers(); } catch { }
        Ai = new Core.AiReviewer(() => Settings, Database, AiEngine);
        Scanner.Ai = Ai;
        Scanner.Thumbs = Thumbs;

        // v7.2: the background re-check. It only runs when the owner turns BOTH
        // the AI master switch and the background toggle on; the timer is
        // re-armed from Settings when that changes.
        var cpuCatalogForNames = Core.CpuCatalog.LoadDefault();
        AiBackground = new Core.AiBackgroundReviewer(() => Settings, Database, Ai, id =>
        {
            var gpu = Catalog.Models.FirstOrDefault(m => m.Id == id);
            if (gpu != null) return gpu.Name;
            var part = Core.PartsCatalog.Find(id);
            if (part != null) return part.Name;
            var cpu = cpuCatalogForNames.Find(id);
            return cpu?.Name ?? id;
        }, msg => Core.Log.Info(msg),
           new Core.AiBackgroundReviewer.AiEngineAdapter(
               () => AiEngine.IsReady, ct => AiEngine.StartConfiguredAsync(ct)));
        if (Settings.AiReviewEnabled && Settings.AiBackgroundRecheckEnabled)
            AiBackground.Start();

        LocalScraper = new Core.Scraping.LocalScrapeService(Database, () => Settings, Settings.BrowserExecutablePath);
        WebScrapeSchedule = new Core.Scraping.LocalScrapeScheduler(() => Settings, () => LocalScraper.IsRunning,
            RunWebStoresAsync);

        // v7.0: if the built-in models are already on disk, bring the text server
        // up in the background so the first scan of the session can use it. A
        // missing model is NOT downloaded here - that is a Settings action (or an
        // automatic download when the owner first switches the AI on).
        if (Settings.AiReviewEnabled && Settings.AiUseBundled && AiEngine.ModelsDownloaded)
        {
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try { await AiEngine.StartConfiguredAsync(CancellationToken.None); }
                catch (Exception ex) { Core.Log.Info("Built-in AI server did not start: " + ex.Message); }
            });
        }
        Planner = new Core.ScanPlanner(Database, () => Settings, Catalog);
        Schedule = new Core.Scheduler(() => Settings, req =>
        {
            if (req.IsPartial)
            {
                if (!Scanner.RunIfIdle(req))
                    Core.Log.Info($"Priority partial scan skipped: another scan is still running ({req.Trigger}).");
            }
            else if (!Scanner.RunIfIdle(req.Trigger))
                Core.Log.Info("Scheduled scan skipped: another scan is still running.");
        }, Quota, EstimateScanCost, budget => Planner.BuildPriorityScan(budget),
           () => Database.CountWholeScans());

        // Versioned history scrub: rows recorded by an older filter are re-judged with
        // the current rules and the junk is deleted, so charts, stats and the market
        // medians the "too good to be true" check relies on all start clean.
        // v1.1 introduced the scrub (HistoryScrubDone), v1.3 re-ran it because the
        // gutted-card rules (no core / no vram / without pcb / water blocks) reject
        // listings earlier filters accepted. v1.4 re-runs it because the Titan X
        // series was split (Maxwell vs Xp) and the old titan-x-pascal rows recorded
        // Maxwell listings under a Pascal score - orphans are deleted outright.
        // Runs in the background; never blocks startup.
        // v2.3 epoch 6: CPU lot pollution - per-target points/snapshots anchored to
        // whole-lot prices by 10+-CPU lots (the AM4 report) are deleted outright; the
        // next scan re-records them lot-free.
        // v2.4 epoch 7: multi-variation pick-list pollution - CPU rows whose lowest
        // listing title names several catalog models (an eBay multi-variation listing:
        // one item, several selectable CPUs, the search price is only the CHEAPEST
        // variant) or carries the standalone READ marker are deleted; the next scan
        // re-records them from the per-variant expansion with correct prices.
        var scrubEpoch = 7;
        if (!demoMode && Settings.HistoryScrubVersion < scrubEpoch)
        {
            var filter = new Core.ListingFilter(Catalog, Core.ScanService.BuildFilterOptions(Settings));
            var validIds = Catalog.Models.Select(m => m.Id)
                .Concat(Core.PartsCatalog.All.Select(s => s.Id))
                .Concat(Core.CpuCatalog.LoadDefault().Models.Select(m => m.Id)).ToList();
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var (points, snaps) = Database.ScrubHistory(Catalog, filter);
                    var (oPoints, oSnaps) = Database.DeleteRowsForUnknownModels(validIds);
                    points += oPoints; snaps += oSnaps;
                    var (lotPoints, lotSnaps) = Database.DeleteCpuLotRows();
                    points += lotPoints; snaps += lotSnaps;
                    // Multi-variation pick-lists and READ titles: titles matching 2+
                    // catalog models (with the full strict/loose semantics) or the
                    // standalone READ word can never be a single-model price.
                    var cpuCatalog = Core.CpuCatalog.LoadDefault();
                    var (vPoints, vSnaps) = Database.DeleteCpuPollutedRows(title =>
                        cpuCatalog.CountMatchedModels(title) > 1 ||
                        System.Text.RegularExpressions.Regex.IsMatch(title, @"\bread\b",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                    points += vPoints; snaps += vSnaps;
                    if (points > 0 || snaps > 0)
                        Core.Log.Info($"History scrub v{scrubEpoch}: removed {points} junk/orphan/lot/pick-list price points and {snaps} snapshots left over by older builds.");
                    Settings.HistoryScrubVersion = scrubEpoch;
                    Settings.HistoryScrubDone = true;   // keep the legacy flag true for downgrades
                    Settings.Save();
                }
                catch (Exception ex) { Core.Log.Error("History scrub failed", ex); }
            });
        }
    }

    /// <summary>The shared eBay API quota tracker (usage + rolling-hour pacing).</summary>
    public static Core.ApiQuota Quota { get; private set; } = null!;

    /// <summary>Ranks scan targets by measured yield (results changed per call) and
    /// packs the leftover daily budget into priority partial scans (v2.2).</summary>
    public static Core.ScanPlanner Planner { get; private set; } = null!;

    /// <summary>Median API-call cost of the last five finished scans; a first-run
    /// estimate from the enabled scan targets when no history exists.</summary>
    private static int EstimateScanCost()
    {
        var costs = Database.RecentScanCosts(5);
        if (costs.Count > 0)
        {
            var sorted = costs.OrderBy(c => c).ToList();
            return sorted[sorted.Count / 2];
        }
        var s = Settings;
        int targets = 0;
        if (s.ScanGpus) targets += Catalog.Models.Count(m => !s.DisabledModels.Contains(m.Id));
        // RAM sweeps by scan GROUP (26 searches), not by the ~420 fine series (v2.2).
        if (s.ScanRam) targets += Core.PartsCatalog.RamGroups.Count;
        targets += Core.PartsCatalog.All.Count(x => x.Kind switch
        {
            Core.PartKind.Ram => false,
            Core.PartKind.Drive => s.ScanDrives,
            Core.PartKind.Psu => s.ScanPsus,
            Core.PartKind.Motherboard => s.ScanMotherboards,
            Core.PartKind.Charger => s.ScanChargers,
            _ => false,
        });
        if (s.ScanCpus) targets += Core.CpuCatalog.LoadDefault().Models.Count(m => !s.DisabledModels.Contains(m.Id));
        return (int)Math.Ceiling(Math.Max(50, targets) * 1.25);
    }

    /// <summary>Rebuilds the web-store scraper after the settings page changes
    /// the browser path, and re-reads the schedule.</summary>
    public static void RebuildLocalScraper()
    {
        try
        {
            if (!LocalScraper.IsRunning)
            {
                try { LocalScraper?.Dispose(); } catch { }
                LocalScraper = new Core.Scraping.LocalScrapeService(Database, () => Settings, Settings.BrowserExecutablePath);
            }
            WebScrapeSchedule?.Refresh();
        }
        catch (Exception ex) { Core.Log.Error("Could not rebuild the web-store scraper", ex); }
    }

    /// <summary>One web-store pass, as started by the schedule and by the "Run
    /// now" button. Never throws: the result is logged and kept for the UI.</summary>
    public static async Task RunWebStoresAsync()
    {
        try
        {
            var summary = await LocalScraper.RunAsync();
            WebStoresLastSummary = summary;
            Core.Log.Info($"Web stores: {summary.Mapped} listings filed onto {summary.SeriesTouched} series "
                + $"({summary.Listings} read, {summary.Rejected} rejected, {summary.PagesFetched} search pages, "
                + $"{summary.DetailsFetched} product pages, {summary.Duration.TotalSeconds:F0}s)");
            foreach (var e in summary.Errors.Take(8)) Core.Log.Info("Web stores: " + e);
            foreach (var n in summary.Notes.Take(12)) Core.Log.Info("Web stores: " + n);
        }
        catch (Exception ex)
        {
            Core.Log.Error("Web-store pass failed", ex);
            WebStoresLastSummary = new Core.Scraping.LocalScrapeSummary { Errors = { ex.Message } };
        }
        WebScrapeChanged?.Invoke();
    }

    public static void Shutdown()
    {
        try { Schedule?.Dispose(); } catch { }
        try { Kicked?.Dispose(); } catch { }
        try { Ai?.Dispose(); } catch { }
        try { AiBackground?.Dispose(); } catch { }
        try { WebScrapeSchedule?.Dispose(); } catch { }
        try { LocalScraper?.Dispose(); } catch { }
        try { AiEngine?.Dispose(); } catch { }
        try { Thumbs?.Dispose(); } catch { }
        try { Database?.Dispose(); } catch { }
        try { Settings?.Save(); } catch { }
    }
}
