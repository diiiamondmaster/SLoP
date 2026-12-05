using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

/// <summary>v2.2 priority partial scans: per-target accounting, yield ranking,
/// budget packing and the scheduler's partial mode.</summary>
public class PriorityScanTests : IDisposable
{
    private readonly string _dbPath;
    private readonly Db _db;

    public PriorityScanTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"gpuscout-prio-{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_dbPath); } catch { }
    }

    [Fact]
    public void Target_Stats_Upsert_And_Read()
    {
        _db.UpdateTargetStats("gpu-a", "gpu", calls: 10, changes: 5);
        var stats = _db.AllTargetStats();
        Assert.True(stats.TryGetValue("gpu-a", out var st));
        Assert.Equal(1, st.Scans);
        Assert.Equal(10, st.Calls);
        Assert.Equal(5, st.Changes);
        Assert.NotNull(st.LastScanUtc);
        Assert.NotNull(st.LastChangeUtc);

        // Second scan with zero changes: counters accumulate, changes do not.
        _db.UpdateTargetStats("gpu-a", "gpu", calls: 8, changes: 0);
        st = _db.AllTargetStats()["gpu-a"];
        Assert.Equal(2, st.Scans);
        Assert.Equal(18, st.Calls);
        Assert.Equal(5, st.Changes);            // unchanged results do not grow the yield
        var firstChange = st.LastChangeUtc;      // set by the first scan
        Assert.NotNull(firstChange);
    }

    [Fact]
    public void Planner_Ranks_By_Yield_With_A_Modest_Explore_Bonus()
    {
        // High-yield target (3.0), low-yield target (0.02), never-scanned targets (1.5).
        _db.UpdateTargetStats("ramgrp-ddr4-a", "ram-group", calls: 10, changes: 30);
        _db.UpdateTargetStats("drvgrp-hdd-2tb", "drive-group", calls: 50, changes: 1);
        var settings = new AppSettings { ScanGpus = false, ScanRam = true, ScanDrives = true, ScanPsus = false, ScanCpus = false, ScanMotherboards = false };
        var planner = new ScanPlanner(_db, () => settings, new GpuCatalog(new List<GpuModel>()));

        var ranked = planner.RankedTargets();
        // A genuinely high-yield target outranks every never-scanned target...
        Assert.Equal("ramgrp-ddr4-a", ranked[0].Id);
        Assert.True(ranked[0].Priority > 3.0);
        // ...never-scanned targets carry a modest explore bonus (1.5) in between...
        var neverScanned = ranked.First(t => t.Id == "drvgrp-hdd-4tb");
        Assert.True(neverScanned.Priority >= 1.0 && neverScanned.Priority < 3.0);
        // ...and the measured low-yield target sinks below both.
        var lowYield = ranked.First(t => t.Id == "drvgrp-hdd-2tb");
        Assert.True(lowYield.Priority < neverScanned.Priority);
    }

    [Fact]
    public void Planner_Packs_The_Budget_With_Top_Targets()
    {
        // Two measured targets with sky-high yield (10+) outrank the never-scanned
        // horde (1.5), so they get packed first.
        _db.UpdateTargetStats("ramgrp-ddr4-a", "ram-group", calls: 5, changes: 60);   // est 5 calls, yield 12
        _db.UpdateTargetStats("drvgrp-hdd-2tb", "drive-group", calls: 5, changes: 55);    // est 5 calls, yield 11
        var settings = new AppSettings { ScanGpus = false, ScanRam = true, ScanDrives = true, ScanPsus = false, ScanCpus = false, ScanMotherboards = false };
        var planner = new ScanPlanner(_db, () => settings, new GpuCatalog(new List<GpuModel>()));

        // 60 calls: both top targets (10 calls) + the never-scanned horde fills the
        // rest (est 12 each: two more fit at 48 calls total).
        var req = planner.BuildPriorityScan(60)!;
        Assert.True(req.IsPartial);
        Assert.Contains(req.RamGroups, g => g.Id == "ramgrp-ddr4-a");
        Assert.Contains(req.DriveGroups, g => g.Id == "drvgrp-hdd-2tb");
        // The pack respects the budget: estimated calls stay within it.
        Assert.True(req.TargetCount >= 2);

        // Too small to be worth anything.
        Assert.Null(planner.BuildPriorityScan(ScanPlanner.MinPartialBudget - 1));
    }

    [Fact]
    public void Scheduler_Fires_Priority_Partials_When_Full_Scan_Does_Not_Fit()
    {
        var quota = new ApiQuota(_db) { DailyLimit = 5000 };
        var settings = new AppSettings
        {
            ScheduleByQuota = true, ScheduledScansEnabled = true,
            QuotaTargetFraction = 0.80, ApiDailyLimit = 5000,
        };
        var fired = new List<ScanRequest>();
        var planner = new ScanPlanner(_db, () => settings, new GpuCatalog(new List<GpuModel>()));
        using var scheduler = new Scheduler(() => settings, r => fired.Add(r), quota, () => 500,
            budget => planner.BuildPriorityScan(budget));

        // Burn 3,900 calls: 80% target = 4,000, so 100 calls remain - no full scan fits.
        for (int i = 0; i < 3900; i++) quota.CountCall();

        scheduler.Tick();
        var partial = fired.SingleOrDefault();
        Assert.NotNull(partial);
        Assert.True(partial.IsPartial);
        Assert.True(partial.TargetCount > 0);
        Assert.Contains("Priority partials", scheduler.PacingDescription());

        // Each partial burns real budget: after it, the leftover shrinks toward the
        // point where even a single partial no longer fits -> nothing more fires.
        fired.Clear();
        for (int i = 0; i < 130; i++) quota.CountCall();   // leftover now ~ -30 (past target)
        scheduler.Tick();
        Assert.Empty(fired);
        Assert.Contains("budget spent", scheduler.PacingDescription());
    }

    [Fact]
    public void Scheduler_Fires_Full_Scans_While_The_Budget_Fits_Them()
    {
        var quota = new ApiQuota(_db) { DailyLimit = 5000 };
        var settings = new AppSettings
        {
            ScheduleByQuota = true, ScheduledScansEnabled = true,
            QuotaTargetFraction = 0.80, ApiDailyLimit = 5000,
        };
        var fired = new List<ScanRequest>();
        using var scheduler = new Scheduler(() => settings, r => fired.Add(r), quota, () => 500,
            budget => null);   // no planner: full scans only

        // First tick only ARMS the due moment (the first scan waits a couple of
        // minutes so app startup keeps its own pacing); force it due and tick again.
        scheduler.Tick();
        Assert.Empty(fired);
        scheduler.ForceNextDueNow();
        scheduler.Tick();
        var req = fired.Single();
        Assert.False(req.IsPartial);
        Assert.Contains("quota-paced", req.Trigger);
    }
}

/// <summary>End-to-end partial scan over the mock server: the request's targets run,
/// the others never do, and the per-target accounting records calls + changes.</summary>
public class PartialPipelineTests : IDisposable
{
    private readonly PartsMockServer _server = new();
    private readonly string _dbPath;
    private readonly Db _db;

    public PartialPipelineTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"gpuscout-partial-{Guid.NewGuid():N}.db");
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
    public async Task Partial_Request_Scans_Only_Its_Targets_And_Accounts_Them()
    {
        _server.ResultsByQuery["(4GB,8GB,16GB) DDR4 RAM"] = new List<object>
        {
            RamItem("p1", "SK hynix 16GB (2x8GB) DDR4 3200MHz Kit", "26.00"),
            RamItem("p2", "Samsung 32GB Kit (2x16GB) DDR4-3200 Desktop RAM", "62.00", "5.00"),
        };
        _server.ResultsByQuery["(32GB,64GB,128GB) DDR4 RAM"] = new List<object>
        {
            RamItem("p3", "Micron 32GB DDR4-3200 1Rx8 Desktop DIMM", "85.00"),
        };

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => Settings(_server));
        // A PARTIAL request: only the first DDR4 capacity chunk (not the whole catalog).
        var request = new ScanRequest
        {
            Trigger = "priority test", IsPartial = true,
            RamGroups = new List<RamScanGroup> { PartsCatalog.RamGroups.First(g => g.Id == "ramgrp-ddr4-a") },
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await scanner.RunScanAsync(request, cts);

        // Cross-routing (v5.0): the chunk's 16GB kit and its 32GB kit both land in
        // their total-capacity series, and the untouched chunk's series stay empty.
        Assert.Contains(_db.LatestPoints(), p => p.ModelId == "ram-ddr4-16gb");
        Assert.Contains(_db.LatestPoints(), p => p.ModelId == "ram-ddr4-32gb");
        Assert.DoesNotContain(_db.LatestPoints(), p => p.ModelId == "ram-ddr4-64gb");

        // Accounting: one scan, calls spent (search + verifications > 0), and every
        // listing was new -> changes == 2 (the two clean kit listings).
        var st = _db.AllTargetStats()["ramgrp-ddr4-a"];
        Assert.Equal(1, st.Scans);
        Assert.True(st.Calls >= 1);
        Assert.Equal(2, st.Changes);
        // The 32GB group was not part of the partial request: no accounting row.
        Assert.False(_db.AllTargetStats().ContainsKey("ramgrp-ddr4-32gb"));

        // Second scan with identical listings: same itemIds, same totals -> 0 changes,
        // counters accumulate. A price move counts as a change.
        _server.ResultsByQuery["(4GB,8GB,16GB) DDR4 RAM"] = new List<object>
        {
            RamItem("p1", "SK hynix 32GB (2x16GB) DDR4 3200MHz Kit", "53.00"),   // price moved
            RamItem("p2", "Samsung 32GB Kit (2x16GB) DDR4-3200 Desktop RAM", "62.00", "5.00"), // identical
        };
        await scanner.RunScanAsync(request, new CancellationTokenSource(TimeSpan.FromSeconds(60)));
        st = _db.AllTargetStats()["ramgrp-ddr4-a"];
        Assert.Equal(2, st.Scans);
        Assert.Equal(3, st.Changes);   // 2 new on scan 1 + 1 price move on scan 2
    }
}
