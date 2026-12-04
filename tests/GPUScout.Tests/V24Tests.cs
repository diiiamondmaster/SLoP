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

/// <summary>v2.4 fixes, each named after the user report that motivated it:
///  - "it is listings that have multiple different selections ... the price is not
///    changed in the app, so it takes all of those cpus at the price of the lowest
///    one" (eBay multi-variation listings, e.g. itm/800599998015): titles naming
///    2+ catalog models are pick-lists - expanded per selection with real prices,
///    never attributed as one model at the cheapest variant's price; the polluted
///    history is scrubbed;
///  - "listings that clearly state READ in the title ... basically means the same
///    as for parts" - the standalone READ word rejects in every category while
///    read/write, read speed and READ 3500MB/s stay;
///  - "make sure that you are searching for everything we have filters for ...
///    I am noticing a lot of missing ram options" - the RAM speed-gap sweep.</summary>
public class V24Tests : IDisposable
{
    private readonly string _dbPath;
    private readonly Db _db;

    public V24Tests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"gpuscout-v24-{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_dbPath); } catch { }
    }

    // ---------------- multi-variation pick-list detection (the AM4 report) ----------------

    [Theory]
    [InlineData("AMD Ryzen 5 5500 5600 5600X Ryzen 7 5700X 5800 Ryzen 9 5900 5950X AM4 CPU")]   // the user's example shape
    [InlineData("AMD Ryzen 3 3100 / 3300X / Ryzen 5 3600 / 5600 / Ryzen 7 3700 AM4 CPU LOT")]
    [InlineData("Intel Core i7-2600K i5-2500K i7-3770 CPU pick one")]
    public void Pick_List_Titles_Match_Multiple_Models(string title)
    {
        var catalog = CpuCatalog.LoadDefault();
        Assert.True(catalog.CountMatchedModels(title) > 1,
            $"expected a pick-list (2+ models), got {catalog.CountMatchedModels(title)}: {title}");
    }

    [Theory]
    [InlineData("AMD Ryzen 5 3600 6-Core Processor")]
    [InlineData("Intel Core i7-2600K SR00C quad-core CPU")]
    [InlineData("Intel Xeon E5-2680 v3 2.60GHz 12-Core Processor")]
    [InlineData("AMD Ryzen 7 5800X3D 8-Core 4.0GHz")]
    public void Single_Model_Titles_Match_Exactly_One_Model(string title)
    {
        var catalog = CpuCatalog.LoadDefault();
        Assert.Equal(1, catalog.CountMatchedModels(title));
    }

    [Fact]
    public void No_Context_Title_Matches_Nothing()
    {
        // A bare number list without CPU context words can never be attributed.
        Assert.Equal(0, CpuCatalog.LoadDefault().CountMatchedModels("5500 5600 camera lens 99mm"));
    }

    [Fact]
    public void Expanded_Variants_Without_A_Model_Label_Are_Rejected()
    {
        // A selection with no label falls back to the parent pick-list title; the
        // loose path would then attribute it to every number in that title at this
        // variant's price. No label = no attribution = rejected.
        var filter = new CpuListingFilter(CpuCatalog.LoadDefault(), new CpuFilterOptions());
        var cpu = CpuCatalog.LoadDefault().Models.First(m => m.Id == "cpu-ryzen-7-5800x");
        var verdict = filter.Evaluate(cpu, new ListingCandidate
        {
            ItemId = "v1", Title = "AMD Ryzen 5 5500 5600 Ryzen 7 5800X CPU",
            Price = 120m, Currency = "USD", Condition = "Used", ConditionId = "3000",
            VariantLabel = "", IsVariant = true,
        });
        Assert.NotNull(verdict);
        Assert.Contains("label", verdict, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Expanded_Variants_With_A_Model_Label_Attribute_Correctly()
    {
        var filter = new CpuListingFilter(CpuCatalog.LoadDefault(), new CpuFilterOptions());
        var catalog = CpuCatalog.LoadDefault();
        var cpu = catalog.Models.First(m => m.Id == "cpu-ryzen-7-5800x");
        // The 5800X selection of a pick-list: its label names the exact model.
        Assert.Null(filter.Evaluate(cpu, new ListingCandidate
        {
            ItemId = "v1", Title = "AMD Ryzen 5 5500 5600 Ryzen 7 5700 5800 CPU",
            Price = 199m, Currency = "USD", Condition = "Used", ConditionId = "3000",
            VariantLabel = "Ryzen 7 5800X", IsVariant = true, Shipping = 0m,
        }));
        // ...and a different model's selection does not attribute to the 5800X.
        Assert.NotNull(filter.Evaluate(cpu, new ListingCandidate
        {
            ItemId = "v2", Title = "AMD Ryzen 5 5500 5600 Ryzen 7 5700 5800 CPU",
            Price = 49m, Currency = "USD", Condition = "Used", ConditionId = "3000",
            VariantLabel = "Ryzen 5 5500", IsVariant = true, Shipping = 0m,
        }));
    }

    // ---------------- READ = for parts (user report) ----------------

    [Theory]
    [InlineData("Intel Core i7-2600K CPU READ")]
    [InlineData("Intel i7-2600K FOR READ")]
    [InlineData("Intel Core i7-2600K *** READ ***")]
    [InlineData("Intel Core i7-2600K READ ONLY")]
    public void Cpu_READ_Titles_Are_Rejected(string title)
    {
        var filter = new CpuListingFilter(CpuCatalog.LoadDefault(), new CpuFilterOptions());
        var cpu = CpuCatalog.LoadDefault().Models.First(m => m.Id == "cpu-i7-2600k");
        Assert.NotNull(filter.Evaluate(cpu, new ListingCandidate
        {
            ItemId = "t1", Title = title, Price = 60m, Currency = "USD",
            Condition = "Used", ConditionId = "3000",
        }));
    }

    [Theory]
    [InlineData("AMD Ryzen Threadripper 1950X 16-Core CPU", "cpu-threadripper-1950x")]   // "READ" inside THREADRIPPER is not the word
    [InlineData("Intel Core i7-2600K ready to ship CPU", "cpu-i7-2600k")]
    [InlineData("Intel Core i7-2600K tested working pull", "cpu-i7-2600k")]
    public void Cpu_READ_Rule_Leaves_Normal_Titles_Alone(string title, string modelId)
    {
        var filter = new CpuListingFilter(CpuCatalog.LoadDefault(), new CpuFilterOptions());
        var cpu = CpuCatalog.LoadDefault().Models.First(m => m.Id == modelId);
        Assert.Null(filter.Evaluate(cpu, new ListingCandidate
        {
            ItemId = "t1", Title = title, Price = 60m, Currency = "USD",
            Condition = "Used", ConditionId = "3000", Shipping = 0m,
        }));
    }

    [Theory]
    [InlineData("Corsair 16GB (2x8GB) DDR4 3200 READ")]
    [InlineData("Samsung 32GB DDR4 2666 ECC Registered FOR READ")]
    [InlineData("Kingston 8GB DDR4 SODIMM laptop RAM *** READ ***")]
    public void Ram_READ_Titles_Are_Rejected(string title)
    {
        var filter = new PartListingFilter(new PartFilterOptions());
        var group = PartsCatalog.RamGroups.First(g => g.Id == "ramgrp-ddr4-8gb");
        Assert.Null(filter.Evaluate(group, new ListingCandidate
        {
            ItemId = "t2", Title = title, Price = 20m, Currency = "USD",
            Condition = "Used", ConditionId = "3000", Shipping = 0m,
        }, _ => null));
    }

    [Theory]
    [InlineData("Crucial 1TB NVMe SSD read/write speeds 3500MB/s")]
    [InlineData("Samsung 980 Pro 1TB NVMe Gen4 SSD READ 3500MB/s Write 3000")]   // a number right behind READ
    [InlineData("WD 2TB HDD read error cleared tested")]
    public void Drive_READ_Hardware_Phrasing_Survives(string title)
    {
        var filter = new PartListingFilter(new PartFilterOptions());
        // v3.2: the READ-phrasing check must hold for EVERY NVMe generation series
        // (the three InlineData titles carry three different generations).
        foreach (var genSeries in PartsCatalog.DriveSeries.Where(s => s.TypeId == "nvme"))
        {
            var part = filter.Evaluate(genSeries, new ListingCandidate
            {
                ItemId = "t3", Title = title, Price = 60m, Currency = "USD",
                Condition = "Used", ConditionId = "3000", Shipping = 0m,
                PrimaryCategory = "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives",
            }, null);
            // null = other series (wrong generation or wrong kind); a part object =
            // passes the junk gates; the READ rule must not reject either way.
            Assert.NotEqual("rejected by READ rule", part?.RejectReason ?? "");
            Assert.True(part == null || part.RejectReason == null || !part.RejectReason.Contains("READ"),
                "the READ rule must not fire on read/write | read speeds | READ <number>");
        }
    }

    [Fact]
    public void Gpu_READ_Titles_Are_Rejected_By_The_Defaults()
    {
        Assert.Contains(ListingFilter.DefaultExclusions,
            p => Regex.IsMatch("RTX 3060 READ desc", p, RegexOptions.IgnoreCase));
        // ...and the hardware phrasing stays legal.
        Assert.DoesNotContain(ListingFilter.DefaultExclusions,
            p => Regex.IsMatch("RTX 3060 read/write tested", p, RegexOptions.IgnoreCase) && p.Contains(@"\bread\b"));
    }

    [Fact]
    public void Psu_And_Mobo_READ_Titles_Are_Rejected()
    {
        var filter = new PartListingFilter(new PartFilterOptions());
        Assert.Null(filter.Evaluate(PartsCatalog.All.First(s => s.Id == "psu-650w"), new ListingCandidate
        {
            ItemId = "t4", Title = "EVGA 650W G5 80+ Gold PSU READ", Price = 40m, Currency = "USD",
            Condition = "Used", ConditionId = "3000", Shipping = 0m,
            PrimaryCategory = "Computers/Tablets & Networking|Computer Components & Parts|Power Supplies",
        }, null));
        Assert.Null(filter.Evaluate(PartsCatalog.All.First(s => s.Id == "mobo-am4"), new ListingCandidate
        {
            ItemId = "t5", Title = "ASUS B550 AM4 motherboard with I/O shield READ", Price = 70m, Currency = "USD",
            Condition = "Used", ConditionId = "3000", Shipping = 0m,
            PrimaryCategory = "Computers/Tablets & Networking|Computer Components & Parts|Motherboards",
        }, null));
    }

    // ---------------- RAM fast-bucket gap searches (v3.0) ----------------

    [Fact]
    public void RamGapSearches_Cover_Every_Fast_Bucket()
    {
        var gaps = PartsCatalog.RamGapSearches;
        // ONE gap per (family x per-stick) group - the OR-grouped query names every
        // fast speed of the family, so page-1 results ARE the premium bucket's kits
        // (the ~134 per-exact-speed searches of v2.4 collapse into ~26).
        foreach (var g in gaps)
        {
            var t = PartsCatalog.RamType(g.TypeId)!;
            Assert.Equal("fast", g.BucketName);
            Assert.Equal($"ramgrp-{g.TypeId}-{g.PerStickGb}gb", g.BaseGroupId);
            Assert.Contains("(", g.SearchQuery);   // the OR group
            Assert.Contains(t.QueryFor(g.PerStickGb), g.SearchQuery);
            foreach (var speed in t.Speeds.Where(s => s >= t.FastBucketMinMt))
                Assert.Contains(speed.ToString(), g.SearchQuery);
        }
        // One per group, not one per speed.
        Assert.Equal(PartsCatalog.RamGroups.Count, gaps.Count);
        // A family without a fast bucket (none today - all eight families have one)
        Assert.All(PartsCatalog.RamTypes, t => Assert.True(t.Speeds.Any(s => s >= t.FastBucketMinMt)));
        // The DDR4 8GB gap query, spelled out.
        var ddr4Gap = gaps.First(g => g.Id == "ramgap-ddr4-8gb-fast");
        Assert.Equal("(3000,3200,3600,4000) 8GB DDR4 RAM", ddr4Gap.SearchQuery);
        Assert.Equal(6, ddr4Gap.SearchFloorUsd);   // the base group's floor rides along
    }

    [Fact]
    public void SeriesIdsWithPricePoints_Finds_The_Empty_Speeds()
    {
        Assert.Empty(_db.SeriesIdsWithPricePoints());
        var run = _db.BeginRun("manual");
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "ram-ddr4-8gbx1-std", Ts = DateTime.UtcNow, AvgLow3 = 2.0,
        });
        var withData = _db.SeriesIdsWithPricePoints();
        Assert.Contains("ram-ddr4-8gbx1-std", withData);
        Assert.DoesNotContain("ram-ddr4-8gbx1-fast", withData);
    }

    [Fact]
    public void Gap_Search_Ids_Get_Target_Stats_So_The_Planner_Sees_Them()
    {
        // The give-up rule: 4 scans with zero changes and still no data -> skip.
        _db.UpdateTargetStats("ramgap-ddr3-4gb-1333", "ram-gap", calls: 4, changes: 0);
        for (int i = 0; i < 4; i++) _db.UpdateTargetStats("ramgap-ddr3-4gb-1600", "ram-gap", calls: 4, changes: 0);
        var stats = _db.AllTargetStats();
        Assert.Equal(1, stats["ramgap-ddr3-4gb-1333"].Scans);
        Assert.Equal(4, stats["ramgap-ddr3-4gb-1600"].Scans);
    }

    // ---------------- history scrub: the polluted rows must go ----------------

    [Fact]
    public void DeleteCpuPollutedRows_Removes_Pick_List_And_READ_Rows_Only()
    {
        var run = _db.BeginRun("manual");
        _db.InsertSnapshots(run, "cpu-ryzen-7-5800x", DateTime.UtcNow, new[]
        {
            new ListingSnapshotRow { Rank = 1, ItemId = "pick1", Title = "AMD Ryzen 5 5500 5600 Ryzen 7 5700 5800 CPU", Price = 49, Total = 49 },
            new ListingSnapshotRow { Rank = 2, ItemId = "read1", Title = "Ryzen 7 5800X READ", Price = 60, Total = 60 },
            new ListingSnapshotRow { Rank = 3, ItemId = "good1", Title = "AMD Ryzen 7 5800X 8-Core Processor", Price = 185, Total = 185 },
        });
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "cpu-ryzen-7-5800x", Ts = DateTime.UtcNow,
            AvgLow3 = 49, Low1ItemId = "pick1", Low1Title = "AMD Ryzen 5 5500 5600 Ryzen 7 5700 5800 CPU", Low1Total = 49,
        });
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "cpu-ryzen-7-5800x", Ts = DateTime.UtcNow,
            AvgLow3 = 60, Low1ItemId = "read1", Low1Title = "Ryzen 7 5800X READ", Low1Total = 60,
        });
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "cpu-ryzen-7-5800x", Ts = DateTime.UtcNow,
            AvgLow3 = 185, Low1ItemId = "good1", Low1Title = "AMD Ryzen 7 5800X 8-Core Processor", Low1Total = 185,
        });

        var catalog = CpuCatalog.LoadDefault();
        var (points, snaps) = _db.DeleteCpuPollutedRows(title =>
            catalog.CountMatchedModels(title) > 1 ||
            Regex.IsMatch(title, @"\bread\b", RegexOptions.IgnoreCase));

        Assert.Equal(2, points);   // pick1 + read1
        Assert.Equal(2, snaps);
        var kept = _db.LatestSnapshots("cpu-ryzen-7-5800x", 12);
        Assert.Single(kept);
        Assert.Equal("good1", kept[0].ItemId);
        Assert.Single(_db.LatestPoints().Where(p => p.ModelId == "cpu-ryzen-7-5800x"));
    }
}

/// <summary>End-to-end v2.4 pipeline tests over the mock server: a multi-variation
/// CPU listing is expanded per selection with real prices (the AM4 report), and the
/// RAM speed-gap sweep fills a still-empty speed series.</summary>
public class V24PipelineTests : IDisposable
{
    private readonly PartsMockServer _server = new();
    private readonly string _dbPath;
    private readonly Db _db;

    public V24PipelineTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"gpuscout-v24pipe-{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_dbPath); } catch { }
        _server.Dispose();
    }

    private static AppSettings CpuOnlySettings(PartsMockServer server) => new()
    {
        EbayAppId = "app", EbayCertId = "cert", ApiBaseUrl = server.BaseUrl,
        ScanGpus = false, ScanRam = false, ScanDrives = false, ScanPsus = false, ScanCpus = true, ScanMotherboards = false,
        DisabledModels = GpuCatalog.LoadDefault().Models.Select(m => m.Id)
            .Concat(CpuCatalog.LoadDefault().Models.Where(m => m.Id != "cpu-ryzen-7-5800x").Select(m => m.Id))
            .ToList(),
    };

    private static object CpuItem(string id, string title, string price, string ship = "0.00") => new
    {
        itemId = id, title,
        itemWebUrl = $"https://www.ebay.com/itm/{id}",
        price = new { value = price, currency = "USD" },
        shippingOptions = new object[] { new { shippingCost = new { value = ship, currency = "USD" } } },
        condition = "Used", conditionId = "3000",
        seller = new { username = "s" + id, feedbackPercentage = "99.5%", feedbackScore = 900 },
        categories = new[] { new { categoryId = "1", categoryName = "CPUs/Processors" } },
        itemEndDate = "2099-12-30T00:00:00Z",
        itemLocation = new { postalCode = "10001", country = "US" },
    };

    /// <summary>A CPU pick-list selection, as returned by get_items_by_item_group:
    /// its own itemId, its own price and the `model` aspect as the label.</summary>
    private static object CpuVariant(string varId, string title, string model, string price) => new
    {
        itemId = $"v1|{varId}",
        title,
        itemWebUrl = "https://www.ebay.com/itm/1234",
        price = new { value = price, currency = "USD" },
        shippingOptions = new object[] { new { shippingCost = new { value = "0.00", currency = "USD" } } },
        condition = "Used", conditionId = "3000",
        localizedAspects = new object[]
        {
            new { name = "model", value = model },
            new { name = "Brand", value = "AMD" },
        },
    };

    [Fact]
    public async Task Multi_Variation_Cpu_Listing_Never_Reaches_Any_Stats()
    {
        // The exact shape the user reported: one listing, several selectable CPUs,
        // the search price is the cheapest variant ($49 for the 5500). v3.1 owner
        // spec: kick out the big multi listings - the pick-list is rejected at the
        // title gate, neither the parent NOR any per-selection variant is recorded.
        _server.ResultsByQuery["Ryzen 7 5800X"] = new List<object>
        {
            CpuItem("pick1", "AMD Ryzen 5 5500 5600 5600X Ryzen 7 5700 5800 AM4 CPU", "49.00"),
        };
        _server.ItemVariationGroup["pick1"] = "g1";
        _server.ItemCategory["pick1"] = "Computers/Tablets & Networking|Computer Components & Parts|CPUs/Processors";
        _server.GroupVariants["g1"] = new List<object>
        {
            CpuVariant("v5500", "AMD Ryzen 5 5500 6-Core CPU", "Ryzen 5 5500", "49.00"),
            CpuVariant("v5800x", "AMD Ryzen 7 5800X 8-Core CPU", "Ryzen 7 5800X", "199.00"),
        };

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => CpuOnlySettings(_server));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await scanner.RunScanAsync(new ScanRequest { Trigger = "manual" }, cts);

        // No 5800X price point exists AT ALL - a missing price beats a wrong one,
        // and the $49 parent price never anchors the 5800X (or anything else).
        Assert.Empty(_db.LatestPoints().Where(p => p.ModelId == "cpu-ryzen-7-5800x"));
        var snaps = _db.LatestSnapshots("cpu-ryzen-7-5800x", 12);
        Assert.DoesNotContain(snaps, s => s.ItemId == "pick1");
        Assert.Empty(snaps.Where(s => s.Flag.Length == 0));
    }

    [Fact]
    public async Task Unexpandable_Pick_List_Still_Never_Reaches_The_Stats()
    {
        // The item-group endpoint hiccups: the parent is kept out of the stats
        // (visible in the review queue with the pick-list reason) - "either filter
        // out these listings, or incorporate them properly".
        _server.ResultsByQuery["Ryzen 7 5800X"] = new List<object>
        {
            CpuItem("pick2", "AMD Ryzen 5 5500 5600 Ryzen 7 5700 5800 AM4 CPU", "49.00"),
        };
        _server.ItemVariationGroup["pick2"] = "g2";     // group known...
        _server.ItemCategory["pick2"] = "Computers/Tablets & Networking|Computer Components & Parts|CPUs/Processors";
        // ...but get_items_by_item_group returns nothing (server hiccup).

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => CpuOnlySettings(_server));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await scanner.RunScanAsync(new ScanRequest { Trigger = "manual" }, cts);

        // No 5800X price point exists at all - a missing price beats a wrong one.
        Assert.Empty(_db.LatestPoints().Where(p => p.ModelId == "cpu-ryzen-7-5800x" && p.Low1ItemId == "pick2"));
        Assert.Empty(_db.LatestSnapshots("cpu-ryzen-7-5800x", 12).Where(s => s.ItemId == "pick2" && s.Flag.Length == 0));
    }

    // ---------------- RAM gap sweep end-to-end ----------------

    private static AppSettings RamOnlySettings(PartsMockServer server) => new()
    {
        EbayAppId = "app", EbayCertId = "cert", ApiBaseUrl = server.BaseUrl,
        ScanGpus = false, ScanRam = true, ScanDrives = false, ScanPsus = false, ScanCpus = false, ScanMotherboards = false,
        DisabledModels = GpuCatalog.LoadDefault().Models.Select(m => m.Id).ToList(),
    };

    [Fact]
    public async Task Ram_Gap_Sweep_Fills_The_Fast_Bucket_The_Base_Search_Never_Returns()
    {
        // v3.0: the gap is the FAST bucket of a group - one OR-grouped query
        // ("(1866,2133) 4GB DDR3 RAM") instead of one search per speed. The mock
        // serves a kit ONLY for that query; the plain "4GB DDR3 RAM" search gets
        // nothing (its price-sorted pages are the reason these series stayed empty
        // - the situation the owner reported).
        _server.ResultsByQuery["(1866,2133)"] = new List<object>
        {
            RamItem("gap1", "4GB DDR3 2133MHz desktop memory stick", "9.99"),
        };

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => RamOnlySettings(_server));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await scanner.RunScanAsync(new ScanRequest { Trigger = "manual" }, cts);

        // The fast-bucket series got its price point from the gap search...
        var point = _db.LatestPoints().SingleOrDefault(p => p.ModelId == "ram-ddr3-4gbx1-fast");
        Assert.NotNull(point);
        Assert.Equal(9.99, point.Low1Price, 2);
        Assert.Equal("gap1", point.Low1ItemId);
        // ...and the gap target is accounted like any other target (yield data for
        // the give-up rule and the planner).
        Assert.Contains(_db.AllTargetStats(), kv => kv.Key == "ramgap-ddr3-4gb-fast");
    }

    [Fact]
    public async Task Ram_Gap_Sweep_Skips_Groups_Whose_Fast_Bucket_Has_Data()
    {
        // The ddr3-4GB fast bucket already has a point: that gap must NOT run. A
        // different group's gap (ddr4 4GB) still does.
        var run = _db.BeginRun("seed");
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "ram-ddr3-4gbx1-fast", Ts = DateTime.UtcNow, AvgLow3 = 2.0,
            Low1ItemId = "seed1", Low1Title = "seeded", Low1Total = 9,
        });
        _server.ResultsByQuery["(1866,2133)"] = new List<object>
        {
            RamItem("gap2133", "4GB DDR3 2133MHz desktop memory stick", "19.99"),
        };
        // The ddr4-4GB fast-bucket query, if it runs, is served by this key.
        _server.ResultsByQuery["(3000,3200,3600,4000)"] = new List<object>
        {
            RamItem("gap4", "4GB DDR4 3200MHz desktop memory stick", "14.99"),
        };

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => RamOnlySettings(_server));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await scanner.RunScanAsync(new ScanRequest { Trigger = "manual" }, cts);

        var stats = _db.AllTargetStats();
        Assert.DoesNotContain(stats, kv => kv.Key == "ramgap-ddr3-4gb-fast");   // never searched
        Assert.Contains(stats, kv => kv.Key == "ramgap-ddr4-4gb-fast");       // the empty one was
        Assert.DoesNotContain(_db.LatestPoints(), p => p.Low1ItemId == "gap2133");
        Assert.Contains(_db.LatestPoints(), p => p.Low1ItemId == "gap4");
    }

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
}

/// <summary>Source-level wiring tests for the v2.4 fixes (same approach as the
/// v2.3 UiWiringTests): the pick-list routing uses the full match count, the
/// deep-verify budget covers more pick-lists, the gap sweep is wired into the scan
/// flow, and the epoch-7 scrub includes the pollution cleanup.</summary>
public class V24UiWiringTests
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
    public void Pick_List_Routing_Uses_The_Full_Match_Count()
    {
        var scanService = Source("src", "GPUScout", "Core", "ScanService.cs");
        var catalog = Source("src", "GPUScout", "Core", "CpuCatalog.cs");
        if (scanService == null || catalog == null) return;

        Assert.Matches(new Regex(@"MatchedModelCount\(catalog, l\.Title\) > 1"), scanService);
        Assert.Matches(new Regex(@"catalog\.CountMatchedModels\(title\)"), scanService);
        Assert.Matches(new Regex(@"public int CountMatchedModels\(string title\)"), catalog);
        // The strict-only count (the bug) is gone.
        Assert.DoesNotMatch(new Regex(@"m\.IncludeRegex\.Any\(r => r\.IsMatch\(title\)\)\)"), scanService);
    }

    [Fact]
    public void Deep_Verify_Rejects_Pick_Lists_Instead_Of_Expanding()
    {
        // v3.1 owner spec: kick out the big multi listings - the scan no longer
        // expands pick-lists through the group endpoint; it rejects them outright.
        var scanService = Source("src", "GPUScout", "Core", "ScanService.cs");
        if (scanService == null) return;
        Assert.DoesNotMatch(new Regex(@"pickLists\.Take"), scanService);
        Assert.DoesNotMatch(new Regex(@"GetItemGroupAsync\("), scanService);
        Assert.Matches(new Regex("multi-variation pick-list"), scanService);
    }

    [Fact]
    public void Gap_Sweep_Is_Wired_Into_The_Scan_Flow()
    {
        var scanService = Source("src", "GPUScout", "Core", "ScanService.cs");
        var partsCatalog = Source("src", "GPUScout", "Core", "PartsCatalog.cs");
        var db = Source("src", "GPUScout", "Core", "Db.cs");
        if (scanService == null || partsCatalog == null || db == null) return;

        Assert.Matches(new Regex(@"await RamGapSweepAsync\(runId, client, partFilter, settings, ct\)"), scanService);
        Assert.Matches(new Regex(@"request\.RamGroups == null && !request\.IsPartial"), scanService);
        Assert.Matches(new Regex(@"public static readonly IReadOnlyList<RamGapSearch> RamGapSearches"), partsCatalog);
        Assert.Matches(new Regex(@"SeriesIdsWithPricePoints\(\)"), db);
    }

    [Fact]
    public void Read_Rule_Ships_In_All_Filter_Defaults()
    {
        var cpu = Source("src", "GPUScout", "Core", "CpuListingFilter.cs");
        var parts = Source("src", "GPUScout", "Core", "PartListingFilter.cs");
        var gpu = Source("src", "GPUScout", "Core", "ListingFilter.cs");
        if (cpu == null || parts == null || gpu == null) return;

        Assert.Contains(@"Rx(@""\bread\b"")", cpu);
        Assert.Contains(@"\bread\b(?!\s*(?:write\b|/\s*write|speeds?\b|errors?\b|level\b|\d))", parts);
        Assert.Contains(@"\bread\b(?!\s*(?:write\b|/\s*write|speeds?\b|\d))", gpu);
        // The READ rule in the GPU defaults bumps the migration stamp.
        Assert.Matches(new Regex(@"public const int DefaultsVersion = 5;"), gpu);
    }

    [Fact]
    public void Epoch7_Scrub_Includes_The_Pick_List_Cleanup()
    {
        var services = Source("src", "GPUScout", "AppServices.cs");
        if (services == null) return;
        Assert.Matches(new Regex(@"var scrubEpoch = 7;"), services);
        Assert.Matches(new Regex(@"DeleteCpuPollutedRows\(title =>"), services);
        Assert.Matches(new Regex(@"CountMatchedModels\(title\) > 1"), services);
    }
}
