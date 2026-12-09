using System;
using System.Collections.Generic;
using System.Linq;
using SLoP.Core;
using SLoP.Core.Scraping;
using Xunit;

namespace SLoP.Tests;

/// <summary>
/// v7.6: Newegg's current search cards ("goods-container") and the PSU rules
/// that live store titles need - a cable's wattage beside the unit's, the
/// proprietary main connectors, SFX12V.
/// </summary>
public class V76ScraperTests
{
    private const string GoodsCard = """
        <div class="goods-container">
          <div class="goods-container-inner">
            <div class="goods-img">
              <a href="https://www.newegg.com/thermaltake-850w/p/1HU-0014-006W8?Item=N82E16817182471&amp;cm_sp=">
                <img src="https://c1.neweggimages.com/productimage/nb300/A8EFS2409301F" alt="x">
              </a>
            </div>
            <div class="goods-container-right">
              <div class="goods-brief">
                <a class="goods-title" title="Thermaltake Toughpower GT 850W ATX 3.1 Standard Power Supply; 80 Plus Gold &amp; Titanium Ready; Native 450W PCIe 5.1 Connector; PS-TPT-0850FNFAGU-3"
                   href="https://www.newegg.com/thermaltake-850w/p/1HU-0014-006W8?Item=N82E16817182471&amp;cm_sp=">Thermaltake Toughpower GT 850W ATX 3.1 Standard Power Supply</a>
                <a class="goods-brand"><img title="Thermaltake" src="x"></a>
                <ul class="goods-features">
                  <li>Thermaltake</li>
                  <li>Gold (ATX 3.1)</li>
                  <li>ATX 3.1 Compatible</li>
                  <li>850 W</li>
                  <li>Model #: PS-TPT-0850FNFAGU-3</li>
                </ul>
              </div>
              <div class="goods-price">
                <span class="goods-price-was">$109.99</span>
                <div class="goods-price-current"><span class="price-current-label">$</span><strong>89</strong><sup>.99</sup></div>
                <p class="product-delivery-title"><i class="icon"></i>Free Shipping from United States</p>
                <p class="goods-sold-by">Sold by: <strong>Newegg</strong></p>
              </div>
            </div>
          </div>
        </div>
        """;

    private static ScrapedListing L(string title, decimal price, string source = "newegg") => new()
    {
        Source = source, SourceItemId = "t-" + title.GetHashCode(), ItemId = source + ":t-" + title.GetHashCode(),
        Title = title, Price = price, Shipping = 0m, Currency = "USD", Condition = "New",
        Specs = new Dictionary<string, string>(),
    };

    private static bool MapPsu(string title, decimal price, out string reason) =>
        SeriesMapper.TryMap(L(title, price), SeriesMapper.Psu, out _, out reason);

    // ------------------------------------------------------- Newegg goods cards

    [Fact]
    public void Newegg_Goods_Card_Is_Read()
    {
        var html = "<html><body><div class=\"page-content\">" + GoodsCard + "</div></body></html>";
        Assert.True(NeweggScraper.IsListingPage(html));
        var cards = NeweggScraper.ParseCategory(html);
        var c = Assert.Single(cards);
        Assert.Equal(89.99m, c.Price);
        Assert.Equal(0m, c.Shipping);
        Assert.Equal("N82E16817182471", c.SourceItemId);
        Assert.Equal("Thermaltake Toughpower GT 850W ATX 3.1 Standard Power Supply; 80 Plus Gold & Titanium Ready; Native 450W PCIe 5.1 Connector; PS-TPT-0850FNFAGU-3", c.Title);
        Assert.Equal("https://www.newegg.com/thermaltake-850w/p/1HU-0014-006W8", c.Url);
        Assert.Equal("Newegg", c.Seller);
        Assert.Equal("Thermaltake", c.Brand);
        Assert.Equal("United States", c.Specs["ships_from"]);
        Assert.Equal("109.99", c.Specs["was_price"]);
        Assert.Equal("PS-TPT-0850FNFAGU-3", c.Specs["model"]);
        Assert.Contains("850 W", c.Specs["features"]);
        Assert.DoesNotContain("Model #", c.Specs["features"]);
    }

    [Fact]
    public void Newegg_Goods_Card_Without_Price_Is_Skipped()
    {
        var html = "<html><body><div class=\"goods-container\"><a class=\"goods-title\" title=\"Sponsored tile with no price\">Sponsored tile</a></div>" + GoodsCard + "</body></html>";
        var cards = NeweggScraper.ParseCategory(html);
        Assert.Single(cards);
        Assert.Equal(89.99m, cards[0].Price);
    }

    [Fact]
    public void Newegg_Goods_Card_Maps_As_A_750W_Supply()
    {
        var c = NeweggScraper.ParseCategory("<html><body>" + GoodsCard + "</body></html>")[0];
        Assert.True(SeriesMapper.TryMap(c, SeriesMapper.Psu, out var part, out var reason), reason);
        Assert.Equal("psu-850w", part!.Series.Id);
        Assert.Equal("850 W", c.Specs["wattage"]);
        Assert.Equal("Thermaltake", c.Specs["brand"]);
    }

    // ------------------------------------------------------------- PSU wattage

    [Theory]
    [InlineData("Thermaltake Toughpower GT 850W ATX 3.1 Standard Power Supply; Native 450W PCIe 5.1 Connector", 850, false)]
    [InlineData("Thermaltake Toughpower GF A3 ATX 3.0 850W 80+ Gold Full Modular Power Supply; PCIe Gen.5 450W 12VHPWR Connector Included", 850, false)]
    [InlineData("SAMA G750 750W ATX 3.1 Full Modular Power Supply, PCIe 5.1 Ready, 12V-2x6 450W, Japanese Main Capacitor", 750, false)]
    [InlineData("SAMA GP850 850W ATX 3.1 Fully Modular Power Supply, PCIe 5.1 Ready 12V-2x6 (450W)", 850, false)]
    [InlineData("Corsair RM850x 850W ATX 3.0 80+ Gold, PCIe 5.0 600W", 850, false)]
    [InlineData("Corsair RMX Series 650W 750W 850W - choose your wattage", 0, true)]
    [InlineData("Corsair RMX Series 650W 750W 850W - choose your wattage|750W", 750, false)]
    public void Cable_Wattages_Do_Not_Hide_The_Unit_s(string title, int watts, bool ambiguous)
    {
        var parts = title.Split('|');
        var p = PartListingParser.ParsePsu(parts[0], parts.Length > 1 ? parts[1] : "");
        Assert.Equal(watts, p.WattageW);
        Assert.Equal(ambiguous, p.WattageAmbiguous);
    }

    [Fact]
    public void A_Card_s_Feature_List_Answers_A_Title_Without_A_Wattage()
    {
        var l = L("ASUS TUF GAMING Bronze PSU, Power Supply", 120.19m);
        l.Specs["features"] = "ASUS | TUF GAMING | 80 PLUS Bronze | 450 W";
        Assert.True(SeriesMapper.TryMap(l, SeriesMapper.Psu, out var part, out var reason), reason);
        Assert.Equal("psu-450w", part!.Series.Id);
    }

    // ------------------------------------------------------- PSU shape rejects

    [Fact]
    public void Proprietary_Main_Connector_Is_Not_A_Desktop_Supply()
    {
        Assert.False(MapPsu("PSU for Q87 Q77 14Pin 450W Power Supply FSP450-50ETN DPS-450DP", 236.99m, out var reason));
        Assert.Contains("not a desktop PC power supply", reason);
    }

    [Fact]
    public void SFX12V_Is_An_SFX_Supply()
    {
        Assert.False(MapPsu("SilverStone ST45SF-G 450 W SFX12V SLI Ready CrossFire Ready 80 PLUS GOLD Certified Power Supply", 195.04m, out var reason));
        Assert.Contains("SFX", reason);
    }

    [Fact]
    public void A_Built_In_Self_Tester_Does_Not_Make_A_Supply_A_Tester()
    {
        Assert.False(MapPsu("EVGA SuperNOVA 450 GM, 80 Plus Gold 450W, Fully Modular, SFX Form Factor, Power Supply, 123-GM-0450-Y1, Includes Power ON Self Tester", 239.00m, out var reason));
        Assert.Contains("SFX", reason);
        Assert.DoesNotContain("tester", reason);
    }
}
