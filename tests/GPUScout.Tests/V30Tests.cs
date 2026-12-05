using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

/// <summary>v3.0 - the eBay-native search revamp. Each test names its owner report:
///  - "The search just searching the name of what you want with 0 filtering is the
///    single biggest killer of the entire app. You are not going to write a better
///    filter than eBay writes on its own API" - every search is now category-
///    restricted with keyword-operator exclusions and OR-group merges
///    (docs/SEARCH_METHODOLOGY.md);
///  - "separate each generation ... into ranges, above this speed is fast ... include
///    an entry for each but just work it into the capacity, so when you read how
///    much ram it is you see like 64gb (4x16)" - RAM speed buckets + kit labels;
///  - "add all of the nvmes together and just allow for filtering by generation as
///    a separate thing" - one NVMe type, generation as a listing attribute;
///  - "you should be able to filter out the modular and semi modular ones" - PSU
///    modular types; "UNIT ONLY"/"NO CABLES" PSUs reject (kicked-list report);
///  - "please take new listings for the x79 and x99 boards" - NEW condition ids for
///    those sockets only;
///  - "a lot of stuff wasn't included that were good listings, simply because there
///    was no data on shipping information" - unknown shipping is no longer a flag.
/// </summary>
public class V30Tests
{
    private readonly PartListingFilter _filter = new(new PartFilterOptions());

    private static PartSeries S(string id) =>
        PartsCatalog.Find(id) ?? throw new ArgumentException($"no series {id}");

    private static ListingCandidate L(string title, decimal price, decimal? ship = 0m,
        string condition = "Used", string conditionId = "3000",
        string category = "Memory (RAM) | Computers/Tablets & Networking") => new()
    {
        ItemId = "t1", Title = title, Price = price, Shipping = ship, Currency = "USD",
        Condition = condition, ConditionId = conditionId, PrimaryCategory = category, Seller = "s",
        SellerFeedbackScore = 500, SellerFeedbackPct = 99.2,
    };

    // ---------------- the eBay-side search specs ----------------

    [Fact]
    public void Gpu_Search_Is_Category_Restricted_With_Token_Exclusions()
    {
        var m = new GpuModel { Id = "rtx-3080", SearchQuery = "RTX 3080", MsrpUsd = 699 };
        var spec = PartsCatalog.SpecFor(m);
        Assert.Equal("RTX 3080", spec.Query[..8]);                       // base query first
        Assert.Contains(" -broken", spec.Query);                          // stacked single negations appended
        Assert.DoesNotContain("-(", spec.Query);                          // never a comma group (12023!)
        Assert.Contains("bracket", spec.Query);                           // the PCIe-bracket trap
        Assert.Contains("read", spec.Query);                              // the READ = for-parts marker
        Assert.Equal(new[] { 27386 }, spec.CategoryIds);                  // Graphics/Video Cards
        Assert.Equal(m.ApiPriceFloor, spec.PriceMinUsd);
    }

    [Fact]
    public void Part_Searches_Carry_The_Right_Category_And_Exclusions()
    {
        // RAM: Computer Memory (RAM).
        var ram = PartsCatalog.SpecFor(PartsCatalog.RamGroups.First(g => g.Id == "ramgrp-ddr4-a"));
        Assert.Equal(new[] { 170083 }, ram.CategoryIds);
        Assert.Contains("lot", ram.Query);                                 // the kicked weird-bits pattern
        Assert.DoesNotContain("read", ram.Query);                         // read/write is RAM-legit phrasing

        // HDD: Internal Hard Disk Drives + the SAS exclusion.
        var hdd = PartsCatalog.SpecFor(S("drv-hdd-2tb"));
        Assert.Equal(new[] { 56083 }, hdd.CategoryIds);
        Assert.Contains("sas", hdd.Query);

        // SSD (NVMe groups since v3.2): Internal SSDs + the "Upgrade for <system>" clone token.
        var nvme = PartsCatalog.SpecFor(PartsCatalog.DriveGroups.First(g => g.Id == "drvgrp-nvme-1tb"));
        Assert.Equal(new[] { 175669 }, nvme.CategoryIds);
        Assert.Contains("upgrade", nvme.Query);
        Assert.Equal("1TB NVMe SSD", nvme.Query[..12]);

        // PSU: Computer Power Supplies + the brand OR group (the exclusion tokens are
        // appended after the wattage phrase as stacked singles, so Contains, not EndsWith).
        var psu = PartsCatalog.SpecFor(S("psu-650w"));
        Assert.Equal(new[] { 42017 }, psu.CategoryIds);
        Assert.StartsWith("(Corsair,", psu.Query);
        Assert.Contains("650W ATX power supply", psu.Query);
        Assert.Contains(" -lot", psu.Query);
        Assert.DoesNotContain("-(", psu.Query);
        // v3.0.1: the 22 brands ride as TWO chunked OR groups (12 + 10) - a single
        // 22-term OR group is rejected by eBay with error 12023 "response too
        // large to return" (live-verified 2026-12-03), while both chunks pass.
        var psuSpecs = PartsCatalog.SpecsFor(S("psu-650w"));
        Assert.Equal(2, psuSpecs.Count);
        Assert.StartsWith("(Corsair,", psuSpecs[0].Query);
        Assert.StartsWith("(NZXT,", psuSpecs[1].Query);
        Assert.All(psuSpecs, sp => Assert.DoesNotContain("-(", sp.Query));
        // Every non-PSU series still has exactly one query.
        Assert.Single(PartsCatalog.SpecsFor(S("drv-nvme3-1tb")));

        // Motherboard: Computer Motherboards.
        var mobo = PartsCatalog.SpecFor(S("mobo-am4"));
        Assert.Equal(new[] { 1244 }, mobo.CategoryIds);
        Assert.Null(mobo.ConditionIds);                                    // used-only by default
    }

    [Fact]
    public void X79_X99_Board_Searches_Include_New_Conditions()
    {
        // Owner spec: "take new listings for the x79 and x99 boards" - the new
        // Chinese-board market. Every other socket stays used-only.
        Assert.Equal(EbayCategory.UsedAndNewConditionIds, PartsCatalog.SpecFor(S("mobo-lga-2011")).ConditionIds);
        Assert.Equal(EbayCategory.UsedAndNewConditionIds, PartsCatalog.SpecFor(S("mobo-lga-2011-3")).ConditionIds);
        Assert.Null(PartsCatalog.SpecFor(S("mobo-am4")).ConditionIds);
        Assert.Null(PartsCatalog.SpecFor(S("mobo-lga-1700")).ConditionIds);
    }

    [Fact]
    public void Query_Operator_Construction_Is_Safe()
    {
        Assert.Equal("RTX 3080", EbayCategory.Query("RTX 3080", Array.Empty<string>()));
        Assert.Equal("8GB DDR4 RAM -lot -wholesale", EbayCategory.Query("8GB DDR4 RAM", new[] { "lot", "wholesale" }));
        Assert.Equal("(3000,3200)", EbayCategory.OrGroup("3000", "3200"));
        // v3.0.1 hotfix regression (live-verified 2026-12-03): eBay Browse rejects
        // large negation groups "-(a,b,c)" with HTTP 400 error 12023 "response too
        // large to return" and silently IGNORES small ones - the v3.0.0 killer. Only
        // stacked single negations are honored, so Query() must never emit "-(".
        var gpuQ = EbayCategory.Query("GeForce RTX 3050 8GB", EbayCategory.GpuTitleExclusions);
        Assert.DoesNotContain("-(", gpuQ);
        Assert.Contains("-broken", gpuQ);
        Assert.DoesNotContain(",", gpuQ);
        Assert.True(gpuQ.Length <= 320);
        // The char budget drops tail tokens instead of producing an oversized query.
        var huge = EbayCategory.Query("0123456789", new[] { "aaaa", "bbbb", "cccc", "dddd" }, 25);
        Assert.True(huge.Length <= 25);
        Assert.Equal("0123456789 -aaaa -bbbb", huge);
        // Single unambiguous tokens only - the safety rule keeps the lethal bare
        // words out: no multi-word phrase ever rides in a comma group.
        Assert.All(EbayCategory.GpuTitleExclusions, t => Assert.False(t.Contains(' ')));
        Assert.All(EbayCategory.RamTitleExclusions, t => Assert.False(t.Contains(' ')));
        Assert.All(EbayCategory.SsdTitleExclusions, t => Assert.False(t.Contains(' ')));
        Assert.All(EbayCategory.HddTitleExclusions, t => Assert.False(t.Contains(' ')));
        Assert.All(EbayCategory.PsuTitleExclusions, t => Assert.False(t.Contains(' ')));
        Assert.All(EbayCategory.MoboTitleExclusions, t => Assert.False(t.Contains(' ')));
        Assert.All(EbayCategory.CpuTitleExclusions, t => Assert.False(t.Contains(' ')));
        // The good-listing words that must NEVER ride in the exclusion groups.
        Assert.DoesNotContain(EbayCategory.GpuTitleExclusions, t => t is "pc" or "cables" or "mining" or "mac" or "damaged" or "fan" or "cooler" or "heatsink");
    }

    // ---------------- RAM buckets (owner's biggest change) ----------------

    [Fact]
    public void Series_Count_Collapses_To_Totals()
    {
        // v5.0: one series per (family x TOTAL capacity) - DDR4 tracks 6 totals
        // (was 32 per-stick x sticks x bucket series, and 128 with per-speed series).
        Assert.Equal(6, PartsCatalog.RamSeries.Count(s => s.TypeId == "ddr4"));
        // The owner's display format is the total: "64GB".
        var q = PartsCatalog.Find("ram-ddr4-64gb")!;
        Assert.Equal("64GB", q.CapacityLabel);
        Assert.Equal("DDR4 64GB", q.Name);
        Assert.Equal("", q.SpeedBucket);
        var single = PartsCatalog.Find("ram-ddr5-8gb")!;
        Assert.Equal("8GB", single.CapacityLabel);
    }

    [Fact]
    public void Listings_Attribute_To_The_Total_Capacity_Keeping_Exact_Speed()
    {
        // The same scan group: a 2666 kit and a 3200 kit both land in "DDR4 16GB",
        // and each listing's exact MT/s is preserved for display.
        var g = PartsCatalog.RamGroups.First(x => x.Id == "ramgrp-ddr4-a");
        var std = _filter.Evaluate(g, L("SK hynix 16GB (2x8GB) DDR4 2666 PC4-21300 Desktop Kit", 25.00m), _ => null);
        Assert.NotNull(std);
        Assert.Equal("ram-ddr4-16gb", std!.Series.Id);
        Assert.Equal(2666, std.SpeedMt);
        Assert.Equal(16, std.CapacityGb);
        Assert.Equal(2, std.Sticks);

        var fast = _filter.Evaluate(g, L("G.Skill Ripjaws V 16GB (2x8GB) DDR4 3200 CL16", 32.00m), _ => null);
        Assert.NotNull(fast);
        Assert.Equal(3200, fast!.SpeedMt);
        // Same total capacity -> the SAME series (speed is a listing attribute).
        Assert.Equal(std.Series.Id, fast.Series.Id);
    }

    [Fact]
    public void Ram_Group_Queries_Are_Or_Grouped_Chunks()
    {
        // v5.0: 1-2 OR-grouped capacity chunk queries per family, 16 groups total
        // (down from 26 groups + 12 gap searches), and no gap searches at all.
        Assert.Equal(25, PartsCatalog.RamGroups.Count);
        Assert.All(PartsCatalog.RamGroups, g =>
        {
            Assert.StartsWith("(", g.SearchQuery);
            Assert.Contains("GB", g.SearchQuery);
            Assert.All(g.Series, s => Assert.Equal(g.TypeId, s.TypeId));
        });
        var ddr4 = PartsCatalog.RamGroups.First(g => g.Id == "ramgrp-ddr4-a");
        Assert.Equal("(4GB,8GB) DDR4 RAM", ddr4.SearchQuery);
        var ddr4b = PartsCatalog.RamGroups.First(g => g.Id == "ramgrp-ddr4-b");
        Assert.Equal("(16GB,32GB) DDR4 RAM", ddr4b.SearchQuery);
        var ddr4c = PartsCatalog.RamGroups.First(g => g.Id == "ramgrp-ddr4-c");
        Assert.Equal("(64GB,128GB) DDR4 RAM", ddr4c.SearchQuery);
        // Every group carries the WHOLE family (cross-routing).
        Assert.Equal(6, ddr4.Series.Count);
        Assert.Equal(6, ddr4b.Series.Count);
        Assert.Equal(6, ddr4c.Series.Count);
    }

    // ---------------- SODIMM part-number routing (kicked-list report) ----------------

    [Fact]
    public void Sodimm_Part_Numbers_Route_To_Laptop_Families()
    {
        // Every one of these was a kicked listing: laptop pulls whose titles carry
        // NO laptop word, parked in desktop series because only the word routing
        // existed. The OEM part numbers betray them.
        var kicked = new[]
        {
            "Samsung M471A5244CB0-CWE 4GB RAM DDR4 3200MHz",                 // M471* = Samsung SODIMM
            "SK Hynix 8GB RAM (1X8GB) HMA81GS6AFR8N DDR4 2400MHz",           // ..S6 = Hynix SODIMM code
            "CRUCIAL 8gb CT8G4SFS8266.8FE1 DDR4 2666",                       // CT..G4S.. = Crucial SODIMM
            "32 GB 2Rx8 PC4-3200 HMAA4GS6CJR8N SKHynix",                      // ..S6 again
        };
        foreach (var title in kicked)
        {
            var p = PartListingParser.ParseRam(title, "");
            Assert.True(p.LaptopDimm, $"expected SODIMM routing: {title}");
        }
        // Desktop DIMMs with the parallel desktop part numbers stay desktop.
        foreach (var title in new[]
        {
            "SK Hynix HMA81GU6AFR8N-UH 8GB (1x8GB) DDR4 2400 Desktop",      // ..U6 = UDIMM
            "Crucial CT8G4DFRA266 8GB DDR4 2666 Desktop",                   // CT..G4D.. = desktop
            "Samsung M378A5244CB0-CWE 4GB DDR4 PC4-3200AA Non-ECC",         // M378* = desktop
            "Micron MTC4C10163S1SC48BA1 16GB DDR5 4800MHz UDIMM",            // Micron: deliberately NOT routed
        })
        {
            var p = PartListingParser.ParseRam(title, "");
            Assert.False(p.LaptopDimm, $"expected desktop routing: {title}");
        }
    }

    // ---------------- PSU: unit-only / no-cables / modular ----------------

    [Fact]
    public void Psu_Unit_Only_And_Modular_Without_Cables_Reject()
    {
        string cat = "Power Supplies | Computers/Tablets & Networking";
        // Each of these was a listing the owner kicked by hand (they were reaching
        // the clean list before v3.0).
        Assert.Null(Eval("psu-850w", "Corsair HX850i 80 Plus Platinum 850W Fully Modular Power Supply - UNIT ONLY", 99.00m, category: cat));
        Assert.Null(Eval("psu-650w", "Great Condition TESTED EVGA SuperNOVA 650 P2 650W Desktop Power Supply NO CABLES", 45.00m, category: cat));
        Assert.Null(Eval("psu-750w", "Corsair HX750i 750W ATX Power Supply Only, No Cords Included", 55.00m, category: cat));
        Assert.Null(Eval("psu-550w", "FSP AURUM 92+ 550W 80+ Platinum Semi-modular ATX Power Supply (Missing Cables)", 30.00m, category: cat));
        // A cables-present unit stays clean.
        var ok = Eval("psu-750w", "Corsair TX750W Power Supply Model CMPSU-750TX 750W W/ Cables & Power Cord", 60.00m, category: cat);
        Assert.NotNull(ok);
        Assert.Equal("", ok!.FlagReason);
    }

    [Fact]
    public void Psu_Modular_Type_Is_A_Filter_Attribute()
    {
        string cat = "Power Supplies | Computers/Tablets & Networking";
        var full = Eval("psu-650w", "Corsair RM650x 650W 80 Plus Gold Fully Modular ATX PSU - tested working", 54.99m, 8.99m, category: cat);
        Assert.Equal("full", full!.ModularType);
        var semi = Eval("psu-550w", "Antec TP-550 TruePower 550W Semi-Modular Power Supply 80 Plus Bronze", 38.00m, category: cat);
        Assert.Equal("semi", semi!.ModularType);
        var non = Eval("psu-450w", "Antec VP-450 450W Desktop Power Supply #0615", 22.00m, category: cat);
        Assert.Equal("", non!.ModularType);
    }

    // ---------------- v3.2: NVMe generations are separate series ----------------

    [Fact]
    public void Nvme_Generations_Are_Separate_Series_Per_Capacity()
    {
        // Owner clarification: separate entries for every speed (generation) AND
        // capacity - "NVMe Gen4 1TB" is its own series, its own price history.
        Assert.Equal(12, PartsCatalog.DriveSeries.Count(s => s.TypeId == "nvme"));
        Assert.Null(PartsCatalog.Find("drv-nvme-1tb"));       // the merged id is gone
        Assert.NotNull(PartsCatalog.Find("drv-nvme3-1tb"));
        Assert.NotNull(PartsCatalog.Find("drv-nvme4-1tb"));
        Assert.NotNull(PartsCatalog.Find("drv-nvme5-1tb"));
        Assert.Equal(4, PartsCatalog.Find("drv-nvme4-1tb")!.Gen);
        Assert.Equal("NVMe SSD Gen4 1TB", PartsCatalog.Find("drv-nvme4-1tb")!.Name);

        // A Gen4-model listing attributes to the Gen4 series and nothing else.
        var gen4 = _filter.Evaluate(S("drv-nvme4-1tb"), L("Samsung 980 PRO 1TB NVMe M.2 SSD", 58.00m,
            category: "Internal (Desktop) Solid State Drives | Computers/Tablets & Networking"), null);
        Assert.NotNull(gen4);
        Assert.Equal(4, gen4!.PcieGen);
        Assert.Null(_filter.Evaluate(S("drv-nvme3-1tb"), L("Samsung 980 PRO 1TB NVMe M.2 SSD", 58.00m,
            category: "Internal (Desktop) Solid State Drives | Computers/Tablets & Networking"), null));
        Assert.Null(_filter.Evaluate(S("drv-nvme5-1tb"), L("Samsung 980 PRO 1TB NVMe M.2 SSD", 58.00m,
            category: "Internal (Desktop) Solid State Drives | Computers/Tablets & Networking"), null));

        var gen5 = _filter.Evaluate(S("drv-nvme5-2tb"), L("Crucial T700 2TB NVMe Gen5 M.2 SSD", 150.00m,
            category: "Internal (Desktop) Solid State Drives | Computers/Tablets & Networking"), null);
        Assert.NotNull(gen5);
        Assert.Equal(5, gen5!.PcieGen);

        // The unmarked used pool defaults to Gen3 - and ONLY the Gen3 series takes it.
        var unmarked = _filter.Evaluate(S("drv-nvme3-512gb"), L("Samsung 512GB NVMe M.2 SSD OEM pull", 25.00m,
            category: "Internal (Desktop) Solid State Drives | Computers/Tablets & Networking"), null);
        Assert.NotNull(unmarked);
        Assert.Equal(3, unmarked!.PcieGen);
        Assert.Null(_filter.Evaluate(S("drv-nvme4-512gb"), L("Samsung 512GB NVMe M.2 SSD OEM pull", 25.00m,
            category: "Internal (Desktop) Solid State Drives | Computers/Tablets & Networking"), null));
    }

    [Fact]
    public void Hdd_Era_Badge_Is_Best_Effort()
    {
        var era = DriveModelEras.EraOf("WD Caviar Green 3TB 3.5\" SATA HDD WD30EZRX-00MMMB0 - Tested");
        Assert.NotNull(era);
        Assert.StartsWith("c.", era);
        // Unrecognized models get NO badge - never a guess.
        Assert.Null(DriveModelEras.EraOf("Seashell-brand mystery drive 2TB HDD"));
    }

    // ---------------- motherboards: new-condition x79/x99 ----------------

    [Fact]
    public void X79_X99_Accept_New_Condition_Boards_Others_Do_Not()
    {
        // The new Chinese-board market (owner spec).
        var x99 = Eval("mobo-lga-2011-3", "HUANANZHI X99-F8 LGA2011-3 DDR4 ATX Motherboard C612 E5 V3 V4", 89.00m,
            condition: "Brand New", conditionId: "1000",
            category: "Motherboards | Computers/Tablets & Networking");
        Assert.NotNull(x99);

        var x79 = Eval("mobo-lga-2011", "Jingsha X79P ATX Motherboard LGA2011 Support DDR3", 59.00m,
            condition: "New other (see details)", conditionId: "1500",
            category: "Motherboards | Computers/Tablets & Networking");
        Assert.NotNull(x79);

        // Other sockets: a NEW board is still out of scope (used market only).
        Assert.Null(Eval("mobo-am4", "ASUS B550 AM4 motherboard with I/O shield", 90.00m,
            condition: "Brand New", conditionId: "1000"));
    }

    // ---------------- shipping transparency (the local pickup report) ----------------

    [Fact]
    public void Unknown_Shipping_Is_Not_A_Flag_Anymore()
    {
        // "a lot of stuff wasn't included that were good listings, simply because
        // there was no data on shipping" - 4,397 such listings were parked in the
        // review queue. Unknown shipping is data we don't have, not a suspicion.
        var p = _filter.Evaluate(S("ram-ddr4-8gb"),
            L("SK hynix 8GB (1x8GB) DDR4 2400 PC4-19200 Desktop", 14.99m, ship: null), null);
        Assert.NotNull(p);
        Assert.Equal("", p!.FlagReason);
    }

    // ---------------- catalog count sanity ----------------

    [Fact]
    public void Catalog_Counts()
    {
        // RAM: every family's tracked TOTAL capacities (v5.0).
        var expected = PartsCatalog.RamTypes.Sum(t => t.TotalGb.Length);
        Assert.Equal(expected, PartsCatalog.RamSeries.Count());
        // Drives: HDD 6 + SATA SSD 4 + NVMe 12 (3 gens x 4 caps, v3.2) + M.2 SATA 4 = 26.
        Assert.Equal(26, PartsCatalog.DriveSeries.Count());
        Assert.Equal(10, PartsCatalog.PsuSeries.Count());
        // v4.0: LGA 1151 split into v1/v2 - 13 series now.
        Assert.Equal(13, PartsCatalog.MotherboardSeries.Count());
    }

    private PartListing? Eval(string seriesId, string title, decimal price, decimal? ship = 0m,
        string condition = "Used", string conditionId = "3000",
        string category = "Memory (RAM) | Computers/Tablets & Networking") =>
        _filter.Evaluate(S(seriesId), L(title, price, ship, condition, conditionId, category), null);
}

/// <summary>Db-level checks for the v3.0 migration.</summary>
public class V30DbTests : IDisposable
{
    private readonly string _dbPath;
    private readonly Db _db;

    public V30DbTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"gpuscout-v30-{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_dbPath); } catch { }
    }

    [Fact]
    public void V3_Series_Remap_Migrates_Old_Ids()
    {
        // Old-format rows (pre-v3 databases): per-exact-speed RAM ids and the three
        // NVMe gen types, written directly into the file like a real v2.4 database.
        _db.Dispose();
        using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_dbPath}"))
        {
            raw.Open();
            using (var wipe = raw.CreateCommand())
            {
                wipe.CommandText = "DELETE FROM migration_log";
                wipe.ExecuteNonQuery();
            }
            using var run = raw.CreateCommand();
            run.CommandText = "INSERT INTO scan_runs(started_at, trigger_kind, models_ok, models_err, models_empty) VALUES('2026-12-01T00:00:00Z','manual',1,0,0)";
            run.ExecuteNonQuery();
            using var idCmd = raw.CreateCommand();
            idCmd.CommandText = "SELECT last_insert_rowid()";
            var runId = idCmd.ExecuteScalar()!.ToString();
            foreach (var (mid, avg) in new[]
            {
                ("ram-ddr4-8gbx2-3200", 1.5), ("ram-ddr4-8gbx2-2400", 1.2),
                ("ram-ddr5-16gbx2-6000", 2.0), ("drv-nvme4-1tb", 55.0),
                ("ram-ddr4-reg-16gbx1-2133", 0.8),
            })
            {
                using var ins = raw.CreateCommand();
                ins.CommandText = $"INSERT INTO price_points(run_id, model_id, ts, avg_low3, low1_total, listings_found, listings_valid) VALUES({runId}, '{mid}', '2026-12-01T00:00:00Z', {avg}, {avg * 20}, 5, 5)";
                ins.ExecuteNonQuery();
            }
        }
        using var reopened = new Db(_dbPath);   // the migration runs on open
        var ids = reopened.LatestPoints().Select(p => p.ModelId).ToList();
        Assert.Contains("ram-ddr4-16gb", ids);   // 8gbx2 (both speeds) -> the 16GB total
        Assert.Contains("ram-ddr5-32gb", ids);   // 16gbx2 -> the 32GB total
        Assert.Contains("drv-nvme3-1tb", ids);   // epoch-8 merged it, epoch-9 split it by pcie_gen (absent -> Gen3)
        Assert.Contains("ram-ddr4-reg-16gb", ids); // 16gbx1 -> the 16GB reg total
        Assert.DoesNotContain(ids, id => id.Contains("gbx"));
    }
}
