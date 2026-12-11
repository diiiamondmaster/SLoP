using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SLoP.Core;
using SLoP.Core.Scraping;
using Xunit;

namespace SLoP.Tests;

/// <summary>
/// v7.4 / v7.5: Newegg category parsing, the AliExpress search-page parser
/// (trimmed live fixtures), the category-driven series mapper, the per-store
/// scrape service and the time-based web-store schedule.
/// </summary>
public class V75ScraperTests
{
    private static string NeweggFixture() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "newegg_motherboards.html"));

    private static string Ali(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "ali_" + name + ".html"));

    private static List<ScrapedListing> Cards(string name) => AliExpressScraper.ParseSearch(Ali(name));

    private static ScrapedListing Card(string name, string titlePart) =>
        Cards(name).First(l => l.Title.Contains(titlePart, StringComparison.OrdinalIgnoreCase));

    private static ScrapedListing L(string title, decimal price, string source = "aliexpress") => new()
    {
        Source = source, SourceItemId = "t-" + title.GetHashCode(), ItemId = source + ":t-" + title.GetHashCode(),
        Title = title, Price = price, Shipping = 0m, Currency = "USD", Condition = "New",
        Specs = new Dictionary<string, string>(),
    };

    private static string Id(ScrapedListing l, string category) => SeriesMapper.Map(l, category)?.Series.Id ?? "";

    // ------------------------------------------------------------ Newegg (v7.4)

    [Fact]
    public void Newegg_Category_Parses_Title_Price_Shipping_And_Spec()
    {
        var listings = NeweggScraper.ParseCategory(NeweggFixture());
        Assert.Equal(3, listings.Count);
        var first = listings[0];
        Assert.Contains("GIGABYTE", first.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(154.99m, first.Price);
        Assert.Equal(0m, first.Shipping);
        Assert.StartsWith("newegg:", first.ItemId);
        Assert.Equal("GIGABYTE", first.Specs["brand"]);
        Assert.Equal("AM4", first.Specs["cpu socket type"]);
    }

    [Fact]
    public void Newegg_Price_Parser_Handles_The_Spaced_Form()
    {
        Assert.Equal(154.99m, NeweggScraper.ParsePrice("$ 154 .99 –"));
        Assert.Equal(1099.00m, NeweggScraper.ParsePrice("$1,099.00"));
        Assert.Equal(0m, NeweggScraper.ParsePrice("see price in cart"));
        Assert.Equal(0m, NeweggScraper.ParseShipping("Free Shipping"));
        Assert.Equal(5.99m, NeweggScraper.ParseShipping("$ 5.99 Shipping"));
        Assert.Null(NeweggScraper.ParseShipping("Special Shipping"));
    }

    [Fact]
    public void Newegg_Skips_Out_Of_Stock_And_Detects_Open_Box()
    {
        const string html = """
            <div class="item-cell"><div class="item-info"><a class="item-title" href="https://www.newegg.com/p/N82E16899999999">Open Box GPU</a></div>
              <ul><li class="price-current">$ 99 .99</li><li class="price-ship">Free Shipping</li></ul></div>
            <div class="item-cell"><div class="item-info"><a class="item-title" href="https://www.newegg.com/p/N82E16899999998">SOLD OUT GPU</a></div>
              <ul><li class="price-current">$ 1 .99</li><li class="price-ship">Free Shipping</li></ul></div>
            """;
        var listings = NeweggScraper.ParseCategory(html);
        var openBox = Assert.Single(listings);
        Assert.Equal("Open Box", openBox.Condition);
        Assert.Equal(99.99m, openBox.Price);
    }

    // ------------------------------------------------- AliExpress (v7.5, live cards)

    [Fact]
    public void Ali_Search_Page_Parses_Cards_And_Drops_Gift_Promo_Cards()
    {
        var cards = Cards("argbctl");                       // 6 priced cards + 2 "welcome gift" cards
        Assert.Equal(6, cards.Count);
        Assert.Equal(6, cards.Select(c => c.SourceItemId).Distinct().Count());
        Assert.Equal("1005007791874002", cards[0].SourceItemId);
        Assert.StartsWith("aliexpress:", cards[0].ItemId);
        Assert.Equal(2.33m, cards[0].Price);
        Assert.Null(cards[0].Shipping);
        Assert.Equal(0m, cards[1].Shipping!.Value);
        Assert.EndsWith("/item/3256806823786247.html", cards[1].Url, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Ali_New_Shopper_Price_Is_The_Regular_Price()
    {
        var card = Cards("argbctl").Single(c => c.SourceItemId == "3256807922360727");
        Assert.Equal(4.19m, card.Price);                    // $1.09 first-order + $3.10 new-shopper saving
        Assert.Equal("$1.09", card.Specs["new_shopper_price"]);
        var hub = Cards("argbctl").Single(c => c.SourceItemId == "3256811852926860");
        Assert.Equal(8.33m, hub.Price);                     // $1.09 + $7.24
        Assert.Equal("argb-controller", Id(hub, SeriesMapper.ArgbController));
        Assert.Equal("10 ports", hub.Specs["ports"]);
    }

    [Fact]
    public void Ali_Card_Text_Is_Html_Decoded_And_Gift_Prices_Never_Enter_The_Series()
    {
        Assert.DoesNotContain("&amp;", string.Join(" | ", Cards("zip").Select(c => c.Title)));
        Assert.Contains(Cards("zip"), c => c.Title.Contains("Black & White", StringComparison.OrdinalIgnoreCase));
        Assert.All(Cards("argbctl"), c => Assert.True(c.Price > 1m));
    }

    [Fact]
    public void Ali_Controllers_With_A_Remote_Map_And_Remoteless_Hubs_Do_Not()
    {
        Assert.All(Cards("argbctl"), c => Assert.Equal("argb-controller", Id(c, SeriesMapper.ArgbController)));
        Assert.Equal("argb-controller", Id(L("Mini ARGB Controller with Remote Control DC5V 3Pin SATA", 4.19m), SeriesMapper.ArgbController));
        Assert.Equal("argb-controller", Id(L("ARGB Fan Hub with Remote Control 5V 3Pin 10 Port", 5m), SeriesMapper.ArgbController));
        Assert.Equal("", Id(L("ARGB Fan Hub 5V 3Pin 10 Port PWM", 5m), SeriesMapper.ArgbController));
        Assert.Equal("", Id(L("LED Strip Controller with Remote 12V RGB", 5m), SeriesMapper.ArgbController));
        Assert.Equal("", Id(L("Controller Remote 2.4G RF Tuya WiFi LED Controller Alexa Google Home RGB Strip", 5m), SeriesMapper.ArgbController));
        Assert.Equal("", Id(L("MUSETEX ATX Mid Tower PC Case with 6 ARGB Fans and Remote Control", 79m), SeriesMapper.ArgbController));
    }

    [Fact]
    public void Fans_Split_By_Size_And_By_Addressable_Lighting()
    {
        Assert.Equal("fan-120-argb", Id(Card("fan120", "Prism 4Pro ARGB"), SeriesMapper.Fan));
        var plain = L("ICE Whale IW-12025 120mm Cooling Fan 4Pin PWM Temperature Control 2000RPM", 9m);
        Assert.Equal("fan-120", Id(plain, SeriesMapper.Fan));
        Assert.Equal("none", plain.Specs["lighting"]);
        Assert.Equal("", Id(Card("fan120", "CPU Air Cooler"), SeriesMapper.Fan));

        Assert.Equal("fan-120-argb", Id(L("ID-COOLING ZF-12025 Case Fan 120mm 5V ARGB", 9m), SeriesMapper.Fan));
        Assert.Equal("fan-120", Id(L("Noctua NF-A12x25 PWM 120mm Case Fan", 24m), SeriesMapper.Fan));
        Assert.Equal("fan-140", Id(L("ARCTIC P14 PWM PST 140mm Case Fan", 12m), SeriesMapper.Fan));
        Assert.Equal("fan-140-argb", Id(L("ARCTIC BioniX P14 A-RGB 140mm PC Case Fan", 15m), SeriesMapper.Fan));

        // plain "RGB" is a 12 V lamp ring, not addressable
        var ring = L("Corsair AF120 RGB 120mm Case Fan", 12m);
        Assert.Equal("fan-120", Id(ring, SeriesMapper.Fan));
        Assert.Equal("RGB", ring.Specs["lighting"]);

        // the variant chips decide when the title is silent
        var chipped = L("JONSBO ZF-140 Case Fan 140mm PWM", 9m);
        chipped.Specs["chips"] = "Black · 5V 3PIN ARGB · 140 MM";
        Assert.Equal("fan-140-argb", Id(chipped, SeriesMapper.Fan));

        var pack = L("3 Pack 120mm ARGB Case Fan PWM", 18m);
        Assert.Equal("fan-120-argb", Id(pack, SeriesMapper.Fan));
        Assert.Equal(3, pack.Units);
        Assert.Equal("3 pcs", pack.Specs["pack"]);
    }

    [Fact]
    public void Wifi_Adapters_Split_By_Bus_And_Laptop_Modules_Are_Rejected()
    {
        Assert.Equal("wifi-usb", Id(Card("wifiusb", "KEBIDUMEI"), SeriesMapper.Wifi));
        Assert.Equal("wifi-pcie", Id(Card("wifipcie", "FENVI"), SeriesMapper.Wifi));
        Assert.Equal("", Id(Card("wifipcie", "AX210HMW"), SeriesMapper.Wifi));

        var dongle = L("EDUP USB 3.0 WiFi Adapter 1300Mbps Wireless Dongle for Laptop Desktop PC", 12m);
        Assert.Equal("wifi-usb", Id(dongle, SeriesMapper.Wifi));
        Assert.Equal("1300Mbps", dongle.Specs["speed"]);
        Assert.Equal("wifi-pcie", Id(L("TP-Link Archer TX55E PCIe WiFi 6 Card", 25m), SeriesMapper.Wifi));
        Assert.Equal("", Id(L("Intel AX210 M.2 WiFi 6E Module", 15m), SeriesMapper.Wifi));
        Assert.Equal("", Id(L("TP-Link Archer AX53 WiFi 6 Router", 60m), SeriesMapper.Wifi));
    }

    [Fact]
    public void Thermal_Paste_Is_Sorted_By_Grams_Then_W_Per_MK_Tier()
    {
        Assert.Equal(12.5m, SeriesMapper.ParseWmk("Thermal Grizzly Kryonaut 12.5 W/M-K"));
        Assert.Equal(8.5m, SeriesMapper.ParseWmk("Arctic MX-4 8.5W/mk"));
        Assert.Null(SeriesMapper.ParseWmk("Arctic MX-4 Thermal Paste 4 g"));

        // grams buckets: v7.9 - a stated size belongs to a row only within 15% of
        // it (3.5 g is the 4 g row); a size between the rows is not tracked.
        Assert.Equal(4, SeriesMapper.PasteGramBucket(3.5m));
        Assert.Equal(0, SeriesMapper.PasteGramBucket(5.5m));
        Assert.Equal(0, SeriesMapper.PasteGramBucket(6m));
        Assert.Equal(0, SeriesMapper.PasteGramBucket(11m));
        Assert.Equal(0, SeriesMapper.PasteGramBucket(20m));
        Assert.Equal(0, SeriesMapper.PasteGramBucket(150m));
        Assert.Equal(0, SeriesMapper.PasteGramBucket(null));
        Assert.Equal(new[] { 1m, 2m, 5m, 10m }, SeriesMapper.ParsePasteSizes("Shin-Etsu X-23-7921-5 1g 2g 5g 10g").OrderBy(v => v));
        Assert.Equal(new[] { 4m, 35m }, SeriesMapper.ParsePasteSizes("Thermal Grease 4g/35g"));

        // fixture cards: v7.9 rejects what used to be priced into the wrong row.
        // The Shin-Etsu card is a 1/2/5/10 g pick-list (the owner's data stored it
        // as a 1 g price), the PTM7950 card is a phase-change pad sold by its
        // dimensions (not a paste syringe) and the Kryonaut Extreme card states
        // 5.5 g - a size no row tracks.
        Assert.False(SeriesMapper.TryMap(Card("paste", "Shin-Etsu"), SeriesMapper.ThermalPaste, out _, out var shinWhy));
        Assert.StartsWith("multi-size", shinWhy);
        Assert.False(SeriesMapper.TryMap(Card("paste", "PTM7950"), SeriesMapper.ThermalPaste, out _, out _));
        Assert.False(SeriesMapper.TryMap(Card("paste", "Kryonaut Extreme"), SeriesMapper.ThermalPaste, out _, out var sizeWhy));
        Assert.Equal("paste size is not tracked (5.5g)", sizeWhy);
        var liquid = Card("paste", "Conductonaut");
        Assert.Equal("paste-0g-liquid-metal", Id(liquid, SeriesMapper.ThermalPaste));

        // synthetic: tier coverage incl. the owner's ~2 W/mK paste
        Assert.Equal("paste-4g-basic", Id(L("OKS 400 Vacuum Silicone Grease 2.4 W/mk 4 g", 6m), SeriesMapper.ThermalPaste));
        Assert.Equal("paste-8g-basic", Id(L("Star Tech Silicone Compound 1.9 W/mk 8 g syringe", 5m), SeriesMapper.ThermalPaste));
        Assert.Equal("paste-8g-low", Id(L("Shin-Etsu X-23-7921-5 Thermal Paste 6.0W/mK 8 g", 8m), SeriesMapper.ThermalPaste));
        Assert.Equal("paste-4g-standard", Id(L("Arctic MX-4 Thermal Compound 4 g 8.5 W/mK", 7m), SeriesMapper.ThermalPaste));
        // v7.9: 5.5 g and 20 g are sizes no row tracks and "1 g 30 g" is a
        // pick-list - all three are rejected instead of being priced into the
        // nearest row.
        Assert.Equal("", Id(L("Thermal Grizzly Kryonaut Extreme Thermal Paste 12.5 W/mK 5.5 g", 30m), SeriesMapper.ThermalPaste));
        Assert.Equal("", Id(L("Thermal Grizzly Conductonaut Liquid Metal Thermal Compound 1 g 30 g", 30m), SeriesMapper.ThermalPaste));
        Assert.Equal("paste-0g-unrated", Id(L("Thermal Grease CPU Paste, conductivity not stated", 5m), SeriesMapper.ThermalPaste));
        Assert.Equal("", Id(L("Thermal Grease CPU Paste 20 g", 5m), SeriesMapper.ThermalPaste));
        Assert.Equal("", Id(L("Thermal Pad 2 mm 40x80 mm", 5m), SeriesMapper.ThermalPaste));

        // v7.9: a multi-size pick-list is REJECTED, never priced into its smallest
        // size (owner spec on drop-down listings) - the reason names that size.
        var multi = L("Thermal Paste 12.4 W/MK 1/4/8/15/30g For Game PC PS5 CPU GPU Cooling", 2.51m);
        Assert.False(SeriesMapper.TryMap(multi, SeriesMapper.ThermalPaste, out _, out var multiWhy));
        Assert.StartsWith("multi-size listing - the shown price is for 1 g", multiWhy);
    }

    [Fact]
    public void Zip_Ties_Cable_Extensions_And_Ram_Heatsinks_Map_With_Their_Variant()
    {
        var ties = Cards("zip").First(c => c.Title.StartsWith("50PCS", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("zip-ties", Id(ties, SeriesMapper.ZipTies));
        Assert.Equal(50, ties.Units);
        Assert.Equal(100, SeriesMapper.PackCount("500/200/100Pcs Plastic Nylon Cable Ties"));
        Assert.Equal("", Id(L("Zip Tie Mount Base 100pcs", 4m), SeriesMapper.ZipTies));

        var kit = Cards("cable").First(c => c.Title.StartsWith("JEYI", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("cable-ext", Id(kit, SeriesMapper.CableExtension));
        Assert.Equal("cable-ext-argb", Id(Card("cableargb", "Side Exit PC PSU Extension"), SeriesMapper.CableExtension));
        Assert.Equal("cable-ext", Id(L("JEYI PSU Extension Cable Kit 24Pin ATX 8Pin EPS", 16m), SeriesMapper.CableExtension));
        Assert.Equal("cable-ext-argb", Id(L("JEYI PSU Extension Cable Kit 24Pin ATX 8Pin EPS ARGB Light Strip", 25m), SeriesMapper.CableExtension));
        Assert.Equal("", Id(L("USB 3.0 Extension Cable 1 m", 5m), SeriesMapper.CableExtension));
        Assert.Equal("", Id(L("ARGB LED Strip 5V 3Pin for PC Case", 6m), SeriesMapper.CableExtension));

        Assert.Equal("ram-heatsink-argb", Id(Card("ramhs", "JONSBO NF-2"), SeriesMapper.RamHeatsink));
        Assert.Equal("ram-heatsink", Id(Cards("ramhs").First(c => c.Title.Contains("Disspation")), SeriesMapper.RamHeatsink));
        var pair = Cards("ramhsargb").First(c => c.Title.StartsWith("Desktop Computer Ram Heatsink ARGB", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("ram-heatsink-argb", Id(pair, SeriesMapper.RamHeatsink));
        Assert.Equal(2, pair.Units);
        Assert.Equal("ram-heatsink", Id(L("Aluminum RAM Heatsink Cooler for DDR4 DDR5", 8m), SeriesMapper.RamHeatsink));
        Assert.Equal("", Id(L("M.2 SSD Heatsink", 6m), SeriesMapper.RamHeatsink));
    }

    [Fact]
    public void Coolers_And_Motherboards_From_AliExpress_Land_In_Their_Series()
    {
        Assert.Equal("cooler-air", Id(Card("cooler", "CPU Air Cooler 6 Heat Pipes"), SeriesMapper.Cooler));
        Assert.Equal("mobo-am5", Id(Card("mobo", "ASUS TUF Gaming B650-E"), SeriesMapper.Motherboard));
        Assert.Equal("cooler-aio-360", Id(L("Cooler Master Elite Liquid 360 AIO CPU Liquid Cooler 360mm", 120m), SeriesMapper.Cooler));
        Assert.Equal("cooler-air", Id(L("Thermalright Peerless Assassin 120 SE CPU Cooler", 30m), SeriesMapper.Cooler));
        Assert.Equal("", Id(L("Thermalright LGA 1700 Mounting Bracket", 6m), SeriesMapper.Cooler));
    }

    // ------------------------------------------------------- mapper rules (v7.5)

    [Fact]
    public void Cases_Split_By_Side_Panel_And_Board_Size_From_The_Specification()
    {
        var unstated = L("Montech AIR 903 MAX Mid Tower ATX Case with 3 fans", 79.99m, "newegg");
        Assert.Equal("case-atx", Id(unstated, SeriesMapper.Case));

        var solid = L("Montech AIR 903 MAX Mid Tower ATX Case", 79.99m, "newegg");
        solid.Specs["Side Panel Window"] = "No";
        solid.Specs["Number of Fans"] = "3";
        solid.Specs["Motherboard Compatibility"] = "ATX, Micro-ATX";
        Assert.Equal("case-atx-solid", Id(solid, SeriesMapper.Case));
        Assert.Equal("no window", solid.Specs["side_panel"]);
        Assert.Equal("3", solid.Specs["fans_included"]);

        var small = L("Cooler Master N200 Compact Mini Tower Computer Case", 49m, "newegg");
        small.Specs["Side Panel"] = "Solid Steel";
        Assert.Equal("case-matx-solid", Id(small, SeriesMapper.Case));

        var window = L("Fractal Design Pop Mini Air MicroATX Case", 60m, "newegg");
        window.Specs["Side Panel Window"] = "Yes";
        Assert.Equal("case-matx", Id(window, SeriesMapper.Case));

        Assert.Equal("glass", SeriesMapper.ClassifySidePanel("x", new Dictionary<string, string> { ["Side Panel Window"] = "Yes" }));
        Assert.Equal("solid", SeriesMapper.ClassifySidePanel("x", new Dictionary<string, string> { ["Side Panel"] = "Solid Steel" }));
        Assert.Equal("ATX", SeriesMapper.CaseFormFactor("x", new Dictionary<string, string> { ["Motherboard Compatibility"] = "ATX, Micro-ATX, Mini-ITX" }));
        Assert.Equal("mATX", SeriesMapper.CaseFormFactor("x", new Dictionary<string, string> { ["Motherboard Compatibility"] = "Micro-ATX, Mini-ITX" }));
        Assert.Equal("", Id(L("Tempered Glass Side Panel Replacement for Mid Tower Case", 20m, "newegg"), SeriesMapper.Case));
    }

    [Fact]
    public void Monitors_And_Bad_Offers_Are_Routed_Or_Rejected()
    {
        Assert.Equal("mon-27-1440p", Id(L("LiteVis 27 Inch QHD Gaming Monitor, 1440P 240Hz Fast IPS", 200m, "newegg"), SeriesMapper.Monitor));
        var oled = L("LG 27 Inch QHD OLED Gaming Monitor 240Hz", 600m, "newegg");
        oled.Specs["Panel Type"] = "OLED";
        Assert.Equal("mon-27-1440p-oled", Id(oled, SeriesMapper.Monitor));
        Assert.Equal("mon-27-1440p", Id(L("LiteVis 27 Inch QHD Gaming Monitor", 200m, "newegg"), SeriesMapper.Monitor));
        Assert.Equal("", Id(L("GIGABYTE B550M GAMING X WIFI6 AM4 AMD B550 DDR4 Motherboard (broken, for parts)", 40m, "newegg"), SeriesMapper.Motherboard));
        Assert.Equal("", Id(L("Arctic MX-4 Thermal Paste 4 g", 0.05m), SeriesMapper.ThermalPaste));
        Assert.Equal("", Id(L("Corsair AF120 RGB 120mm Case Fan", 900m), SeriesMapper.Fan));
    }

    [Fact]
    public void Every_Requested_Accessory_Series_Exists_Twice_Where_Argb_Splits_It()
    {
        foreach (var id in new[]
        {
            "wifi-usb", "wifi-pcie", "fan-120", "fan-120-argb", "fan-140", "fan-140-argb", "argb-controller",
            "paste-1g-basic", "paste-2g-low", "paste-4g-standard", "paste-15g-high", "paste-30g-liquid-metal",
            "paste-60g-unrated", "paste-0g-unrated", "paste-0g-low", "zip-ties",
            "cable-ext", "cable-ext-argb", "ram-heatsink", "ram-heatsink-argb",
        })
            Assert.NotNull(PartsCatalog.Find(id));
        Assert.Equal(2, PartsCatalog.AccessorySeries.Count(s => s.Id.StartsWith("fan-120", StringComparison.Ordinal)));
        Assert.Equal(2, PartsCatalog.AccessorySeries.Count(s => s.Id.StartsWith("cable-ext", StringComparison.Ordinal)));
        Assert.Equal(2, PartsCatalog.AccessorySeries.Count(s => s.Id.StartsWith("ram-heatsink", StringComparison.Ordinal)));
    }

    [Fact]
    public void Accessory_Filter_Accepts_Wifi_And_Fans_And_Rejects_Wrong_Size()
    {
        var filter = new PartListingFilter(new PartFilterOptions { AllowNewCondition = true });
        Assert.NotNull(filter.Evaluate(PartsCatalog.Find("wifi-usb")!, Candidate("EDUP USB 3.0 WiFi Adapter 1300Mbps", 18m), null));
        Assert.NotNull(filter.Evaluate(PartsCatalog.Find("fan-120")!, Candidate("ID-COOLING ZF-12025 Case Fan 120mm ARGB", 9m), null));
        Assert.Null(filter.Evaluate(PartsCatalog.Find("fan-140")!, Candidate("ID-COOLING ZF-12025 Case Fan 120mm ARGB", 9m), null));
        Assert.NotNull(filter.Evaluate(PartsCatalog.Find("fan-140")!, Candidate("Noctua NF-A14 PWM 140mm Case Fan", 24m), null));
    }

    // ------------------------------------------------------- service + schedule

    [Fact]
    public async Task Local_Scrape_Records_Store_Rows_Cheapest_First_With_A_Known_Total()
    {
        var path = Path.Combine(Path.GetTempPath(), "slop-v75-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var db = new Db(path);
            var settings = new AppSettings { ScrapeNewegg = true };
            var boards = new List<ScrapedListing>
            {
                L("GIGABYTE B550M GAMING X WIFI6 AM4 AMD B550 DDR4 Micro ATX Motherboard", 154.99m, "newegg"),
                L("ASRock B550M Pro4 AM4 AMD B550 Micro ATX Motherboard", 109.99m, "newegg"),
            };
            boards[0].SourceItemId = "N82E16813145586";
            boards[0].ItemId = "newegg:N82E16813145586";
            var service = new LocalScrapeService(db, () => settings, (t, _) =>
            {
                var result = new ScrapeResult { Source = "newegg" };
                if (t.Category == SeriesMapper.Motherboard) result.Listings.AddRange(boards);
                return Task.FromResult(result);
            }, (l, _) => Task.FromResult(l));

            var summary = await service.RunAsync();

            Assert.True(summary.Mapped >= 2);
            var rows = db.LatestSnapshots("mobo-am4", 5).Where(r => r.Source == "newegg").ToList();
            Assert.Equal(2, rows.Count);
            Assert.Equal(109.99, rows[0].Price);
            Assert.All(rows, r => Assert.Equal(0.0, r.Ship));
            Assert.Contains(rows, r => r.ItemId == "newegg:N82E16813145586");
        }
        finally { try { File.Delete(path); } catch { } }
    }

    [Fact]
    public void Web_Store_Schedule_Is_Time_Based_And_Clamped()
    {
        Assert.Equal(15, LocalScrapeScheduler.Clamp(1));
        Assert.Equal(30, LocalScrapeScheduler.Clamp(30));
        Assert.Equal(1440, LocalScrapeScheduler.Clamp(99999));

        var t0 = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);
        var now = t0.AddMinutes(10);
        var settings = new AppSettings { ScrapeNewegg = true, WebScrapeScheduleEnabled = true, WebScrapeIntervalMinutes = 30, WebScrapeLastRunUtc = t0 };
        using var schedule = new LocalScrapeScheduler(() => settings, () => false, () => Task.CompletedTask, () => now);
        Assert.Equal(t0.AddMinutes(30), schedule.NextRunUtc());
        Assert.False(schedule.IsDue());
        now = t0.AddMinutes(31);
        Assert.True(schedule.IsDue());
        settings.WebScrapeScheduleEnabled = false;
        Assert.False(schedule.IsDue());
    }

    [Fact]
    public void Settings_Validate_The_Web_Schedule_And_The_Zip_Code()
    {
        var settings = new AppSettings { WebScrapeIntervalMinutes = 7, ZipCode = "abc" };
        settings.Validate();
        Assert.Equal(15, settings.WebScrapeIntervalMinutes);
        Assert.Equal("10001", settings.ZipCode);
        var zipped = new AppSettings { WebScrapeIntervalMinutes = 4000, ZipCode = "90210-1234" };
        zipped.Validate();
        Assert.Equal(1440, zipped.WebScrapeIntervalMinutes);
        Assert.Equal("90210", zipped.ZipCode);
    }

    private static ListingCandidate Candidate(string title, decimal price) => new()
    {
        ItemId = "t|" + title.GetHashCode(), Title = title, Price = price, Shipping = 0m,
        Condition = "New", ConditionId = "1000", Currency = "USD", PrimaryCategory = "newegg",
    };
}
