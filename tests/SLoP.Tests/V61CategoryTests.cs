using System;
using System.Linq;
using SLoP.Core;
using Xunit;

namespace SLoP.Tests;

/// <summary>v6.1 sourcing categories: the query layer, the title parsers and the
/// filter gates for CPU coolers, cases, monitors and gaming laptops. These are the
/// regressions behind the v6.0 scan log: every cooler/case/monitor/laptop search
/// came back empty or threw NullReferenceException.</summary>
public class V61CategoryTests
{
    private static PartListingFilter Filter() => new(new PartFilterOptions());

    private static ListingCandidate L(string title, decimal price = 100m, string condId = "3000") => new()
    {
        ItemId = "v1|1|0", Title = title, Price = price, Shipping = 0m,
        Condition = "Used", ConditionId = condId, Currency = "USD",
    };

    // ---------------- query layer ----------------

    [Fact]
    public void Cooler_Query_Does_Not_Negate_Legitimate_Words()
    {
        var spec = PartsCatalog.SpecFor(PartsCatalog.CoolerSeries.First(s => s.TypeId == "air"));
        Assert.DoesNotContain("-radiator", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-pump", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-block", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-tube", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("CPU cooler", spec.Query);
        Assert.Equal(131486, spec.CategoryIds![0]);
    }

    [Fact]
    public void AIO_Query_Uses_The_Water_Cooling_Category()
    {
        var spec = PartsCatalog.SpecFor(PartsCatalog.CoolerSeries.First(s => s.Id.EndsWith("240")));
        Assert.Equal(131503, spec.CategoryIds![0]);
        Assert.Contains("240mm", spec.Query);
    }

    [Fact]
    public void Case_Query_Does_Not_Negate_Fan_Panel_Psu()
    {
        var spec = PartsCatalog.SpecFor(PartsCatalog.CaseSeries.First(s => s.TypeId == "atx"));
        Assert.DoesNotContain("-fan", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-panel", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-psu", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-hdd", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ATX mid tower", spec.Query);
    }

    [Fact]
    public void Monitor_Query_Uses_OR_Size_And_Resolution_Groups()
    {
        var spec = PartsCatalog.SpecFor(PartsCatalog.MonitorSeries.First(s => s.Id == "mon-24-1080p"));
        Assert.Contains("(24,24.5,25) inch", spec.Query);
        Assert.Contains("(1080p,FHD)", spec.Query);
        Assert.DoesNotContain("-stand", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-cable", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gaming", spec.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Laptop_Query_Keeps_Ram_Ssd_And_Charger_Wording()
    {
        var spec = PartsCatalog.SpecFor(PartsCatalog.LaptopGroups.First(g => g.Gpu == "RTX 3060"));
        Assert.DoesNotContain("-ram", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-ssd", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-charger", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-display", spec.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("RTX 3060", spec.Query);
        Assert.DoesNotContain("gaming laptop", spec.Query);
        Assert.Equal(177, spec.CategoryIds![0]);
    }

    // ---------------- cooler parser + filter ----------------

    [Theory]
    [InlineData("Thermalright Peerless Assassin 120 SE CPU Air Cooler LGA1700 LGA1200 AM4 AM5", "LGA1700,LGA1200,AM4,AM5")]
    [InlineData("Cooler Master Hyper 212 Black Edition CPU Cooler AM4", "AM4")]
    [InlineData("Noctua NH-D15 chromax.black CPU Cooler Intel 115X", "LGA115X")]
    public void Cooler_Parses_Sockets(string title, string expected)
    {
        var p = PartListingParser.ParseCooler(title);
        Assert.Equal(expected, string.Join(",", p.Sockets));
    }

    [Fact]
    public void Cooler_Does_Not_Treat_RPM_As_A_Socket()
    {
        var p = PartListingParser.ParseCooler("120mm CPU fan 1200RPM PWM cooler");
        Assert.Empty(p.Sockets);
    }

    [Fact]
    public void Cooler_Accessory_Titles_Are_Flagged()
    {
        Assert.True(PartListingParser.ParseCooler("AM4 CPU Cooler Backplate Metal Mounting Bracket").Accessory);
        Assert.True(PartListingParser.ParseCooler("Dell Inspiron 15 5570 Laptop CPU Cooling Fan Heatsink").Accessory);
        Assert.False(PartListingParser.ParseCooler("DeepCool AK620 CPU Air Cooler 120mm").Accessory);
    }

    [Fact]
    public void Air_Series_Takes_Air_Coolers_And_Rejects_AIO()
    {
        var filter = Filter();
        var air = PartsCatalog.CoolerSeries.First(s => s.TypeId == "air");
        Assert.NotNull(filter.Evaluate(air, L("Thermalright Peerless Assassin 120 SE CPU Air Cooler LGA1700", 35m), null));
        Assert.Null(filter.Evaluate(air, L("Corsair H100i 240mm AIO Liquid CPU Cooler", 60m), null));
    }

    [Fact]
    public void AIO_Series_Takes_The_Right_Size()
    {
        var filter = Filter();
        var aio240 = PartsCatalog.CoolerSeries.First(s => s.Id.EndsWith("240"));
        var aio360 = PartsCatalog.CoolerSeries.First(s => s.Id.EndsWith("360"));
        Assert.NotNull(filter.Evaluate(aio240, L("MSI MAG CoreLiquid 240R AIO Liquid CPU Cooler 240mm", 55m), null));
        Assert.Null(filter.Evaluate(aio240, L("Arctic Liquid Freezer II 360 AIO 360mm", 90m), null));
        Assert.NotNull(filter.Evaluate(aio360, L("Arctic Liquid Freezer II 360 AIO 360mm", 90m), null));
    }

    [Fact]
    public void Cooler_Accessory_Never_Enters_The_List()
    {
        var filter = Filter();
        var air = PartsCatalog.CoolerSeries.First(s => s.TypeId == "air");
        // v7.9: these are NAMED rejects now (the scan log counts them). A named
        // reject still never enters the list; a clean listing would still fail.
        foreach (var title in new[] { "AM4 CPU Cooler Mounting Bracket Kit Backplate", "Dell Latitude 3490 Laptop CPU Cooling Fan Heatsink" })
        {
            var part = filter.Evaluate(air, L(title, 12m), null);
            Assert.True(part == null || !string.IsNullOrEmpty(part.RejectReason), title);
        }
    }

    // ---------------- case parser + filter ----------------

    // A case belongs to the largest board it is sold for: a "Micro ATX Mini ITX"
    // tower takes a micro-ATX board, so it is a micro-ATX case (v7.6 rule).
    [Theory]
    [InlineData("Cooler Master MasterBox Q300L Micro-ATX PC Case", "mATX")]
    [InlineData("NZXT H510 ATX Mid Tower Case", "ATX")]
    [InlineData("Fractal Design Meshify C Tempered Glass ATX Computer Case", "ATX")]
    [InlineData("darkFlash Micro ATX Mini ITX Tower Computer Case DLM22", "mATX")]
    [InlineData("Lian Li PC-O11 Dynamic E-ATX Case", "E-ATX")]
    public void Case_Form_Factor_Is_The_Largest_Board_The_Case_Takes(string title, string expected)
    {
        Assert.Equal(expected, PartListingParser.ParseCase(title).FormFactor);
    }

    [Fact]
    public void Case_Unknown_Form_Factor_Stays_Unknown()
    {
        Assert.Equal("", PartListingParser.ParseCase("ViprTech White/Black Tempered Glass Steel Computer Case").FormFactor);
    }

    [Fact]
    public void Case_Parses_Bays_Fans_And_Glass()
    {
        var p = PartListingParser.ParseCase("MOROVOL ATX Mid Tower PC Case Tempered Glass 2x3.5\" 4x2.5\" 6 ARGB Fans Pre-Installed");
        Assert.Equal(2, p.Bays35);
        Assert.Equal(4, p.Bays25);
        Assert.Equal(6, p.Fans);
        Assert.True(p.Glass);
        Assert.True(p.FanArgb);
    }

    [Fact]
    public void Case_Accessory_Titles_Are_Rejected()
    {
        var filter = Filter();
        var atx = PartsCatalog.CaseSeries.First(s => s.TypeId == "atx");
        Assert.Null(filter.Evaluate(atx, L("NZXT H510 Front Panel ONLY - replacement panel", 25m), null));
        Assert.Null(filter.Evaluate(atx, L("Fans for Lian Li Lancool 216 RGB Tempered Glass ATX Mid-Tower Case", 25m), null));
        Assert.Null(filter.Evaluate(atx, L("Lot (5) Original NZXT H440 ATX Mid Tower Case Rear Panel Slot Cover Filler Plate", 15m), null));
    }

    [Fact]
    public void mATX_Series_Needs_A_Confirmed_Small_Case()
    {
        var filter = Filter();
        var matx = PartsCatalog.CaseSeries.First(s => s.TypeId == "matx");
        Assert.NotNull(filter.Evaluate(matx, L("Cooler Master MasterBox Q300L Micro-ATX PC Case", 35m), null));
        Assert.Null(filter.Evaluate(matx, L("NZXT H510 ATX Mid Tower Case", 35m), null));
        Assert.Null(filter.Evaluate(matx, L("ViprTech Tempered Glass Steel Mid Tower Case", 35m), null));
    }

    // ---------------- monitor parser + filter ----------------

    [Theory]
    [InlineData("LG 24MK430H-B 24in IPS LCD Monitor 1080p 75Hz", 24, "1080p", 75)]
    [InlineData("Sceptre Curved 24.5-Inch Gaming Monitor 240Hz 1080P", 25, "1080p", 240)]
    [InlineData("Dell UltraSharp U2715Hc 27-inch QHD IPS LED Monitor", 27, "1440p", 0)]
    [InlineData("LG 27UD58 27\" IPS LED 4K UHD Monitor 60Hz", 27, "4K", 60)]
    [InlineData("MSI MPG 321URX QD-OLED 32\" 4K UHD 240Hz", 32, "4K", 240)]
    public void Monitor_Parses_Size_Res_And_Refresh(string title, int inches, string res, int hz)
    {
        var p = PartListingParser.ParseMonitor(title);
        Assert.Equal(inches, p.Inches);
        Assert.Equal(res, p.Resolution);
        Assert.Equal(hz, p.RefreshHz);
    }

    [Fact]
    public void Monitor_Parses_Defects_And_Accessories()
    {
        var dp = PartListingParser.ParseMonitor("ASUS 27 inch 1440p monitor - 1 dead pixel, minor screen defect");
        Assert.True(dp.DeadPixel);
        var noStand = PartListingParser.ParseMonitor("Dell P2715QT 27\" UHD Monitor - No Stand");
        Assert.True(noStand.NoStand);
        var accessory = PartListingParser.ParseMonitor("Alienware 27\" Gaming Monitor Stand Only");
        Assert.True(accessory.Accessory);
        var oled = PartListingParser.ParseMonitor("LG 27GS95QE 27-inch QHD 240Hz OLED Gaming Monitor");
        Assert.Equal("OLED", oled.Panel);
    }

    [Fact]
    public void Monitor_Size_Band_Is_Nearest_Within_Half_An_Inch()
    {
        Assert.Equal(24, PartListingFilter.MonitorBandOf(24));
        Assert.Equal(24, PartListingFilter.MonitorBandOf(25));
        Assert.Equal(27, PartListingFilter.MonitorBandOf(27));
        Assert.Equal(27, PartListingFilter.MonitorBandOf(26));
        Assert.Equal(32, PartListingFilter.MonitorBandOf(32));
        Assert.Equal(0, PartListingFilter.MonitorBandOf(22));
        Assert.Equal(0, PartListingFilter.MonitorBandOf(30));
    }

    [Fact]
    public void Monitor_Series_Attributes_By_Size_Res_And_Panel()
    {
        var filter = Filter();
        var mon = PartsCatalog.MonitorSeries.First(s => s.Id == "mon-27-1440p");
        Assert.NotNull(filter.Evaluate(mon, L("Dell UltraSharp U2715Hc 27-inch QHD IPS LED Monitor", 90m), null));
        Assert.Null(filter.Evaluate(mon, L("LG 24MK430H-B 24in IPS 1080p 75Hz Monitor", 40m), null));
        Assert.Null(filter.Evaluate(mon, L("LG 27GS95QE 27-inch QHD 240Hz OLED Gaming Monitor", 500m), null));
        var oled = PartsCatalog.MonitorSeries.First(s => s.Id == "mon-27-1440p-oled");
        Assert.NotNull(filter.Evaluate(oled, L("LG 27GS95QE 27-inch QHD 240Hz OLED Gaming Monitor", 500m), null));
        Assert.Null(filter.Evaluate(oled, L("Dell UltraSharp U2715Hc 27-inch QHD IPS LED Monitor", 90m), null));
    }

    [Fact]
    public void Monitor_Accessory_Never_Enters_The_List()
    {
        var filter = Filter();
        var mon = PartsCatalog.MonitorSeries.First(s => s.Id == "mon-27-1440p");
        // v7.9: these are NAMED rejects now (the scan log counts them). A named
        // reject still never enters the list; a clean listing would still fail.
        foreach (var (title, price) in new[]
        {
            ("Alienware 27\" Gaming Monitor Stand Only, Pre-Owned", 30m),
            ("Left and Right Speakers For ASUS TUF Gaming 27 1440P Monitor", 32m),
            ("ASUS TUF Gaming 27 1440P Monitor - PCB Main Board Assembly", 30m),
        })
        {
            var part = filter.Evaluate(mon, L(title, price), null);
            Assert.True(part == null || !string.IsNullOrEmpty(part.RejectReason), title);
        }
    }

    // ---------------- laptop parser + filter ----------------

    [Fact]
    public void Laptop_Parses_Specs()
    {
        var p = PartListingParser.ParseLaptop("Lenovo Legion 5 15.6\" Gaming Laptop RTX 3060 Ryzen 7 5800H 16GB RAM 512GB SSD");
        Assert.Equal("Lenovo".ToUpperInvariant(), p.Brand);
        Assert.Equal("RTX 3060", p.Gpu);
        Assert.Equal("Ryzen 7 5800H", p.Cpu);
        Assert.Equal(16, p.RamGb);
        Assert.Equal(512, p.StorageGb);
        Assert.False(p.Accessory);
        Assert.False(p.PartsOnly);
    }

    [Fact]
    public void Laptop_Parses_Completeness_States()
    {
        var p = PartListingParser.ParseLaptop("ASUS TUF Gaming F15 FX506HM i7-11800H No RAM/SSD/OS/Batt RTX 3060");
        Assert.Contains("noram", p.States);
        Assert.Contains("nodrive", p.States);
        Assert.Contains("noos", p.States);
        Assert.Contains("nobattery", p.States);
        var noCharger = PartListingParser.ParseLaptop("MSI GF63 Gaming Laptop RTX 4050 - No Charger");
        Assert.Contains("nocharger", noCharger.States);
    }

    [Fact]
    public void Laptop_Accessory_And_Parts_Titles_Are_Rejected()
    {
        Assert.True(PartListingParser.ParseLaptop("For Asus TUF Gaming FX517ZR RTX 3060 12V CPU GPU Cooler Fans").Accessory);
        Assert.True(PartListingParser.ParseLaptop("ASUS TUF Gaming F15 RTX 3060 Gaming Laptop - For Parts").PartsOnly);
        Assert.False(PartListingParser.ParseLaptop("HP Victus 15.6\" i5-13420H 16GB 512GB RTX 4050 Gaming Laptop").Accessory);
    }

    [Fact]
    public void Laptop_Attributes_To_The_Catalog_Model()
    {
        var filter = Filter();
        var group = PartsCatalog.LaptopGroups.First(g => g.Gpu == "RTX 3060");
        var part = filter.Evaluate(group, L("Lenovo Legion 5 15.6\" Gaming Laptop RTX 3060 Ryzen 7 5800H 16GB RAM 512GB SSD", 700m),
            _ => null);
        Assert.NotNull(part);
        Assert.Equal(PartKind.Laptop, part!.Series.Kind);
        Assert.Equal(78, part.GpuScore);
        Assert.Equal(16, part.RamGb);
        Assert.Equal(512, part.StorageGb);
        Assert.Contains("gpuscore=78", part.AttrsString);
    }

    [Fact]
    public void Laptop_Non_Catalog_Line_Still_Lands_In_The_Generic_Series()
    {
        var filter = Filter();
        var group = PartsCatalog.LaptopGroups.First(g => g.Gpu == "RTX 4050");
        var part = filter.Evaluate(group, L("NoName Gaming Laptop RTX 4050 i5-12450H 16GB RAM 512GB SSD", 650m), _ => null);
        Assert.NotNull(part);
        Assert.StartsWith("laptop-generic-rtx-4050", part!.Series.Id);
        Assert.Equal(75, part.GpuScore);
    }

    [Fact]
    public void Laptop_Does_Not_Crash_When_No_Series_Median_Exists()
    {
        var filter = Filter();
        var group = PartsCatalog.LaptopGroups.First(g => g.Gpu == "RTX 5070");
        var part = filter.Evaluate(group, L("Generic RTX 5070 Gaming Laptop 32GB 1TB", 1600m), _ => null);
        Assert.NotNull(part);
        Assert.Equal(PartKind.Laptop, part!.Series.Kind);
    }
}

public class V61CategoryRegressionTests
{
    private static PartListingFilter Filter() => new(new PartFilterOptions());

    private static ListingCandidate L(string title, decimal price = 100m) => new()
    {
        ItemId = "v1|1|0", Title = title, Price = price, Shipping = 0m,
        Condition = "Used", ConditionId = "3000", Currency = "USD",
    };

    [Fact]
    public void Open_Frame_Test_Bench_Is_Not_A_Case()
    {
        var filter = Filter();
        var matx = PartsCatalog.CaseSeries.First(s => s.TypeId == "matx");
        Assert.Null(filter.Evaluate(matx, L("ATX Open Frame PC Test Bench Case Black SPCC Steel Micro ATX ITX", 25m), null));
    }

    [Fact]
    public void AIO_Without_Fans_Is_Rejected()
    {
        var filter = Filter();
        var aio240 = PartsCatalog.CoolerSeries.First(s => s.Id.EndsWith("240"));
        // v7.9: these are NAMED rejects now (the scan log counts them). A named
        // reject still never enters the list; a clean listing would still fail.
        var noFans = filter.Evaluate(aio240, L("Corsair H100i 240mm AIO Liquid CPU Cooler Radiator Pump No Fans", 25m), null);
        Assert.True(noFans == null || !string.IsNullOrEmpty(noFans.RejectReason));
    }

    [Fact]
    public void Multi_Size_Monitor_Listing_Is_Rejected()
    {
        var filter = Filter();
        var mon = PartsCatalog.MonitorSeries.First(s => s.Id == "mon-24-1080p");
        // v7.9: these are NAMED rejects now (the scan log counts them). A named
        // reject still never enters the list; a clean listing would still fail.
        var multiSize = filter.Evaluate(mon, L("22/23/24 inch DELL ASUS SAMSUNG BenQ 1080p FHD Widescreen Monitor", 38m), null);
        Assert.True(multiSize == null || !string.IsNullOrEmpty(multiSize.RejectReason));
    }

    [Fact]
    public void Laptop_With_A_Different_CPU_Falls_Back_To_Generic()
    {
        var filter = Filter();
        var group = PartsCatalog.LaptopGroups.First(g => g.Gpu == "RTX 3060");
        // The catalog's Omen 16 model is i7-12700H; this title says i9-12900H.
        var part = filter.Evaluate(group, L("HP Omen 16.1-inch Gaming Laptop NVIDIA RTX 3060, I9-12900H, 1TB, 16GB", 700m), _ => null);
        Assert.NotNull(part);
        Assert.StartsWith("laptop-generic-rtx-3060", part!.Series.Id);
    }

    [Fact]
    public void Legion_5_Pro_Lands_In_The_Pro_Model()
    {
        var filter = Filter();
        var group = PartsCatalog.LaptopGroups.First(g => g.Gpu == "RTX 3060");
        var part = filter.Evaluate(group, L("Lenovo Legion 5 Pro Gaming Laptop RTX 3060 Ryzen 7 5800H 64GB RAM 500GB SSD", 775m), _ => null);
        Assert.NotNull(part);
        Assert.Equal("laptop-lenovo-legion-5-pro-rtx3060", part!.Series.Id);
    }

    [Fact]
    public void Read_Marker_Flags_The_Listing()
    {
        var filter = Filter();
        var air = PartsCatalog.CoolerSeries.First(s => s.TypeId == "air");
        var part = filter.Evaluate(air, L("CyberPowerPC Air-Cooled CPU Cooler 214-XT ARGB Heatsink AM4 AM5 *Read", 12m), null);
        Assert.NotNull(part);
        Assert.Contains("read the description", part!.FlagReason, StringComparison.OrdinalIgnoreCase);
    }
}
