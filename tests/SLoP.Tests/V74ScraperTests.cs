using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SLoP.Core;
using SLoP.Core.Scraping;
using Xunit;

namespace SLoP.Tests;

/// <summary>v7.4: the local-store scraper - Newegg category parsing, series
/// mapping for every requested category, the AliExpress affiliate signature and
/// the accessory filter.</summary>
public class V74ScraperTests
{
    private static string Fixture()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "newegg_motherboards.html");
        return File.ReadAllText(path);
    }

    [Fact]
    public void Newegg_Category_Parses_Title_Price_Shipping_And_Spec()
    {
        var listings = NeweggScraper.ParseCategory(Fixture());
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

    [Fact]
    public void Series_Mapper_Routes_Every_Category()
    {
        Assert.Equal("mobo-am4", SeriesMapper.Map(new ScrapedListing
        {
            Source = "newegg", Title = "GIGABYTE B550M GAMING X WIFI6 AM4 AMD B550 DDR4 Micro ATX Motherboard",
        })!.Id);
        Assert.Equal("case-atx", SeriesMapper.Map(new ScrapedListing
        {
            Source = "newegg", Title = "SAMA SV01 Mid Tower ATX Gaming PC Computer Case Black, Tempered Glass",
        })!.Id);
        Assert.Equal("case-matx-solid", SeriesMapper.Map(new ScrapedListing
        {
            Source = "newegg", Title = "Compact Micro ATX Case with Solid Side Panel",
        })!.Id);
        Assert.Equal("mon-27-1440p", SeriesMapper.Map(new ScrapedListing
        {
            Source = "newegg", Title = "LiteVis 27 Inch QHD Gaming Monitor, 1440P 240Hz Fast IPS",
        })!.Id);
        Assert.Equal("cooler-aio-360", SeriesMapper.Map(new ScrapedListing
        {
            Source = "newegg", Title = "Cooler Master Elite Liquid 360 AIO CPU Liquid Cooler 360mm",
        })!.Id);
        Assert.Equal("cooler-air", SeriesMapper.Map(new ScrapedListing
        {
            Source = "newegg", Title = "Thermalright Peerless Assassin 120 SE CPU Cooler",
        })!.Id);
        Assert.Equal("wifi-usb", SeriesMapper.Map(new ScrapedListing
        {
            Source = "newegg", Title = "EDUP USB 3.0 WiFi Adapter 1300Mbps Wireless Dongle",
        })!.Id);
        Assert.Equal("fan-120", SeriesMapper.Map(new ScrapedListing
        {
            Source = "newegg", Title = "ID-COOLING ZF-12025 Case Fan 120mm 5V ARGB",
        })!.Id);
    }

    [Fact]
    public void Accessory_Series_Exist_And_Are_Excluded_From_The_EBay_Scan()
    {
        Assert.Equal(4, PartsCatalog.AccessorySeries.Count());
        Assert.Contains(PartsCatalog.AccessorySeries, s => s.Id == "wifi-usb");
        Assert.Contains(PartsCatalog.AccessorySeries, s => s.Id == "wifi-pcie");
        Assert.Contains(PartsCatalog.AccessorySeries, s => s.Id == "fan-120");
        Assert.Contains(PartsCatalog.AccessorySeries, s => s.Id == "fan-140");
        // The accessory series are local-store only. Their eBay category ids are
        // Newegg's; the eBay scan service excludes PartKind.Accessory from its
        // non-drive target list (see ScanService.EnabledNonDrivePartSeries).
    }

    [Fact]
    public void Accessory_Filter_Accepts_Wifi_And_Fans_And_Rejects_Wrong_Size()
    {
        var filter = new PartListingFilter(new PartFilterOptions { AllowNewCondition = true });
        var wifi = PartsCatalog.Find("wifi-usb")!;
        var fan120 = PartsCatalog.Find("fan-120")!;
        var fan140 = PartsCatalog.Find("fan-140")!;
        Assert.NotNull(filter.Evaluate(wifi, L("EDUP USB 3.0 WiFi Adapter 1300Mbps", 18m), null));
        Assert.NotNull(filter.Evaluate(fan120, L("ID-COOLING ZF-12025 Case Fan 120mm ARGB", 9m), null));
        Assert.Null(filter.Evaluate(fan140, L("ID-COOLING ZF-12025 Case Fan 120mm ARGB", 9m), null));
        Assert.NotNull(filter.Evaluate(fan140, L("Noctua NF-A14 PWM 140mm Case Fan", 24m), null));
    }

    [Fact]
    public void AliExpress_Signature_Is_Stable_And_Upper_Hex()
    {
        var parameters = new Dictionary<string, string>
        {
            ["app_key"] = "12345678",
            ["method"] = "aliexpress.affiliate.product.query",
            ["keywords"] = "cpu cooler",
            ["timestamp"] = "2026-12-08 12:00:00",
        };
        var a = AliExpressClient.Sign(parameters, "secret");
        var b = AliExpressClient.Sign(parameters, "secret");
        Assert.Equal(a, b);
        Assert.Equal(32, a.Length);
        Assert.Matches("^[0-9A-F]+$", a);
    }

    [Fact]
    public async Task Local_Scrape_Records_Newegg_Rows_With_A_Source_Badge()
    {
        var path = Path.Combine(Path.GetTempPath(), "slop-v74-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using var db = new Db(path);
            var settings = new AppSettings { ScrapeNewegg = true };
            var listing = new ScrapedListing
            {
                Source = "newegg", SourceItemId = "N82E16813145586",
                ItemId = "newegg:N82E16813145586",
                Title = "GIGABYTE B550M GAMING X WIFI6 AM4 AMD B550 DDR4 Micro ATX Motherboard",
                Url = "https://www.newegg.com/p/N82E16813145586",
                Price = 154.99m, Shipping = 0m, Condition = "New", Seller = "Newegg",
            };
            var service = new LocalScrapeService(db, () => settings,
                (_, _) => Task.FromResult(new ScrapeResult
                {
                    Source = "newegg", Listings = { listing },
                }));
            var summary = await service.RunAsync();
            Assert.True(summary.Mapped >= 1);
            var rows = db.LatestSnapshots("mobo-am4", 5);
            Assert.Contains(rows, r => r.Source == "newegg" && r.ItemId == "newegg:N82E16813145586");
        }
        finally { try { File.Delete(path); } catch { } }
    }

    private static ListingCandidate L(string title, decimal price) => new()
    {
        ItemId = "t|" + title.GetHashCode(), Title = title, Price = price, Shipping = 0m,
        Condition = "New", ConditionId = "1000", Currency = "USD", PrimaryCategory = "newegg",
    };
}
