using System;
using System.Linq;
using SLoP.Core;
using Xunit;

namespace SLoP.Tests;

/// <summary>v6.3: the owner's search/filter report - laptop score columns and
/// charger state, the separate laptop-charger market, monitor defect panels,
/// cooler socket detection, case glass/solid separation and case stats, board
/// RAM slots, and the narrowed ECC rule.</summary>
public class V63CategoryTests
{
    private static PartListingFilter Filter() => new(new PartFilterOptions());

    private static ListingCandidate L(string title, decimal price = 100m, string condId = "3000", string category = "") => new()
    {
        ItemId = "v63|" + Math.Abs(title.GetHashCode()) + "|0", Title = title, Price = price, Shipping = 0m,
        Condition = "Used", ConditionId = condId, Currency = "USD", PrimaryCategory = category,
    };

    [Fact]
    public void Laptop_Query_Is_The_GPU_Token_Only()
    {
        // The old "RTX 3060 gaming laptop" query missed every Dell G15 / Omen
        // title that names the GPU but never says "gaming".
        var spec = PartsCatalog.SpecFor(PartsCatalog.LaptopGroups.First(g => g.Gpu == "RTX 3060"));
        Assert.StartsWith("RTX 3060", spec.Query);
        Assert.DoesNotContain("gaming laptop", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(177, spec.CategoryIds![0]);
    }

    [Fact]
    public void Monitor_Query_Drops_The_Word_Monitor()
    {
        var spec = PartsCatalog.SpecFor(PartsCatalog.Find("mon-24-1080p")!);
        Assert.Contains("(24,24.5,25) inch", spec.Query);
        Assert.Contains("(1080p,FHD)", spec.Query);
        Assert.DoesNotContain("monitor", spec.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Cooler_Parses_Bare_Socket_Lists()
    {
        var p = PartListingParser.ParseCooler("Thermalright Peerless Assassin 120 SE 1700/1200/115X AM4 AM5");
        Assert.Contains("LGA1700", p.Sockets);
        Assert.Contains("LGA1200", p.Sockets);
        Assert.Contains("LGA115X", p.Sockets);
        Assert.Contains("AM4", p.Sockets);
        Assert.Contains("AM5", p.Sockets);
    }

    [Fact]
    public void Cooler_Rejects_Laptop_And_Server_Heatsinks()
    {
        var series = PartsCatalog.Find("cooler-air")!;
        // v7.9: these are NAMED rejects now (the scan log counts them). A named
        // reject still never enters the list; a clean listing would still fail.
        foreach (var title in new[]
        {
            "Genuine Dell XPS 14Z CPU Cooling Fan w/Heatsink AT0JN001DM0",
            "Dell OptiPlex 3050 5050 7050 4-Pin CPU Cooler Heatsink & Fan",
            "2 PCS 12 CM CPU Heatsink Fan Buckle",
        })
        {
            var part = Filter().Evaluate(series, L(title), null);
            Assert.True(part == null || !string.IsNullOrEmpty(part.RejectReason), title);
        }
    }

    [Fact]
    public void Case_Separates_Glass_And_Solid_Side_Panels()
    {
        var glass = PartsCatalog.Find("case-atx")!;
        var solid = PartsCatalog.Find("case-atx-solid")!;
        var glassListing = Filter().Evaluate(glass, L("Corsair 4000D Tempered Glass Mid-Tower ATX PC Case"), null);
        Assert.NotNull(glassListing);
        Assert.Equal("glass", glassListing!.SidePanel);

        Assert.Null(Filter().Evaluate(glass, L("Cooler Master N200 Solid Side Panel Micro ATX Case"), null));

        var solidListing = Filter().Evaluate(solid, L("Fractal Design Focus G Solid Side Panel ATX Mid Tower Case"), null);
        Assert.NotNull(solidListing);
        Assert.Equal("solid", solidListing!.SidePanel);

        Assert.Null(Filter().Evaluate(solid, L("NZXT H510 Tempered Glass ATX Mid Tower Case"), null));
    }

    [Fact]
    public void Case_Rejects_Test_Bench_Accessories_And_Whole_PCs()
    {
        var series = PartsCatalog.Find("case-atx")!;
        Assert.Null(Filter().Evaluate(series, L("Compact Mid Tower PC Bench - Supports Multi-GPU Installation"), null));
        Assert.Null(Filter().Evaluate(series, L("Phanteks NV5 Showcase Mid Tower ATX Chassis - ACCESSORIES ONLY"), null));
        Assert.Null(Filter().Evaluate(series, L("Open Air PC Case Bench ATX Micro ATX ITX Motherboard Support"), null));
        Assert.Null(Filter().Evaluate(series, L("Gaming PC Desktop RTX 4070 Ryzen 7 7800X3D 32GB RAM"), null));
    }

    [Fact]
    public void Case_Records_Radiator_Gpu_And_Cpu_Clearance()
    {
        var p = PartListingParser.ParseCase("ATX Mid Tower Case 360mm Radiator Support GPU up to 400mm CPU Cooler up to 170mm");
        Assert.Equal(360, p.RadiatorMm);
        Assert.Equal(400, p.GpuLengthMm);
        Assert.Equal(170, p.CpuCoolerHeightMm);
    }

    [Fact]
    public void Monitor_Defect_Panels_Route_To_Their_Own_Series()
    {
        var clean = PartsCatalog.Find("mon-24-1080p")!;
        var defect = PartsCatalog.Find("mon-24-1080p-defect")!;
        var title = "Dell 24 inch 1080p monitor - one dead pixel, otherwise working";
        Assert.Null(Filter().Evaluate(clean, L(title), null));

        var d = Filter().Evaluate(defect, L(title), null);
        Assert.NotNull(d);
        Assert.True(d!.Defect);

        Assert.Null(Filter().Evaluate(defect, L("Dell 24 inch 1080p monitor for parts"), null));
    }

    [Fact]
    public void Motherboard_Parses_Ram_Slots()
    {
        Assert.Equal(4, MoboParser.Parse("ASUS Prime B550M-A (WiFi) 4x DDR4 Micro ATX Motherboard").RamSlots);
        Assert.Equal(2, MoboParser.Parse("Gigabyte B450M DS3H 2 DIMM DDR4 mATX").RamSlots);
        Assert.Equal(2, MoboParser.Parse("ASRock B450M Pro4 dual channel DDR4").RamSlots);
        Assert.Equal(0, MoboParser.Parse("ASUS Prime Z690-P DDR4 ATX Motherboard").RamSlots);
    }

    [Fact]
    public void Laptop_Parses_Charger_State()
    {
        Assert.Equal("yes", PartListingParser.ParseLaptop("ASUS TUF Gaming F15 RTX 3060 with charger").ChargerState);
        Assert.Equal("no", PartListingParser.ParseLaptop("Dell G15 RTX 3060 no charger").ChargerState);
        Assert.Equal("", PartListingParser.ParseLaptop("Lenovo Legion 5 RTX 3060 16GB").ChargerState);
    }

    [Fact]
    public void Laptop_Parts_Repair_Title_Is_Rejected()
    {
        var group = PartsCatalog.LaptopGroups.First(g => g.Gpu == "RTX 3060");
        Assert.Null(Filter().Evaluate(group,
            L("Acer Predator Helios 300 15.6\" i7-11800H Nvidia RTX 3060 - PARTS / REPAIR"), _ => null));
    }

    [Fact]
    public void Laptop_Charger_Evaluation_Matches_Wattage_And_Rejects_Accessories()
    {
        var series = PartsCatalog.Find("charger-180w")!;
        var good = Filter().Evaluate(series,
            L("Dell 180W Laptop Charger AC Adapter 7.4mm", category: "Laptop Power Adapters/Chargers"), null);
        Assert.NotNull(good);
        Assert.Equal("DELL", good!.ChargerBrand);
        Assert.Equal("barrel 7.4mm", good.ChargerConnector);

        Assert.Null(Filter().Evaluate(series, L("Dell 150W Laptop Charger AC Adapter", category: "Laptop Power Adapters/Chargers"), null));
        Assert.Null(Filter().Evaluate(series, L("180W Laptop Charger USB-C Cable", category: "Laptop Power Adapters/Chargers"), null));
        Assert.Null(Filter().Evaluate(series, L("Dell Inspiron 15 3000 Laptop", category: "PC Laptops & Netbooks"), null));
    }

    [Fact]
    public void Laptop_Charger_Catalog_Points_At_The_Right_Brick()
    {
        Assert.Equal("180W barrel 7.4mm", LaptopChargerCatalog.Required("DELL", "RTX 3060"));
        Assert.Equal("170W slim tip", LaptopChargerCatalog.Required("LENOVO", "RTX 3060"));
        Assert.Equal("charger-180w", LaptopChargerCatalog.SeriesIdFor("DELL", "RTX 3060"));
    }

    [Fact]
    public void Case_Catalog_Has_Every_Board_Size_With_And_Without_A_Window()
    {
        // v7.6: ATX, mATX and ITX cases, each with a glass side panel or without a window.
        Assert.Equal(6, PartsCatalog.CaseSeries.Count());
        Assert.Contains(PartsCatalog.CaseSeries, s => s.Id == "case-atx-solid");
        Assert.Contains(PartsCatalog.CaseSeries, s => s.Id == "case-matx-solid");
        Assert.Contains(PartsCatalog.CaseSeries, s => s.Id == "case-itx");
        Assert.Contains(PartsCatalog.CaseSeries, s => s.Id == "case-itx-solid");
        Assert.All(PartsCatalog.CaseSeries, s => Assert.True(s.TypeId is "atx" or "matx" or "itx" or "atx-solid" or "matx-solid" or "itx-solid", s.TypeId));
    }

    [Fact]
    public void Ecc_Is_Only_For_Lga2011_Xeons()
    {
        CpuModel C(string id) => CpuCatalog.LoadDefault().Find(id)!;
        Assert.True(WizardSolver.RdimmAllowed(C("cpu-e5-2670")));       // X79 Xeon
        Assert.True(WizardSolver.RdimmAllowed(C("cpu-e5-2680-v4")));    // X99 Xeon
        Assert.False(WizardSolver.RdimmAllowed(C("cpu-i7-5820k")));     // X99 i7 Extreme
        Assert.False(WizardSolver.RdimmAllowed(C("cpu-gold-6142")));    // LGA 3647 - out of the wizard
        Assert.False(WizardSolver.RdimmRequired("LGA 3647"));
    }
}
