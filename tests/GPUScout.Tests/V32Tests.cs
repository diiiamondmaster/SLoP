using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

/// <summary>v3.2 - the shipping settlement and the NVMe/owner-report fixes:
///  - "listings like this one [itm/206744296463] are being picked up even though they
///    only have local shipping ... figure out how to filter out local shipping and
///    keep listings that have both, and just shipping once and for all" - the
///    live-verified pickupOptions / deliveryOptions detection (search-side gate +
///    verified rejection), ships-and-pickup listings stay;
///  - "I still wanted separate entries for all the speeds and capacities, I just
///    wanted to be able to see them all at once and then be able to filter by them,
///    not just have them all on the same bucket" - NVMe generations are separate
///    (gen x capacity) series, scanned as one group per capacity (zero extra calls);
///  - "go and find some of the cpu models that we are missing for these sockets ...
///    also add lga 1151 cpus as well ... particularly in the x79 range" - the
///    catalog grew to 173 models across 12 sockets, every PassMark score
///    re-scraped from PassMark (fact-checked against their published charts).
/// </summary>
public class V32ShippingTests
{
    private static ListingCandidate L(string title, decimal price, decimal? ship, bool pickup) => new()
    {
        ItemId = "t1", Title = title, Price = price, Shipping = ship, LocalPickup = pickup,
        Currency = "USD", Condition = "Used", ConditionId = "3000", Seller = "s",
    };

    // ---------------- search-side pickup detection (live-verified shapes) ----------------

    /// <summary>Item summary shapes captured from the live API on 2026-12-04:
    /// the owner-reported local-pickup-only listing v1|206744296463|0 carries
    /// pickupOptions and NO shippingOptions; shippable listings carry
    /// shippingOptions; "both" listings carry both.</summary>
    private const string PickupOnlySummary = """
        {"itemSummaries":[{
          "itemId":"v1|206744296463|0",
          "title":"Kingston 16GB 2RX4 PC4-2133P-RA0-10 16GB (1x16GB) RAM DDR4 2133MHz",
          "price":{"value":"29.99","currency":"USD"},
          "condition":"Used","conditionId":"3000",
          "pickupOptions":[{"pickupLocationType":"ARRANGED_LOCATION"}],
          "distanceFromPickupLocation":{"unitOfMeasure":"mi","value":"2435"},
          "buyingOptions":["FIXED_PRICE"],
          "itemLocation":{"postalCode":"928**","country":"US"}
        }]}
        """;

    private const string ShippableAndBothSummaries = """
        {"itemSummaries":[
          {"itemId":"v1|366830925936|0",
           "title":"KINGSTON 16GB 2Rx4 PC4-2133P-RA1-11 KTH-PL421/16G",
           "price":{"value":"49.18","currency":"USD"},
           "condition":"Used","conditionId":"3000",
           "shippingOptions":[{"shippingCostType":"FIXED","shippingCost":{"value":"7.03","currency":"USD"}}],
           "itemLocation":{"postalCode":"928**","country":"US"}},
          {"itemId":"v1|168793112283|0",
           "title":"Kingston KTH-PL421/16G 16GB (1x16GB) 2Rx4 PC4-2133P DDR4 Server Memory",
           "price":{"value":"24.00","currency":"USD"},
           "condition":"Used","conditionId":"3000",
           "pickupOptions":[{"pickupLocationType":"ARRANGED_LOCATION"}],
           "shippingOptions":[{"shippingCostType":"CALCULATED","shippingCost":{"value":"0.00","currency":"USD"}}],
           "itemLocation":{"postalCode":"928**","country":"US"}}
        ]}
        """;

    [Fact]
    public void Search_Summary_PickupOptions_Mark_LocalPickup()
    {
        var pickupOnly = EbayClient.ParseSummaries(PickupOnlySummary).Single();
        Assert.True(pickupOnly.LocalPickup);       // the live-verified marker
        Assert.Null(pickupOnly.Shipping);          // no shippingOptions at all
        Assert.Equal(29.99m, pickupOnly.Price);

        var others = EbayClient.ParseSummaries(ShippableAndBothSummaries);
        var shippable = others.Single(c => c.ItemId.Contains("366830925936"));
        Assert.False(shippable.LocalPickup);       // pure shipping listing
        Assert.Equal(7.03m, shippable.Shipping);

        var both = others.Single(c => c.ItemId.Contains("168793112283"));
        Assert.True(both.LocalPickup);            // pickup AND shipping - kept
        Assert.Equal(0m, both.Shipping);
    }

    // ---------------- single-item deliveryOptions detection ----------------

    private const string PickupOnlyItem = """
        {"itemId":"v1|206744296463|0","title":"Kingston 16GB 2RX4 PC4-2133P-RA0-10",
         "condition":"Used","conditionId":"3000",
         "shipToLocations":{"regionIncluded":[{"regionName":"United States","regionType":"COUNTRY","regionId":"US"}]},
         "estimatedAvailabilities":[{"deliveryOptions":["SELLER_ARRANGED_LOCAL_PICKUP"],"estimatedAvailabilityStatus":"IN_STOCK"}]}
        """;

    private const string ShipToHomeItem = """
        {"itemId":"v1|168793112283|0","title":"Kingston KTH-PL421/16G",
         "shippingOptions":[{"shippingServiceCode":"FedEx Ground Economy","shippingCarrierCode":"FedEx","type":"Economy Shipping","shippingCost":{"value":"0.00","currency":"USD"},"shippingCostType":"CALCULATED"}],
         "estimatedAvailabilities":[{"deliveryOptions":["SHIP_TO_HOME"],"estimatedAvailabilityStatus":"IN_STOCK"}]}
        """;

    private const string BothDeliveryItem = """
        {"itemId":"v1|555001|0","title":"Corsair Vengeance 32GB kit",
         "shippingOptions":[{"type":"Economy Shipping","shippingCost":{"value":"6.50","currency":"USD"}}],
         "estimatedAvailabilities":[{"deliveryOptions":["SHIP_TO_HOME","SELLER_ARRANGED_LOCAL_PICKUP"]}]}
        """;

    private const string LocalPickupServiceItem = """
        {"itemId":"v1|555002|0","title":" Corsair Vengeance 32GB kit",
         "shippingOptions":[
           {"type":"Local Pickup","shippingCost":{"value":"0.00","currency":"USD"}},
           {"type":"Economy Shipping","shippingCost":{"value":"6.50","currency":"USD"}}]}
        """;

    [Fact]
    public async Task Get_Item_Detects_LocalPickupOnly_From_DeliveryOptions()
    {
        using var server = new PartsMockServer();
        server.ItemJson["p1"] = PickupOnlyItem;
        server.ItemJson["p2"] = ShipToHomeItem;
        server.ItemJson["p3"] = BothDeliveryItem;
        server.ItemJson["p4"] = LocalPickupServiceItem;
        using var client = new EbayClient("app", "cert", server.BaseUrl);

        var pickupOnly = await client.GetItemAsync("p1");
        Assert.NotNull(pickupOnly);
        Assert.True(pickupOnly!.LocalPickupOnly);      // every delivery option is pickup
        Assert.Null(pickupOnly.ShippingCost);         // no shippingOptions row at all

        var shippable = await client.GetItemAsync("p2");
        Assert.False(shippable!.LocalPickupOnly);
        Assert.Equal(0m, shippable.ShippingCost);

        var both = await client.GetItemAsync("p3");
        Assert.False(both!.LocalPickupOnly);          // SHIP_TO_HOME present - it ships
        Assert.Equal(6.50m, both.ShippingCost);

        var pickupService = await client.GetItemAsync("p4");
        Assert.False(pickupService!.LocalPickupOnly); // no estimatedAvailabilities
        Assert.Equal(6.50m, pickupService.ShippingCost); // the $0 "Local Pickup" row never counts as the cost
    }

    // ---------------- the pipeline gates ----------------

    private static PartListing Evaluate(string seriesId, ListingCandidate l) =>
        new PartListingFilter(new PartFilterOptions())
            .Evaluate(PartsCatalog.Find(seriesId)!, l, null) ?? throw new Exception("null");

    [Fact]
    public void Filter_Pipeline_Shapes_Stay_Clean()
    {
        // The filter itself does not reject anything for shipping reasons - the
        // gates live in the scan consume loops and the deep-verify (verified there).
        var part = Evaluate("ram-ddr4-16gb", L("Samsung 16GB DDR4-3200 Desktop", 20m, null, true));
        Assert.Null(part.RejectReason);
    }
}

public class V32PickupPipelineTests : IDisposable
{
    private readonly PartsMockServer _server = new();
    private readonly string _dbPath;
    private readonly Db _db;

    public V32PickupPipelineTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"gpuscout-v32-{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_dbPath); } catch { }
        _server.Dispose();
    }

    /// <summary>The search-summary shape of a local-pickup-only listing: the
    /// pickupOptions marker and NO parsable shipping cost.</summary>
    private static object PickupItem(string id, string title, string price) => new
    {
        itemId = id,
        title,
        itemWebUrl = $"https://www.ebay.com/itm/{id}",
        price = new { value = price, currency = "USD" },
        pickupOptions = new object[] { new { pickupLocationType = "ARRANGED_LOCATION" } },
        condition = "Used",
        conditionId = "3000",
        seller = new { username = "seller" + id, feedbackPercentage = "99.5%", feedbackScore = 900 },
        categories = new[] { new { categoryId = "1", categoryName = "Memory (RAM)" } },
        itemEndDate = "2099-12-30T00:00:00Z",
        itemLocation = new { postalCode = "10001", country = "US" },
    };

    /// <summary>Ships-and-pickup ("both") listing: the marker AND a shipping cost.</summary>
    private static object BothItem(string id, string title, string price, string ship) => new
    {
        itemId = id,
        title,
        itemWebUrl = $"https://www.ebay.com/itm/{id}",
        price = new { value = price, currency = "USD" },
        pickupOptions = new object[] { new { pickupLocationType = "ARRANGED_LOCATION" } },
        shippingOptions = new object[] { new { shippingCost = new { value = ship, currency = "USD" } } },
        condition = "Used",
        conditionId = "3000",
        seller = new { username = "seller" + id, feedbackPercentage = "99.5%", feedbackScore = 900 },
        categories = new[] { new { categoryId = "1", categoryName = "Memory (RAM)" } },
        itemEndDate = "2099-12-30T00:00:00Z",
        itemLocation = new { postalCode = "10001", country = "US" },
    };

    private static object PlainItem(string id, string title, string price, string ship) => new
    {
        itemId = id,
        title,
        itemWebUrl = $"https://www.ebay.com/itm/{id}",
        price = new { value = price, currency = "USD" },
        shippingOptions = new object[] { new { shippingCost = new { value = ship, currency = "USD" } } },
        condition = "Used",
        conditionId = "3000",
        seller = new { username = "seller" + id, feedbackPercentage = "99.5%", feedbackScore = 900 },
        categories = new[] { new { categoryId = "1", categoryName = "Memory (RAM)" } },
        itemEndDate = "2099-12-30T00:00:00Z",
        itemLocation = new { postalCode = "10001", country = "US" },
    };

    private AppSettings Settings() => new()
    {
        EbayAppId = "app", EbayCertId = "cert", ApiBaseUrl = _server.BaseUrl,
        ScanGpus = false, ScanRam = true, ScanDrives = false, ScanCpus = false,
        DisabledModels = GpuCatalog.LoadDefault().Models.Select(m => m.Id).ToList(),
    };

    [Fact]
    public async Task Local_Pickup_Only_Is_Rejected_At_Search_Time_Both_Kept()
    {
        // Owner report: "listings like this one are being picked up even though they
        // only have local shipping" - the pickupOptions marker with no parsable
        // shipping cost never enters the lists; a both (pickup + shipping) listing
        // stays clean with its real shipping cost.
        _server.ResultsByQuery["(4GB,8GB,16GB) DDR4 RAM"] = new List<object>
        {
            PickupItem("p1", "Kingston 32GB (2x16GB) DDR4 2133MHz Kit", "29.99"),   // pickup-only
            BothItem("b1", "SK hynix 32GB (2x16GB) DDR4 3200MHz Kit", "50.00", "4.00"), // ships + pickup
            PlainItem("n1", "Crucial 32GB (2x16GB) DDR4 3200MHz Kit", "60.00", "0.00"),
        };

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, Settings);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var summary = await scanner.RunScanAsync("test", null, cts);
        Assert.True(summary.ModelsErr == 0, string.Join("; ", summary.Errors));

        // The pickup-only listing is nowhere: no snapshot, no point, not even flagged.
        Assert.Empty(_db.LatestSnapshots("ram-ddr4-32gb", 12).Where(s => s.ItemId == "p1"));
        Assert.DoesNotContain(_db.LatestPoints().SelectMany(p => new[] { p.Low1ItemId }), id => id == "p1");

        // The both-listing is CLEAN with its real shipping in the total ($50 + $4).
        var snaps = _db.LatestSnapshots("ram-ddr4-32gb", 12);
        var both = snaps.Single(s => s.ItemId == "b1");
        Assert.Equal(54.0, both.Total, 1);
        Assert.Equal("", both.Flag);
    }

    [Fact]
    public async Task Deep_Verify_Rejects_Verified_LocalPickupOnly()
    {
        // A listing whose summary exposes NEITHER the marker NOR a cost (the rare
        // eBay shape) reaches the clean list with unknown shipping; the deep-verify
        // fetch sees deliveryOptions = pickup-only and rejects it outright, caching
        // the verdict so later scans never re-fetch it.
        _server.ResultsByQuery["(4GB,8GB,16GB) DDR4 RAM"] = new List<object>
        {
            PlainItem("u1", "Kingston 32GB (2x16GB) DDR4 2133MHz Kit", "29.99", ""),   // no ship row
            PlainItem("n1", "Crucial 32GB (2x16GB) DDR4 3200MHz Kit", "60.00", "0.00"),
            PlainItem("n2", "Samsung 32GB Kit (2x16GB) DDR4-3200 Desktop RAM", "62.00", "5.00"),
        };
        // The single-item endpoint reveals u1 is local-pickup-ONLY.
        _server.ItemDeliveryOptions["u1"] = new[] { "SELLER_ARRANGED_LOCAL_PICKUP" };

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, Settings);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var summary = await scanner.RunScanAsync("test", null, cts);
        Assert.True(summary.ModelsErr == 0, string.Join("; ", summary.Errors));

        Assert.Empty(_db.LatestSnapshots("ram-ddr4-32gb", 12).Where(s => s.ItemId == "u1"));
        // The verdict is cached as a reject - the price point never uses u1.
        Assert.DoesNotContain(_db.LatestPoints(), p => p.Low1ItemId == "u1");

        // A second scan does not re-fetch the item (cached reject verdict).
        var callsBefore = _server.ItemFetchCount;
        var scanner2 = new ScanService(GpuCatalog.LoadDefault(), _db, Settings);
        using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await scanner2.RunScanAsync("test", null, cts2);
        Assert.Equal(callsBefore, _server.ItemFetchCount);
    }
}

public class V32NvmeGenTests
{
    [Fact]
    public void Drive_Groups_Are_The_Scan_Unit_With_Gen_Series()
    {
        // 18 groups: 6 HDD + 4 SATA SSD + 4 NVMe + 4 M.2 SATA capacities - the SAME
        // search count the pre-v3.2 per-series drive scans used (the gen split adds
        // zero API calls; each group query is the capacity's single search).
        Assert.Equal(18, PartsCatalog.DriveGroups.Count);
        Assert.Equal(PartsCatalog.DriveSeries.Count(),
            PartsCatalog.DriveGroups.Sum(g => g.Series.Count));

        // Every NVMe group carries the three generation series; the query is shared.
        foreach (var g in PartsCatalog.DriveGroups.Where(g => g.TypeId == "nvme"))
        {
            Assert.Equal(3, g.Series.Count);
            Assert.Equal(new[] { 3, 4, 5 }, g.Series.Select(s => s.Gen).OrderBy(x => x).ToArray());
            Assert.All(g.Series, s => Assert.Equal(g.CapacityLabel, s.CapacityLabel));
            Assert.Equal(g.SearchQuery, g.Series[0].SearchQuery);
            Assert.Equal($"{g.CapacityLabel} NVMe SSD", g.SearchQuery);   // the capacity's single search
        }

        // Non-NVMe drive types keep exactly one series per capacity.
        Assert.All(PartsCatalog.DriveGroups.Where(g => g.TypeId != "nvme"),
            g => Assert.Single(g.Series));
    }

    [Fact]
    public void Drive_Group_Evaluate_Attributes_Per_Generation()
    {
        // One search feeds all three generations: explicit token > known model >
        // Gen3 default (the cheap used pool).
        var group = PartsCatalog.DriveGroups.First(g => g.Id == "drvgrp-nvme-1tb");
        var filter = new PartListingFilter(new PartFilterOptions());
        var cat = "Internal (Desktop) Solid State Drives | Computers/Tablets & Networking";

        ListingCandidate L(string title, decimal price) => new()
        {
            ItemId = "t" + title.GetHashCode(), Title = title, Price = price, Shipping = 0m,
            Currency = "USD", Condition = "Used", ConditionId = "3000",
            PrimaryCategory = cat, Seller = "s", SellerFeedbackScore = 500, SellerFeedbackPct = 99.2,
        };

        var gen4 = filter.Evaluate(group, L("Samsung 980 PRO 1TB NVMe M.2 SSD", 58m), _ => null);
        Assert.NotNull(gen4);
        Assert.Equal("drv-nvme4-1tb", gen4!.Series.Id);

        var gen5 = filter.Evaluate(group, L("Crucial T700 1TB NVMe Gen5 M.2 SSD", 149m), _ => null);
        Assert.NotNull(gen5);
        Assert.Equal("drv-nvme5-1tb", gen5!.Series.Id);

        var unmarked = filter.Evaluate(group, L("Ramaxel AM620 1TB M.2 80mm SSD", 40m), _ => null);
        Assert.NotNull(unmarked);
        Assert.Equal("drv-nvme3-1tb", unmarked!.Series.Id);   // the default pool

        // Conflicting evidence is rejected, not guessed.
        Assert.Null(filter.Evaluate(group, L("1TB NVMe PCIe 4.0 Gen3 x4 SSD", 40m), _ => null));

        // The group's search spec is the SSD category with the capacity query.
        var spec = PartsCatalog.SpecFor(group);
        Assert.Equal(new[] { 175669 }, spec.CategoryIds);
        Assert.StartsWith("1TB NVMe SSD", spec.Query);
    }

    [Fact]
    public void HDD_Group_Keeps_Its_Own_Category_And_Exclusions()
    {
        var spec = PartsCatalog.SpecFor(PartsCatalog.DriveGroups.First(g => g.Id == "drvgrp-hdd-2tb"));
        Assert.Equal(new[] { 56083 }, spec.CategoryIds);
        Assert.Contains(" -sas", spec.Query);
        Assert.StartsWith("2TB SATA hard drive", spec.Query);
    }
}

public class V32DbTests : IDisposable
{
    private readonly string _dbPath;
    private readonly Db _db;

    public V32DbTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"gpuscout-v32db-{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_dbPath); } catch { }
    }

    [Fact]
    public void V3_Nvme_Gen_Split_Migrates_V3_1_Rows()
    {
        // A v3.1-format database: "drv-nvme-<cap>" rows, each snapshot carrying its
        // parsed pcie_gen. Reopening splits them onto the gen series (pcie_gen 4 ->
        // drv-nvme4-..., NULL -> the Gen3 default), the price point follows its
        // low-1 item's snapshot, and the capacity series' accounting row becomes
        // the new scan GROUP's row.
        _db.Dispose();
        using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_dbPath}"))
        {
            raw.Open();
            using (var wipe = raw.CreateCommand())
            {
                wipe.CommandText = "DELETE FROM migration_log";   // let epoch-9 re-run
                wipe.ExecuteNonQuery();
            }
            using var run = raw.CreateCommand();
            run.CommandText = "INSERT INTO scan_runs(started_at, trigger_kind, models_ok, models_err, models_empty) VALUES('2026-12-02T00:00:00Z','manual',1,0,0)";
            run.ExecuteNonQuery();
            using var idCmd = raw.CreateCommand();
            idCmd.CommandText = "SELECT last_insert_rowid()";
            var runId = idCmd.ExecuteScalar()!.ToString();

            // Two price points: one whose low-1 item is a Gen4 snapshot, one with no
            // matching snapshot at all (defaults to Gen3).
            foreach (var (mid, lowId) in new[] { ("drv-nvme-1tb", "i44"), ("drv-nvme-2tb", "") })
            {
                using var ins = raw.CreateCommand();
                ins.CommandText = $"INSERT INTO price_points(run_id, model_id, ts, avg_low3, low1_total, low1_item_id, listings_found, listings_valid) VALUES({runId}, '{mid}', '2026-12-02T00:00:00Z', 55.0, 1100.0, '{lowId}', 5, 5)";
                ins.ExecuteNonQuery();
            }

            // Snapshots: i44 is pcie_gen 4; i45 is unstated (NULL -> Gen3 default).
            using (var ins = raw.CreateCommand())
            {
                ins.CommandText = $"INSERT INTO listing_snapshots(run_id, model_id, ts, rank, item_id, title, price, ship, total, end_time, capacity_gb, pcie_gen) VALUES({runId}, 'drv-nvme-1tb', '2026-12-02T00:00:00Z', 1, 'i44', 'Samsung 980 PRO 1TB NVMe', 60.0, 0.0, 60.0, '2099-12-30T00:00:00Z', 1000, 4)";
                ins.ExecuteNonQuery();
            }
            using (var ins = raw.CreateCommand())
            {
                ins.CommandText = $"INSERT INTO listing_snapshots(run_id, model_id, ts, rank, item_id, title, price, ship, total, end_time, capacity_gb, pcie_gen) VALUES({runId}, 'drv-nvme-1tb', '2026-12-02T00:00:00Z', 2, 'i45', 'KingSpec 1TB NVMe Gen4', 60.0, 0.0, 60.0, '2099-12-30T00:00:00Z', 1000, NULL)";
                ins.ExecuteNonQuery();
            }

            // The v3.1 accounting row for the 1TB capacity series.
            using var st = raw.CreateCommand();
            st.CommandText = "INSERT INTO target_stats(target_id, kind, scans, calls, changes, last_scan_utc) VALUES('drv-nvme-1tb', 'part', 3, 40, 7, '2026-12-02T00:00:00Z')";
            st.ExecuteNonQuery();
        }

        using var reopened = new Db(_dbPath);    // the epoch-9 migration runs on open

        // Snapshots split by their own parsed generation.
        var snapIds = reopened.LatestSnapshots("drv-nvme4-1tb", 12).Select(s => s.ItemId).ToList();
        Assert.Contains("i44", snapIds);
        Assert.DoesNotContain(reopened.LatestSnapshots("drv-nvme4-1tb", 12), s => s.ItemId == "i45");
        Assert.Contains(reopened.LatestSnapshots("drv-nvme3-1tb", 12), s => s.ItemId == "i45");

        // Price points: the low-1 item i44 is Gen4 -> drv-nvme4-1tb; the orphan
        // 2TB point defaults to Gen3.
        var points = reopened.LatestPoints().Select(p => p.ModelId).ToList();
        Assert.Contains("drv-nvme4-1tb", points);
        Assert.Contains("drv-nvme3-2tb", points);
        Assert.DoesNotContain(points, id => id == "drv-nvme-1tb" || id == "drv-nvme-2tb");

        // The capacity series' accounting row moved to the scan GROUP id.
        var stats = reopened.AllTargetStats();
        Assert.True(stats.TryGetValue("drvgrp-nvme-1tb", out var t));
        Assert.Equal(3, t.Scans);
        Assert.Equal(40, t.Calls);
        Assert.Equal(7, t.Changes);
        Assert.False(stats.ContainsKey("drv-nvme-1tb"));
    }
}

public class V32CpuCatalogTests
{
    private static CpuCatalog Catalog => CpuCatalog.LoadDefault();

    private static CpuModel M(string id) =>
        Catalog.Models.FirstOrDefault(m => m.Id == id) ?? throw new ArgumentException($"no model {id}");

    [Fact]
    public void Catalog_Grew_To_173_Models_Across_13_Sockets()
    {
        Assert.Equal(173, Catalog.Models.Count);
        // v4.0: LGA 1151 split into its two generations - 13 sockets now.
        Assert.Equal(13, Catalog.Models.Select(m => m.Socket).Distinct().Count());
        Assert.Equal(11, Catalog.Models.Count(m => m.Socket == "LGA 1151 v1"));
        Assert.Equal(10, Catalog.Models.Count(m => m.Socket == "LGA 1151 v2"));
        Assert.DoesNotContain(Catalog.Models, m => m.Socket == "LGA 1151");

        // The x79 range doubled: v1 staples + the entire Ivy Bridge-E v2 line + i7-4960X.
        Assert.Equal(30, Catalog.Models.Count(m => m.Socket == "LGA 2011 (X79)"));
        Assert.NotNull(M("cpu-i7-4960x"));
        Assert.NotNull(M("cpu-e5-2620"));
        Assert.NotNull(M("cpu-e5-2680-v2"));
        Assert.NotNull(M("cpu-e5-2697-v2"));
        // E5-2698/2699 v2 are OEM-only chips PassMark does not list - not tracked.
        Assert.DoesNotContain(Catalog.Models, m => m.Name.Contains("2698 v2"));
        Assert.DoesNotContain(Catalog.Models, m => m.Name.Contains("2699 v2"));

        // Every score is live-scraped PassMark and above the owner's floor.
        Assert.All(Catalog.Models, m => Assert.True(m.PassmarkMulti >= 1000, $"{m.Name} below floor"));
        // The search floor rule still applies.
        var e52620 = M("cpu-e5-2620");
        Assert.Equal(10, PartsCatalog.SpecFor(e52620).PriceMinUsd);
    }

    [Fact]
    public void X79_V2_Patterns_Distinguish_Chips()
    {
        // "Xeon E5-2680 v2" matches the v2 model and never the versionless v1.
        Assert.True(Catalog.TitleMatches(M("cpu-e5-2680-v2"), "Intel Xeon E5-2680 v2 2.80GHz 10-Core LGA 2011"));
        Assert.False(Catalog.TitleMatches(M("cpu-e5-2680"), "Intel Xeon E5-2680 v2 2.80GHz 10-Core LGA 2011"));
        Assert.False(Catalog.TitleMatches(M("cpu-e5-2680-v3"), "Intel Xeon E5-2680 v2 2.80GHz 10-Core LGA 2011"));

        // Bare "E5-2680" is the v1 chip; "2680 V2" spacing matches too.
        Assert.True(Catalog.TitleMatches(M("cpu-e5-2680"), "Intel Xeon E5-2680 2.70GHz 8-Core LGA 2011"));
        Assert.True(Catalog.TitleMatches(M("cpu-e5-2680-v2"), "Xeon E5-2680 V2 CPU 2.8GHz"));
        Assert.False(Catalog.TitleMatches(M("cpu-e5-2680-v2"), "Intel Xeon E5-2680 2.70GHz 8-Core LGA 2011"));

        // i7-4960X vs i7-4930K on the same socket.
        Assert.True(Catalog.TitleMatches(M("cpu-i7-4960x"), "Intel Core i7-4960X 3.6GHz 6-Core LGA 2011"));
        Assert.False(Catalog.TitleMatches(M("cpu-i7-4930k"), "Intel Core i7-4960X 3.6GHz 6-Core LGA 2011"));
        // The v3.2 token fix also repairs the long-standing i7-3960X: the old
        // word-boundary token could never match "3960X" at all.
        Assert.True(Catalog.TitleMatches(M("cpu-i7-3960x"), "Intel Core i7-3960X 3.30GHz 6-Core LGA 2011 CPU"));
        Assert.False(Catalog.TitleMatches(M("cpu-i7-3960x"), "Intel Core i7-3930K 3.2GHz 6-Core CPU"));
    }

    [Fact]
    public void E3_V5_V6_Never_Match_The_Plain_E3()
    {
        // v3.2 pattern fix: the versionless E3-1230 excludes its ACTUAL versioned
        // siblings (v2/v5/v6) instead of the old hardcoded v[2-4] set.
        Assert.True(Catalog.TitleMatches(M("cpu-e3-1230-v5"), "Intel Xeon E3-1230 v5 3.2GHz LGA 1151 CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-e3-1230-v6"), "Xeon E3-1230 v6 Kaby Lake CPU"));
        Assert.False(Catalog.TitleMatches(M("cpu-e3-1230"), "Intel Xeon E3-1230 v5 3.2GHz LGA 1151 CPU"));
        Assert.False(Catalog.TitleMatches(M("cpu-e3-1230"), "Xeon E3-1230 v6 Kaby Lake CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-e3-1230"), "Intel Xeon E3-1230 3.2GHz CPU"));
        // And the LGA 1155 pair still tells apart.
        Assert.False(Catalog.TitleMatches(M("cpu-e3-1230"), "Intel Xeon E3-1230 v2 3.3GHz CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-e3-1230-v2"), "Intel Xeon E3-1230 v2 3.3GHz CPU"));
    }

    [Fact]
    public void Lga1151_Model_Patterns_Tell_Suffixes_Apart()
    {
        Assert.True(Catalog.TitleMatches(M("cpu-i7-7700k"), "Intel Core i7-7700K 4.2GHz CPU"));
        Assert.False(Catalog.TitleMatches(M("cpu-i7-7700"), "Intel Core i7-7700K 4.2GHz CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-i7-7700"), "Intel Core i7-7700 3.6GHz CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-i5-9400f"), "Intel Core i5-9400F 2.9GHz CPU"));
        Assert.False(Catalog.TitleMatches(M("cpu-i5-9400f"), "Intel Core i5-9400 2.9GHz CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-i7-8700k"), "Intel Core i7-8700K 3.7GHz CPU"));
        Assert.False(Catalog.TitleMatches(M("cpu-i7-8700"), "Intel Core i7-8700K 3.7GHz CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-i9-9900k"), "Intel Core i9-9900K 5.0GHz CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-i5-11400"), "Intel Core i5-11400 2.6GHz CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-i7-11700k"), "Intel Core i7-11700K 3.6GHz Rocket Lake CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-ryzen-7-2700x"), "AMD Ryzen 7 2700X 8-Core CPU"));
        Assert.False(Catalog.TitleMatches(M("cpu-ryzen-7-2700x"), "AMD Ryzen 7 2700 8-Core CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-ryzen-7-2700"), "AMD Ryzen 7 2700 8-Core CPU"));
        Assert.True(Catalog.TitleMatches(M("cpu-ryzen-5-3600x"), "AMD Ryzen 5 3600X 6-Core CPU"));
        Assert.False(Catalog.TitleMatches(M("cpu-ryzen-5-3600x"), "AMD Ryzen 5 3600 6-Core CPU"));
    }
}
