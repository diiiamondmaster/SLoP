using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GPUScout;

/// <summary>Central composition root: loads settings, catalog, database and wires services.</summary>
public static class AppServices
{
    public static Core.AppSettings Settings { get; private set; } = new();
    public static Core.GpuCatalog Catalog { get; private set; } = new(new List<Core.GpuModel>());
    public static Core.Db Database { get; private set; } = null!;
    public static Core.ScanService Scanner { get; private set; } = null!;
    public static Core.Scheduler Schedule { get; private set; } = null!;
    public static bool DemoMode { get; private set; }

    public static string DatabasePath => Path.Combine(Core.AppSettings.SettingsDir, DemoMode ? Path.Combine("demo", "gpuscout.db") : "gpuscout.db");

    public static void Init(bool demoMode)
    {
        DemoMode = demoMode;
        Settings = Core.AppSettings.Load();
        if (demoMode) Settings.DemoData = true;
        Catalog = Core.GpuCatalog.LoadDefault();
        Database = new Core.Db(DatabasePath);
        if (demoMode)
        {
            Core.ScanService.DemoScanOverride = models => DemoDataSeeder.SimulateScan(Database, Catalog, models.ToList());
            Core.ScanService.DemoPartsScanOverride = series => DemoDataSeeder.SimulatePartsScan(Database, series.ToList());
            Core.ScanService.DemoCpuScanOverride = cpus => DemoDataSeeder.SimulateCpuScan(Database, cpus.ToList());
            DemoDataSeeder.SeedHistoryIfNeeded(Database, Catalog);
        }
        Core.Log.Info($"GPUScout v{Core.UpdaterService.CurrentVersion} started ({(demoMode ? "demo mode" : "live mode")}).");
        var stats = Database.Stats();
        Core.Log.Info($"Database: {stats.points:N0} price points across {stats.runs:N0} scans.");

        Scanner = new Core.ScanService(Catalog, Database, () => Settings);
        Schedule = new Core.Scheduler(() => Settings, trigger =>
        {
            if (!Scanner.RunIfIdle(trigger))
                Core.Log.Info("Scheduled scan skipped: another scan is still running.");
        });

        // Versioned history scrub: rows recorded by an older filter are re-judged with
        // the current rules and the junk is deleted, so charts, stats and the market
        // medians the "too good to be true" check relies on all start clean.
        // v1.1 introduced the scrub (HistoryScrubDone), v1.3 re-ran it because the
        // gutted-card rules (no core / no vram / without pcb / water blocks) reject
        // listings earlier filters accepted. v1.4 re-runs it because the Titan X
        // series was split (Maxwell vs Xp) and the old titan-x-pascal rows recorded
        // Maxwell listings under a Pascal score - orphans are deleted outright.
        // Runs in the background; never blocks startup.
        var scrubEpoch = 4;   // bump whenever the filter or catalog gets materially stricter/renamed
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
                    if (points > 0 || snaps > 0)
                        Core.Log.Info($"History scrub v{scrubEpoch}: removed {points} junk/orphan price points and {snaps} snapshots left over by older builds.");
                    Settings.HistoryScrubVersion = scrubEpoch;
                    Settings.HistoryScrubDone = true;   // keep the legacy flag true for downgrades
                    Settings.Save();
                }
                catch (Exception ex) { Core.Log.Error("History scrub failed", ex); }
            });
        }
    }

    public static void Shutdown()
    {
        try { Schedule?.Dispose(); } catch { }
        try { Database?.Dispose(); } catch { }
        try { Settings?.Save(); } catch { }
    }
}
