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
            DemoDataSeeder.SeedHistoryIfNeeded(Database, Catalog);
        }
        Scanner = new Core.ScanService(Catalog, Database, () => Settings);
        Schedule = new Core.Scheduler(() => Settings, trigger =>
        {
            if (!Scanner.RunIfIdle(trigger))
                Core.Log.Info("Scheduled scan skipped: another scan is still running.");
        });
    }

    public static void Shutdown()
    {
        try { Schedule?.Dispose(); } catch { }
        try { Database?.Dispose(); } catch { }
        try { Settings?.Save(); } catch { }
    }
}
