using System;
using System.IO;
using System.Linq;
using SLoP.Core;
using Xunit;

namespace SLoP.Tests;

/// <summary>v7.2: the owner's second filter report - open-air/test-bench cases,
/// solid-panel case sections, laptop heatsinks in the cooler list, motherboard
/// RAM slots, NVMe Gen4/Gen5 coverage, CPU box-only listings, the new GPU
/// generations, and the background AI re-check.</summary>
public class V72Tests
{
    private static PartListingFilter Filter() => new(new PartFilterOptions());
    private static readonly GpuCatalog Gpus = GpuCatalog.LoadDefault();
    private static readonly CpuCatalog Cpus = CpuCatalog.LoadDefault();

    private static ListingCandidate L(string title, decimal price = 100m, string condId = "3000",
        string category = "") => new()
    {
        ItemId = "v72|" + Math.Abs(title.GetHashCode()) + "|0", Title = title, Price = price,
        Shipping = 0m, Condition = "Used", ConditionId = condId, Currency = "USD",
        PrimaryCategory = category,
    };

    // ---------------- GPUs: RTX 50 / RX 9000 / Intel Arc ----------------

    [Theory]
    [InlineData("rtx-5090", "NVIDIA GeForce RTX 5090 32GB GDDR7 Graphics Card")]
    [InlineData("rtx-5080", "MSI Ventus RTX 5080 16GB")]
    [InlineData("rtx-5070-ti", "ASUS TUF Gaming RTX 5070 Ti 16GB")]
    [InlineData("rtx-5070", "Gigabyte RTX 5070 12GB Gaming OC")]
    [InlineData("rtx-5060-ti-16gb", "Zotac RTX 5060 Ti 16GB")]
    [InlineData("rtx-5060", "EVGA RTX 5060 8GB")]
    [InlineData("rtx-5050", "Palit RTX 5050 8GB")]
    [InlineData("rx-9070-xt", "Sapphire Pulse AMD Radeon RX 9070 XT 16GB")]
    [InlineData("rx-9070", "PowerColor Fighter AMD Radeon RX 9070")]
    [InlineData("rx-9070-gre", "XFX AMD Radeon RX 9070 GRE 12GB")]
    [InlineData("rx-9060-xt-16gb", "ASRock Challenger RX 9060 XT 16GB")]
    [InlineData("rx-9060-xt-8gb", "Gigabyte Gaming RX 9060 XT 8GB")]
    [InlineData("arc-b580", "Intel Arc B580 12GB Graphics Card")]
    [InlineData("arc-b570", "ASRock Intel Arc B570 10GB")]
    [InlineData("arc-a770-16gb", "Intel Arc A770 16GB Limited Edition")]
    [InlineData("arc-a770-8gb", "Sparkle Intel Arc A770 8GB")]
    [InlineData("arc-a750", "Intel Arc A750 8GB")]
    [InlineData("arc-a580", "Intel Arc A580 8GB")]
    [InlineData("arc-a380", "ASRock Intel Arc A380 6GB")]
    public void New_Gpu_Generations_Match_Their_Titles(string id, string title)
    {
        var model = Gpus.Find(id);
        Assert.NotNull(model);
        Assert.True(Gpus.TitleMatches(model!, title), $"{id} did not match: {title}");
    }

    [Fact]
    public void Rtx_5070_Does_Not_Eat_A_5070_Ti()
    {
        var ti = Gpus.Find("rtx-5070-ti")!;
        Assert.True(Gpus.TitleMatches(ti, "RTX 5070 Ti 16GB"));
        var plain = Gpus.Find("rtx-5070")!;
        Assert.True(Gpus.TitleMatches(plain, "RTX 5070 12GB"));
        Assert.False(Gpus.TitleMatches(plain, "RTX 5070 Ti 16GB"));
    }

    [Fact]
    public void Intel_Arc_Needs_A_Gpu_Context()
    {
        var a770 = Gpus.Find("arc-a770-16gb")!;
        Assert.False(Gpus.TitleMatches(a770, "A770 motherboard for sale"));
        Assert.True(Gpus.TitleMatches(a770, "Intel Arc A770 16GB graphics card"));
    }

    [Fact]
    public void New_Gpu_Catalog_Counts_And_Brands()
    {
        Assert.Equal(98, Gpus.Models.Count);
        Assert.Equal(55, Gpus.Models.Count(m => m.Brand == "NVIDIA"));
        Assert.Equal(36, Gpus.Models.Count(m => m.Brand == "AMD"));
        Assert.Equal(7, Gpus.Models.Count(m => m.Brand == "Intel"));
        Assert.All(Gpus.Models.Where(m => m.ReleaseYear >= 2024),
            m => Assert.True(m.TimeSpyGraphics > 0, $"{m.Id} missing Time Spy"));
    }

    // ---------------- CPU box-only listings ----------------

    [Theory]
    [InlineData("cpu-ryzen-5-3600", "AMD Ryzen 5 3600 empty box")]
    [InlineData("cpu-ryzen-7-3800x", "Lot of AMD Ryzen EMPTY Boxes w/ Inserts for Ryzen 5-2600X, 7-3800X, 9-3900XT")]
    [InlineData("cpu-i9-9900k", "Intel Core i9-9900K Processor - Box Only")]
    [InlineData("cpu-ryzen-7-5800x", "AMD Ryzen 7 5800X box and cooler only, no CPU")]
    public void Cpu_Box_Only_Listings_Are_Rejected(string modelId, string title)
    {
        var filter = new CpuListingFilter(Cpus, new CpuFilterOptions());
        var model = Cpus.Find(modelId)!;
        var reason = filter.Evaluate(model, L(title, 30m), null);
        Assert.NotNull(reason);
        Assert.Contains("title filter", reason);
    }

    [Fact]
    public void Boxed_Cpu_Is_Not_Rejected()
    {
        var filter = new CpuListingFilter(Cpus, new CpuFilterOptions());
        var model = Cpus.Find("cpu-ryzen-5-3600")!;
        Assert.Null(filter.Evaluate(model, L("AMD Ryzen 5 3600 6-Core Processor - Boxed", 85m)));
    }

    // ---------------- CPU coolers ----------------

    [Theory]
    [InlineData("TOSHIBA SATELLITE C855D-S5116 HEATSINK / CPU COOLING FAN V000270070")]
    [InlineData("GENUINE!! ASUS VIVOBOOK S300CA-BBI5T01 HEATSINK CPU COOLING FAN 13NB00Z1AM0601")]
    [InlineData("GENUINE!! ACER CHROMEBOOK C910-C37P SERIES CPU FAN / HEATSINK 34ZRFTATN10")]
    [InlineData("Genuine HP ENVY x360 15m-bp CPU Cooling Fan w/ Heatsink 936169-001")]
    [InlineData("CPU Heatsink Dell VNX78 CPU Heatsink - Integrated")]
    public void Air_Cooler_List_Drops_Laptop_Heatsinks(string title)
    {
        // v7.9: the cooler rejects are NAMED now (the scan log counts them). A named
        // reject still never enters the list; a clean listing would still fail.
        var air = PartsCatalog.Find("cooler-air")!;
        var part = Filter().Evaluate(air, L(title, 9m), null);
        Assert.True(part == null || !string.IsNullOrEmpty(part.RejectReason));
    }

    [Theory]
    [InlineData("Thermalright Peerless Assassin 120 SE CPU Cooler 120mm dual tower")]
    [InlineData("Noctua NH-D15 chromax.black CPU Cooler")]
    [InlineData("Cooler Master Hyper 212 Black Edition 42.26 CFM")]
    [InlineData("be quiet! Dark Rock Pro 4 CPU Cooler")]
    [InlineData("ID-Cooling SE-214-XT ARGB CPU Cooler AM4 AM5 LGA1700")]
    public void Air_Cooler_List_Keeps_Desktop_Towers(string title)
    {
        var air = PartsCatalog.Find("cooler-air")!;
        var part = Filter().Evaluate(air, L(title, 25m), null);
        Assert.NotNull(part);
    }

    [Theory]
    [InlineData("G1/4 T 50mm x 240mm Cylinder Reservoir Water Cooling Tank for PC Liquid Cooling")]
    [InlineData("12 Pipe Aluminum Liquid Cooling Radiator, 240mm Heat Exchanger for PC Water Cooling")]
    [InlineData("Sigma F36 BK ARGB Single Frame 360mm PC Fan, for AIO Radiators Cooler BLACK")]
    [InlineData("DIY Liquid Cooling System High-Density Fins 10 Row Aluminum Tubes Radiator 240mm")]
    [InlineData("Used CPU Cooler Untested 360mm radiator and heatsink pump AIO")]
    public void Aio_List_Drops_Custom_Loop_Parts_And_Fan_Packs(string title)
    {
        // v7.9: the cooler rejects are NAMED now (the scan log counts them). A named
        // reject still never enters the list; a clean listing would still fail.
        var aio = PartsCatalog.Find("cooler-aio-240")!;
        var part = Filter().Evaluate(aio, L(title, 30m), null);
        Assert.True(part == null || !string.IsNullOrEmpty(part.RejectReason));
    }

    [Theory]
    [InlineData("Cooler Master MasterLiquid ML240L V2 RGB 240mm AIO Liquid CPU Cooler - NEW")]
    [InlineData("NZXT Kraken 240 RGB - 240mm AIO CPU Liquid Cooler")]
    [InlineData("Thermalright Aqua Elite 240 V3 240mm All in One Liquid CPU Cooling Kit")]
    public void Aio_List_Keeps_Real_Aios(string title)
    {
        var aio = PartsCatalog.Find("cooler-aio-240")!;
        Assert.NotNull(Filter().Evaluate(aio, L(title, 30m), null));
    }

    // ---------------- cases ----------------

    [Theory]
    [InlineData("Open Air Case ATX Test Bench for ATX/Micro/ITX Motherboards 305mm")]
    [InlineData("ATX Open Frame Mining Rig Frame Case")]
    [InlineData("PC Test Bench Open Air Computer Case")]
    [InlineData("Versatile Black Alloy Steel Gaming Case for ATX/Micro/ITX Motherboards 305mm")]
    public void Open_Air_And_Test_Bench_Cases_Are_Not_Cases(string title)
    {
        var matx = PartsCatalog.Find("case-matx")!;
        Assert.Null(Filter().Evaluate(matx, L(title, 30m), null));
    }

    [Fact]
    public void Solid_Case_Series_Do_Not_Use_The_Emptying_Negated_Query()
    {
        Assert.DoesNotContain("-glass", PartsCatalog.Find("case-atx-solid")!.SearchQuery);
        Assert.DoesNotContain("-glass", PartsCatalog.Find("case-matx-solid")!.SearchQuery);
        Assert.Equal("ATX mid tower", PartsCatalog.Find("case-atx-solid")!.SearchQuery);
    }

    [Fact]
    public void Solid_Cases_Route_From_The_Base_Query()
    {
        var solid = PartsCatalog.Find("case-atx-solid")!;
        var glass = PartsCatalog.Find("case-atx")!;
        var title = "Fractal Design Focus G Solid Side Panel ATX Mid Tower Case";
        Assert.NotNull(Filter().Evaluate(solid, L(title, 60m), null));
        Assert.Null(Filter().Evaluate(glass, L(title, 60m), null));
    }

    // ---------------- motherboards ----------------

    [Theory]
    [InlineData("ASUS PRIME B550-PLUS DDR4 4 x DIMM", 4)]
    [InlineData("MSI B550M PRO-VDH DDR4 4x DDR4", 4)]
    [InlineData("Gigabyte B760M DS3H 4-DIMM DDR5", 4)]
    [InlineData("ASRock Z690 Extreme memory slots: 4", 4)]
    [InlineData("ASUS P8Z77-V LGA1155 dual channel DDR3", 2)]
    public void Mobo_Ram_Slots_Parse_Every_Title_Shape(string title, int expected)
    {
        Assert.Equal(expected, MoboParser.Parse(title).RamSlots);
    }

    [Fact]
    public void Mobo_Board_Only_Combo_And_Wrong_Socket_Are_Rejected()
    {
        var lga1700 = PartsCatalog.Find("mobo-lga-1700")!;
        Assert.Null(Filter().Evaluate(lga1700, L("GIGABYTE Z790 EAGLE AX LGA1700 DDR5 ATX Motherboard - *REPAIRED* *BOARD ONLY*", 49m), null));
        var lga1155 = PartsCatalog.Find("mobo-lga-1155")!;
        // v7.9: a board + CPU listing is a NAMED reject ("board + CPU/RAM bundle").
        var combo = Filter().Evaluate(lga1155, L("ASRock H61M-DGS MicroATX Desktop Motherboard & CPU | DDR3 LGA 1155", 32m), null);
        Assert.True(combo == null || !string.IsNullOrEmpty(combo.RejectReason));
        // "E3-1200 v5" is a Xeon model, not the LGA 1200 socket.
        Assert.NotEqual("LGA 1200", MoboParser.Parse("Supermicro Socket H4 LGA1151 E3-1200 v5/v6 Motherboard").Socket);
        // X99 is DDR4-only.
        var x99 = PartsCatalog.Find("mobo-lga-2011-3")!;
        Assert.Null(Filter().Evaluate(x99, L("X99 Motherboard Kit LGA 2011-3 DDR3 HM554327", 66m), null));
    }

    [Fact]
    public void Air_Cooler_Query_Targets_Desktop_Coolers()
    {
        var spec = PartsCatalog.SpecFor(PartsCatalog.Find("cooler-air")!);
        Assert.StartsWith("CPU cooler", spec.Query);
        Assert.DoesNotContain("heatsink", spec.Query, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- NVMe generations ----------------

    [Fact]
    public void Gen5_Models_Resolve_To_The_Gen5_Series()
    {
        var gen5 = PartsCatalog.Find("drv-nvme5-2tb")!;
        Assert.NotNull(Filter().Evaluate(gen5, L("Crucial T700 2TB NVMe Gen5 M.2 SSD", 150m), null));;
        Assert.NotNull(Filter().Evaluate(gen5, L("Samsung 9100 Pro 2TB PCIe 5.0 NVMe SSD", 180m), null));;
        Assert.NotNull(Filter().Evaluate(gen5, L("WD Black SN8100 2TB NVMe SSD", 190m), null));;
    }

    [Fact]
    public void Nvme_Groups_Run_Gen_Targeted_Queries()
    {
        var g = PartsCatalog.DriveGroups.First(x => x.TypeId == "nvme" && x.CapacityLabel == "1TB");
        var specs = PartsCatalog.SpecsFor(g);
        Assert.Equal(5, specs.Count);   // base + Gen4 word + PCIe 4.0 + Gen5 word + PCIe 5.0
        Assert.Contains(specs, s => s.Query.Contains("Gen5 NVMe SSD 1TB"));
        Assert.Contains(specs, s => s.Query.Contains("PCIe 5.0 NVMe SSD 1TB"));
        Assert.Contains(specs, s => s.Query.Contains("Gen4 NVMe SSD 1TB"));
    }

    // ---------------- background AI re-check ----------------

    [Fact]
    public void Judgment_Only_Flag_Detection()
    {
        Assert.True(AiBackgroundReviewer.IsJudgmentOnly("untested"));
        Assert.True(AiBackgroundReviewer.IsJudgmentOnly("untested; sold as-is"));
        Assert.False(AiBackgroundReviewer.IsJudgmentOnly(""));
        Assert.False(AiBackgroundReviewer.IsJudgmentOnly("shipping cost unknown (calculated shipping) - visible but not counted"));
        Assert.False(AiBackgroundReviewer.IsJudgmentOnly("no stand included"));
    }

    [Fact]
    public void Recheck_Query_Prefers_Cheap_Clean_Rows_And_Applies_Flags()
    {
        var path = Path.Combine(Path.GetTempPath(), "slop-v72-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var db = new Db(path);
            var run = db.BeginRun("manual");
            db.InsertSnapshots(run, "rtx-3060-12gb", DateTime.UtcNow, new[]
            {
                new ListingSnapshotRow { Rank = 1, ItemId = "cheap", Title = "RTX 3060 12GB working card", Price = 120, Total = 120, Flag = "" },
                new ListingSnapshotRow { Rank = 2, ItemId = "flag", Title = "RTX 3060 12GB untested", Price = 100, Total = 100, Flag = "untested" },
            });
            var rows = db.RecentListingsForAiRecheck(10);
            Assert.Equal("cheap", rows[0].Item1);
            db.ApplyAiRecheck("cheap", AiReviewer.TitleHash("RTX 3060 12GB working card"),
                "AI recheck: title names a different card", "demote", "test");
            Assert.Equal(1, db.CountAiRechecks());
            Assert.Contains("AI recheck", db.LatestSnapshots("rtx-3060-12gb", 5).First(r => r.ItemId == "cheap").Flag);
        }
        finally { try { File.Delete(path); } catch { } }
    }
}
