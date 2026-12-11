using System;
using System.Collections.Generic;
using System.Linq;
using SLoP.Core;
using SLoP.Core.Scraping;
using Xunit;

namespace SLoP.Tests;

/// <summary>
/// v7.9 filter work (G-F1, G-F2): every "junk" title here was stored as a CLEAN
/// price in the owner's database; the "normal" titles next to each rule are the
/// listings the rule must keep.
/// </summary>
public class V79FilterTests
{
    private static PartSeries S(string id) => PartsCatalog.Find(id) ?? throw new InvalidOperationException("no series " + id);
    private static PartSeries Mobo(string socket) => PartsCatalog.MotherboardSeries.First(s => s.CapacityLabel == socket);
    private static PartSeries Psu(int w) => PartsCatalog.PsuSeries.First(s => s.WattageW == w);
    private static PartSeries Cooler(string needle) => PartsCatalog.All.First(s => s.Kind == PartKind.Cooler && s.Id.Contains(needle));
    private static PartSeries Monitor(string tail) => PartsCatalog.All.First(s => s.Kind == PartKind.Monitor && s.Id.EndsWith(tail, StringComparison.Ordinal));

    private const string PsuCat = "Computers/Tablets & Networking | Computer Components | Power Supplies";

    private readonly PartListingFilter _filter = new(new PartFilterOptions());

    private static ListingCandidate L(string title, decimal price, string category = "Motherboards | Computers/Tablets & Networking") => new()
    {
        ItemId = "m1", Title = title, Price = price, Shipping = 0m, Currency = "USD",
        Condition = "Used", ConditionId = "3000", PrimaryCategory = category,
        Seller = "s", SellerFeedbackScore = 500, SellerFeedbackPct = 99.2,
    };

    private static ScrapedListing Store(string title, decimal price, string source = "aliexpress") => new()
    {
        Source = source, SourceItemId = "t-" + title.GetHashCode(), ItemId = source + ":t-" + title.GetHashCode(),
        Title = title, Price = price, Shipping = 0m, Currency = "USD", Condition = "New",
        Specs = new Dictionary<string, string>(),
    };

    private static string Flags(PartListing? p) => p?.FlagReason ?? "";

    // ---------------------------------------------------------------- (a) bare LCD panel

    [Fact]
    public void G_F1a_BareLcdPanel_Is_Not_A_Monitor()
    {
        const string panel = "Original 27 Inch LCD Screen LM270WQ4-SSA1 LM270WQ4-SSC1 LM270WQ4-SSE1 LM270WQ4-SSH1 LCD Screen 2560x1440";
        Assert.False(SeriesMapper.TryMap(Store(panel, 93.28m), SeriesMapper.Monitor, out _, out var why));
        Assert.Equal("bare LCD panel, not a monitor", why);
        Assert.Equal("bare LCD panel, not a monitor", _filter.Evaluate(Monitor("-1440p"), L(panel, 93.28m), null)?.RejectReason);

        // A real monitor may say "LED Screen" next to the word monitor.
        const string monitor = "24 Inch Gaming IPS Panel 2ms Monitor 144Hz 1080p LED Screen";
        Assert.True(SeriesMapper.TryMap(Store(monitor, 99m), SeriesMapper.Monitor, out var part, out why));
        Assert.Equal("mon-24-1080p", part!.Series.Id);
    }

    // ---------------------------------------------------------------- (q) two sizes in one title

    [Fact]
    public void G_F1q_MonitorTitle_Naming_Two_Sizes_Is_MultiSize()
    {
        const string two = "24 inch 144hz monitor 27 ultra-thin high definition curved desktop computer gaming 2K monitoring screen";
        Assert.False(SeriesMapper.TryMap(Store(two, 66.39m), SeriesMapper.Monitor, out _, out var why));
        Assert.StartsWith("multi-size", why);
        Assert.StartsWith("multi-size", _filter.Evaluate(Monitor("-1080p"), L(two, 66.39m), null)?.RejectReason);

        const string one = "LiteVis 24 Inch Curved Gaming Monitor FHD 1080P VA Panel 100Hz";
        Assert.True(SeriesMapper.TryMap(Store(one, 99m), SeriesMapper.Monitor, out var part, out _));
        Assert.Equal("mon-24-1080p", part!.Series.Id);
        Assert.Null(_filter.Evaluate(Monitor("-1080p"), L(one, 99m), null)?.RejectReason);
    }

    // ---------------------------------------------------------------- (b) "E3-1200" is not LGA 1200

    [Fact]
    public void G_F1b_XeonE3_1200_Is_Not_An_Lga1200_Board()
    {
        const string t = "Supermicro Socket H4 LGA1151 E3-1200 v5/v6 & 6th/7th M.2 Motherboard X11SSW-4TF";
        Assert.Equal("LGA 1151 v1", MoboParser.Parse(t).Socket);
        var wrong = _filter.Evaluate(Mobo("LGA 1200"), L(t, 39.99m), null);
        Assert.True(wrong == null || !string.IsNullOrEmpty(wrong.RejectReason));
    }

    // ---------------------------------------------------------------- (c) server blade

    [Fact]
    public void G_F1c_ServerBladeBoard_Is_Rejected()
    {
        const string t = "73-17637-09 Cisco UCS B200 M5 Blade Dual LGA 3647 Server Motherboard **Pulled**";
        Assert.Equal("server blade board", _filter.Evaluate(Mobo("LGA 3647"), L(t, 99m), null)?.RejectReason);
        Assert.False(SeriesMapper.TryMap(Store(t, 99m), SeriesMapper.Motherboard, out _, out var why));
        Assert.Equal("server blade board", why);
    }

    // ---------------------------------------------------------------- (d) board + CPU sets

    [Theory]
    [InlineData("X79 Motherboard With For LGA2011 E5 2670V2 CPU", 42.99)]
    [InlineData("Qiyida X79 Motherboard Set With LGA2011 Combos Xeon E5 2689 CPU 4pcs x 4GB DDR3", 106.0)]
    public void G_F1d_BoardCpuCombos_Are_Rejected_OnBothPaths(string title, double price)
    {
        var p = (decimal)price;
        Assert.False(SeriesMapper.TryMap(Store(title, p), SeriesMapper.Motherboard, out _, out var why));
        Assert.Contains("bundle", why);
        Assert.Contains("bundle", _filter.Evaluate(Mobo("LGA 2011"), L(title, p), null)?.RejectReason);
    }

    [Fact]
    public void G_F1d_ReplacementForCpu_Is_Flagged_Not_Rejected()
    {
        const string t = "X79 Motherboard LGA2011 Socket DDR3 Mainboard Replacement for E5 2660v2";
        Assert.True(SeriesMapper.TryMap(Store(t, 47.89m), SeriesMapper.Motherboard, out var part, out _));
        Assert.Contains("board + CPU set", part!.FlagReason);
        var r = _filter.Evaluate(Mobo("LGA 2011"), L(t, 47.89m), null);
        Assert.True(r == null || r.FlagReason.Contains("board + CPU set"));
    }

    // ---------------------------------------------------------------- (e) non-standard PSUs

    [Theory]
    [InlineData("RGEEK 450W 24Pin 12V DC Input Peak 450W Output Realan Mini ITX Pico PSU DC ATX PC Switch DC-DC ATX Power Supply", 450)]
    [InlineData("Almost New Original Power Supply For FSP Intel NUC9 500W For FSP500-30AS", 500)]
    public void G_F1e_NonStandardPsu_Is_Rejected(string title, int watts)
    {
        Assert.Equal("not a standard ATX power supply (pico / DC-DC / external unit)",
            _filter.Evaluate(Psu(watts), L(title, 25m, PsuCat), null)?.RejectReason);
        Assert.False(SeriesMapper.TryMap(Store(title, 25m), SeriesMapper.Psu, out _, out var why));
        Assert.Contains("standard ATX power supply", why);
    }

    [Fact]
    public void G_F1e_DcDcConverterDesign_Is_Still_A_Normal_Psu()
    {
        Assert.False(PartListingParser.ParsePsu("SAMA GP650 650W Power Supply Full Bridge LLC + DC-DC Design 80 Plus Gold Fully Modular", "").NonStandard);
        Assert.False(PartListingParser.ParsePsu("Corsair RM750x 750W 80 Plus Gold Fully Modular ATX Power Supply", "").NonStandard);
    }

    // ---------------------------------------------------------------- (f)(g)(h) thermal paste

    [Fact]
    public void G_F1f_PasteCleaner_Is_Not_Paste()
    {
        Assert.False(SeriesMapper.TryMap(Store("Arctic Silver ArctiClean 60ml Kit Thermal Grease Remover & Purifier", 17.96m),
            SeriesMapper.ThermalPaste, out _, out var why));
        Assert.Equal("paste cleaner/remover", why);
    }

    [Fact]
    public void G_F1g_Untracked_And_MultiSize_Paste_Are_Rejected()
    {
        Assert.False(SeriesMapper.TryMap(Store("ARCTIC MX-4 (20 g) Thermal Compound", 6m), SeriesMapper.ThermalPaste, out _, out var why));
        Assert.Equal("paste size is not tracked (20g)", why);
        Assert.False(SeriesMapper.TryMap(Store("Thermal Grease 4g/35g", 5m), SeriesMapper.ThermalPaste, out _, out why));
        Assert.StartsWith("multi-size", why);
        Assert.Equal(0, SeriesMapper.PasteGramBucket(150m));
        Assert.Equal(4, SeriesMapper.PasteGramBucket(3.5m));
        Assert.Equal(4, SeriesMapper.PasteGramBucket(4.4m));
        Assert.True(SeriesMapper.TryMap(Store("Arctic MX-4 (4 g) Thermal Compound", 6m), SeriesMapper.ThermalPaste, out var part, out _));
        Assert.Equal("paste-4g-standard", part!.Series.Id);
    }

    [Theory]
    [InlineData("Arctic ACTCP00079A MX-6 (2 g) Thermal Compound", "paste-2g-high")]
    // The first row is the real title the owner's data stored as "unrated" (a
    // Kryonaut Extreme is 14.2 W/mK). The v7.5 gate still needs a paste word in
    // the title and every stored Kryonaut title carries one, so the row keeps the
    // real wording. 3.5 g is Noctua's standard syringe: it sits in the 4 g row.
    [InlineData("1g Thermal Grizzly Kryonaut Extreme KE Thermal Paste Silicone for CPU/GPU Cooler Large Capacity Compound Cooling Grease", "paste-1g-high")]
    [InlineData("Thermal Grizzly Kryonaut Thermal Paste for CPU and GPU", "paste-0g-high")]
    [InlineData("Noctua NT-H1 3.5g Thermal Paste", "paste-4g-standard")]
    public void G_F1h_KnownPaste_Product_Sets_The_Tier(string title, string seriesId)
    {
        Assert.True(SeriesMapper.TryMap(Store(title, 9m), SeriesMapper.ThermalPaste, out var part, out _));
        Assert.Equal(seriesId, part!.Series.Id);
    }

    [Fact]
    public void G_F1h_Stated_Conductivity_Wins_Over_The_ProductTable()
    {
        Assert.Equal("paste-4g-low", SeriesMapper.PasteSeries(5m, "Arctic MX-4 4g", 4m, ""));
    }

    // ---------------------------------------------------------------- (i) fan splitters

    [Fact]
    public void G_F1i_FanSplitter_Is_Not_A_CableExtension()
    {
        Assert.False(SeriesMapper.TryMap(Store("2 /3 /4 Way 4-Pin PWM Fan Splitter Cable", 1.58m),
            SeriesMapper.CableExtension, out _, out var why));
        Assert.StartsWith("fan splitter", why);
        Assert.Equal("fan splitter/hub, not an extension cable",
            _filter.Evaluate(S("cable-ext"), L("4 Pin Pwm Fan Cable 1 To 2/3/4 Ways Splitter", 3m), null)?.RejectReason);
        Assert.Null(_filter.Evaluate(S("cable-ext"), L("24 Pin ATX Sleeved Cable Extension Kit", 12m), null)?.RejectReason);
    }

    // ---------------------------------------------------------------- (j)(k)(l) laptops

    [Fact]
    public void G_F1j_Laptop_Without_Charger_Is_Flagged()
    {
        const string t = "Eluktronics RP-15 G2 Laptop Ryzen 7 | 16GB | 1 TB NVME Win 11 No PS | RTX 4070";
        Assert.Equal("no", PartListingParser.ParseLaptop(t).ChargerState);
        Assert.Contains("nocharger", PartListingParser.ParseLaptop(t).States);
        var part = _filter.Evaluate(new LaptopScanGroup { Gpu = "RTX 4070" }, L(t, 745m), _ => null);
        Assert.NotNull(part);
        Assert.Equal("no", part!.ChargerState);
        Assert.Contains("no charger/AC adapter included", part.FlagReason);
        Assert.Equal("yes", PartListingParser.ParseLaptop("Eluktronics RP-15 G2 Laptop Win 11 with PS | RTX 4060").ChargerState);
    }

    [Fact]
    public void G_F1k_Laptop_Sold_With_Extra_Items_Is_Flagged()
    {
        const string t = "Lenovo Legion 5 15.6\" GTX 1650 Ti Gaming Laptop 24GB RAM + Portable Monitor";
        Assert.True(PartListingFilter.LaptopBundle(t));
        Assert.False(PartListingFilter.LaptopBundle("ASUS TUF Gaming F15 RTX 3060 16GB RAM 1TB+1TB SSD"));
        var part = _filter.Evaluate(new LaptopScanGroup { Gpu = "GTX 1650" }, L(t, 500m), _ => null);
        Assert.NotNull(part);
        Assert.Contains("sold with extra items (bundle)", part!.FlagReason);
    }

    [Fact]
    public void G_F1l_NamedSeries_Does_Not_Take_Another_ScreenSize()
    {
        var part = _filter.Evaluate(new LaptopScanGroup { Gpu = "RTX 3070" },
            L("Acer Nitro 5 17.3\" Ryzen 7 16GB 1TB SSD RTX 3070 Laptop", 700m), _ => null);
        Assert.NotNull(part);
        Assert.Equal(LaptopCatalog.GenericIdOf("RTX 3070"), part!.Series.Id);
        Assert.Equal(15, PartListingFilter.LaptopSizeOf("Lenovo Legion 5 15.6\" RTX 3070"));
        Assert.Equal(0, PartListingFilter.LaptopSizeOf("ASUS TUF Gaming A15 RTX 3060"));
    }

    // ---------------------------------------------------------------- (m) "see pictures" marker

    [Fact]
    public void G_F1m_SeePictures_Marker_Is_A_Flag()
    {
        var part = _filter.Evaluate(Cooler("aio-360"),
            L("Cooler Master Elite Liquid 360 AIO CPU Liquid Cooler ARGB 360mm WHITE *SEE PICT", 60m), null);
        Assert.Contains("seller asks to look at the pictures", Flags(part));
        // "Fully tested, see pictures" is normal wording and is not flagged.
        var fan = _filter.Evaluate(S("fan-120"), L("Cooler Master 120mm case fan Fully Tested See Pictures", 8m), null);
        Assert.DoesNotContain("look at the pictures", Flags(fan));
    }

    // ---------------------------------------------------------------- (n) M.2 / mini-PCIe Wi-Fi cards

    [Fact]
    public void G_F1n_M2_WifiCard_Is_Flagged_In_The_PcieSeries()
    {
        var part = _filter.Evaluate(S("wifi-pcie"), L("Intel 7265NGW Dual Band WiFi 2 Port MPCIe WiFi Adapter 0K57GX", 8m), null);
        Assert.Contains("M.2/mini-PCIe card, not a full-size PCIe card", Flags(part));
        var full = _filter.Evaluate(S("wifi-pcie"), L("TP-Link Archer T5E PCIe WiFi 6 Bluetooth 5.2 Adapter", 25m), null);
        Assert.DoesNotContain("M.2/mini-PCIe", Flags(full));
    }

    // ---------------------------------------------------------------- (o)(p) drives

    [Fact]
    public void G_F1op_ShortSticks_And_OffList_Brands_Are_Flagged()
    {
        Assert.True(SeriesMapper.TryMap(Store("SK Hynix BC711 256GB NVMe M.2 2230 SSD", 20m), SeriesMapper.Drive, out var stick, out _));
        Assert.Contains("short 2230/2242 stick", stick!.FlagReason);
        Assert.True(SeriesMapper.TryMap(Store("Timetec 1TB SSD 3D NAND SATA 2.5 Inch", 40m), SeriesMapper.Drive, out var brand, out _));
        Assert.Contains("drive brand not on the reliability list", brand!.FlagReason);
        Assert.True(SeriesMapper.TryMap(Store("Samsung 870 EVO 1TB SSD SATA 2.5 Inch", 60m), SeriesMapper.Drive, out var ok, out _));
        Assert.DoesNotContain("reliability list", ok!.FlagReason);
    }

    // ---------------------------------------------------------------- (r) phone / multi-port chargers

    [Fact]
    public void G_F1r_PhoneCharger_Is_Rejected_MultiPort_Is_Flagged()
    {
        Assert.False(SeriesMapper.TryMap(Store("120W Super Fast Charge Type C USB Phone Charger With Telescopic Retractable USB C Cable For Iphone 16 15 Samsung Laptop", 9.19m),
            SeriesMapper.Charger, out _, out var why));
        Assert.Equal("phone charger", why);
        Assert.Equal("phone charger", _filter.Evaluate(S("charger-120w"), L("120W Super Fast Charge Type C USB Phone Charger With Telescopic Retractable USB C Cable For Iphone 16 15 Samsung Laptop", 9.19m), null)?.RejectReason);
        Assert.True(SeriesMapper.TryMap(Store("120W Ultra Fast Charger UK Plug 2-Port USB C Type C Multi Wall Charger", 20m),
            SeriesMapper.Charger, out var multi, out _));
        Assert.Contains("multi-port USB charger", multi!.FlagReason);
    }

    // ---------------------------------------------------------------- P1 / P5 read marker, OEM suffix

    [Theory]
    [InlineData("Samsung 970 EVO Plus 1TB NVMe SSD Read 3500MB/s", false)]
    [InlineData("WD SN850X 2TB NVMe Gen4 SSD Seq. Read Speeds Up to 7300MB/s", false)]
    [InlineData("AMD Ryzen 5 5600 CPU *** READ ***", true)]
    [InlineData("Intel i7-4790 *read*", true)]
    public void P1_ReadSpeed_Is_Not_A_ReadMarker(string title, bool marker)
    {
        Assert.Equal(marker, PartListingFilter.ReadMarker(title));
    }

    [Fact]
    public void P5_ForSystem_Suffix_Is_Excused_For_Drives_Too()
    {
        Assert.True(PartListingFilter.OemUpgradeExcused(PartKind.Drive, "Samsung 870 EVO 1TB SSD for Dell Latitude"));
        Assert.False(PartListingFilter.OemUpgradeExcused(PartKind.Drive, "Caddy for Dell Latitude"));
        Assert.True(PartListingFilter.OemUpgradeExcused(PartKind.Ram, "8GB DDR4 SO-DIMM for Lenovo ThinkPad"));
    }

    // ---------------------------------------------------------------- P2 / P7 / P8 named rejects, accessory families

    [Fact]
    public void P2_OtherAccessorySeries_Need_Their_Own_Product()
    {
        Assert.Equal("not this accessory product", _filter.Evaluate(S("zip-ties"), L("CPU Cooler 120mm fan", 9m), null)?.RejectReason);
        Assert.Null(_filter.Evaluate(S("zip-ties"), L("100pcs Nylon Zip Ties 4 Inch", 5m), null)?.RejectReason);
    }

    [Fact]
    public void P7_Cooler_Rejects_Name_Their_Reason()
    {
        Assert.Equal("cooler accessory (bracket, mounting kit, paste, laptop heatsink)",
            _filter.Evaluate(Cooler("cooler-air"), L("Cooler Master Hyper 212 mounting bracket kit", 9m), null)?.RejectReason);
        Assert.False(string.IsNullOrEmpty(_filter.Evaluate(Cooler("cooler-air"), L("Noctua NT-H1 10g Thermal Paste", 9m), null)?.RejectReason));
    }

    [Fact]
    public void P8_Monitor_Rejects_Name_Their_Reason()
    {
        Assert.Contains("not a tracked desktop monitor size",
            _filter.Evaluate(Monitor("-1080p"), L("15 inch portable monitor", 40m), null)?.RejectReason);
    }

    // ---------------------------------------------------------------- P9 / P10 accessory price bounds

    [Fact]
    public void P9P10_AccessoryBounds_Are_PerFamily()
    {
        Assert.Equal(120.0, PartListingFilter.AccessoryBounds(S("paste-4g-standard")).max);
        Assert.Equal(40.0, PartListingFilter.AccessoryBounds(S("zip-ties")).max);
        Assert.Equal(400.0, PartListingFilter.AccessoryBounds(S("wifi-pcie")).max);
        var cheap = _filter.Evaluate(S("zip-ties"), L("100pcs Nylon Zip Ties 4 Inch", 2.5m), null);
        Assert.DoesNotContain("scam floor", Flags(cheap));
        Assert.Contains("outside sanity range", _filter.Evaluate(S("zip-ties"), L("100pcs Nylon Zip Ties 4 Inch", 60m), null)?.RejectReason);
    }

    // ---------------------------------------------------------------- G-F2 named laptop queries

    [Theory]
    [InlineData("laptop-asus-tuf-gaming-a15-rtx3060", "ASUS TUF Gaming A15 RTX 3060 laptop")]
    [InlineData("laptop-hp-victus-16-rtx3070", "HP Victus 16 RTX 3070 laptop")]
    [InlineData("laptop-lenovo-legion-5-pro-rtx3070", "Lenovo Legion 5 Pro RTX 3070 laptop")]
    public void G_F2_NamedModelSeries_Query_Carries_The_ModelName(string id, string query)
    {
        var series = LaptopCatalog.Series.First(s => s.Id == id);
        Assert.Equal(query, series.SearchQuery);
        Assert.Equal(query + " -sleeve -bag -dock -skin -shell -hinge -motherboard -desktop -lot -keychain",
            PartsCatalog.SpecFor(series).Query);
        // The scan unit stays the GPU-family group ("laptopgrp-<gpu slug>"): a named
        // model adds no search of its own, so its listings arrive with the family.
        var group = PartsCatalog.LaptopGroups.First(g => g.Id == "laptopgrp-" + series.CapacityLabel.ToLowerInvariant().Replace(" ", "-"));
        Assert.Equal(series.CapacityLabel, group.SearchQuery);
        Assert.Contains(series, group.Series);
    }

    [Fact]
    public void G_F2_GenericFamilySeries_Keep_The_Broad_Query()
    {
        Assert.Equal("RTX 3060", PartsCatalog.LaptopGroups.First(g => g.Id == "laptopgrp-rtx-3060").SearchQuery);
        Assert.DoesNotContain(",", PartsCatalog.LaptopGroups.SelectMany(g => PartsCatalog.SpecFor(g).Query.Split(' ')).Where(t => t.Contains(",")));
    }
}
