using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

/// <summary>v2.3 fixes, each named after the user report that motivated it:
///  - CPU lots ("10x Ryzen") stop anchoring whole-lot prices onto single AM4 chips,
///  - manual scans run every category (the soft budget stop left blank categories),
///  - priority partials only engage after 10 whole scans,
///  - kicked listings vanish from the database and future scans (kicked.db),
///  - the chart toggle survives category switches and the charts get real filters.</summary>
public class V23Tests : IDisposable
{
    private readonly string _dbPath;
    private readonly Db _db;

    public V23Tests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"gpuscout-v23-{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_dbPath); } catch { }
    }

    // ---------------- CPU lot detection (the AM4 report) ----------------

    [Theory]
    [InlineData("10x AMD Ryzen 5 3600 CPUs", 10)]
    [InlineData("Lot of 12 Intel Xeon E5-2670 Processors", 12)]
    [InlineData("x10 CPU lot assorted AM4", 10)]
    [InlineData("2x Intel Core i7-2600 CPUs", 2)]
    [InlineData("Matching pair of Xeon E5-2680 v4", 2)]
    [InlineData("Lot of 8 AMD Ryzen 7 5800X", 8)]
    public void DetectCpuCount_Handles_Two_Digit_Lots(string title, int expected)
        => Assert.Equal(expected, ScanService.DetectCpuCount(title));

    [Theory]
    [InlineData("AMD Ryzen 5 3600X 6-Core Processor", 1)]       // the X suffix is a model name, not a lot
    [InlineData("Intel Xeon X5650 2.66GHz Six-Core", 1)]         // X5650 is a CPU name
    [InlineData("Intel Core i5-2400 CPU 3.10GHz", 1)]
    [InlineData("AMD Ryzen 7 5800X3D 8-Core 4.0GHz", 1)]
    public void DetectCpuCount_Does_Not_See_Lots_In_Model_Numbers(string title, int expected)
        => Assert.Equal(expected, ScanService.DetectCpuCount(title));

    [Theory]
    [InlineData("10x AMD Ryzen 5 3600 CPUs", "cpu-ryzen-5-3600")]          // the exact AM4 shape the user reported
    [InlineData("Lot of 12 Intel Xeon E5-2670 Processors", "cpu-e5-2670")]
    [InlineData("Joblot of AMD Ryzen 5 3600 CPUs mixed AM4", "cpu-ryzen-5-3600")]
    [InlineData("AMD Ryzen 5 3600 CPUs x10 lot assorted pulls", "cpu-ryzen-5-3600")]
    public void CpuFilter_Rejects_Two_Digit_And_Job_Lots(string title, string modelId)
    {
        var filter = new CpuListingFilter(CpuCatalog.LoadDefault(), new CpuFilterOptions());
        var cpu = CpuCatalog.LoadDefault().Models.First(m => m.Id == modelId);
        var verdict = filter.Evaluate(cpu, new ListingCandidate
        {
            ItemId = "t1", Title = title, Price = 120m, Currency = "USD",
            Condition = "Used", ConditionId = "3000", CardCount = ScanService.DetectCpuCount(title),
        });
        Assert.NotNull(verdict);
        Assert.Contains("lot", verdict, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Cpu_Lot_Prices_Never_Reach_Stats_Even_When_Detection_Misses_The_Title()
    {
        // The belt-and-braces path: the title hides the count, but the filter's lot
        // regexes catch it anyway - a lot must never become a single-CPU price.
        var filter = new CpuListingFilter(CpuCatalog.LoadDefault(), new CpuFilterOptions());
        var cpu = CpuCatalog.LoadDefault().Models.First(m => m.Id == "cpu-ryzen-5-3600");
        var verdict = filter.Evaluate(cpu, new ListingCandidate
        {
            ItemId = "t2", Title = "10x AMD Ryzen 5 3600 6-Core CPU's working pulls",
            Price = 120m, Currency = "USD", Condition = "Used", ConditionId = "3000",
            CardCount = 1,   // detection failed -> the filter must still reject
        });
        Assert.NotNull(verdict);
    }

    // ---------------- whole-scan counting + scheduler learning gate ----------------

    [Fact]
    public void CountWholeScans_Counts_Only_Complete_Non_Partial_Runs()
    {
        Assert.Equal(0, _db.CountWholeScans());

        // Three clean whole scans.
        for (int i = 0; i < 3; i++)
        {
            var id = _db.BeginRun($"scan {i}");
            _db.FinishRun(id, 100, 0, 5, note: null, apiCalls: 2000);
        }
        // A partial scan and a quota-stopped scan do NOT count.
        var partial = _db.BeginRun("priority", isPartial: true);
        _db.FinishRun(partial, 10, 0, 0, note: null, apiCalls: 120);
        var stopped = _db.BeginRun("manual");
        _db.FinishRun(stopped, 60, 0, 10, note: "quota", apiCalls: 1500);

        Assert.Equal(3, _db.CountWholeScans());
    }

    [Fact]
    public void Scheduler_Priority_Partials_Stay_Off_Until_Ten_Whole_Scans()
    {
        var quota = new ApiQuota(_db) { DailyLimit = 5000 };
        var settings = new AppSettings
        {
            ScheduleByQuota = true, ScheduledScansEnabled = true,
            QuotaTargetFraction = 0.80, ApiDailyLimit = 5000,
        };
        var fired = new List<ScanRequest>();
        var planner = new ScanPlanner(_db, () => settings, new GpuCatalog(new List<GpuModel>()));

        int wholeScans = 9;   // learning phase: one short of the gate
        using var scheduler = new Scheduler(() => settings, r => fired.Add(r), quota, () => 500,
            budget => planner.BuildPriorityScan(budget), () => wholeScans);

        for (int i = 0; i < 3900; i++) quota.CountCall();   // 100 calls left - no full scan fits
        scheduler.Tick();

        Assert.Empty(fired);   // the smart scanner holds fire
        Assert.Contains("10 whole scans", scheduler.PacingDescription());

        // The 10th whole scan unlocks priority partials.
        wholeScans = 10;
        scheduler.ForceNextDueNow();
        scheduler.Tick();
        var partial = fired.SingleOrDefault();
        Assert.NotNull(partial);
        Assert.True(partial.IsPartial);
    }

    // ---------------- kicked listings (kicked.db) ----------------

    [Fact]
    public void KickedListings_Records_Skips_And_Clears()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gpuscout-kicked-{Guid.NewGuid():N}.db");
        try
        {
            using var kicked = new KickedListings(path);
            Assert.Equal(0, kicked.Count);
            Assert.False(kicked.IsKicked("123"));

            kicked.Kick(new ListingSnapshotRow
            {
                ItemId = "123", Title = "10x Ryzen 3600 lot", Price = 120, Ship = 0, Total = 120,
                LotCount = 10, CapacityGb = 32, Sticks = 2, SpeedMt = 3200, Flag = "test",
            }, "CPU", "cpu-ryzen-5-3600", "Ryzen 5 3600");

            Assert.Equal(1, kicked.Count);
            Assert.True(kicked.IsKicked("123"));
            Assert.True(File.Exists(path));   // its own uploadable file

            // Re-open: the kick set survives restarts.
            using var reopened = new KickedListings(path);
            Assert.True(reopened.IsKicked("123"));
            reopened.Clear();
            Assert.Equal(0, reopened.Count);
            Assert.False(reopened.IsKicked("123"));
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void DeleteListingEverywhere_Removes_Snapshots_And_Anchored_Points()
    {
        var run = _db.BeginRun("manual");
        _db.InsertSnapshots(run, "ram-ddr4-8gbx2-fast", DateTime.UtcNow, new[]
        {
            new ListingSnapshotRow { Rank = 1, ItemId = "bad1", Title = "junk", Price = 5, Total = 5 },
            new ListingSnapshotRow { Rank = 2, ItemId = "good1", Title = "good", Price = 50, Total = 50 },
        });
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "ram-ddr4-8gbx2-fast", Ts = DateTime.UtcNow,
            AvgLow3 = 20, Low1ItemId = "bad1", Low1Title = "junk", Low1Total = 5,
        });

        var removed = _db.DeleteListingEverywhere("bad1");
        Assert.Equal(2, removed);   // one snapshot + one anchored price point
        Assert.Empty(_db.LatestSnapshots("ram-ddr4-8gbx2-fast", 12).Where(s => s.ItemId == "bad1"));
        Assert.Empty(_db.LatestPoints().Where(p => p.Low1ItemId == "bad1"));
    }

    [Fact]
    public void DeleteCpuLotRows_Scrubs_Only_CPU_Lot_Pollution()
    {
        var run = _db.BeginRun("manual");
        _db.InsertSnapshots(run, "cpu-ryzen-5-3600", DateTime.UtcNow, new[]
        {
            new ListingSnapshotRow { Rank = 1, ItemId = "lot1", Title = "10x", Price = 120, Total = 120, LotCount = 10 },
            new ListingSnapshotRow { Rank = 2, ItemId = "one1", Title = "single", Price = 85, Total = 85, LotCount = 1 },
        });
        _db.InsertSnapshots(run, "rtx-3060-12gb", DateTime.UtcNow, new[]
        {
            new ListingSnapshotRow { Rank = 1, ItemId = "gpu-lot", Title = "2x", Price = 300, Total = 300, LotCount = 2 },
        });
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "cpu-ryzen-5-3600", Ts = DateTime.UtcNow,
            AvgLow3 = 12, Low1ItemId = "lot1", Low1Total = 12, Low1IsLot = true,
        });
        // A run records at most one point per model (v5.0 unique index), so the clean
        // point lives in its own run.
        var run2 = _db.BeginRun("manual");
        _db.InsertPricePoint(run2, new PricePoint
        {
            RunId = run2, ModelId = "cpu-ryzen-5-3600", Ts = DateTime.UtcNow,
            AvgLow3 = 85, Low1ItemId = "one1", Low1Total = 85, Low1IsLot = false,
        });
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "rtx-3060-12gb", Ts = DateTime.UtcNow,
            AvgLow3 = 150, Low1ItemId = "gpu-lot", Low1Total = 150, Low1IsLot = true,
        });

        var (points, snaps) = _db.DeleteCpuLotRows();
        Assert.Equal(1, points);   // only the CPU lot point
        Assert.Equal(1, snaps);    // only the CPU lot snapshot; the GPU lot (user setting) and the single CPU stay
        Assert.Empty(_db.LatestSnapshots("cpu-ryzen-5-3600", 12).Where(s => s.LotCount > 1));
        Assert.NotEmpty(_db.LatestSnapshots("rtx-3060-12gb", 12).Where(s => s.LotCount > 1));
        Assert.DoesNotContain(_db.LatestPoints(), p => p.ModelId == "cpu-ryzen-5-3600" && p.Low1IsLot);
    }
}

/// <summary>End-to-end v2.3 pipeline tests over the mock server: kicked items never
/// enter a scan, manual scans cover every category even past the soft budget stop.</summary>
public class V23PipelineTests : IDisposable
{
    private readonly PartsMockServer _server = new();
    private readonly string _dbPath;
    private readonly Db _db;

    public V23PipelineTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"gpuscout-v23pipe-{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_dbPath); } catch { }
        _server.Dispose();
    }

    private static AppSettings Settings(PartsMockServer server) => new()
    {
        EbayAppId = "app", EbayCertId = "cert", ApiBaseUrl = server.BaseUrl,
        ScanGpus = false, ScanRam = true, ScanDrives = false, ScanPsus = false, ScanCpus = false, ScanMotherboards = false,
        DisabledModels = GpuCatalog.LoadDefault().Models.Select(m => m.Id).ToList(),
    };

    private static object RamItem(string id, string title, string price, string ship = "0.00") => new
    {
        itemId = id, title,
        itemWebUrl = $"https://www.ebay.com/itm/{id}",
        price = new { value = price, currency = "USD" },
        shippingOptions = new object[] { new { shippingCost = new { value = ship, currency = "USD" } } },
        condition = "Used", conditionId = "3000",
        seller = new { username = "s" + id, feedbackPercentage = "99.5%", feedbackScore = 900 },
        categories = new[] { new { categoryId = "1", categoryName = "Memory (RAM)" } },
        itemEndDate = "2099-12-30T00:00:00Z",
        itemLocation = new { postalCode = "10001", country = "US" },
    };

    [Fact]
    public async Task Kicked_Items_Are_Never_Scanned_Again()
    {
        _server.ResultsByQuery["(4GB,8GB,16GB) DDR4 RAM"] = new List<object>
        {
            RamItem("k1", "SK hynix 32GB (2x16GB) DDR4 3200MHz Kit", "20.00"),   // kicked junk price
            RamItem("k2", "Samsung 32GB Kit (2x16GB) DDR4-3200 Desktop RAM", "56.00", "5.00"),
        };
        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => Settings(_server))
        {
            IsKicked = id => id == "k1",   // the user kicked k1
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await scanner.RunScanAsync(new ScanRequest { Trigger = "manual" }, cts);

        // k1 never recorded: not among snapshots, and it is not the price point's low1.
        var snaps = _db.LatestSnapshots("ram-ddr4-32gb", 12);
        Assert.DoesNotContain(snaps, s => s.ItemId == "k1");
        var point = _db.LatestPoints().Single(p => p.ModelId == "ram-ddr4-32gb");
        Assert.Equal("k2", point.Low1ItemId);
        Assert.Equal(61, point.Low1Total, 2);
    }

    [Fact]
    public async Task Manual_Scans_Run_Every_Category_Past_The_Soft_Budget_Stop()
    {
        _server.ResultsByQuery["(4GB,8GB,16GB) DDR4 RAM"] = new List<object>
        {
            RamItem("m1", "SK hynix 32GB (2x16GB) DDR4 3200MHz Kit", "56.00"),
            RamItem("m2", "Samsung 32GB Kit (2x16GB) DDR4-3200 Desktop RAM", "62.00", "5.00"),
        };
        var quota = new ApiQuota(_db) { DailyLimit = 5000 };
        // Burn past the 97% soft stop: 4,900 of 5,000 - scheduled scans abort here.
        for (int i = 0; i < 4900; i++) quota.CountCall();

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => Settings(_server), quota);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await scanner.RunScanAsync(new ScanRequest { Trigger = "manual" }, cts);

        // The manual scan still covered the RAM group - no blank category.
        Assert.Contains(_db.LatestPoints(), p => p.ModelId == "ram-ddr4-32gb");

        // A scheduled scan at the same usage stops early (note = quota, no coverage).
        _db.DeleteListingEverywhere("m1"); _db.DeleteListingEverywhere("m2");
        await scanner.RunScanAsync(new ScanRequest { Trigger = "scheduled" }, new CancellationTokenSource(TimeSpan.FromSeconds(60)));
        Assert.Empty(_db.LatestPoints());
    }
}

/// <summary>Source-level wiring tests for the v2.3 UI fixes (same approach as the
/// v2.0.1 UiWiringTests): the chart toggle must persist across category switches,
/// the chart pages must carry filter rows, the drawer items must expose Kick, and
/// the CPU list must never pick a lot snapshot as the best deal.</summary>
public class V23UiWiringTests
{
    private static string? FindRepoFile(params string[] rel)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 9 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(rel.Prepend(dir.FullName).ToArray());
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? Source(params string[] rel)
    {
        var f = FindRepoFile(rel);
        return f == null ? null : File.ReadAllText(f);
    }

    [Fact]
    public void Chart_Toggle_Persists_Across_Category_Switches()
    {
        var code = Source("src", "GPUScout", "MainWindow.axaml.cs");
        if (code == null) return;   // published test layout - skipped

        // ShowCategory must route through the remembered view mode...
        Assert.Matches(new Regex(@"ShowPage\(_chartViewActive \? pair\.chart : pair\.list, nav\)"), code);
        // ...and ShowView must update it.
        Assert.Matches(new Regex(@"_chartViewActive = !list;"), code);
    }

    [Fact]
    public void Chart_Pages_Carry_Filter_Rows_And_Filter_The_Plotted_Set()
    {
        var partsXaml = Source("src", "GPUScout", "Views", "PartsHistoryPage.axaml");
        var partsCode = Source("src", "GPUScout", "Views", "PartsHistoryPage.axaml.cs");
        var gpuXaml = Source("src", "GPUScout", "Views", "PriceHistoryPage.axaml");
        var gpuCode = Source("src", "GPUScout", "Views", "PriceHistoryPage.axaml.cs");
        if (partsXaml == null || partsCode == null || gpuXaml == null || gpuCode == null) return;

        // Both chart pages have a FilterPanel...
        Assert.Contains("FilterPanel", partsXaml);
        Assert.Contains("FilterPanel", gpuXaml);
        // ...the parts page builds kind-aware controls (RAM capacity, drive gen,
        // PSU wattage - speed and sticks are listing attributes since v5.0)...
        Assert.Contains("\"Capacity\"", partsCode);
        Assert.Contains("\"PCIe gen\"", partsCode);
        Assert.Contains("\"Wattage\"", partsCode);
        Assert.DoesNotContain("\"Speed\"", partsCode);
        // ...and the plotted set is checked AND filter-visible series.
        Assert.Matches(new Regex(@"Checked && visibleIds\.Contains\(s\.Id\)"), partsCode);
        // The GPU/CPU chart filters by socket/brand/VRAM the same way.
        Assert.Matches(new Regex(@"Checked && visibleIds\.Contains\(m\.Id\)"), gpuCode);
        Assert.Contains("\"All sockets\"", gpuCode);
    }

    [Fact]
    public void Listing_Drawers_Expose_Kick_And_The_Cpu_List_Skips_Lots()
    {
        var deals = Source("src", "GPUScout", "Views", "DealsPage.axaml");
        var cpu = Source("src", "GPUScout", "Views", "CpuListPage.axaml");
        var parts = Source("src", "GPUScout", "Views", "PartsListPage.axaml");
        var cpuCode = Source("src", "GPUScout", "Views", "CpuListPage.axaml.cs");
        if (deals == null || cpu == null || parts == null || cpuCode == null) return;

        Assert.Contains("OnKickListing", deals);
        Assert.Contains("OnKickListing", cpu);
        Assert.Contains("OnKickListing", parts);
        // BestLive never picks a multi-CPU lot snapshot, and lot price points are not
        // used as the fallback either.
        Assert.Matches(new Regex(@"s\.LotCount <= 1 && IsLive\(s, soon\)"), cpuCode);
        Assert.Matches(new Regex(@"Point != null && !Point\.Low1IsLot \? Point\.Low1Total"), cpuCode);
    }

    [Fact]
    public void AppServices_Wires_The_Kick_List_And_The_Whole_Scan_Gate()
    {
        var services = Source("src", "GPUScout", "AppServices.cs");
        var scheduler = Source("src", "GPUScout", "Core", "Scheduler.cs");
        var scanService = Source("src", "GPUScout", "Core", "ScanService.cs");
        if (services == null || scheduler == null || scanService == null) return;

        // The scanner consults the kicked set...
        Assert.Matches(new Regex(@"IsKicked = Kicked\.IsKicked"), services);
        Assert.Matches(new Regex(@"IsKicked != null && IsKicked\(l\.ItemId\)"), scanService);
        // ...the scheduler is fed the whole-scan count, gated at 10...
        Assert.Matches(new Regex(@"\(\) => Database\.CountWholeScans\(\)"), services);
        Assert.Matches(new Regex(@"WholeScansBeforePartials = 10"), scheduler);
        // ...and the scrub epoch covers the CPU lot cleanup.
        Assert.Contains("DeleteCpuLotRows()", services);
    }
}
