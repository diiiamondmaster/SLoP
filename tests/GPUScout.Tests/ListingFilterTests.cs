using System;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

public class ListingFilterTests
{
    private static readonly GpuCatalog Catalog = GpuCatalog.LoadDefault();
    private static readonly FilterOptions Options = new()
    {
        IncludeMultiCardLots = false,
        MinTotalFloorUsd = 20m,
        MsrpFloorFraction = 0.10,
    };
    private readonly ListingFilter _filter = new(Catalog, Options);

    private static ListingCandidate L(GpuModel model, string title, decimal price, decimal ship = 0m,
        string condition = "Used", string currency = "USD")
        => new()
        {
            ItemId = Guid.NewGuid().ToString(),
            Title = title,
            Url = "https://www.ebay.com/itm/123",
            Price = price,
            Shipping = ship,
            Condition = condition,
            ConditionId = "3000",
            Currency = currency,
            Seller = "seller",
            CardCount = ListingFilter.DetectCardCount(title),
        };

    private static GpuModel M(string id) => Catalog.Find(id)!;

    [Theory]
    [InlineData("NVIDIA GeForce RTX 3080 Gaming Trio X - BROKEN FOR PARTS", 80)]
    [InlineData("MSI RTX 3080 Ventus 3X 10G - UNTESTED sold as-is", 199)]
    [InlineData("RTX 3080 backplate only", 15)]
    [InlineData("RTX 3080 bracket and backplate", 18)]
    [InlineData("RTX 3080 box only, empty original box", 25)]
    [InlineData("RTX 3080 waterblock for EK loop", 89)]
    [InlineData("DELL RTX 3080 laptop GPU MXM module", 250)]
    [InlineData("RTX 3080 - no display output, fan issues", 210)]
    [InlineData("NVIDIA RTX 3080 Founders - artifacts in games, faulty", 240)]
    [InlineData("RTX 3080 fan replacement kit shroud", 35)]
    [InlineData("RTX 3080 10GB - crashes under load, for repair", 220)]
    [InlineData("Gigabyte RTX 3080 Gaming OC - damaged PCB corner", 150)]
    [InlineData("RTX 3080 riser cable PCIe 4.0", 40)]
    [InlineData("RTX 3080 I/O plate shield", 12)]
    [InlineData("2x RTX 3080 mining bundle lot", 700)]
    [InlineData("RTX 3080 paperweight joke gift", 15)]
    [InlineData("RTX 3080 untested pull, no returns", 190)]
    [InlineData("NVIDIA RTX 3080 thermal throttling and shuts down", 230)]
    public void Junk_Listings_Are_Rejected(string title, decimal price)
    {
        var l = L(M("rtx-3080-10gb"), title, price);
        Assert.NotNull(_filter.Evaluate(M("rtx-3080-10gb"), l));
    }

    [Theory]
    [InlineData("MSI GeForce RTX 3080 Ventus 3X 10G OC - tested, works great", 419.99, 12.99)]
    [InlineData("NVIDIA GEFORCE RTX 3080 FOUNDERS EDITION", 410, 0)]
    [InlineData("EVGA RTX 3080 FTW3 Ultra Gaming - pulled from working system", 425, 14.50)]
    [InlineData("Zotac RTX 3080 Trinity - no box, no issues, zero problems", 400, 0)]
    [InlineData("Gigabyte RTX 3080 Gaming OC 10GB - used for mining 1 year, repasted", 389, 20)]
    [InlineData("ASUS TUF RTX 3080 10GB - no artifacts, minor coil whine", 399, 0)]
    [InlineData("MSI RTX 3080 SUPRIM X 10G LHR", 435, 15)]
    [InlineData("RTX 3080 10GB graphics card, VRAM 10 GB GDDR6X", 405, 10)]
    public void Good_Used_Listings_Pass(string title, decimal price, decimal ship)
    {
        var l = L(M("rtx-3080-10gb"), title, price, ship);
        var reason = _filter.Evaluate(M("rtx-3080-10gb"), l);
        Assert.Null(reason);
    }

    [Fact]
    public void Below_Scam_Floor_Is_Rejected()
    {
        // 3080 MSRP floor = 10% of $499 = $49.98 -> a $45 total listing is rejected
        var l = L(M("rtx-3080-10gb"), "MSI RTX 3080 Ventus 3X 10G OC", 40, 4);
        Assert.NotNull(_filter.Evaluate(M("rtx-3080-10gb"), l));
        // A $5 580 is junk even though its MSRP floor is low
        var cheap = L(M("rx-580-8gb"), "Sapphire RX 580 8GB Pulse", 5, 0);
        Assert.NotNull(_filter.Evaluate(M("rx-580-8gb"), cheap));
    }

    [Fact]
    public void Non_Used_Conditions_Are_Rejected()
    {
        var parts = L(M("rtx-3080-10gb"), "MSI RTX 3080 Ventus 3X 10G OC", 400, 0, "For parts or not working");
        Assert.NotNull(_filter.Evaluate(M("rtx-3080-10gb"), parts));
        var newBox = L(M("rtx-3080-10gb"), "MSI RTX 3080 Ventus 3X 10G OC", 700, 0, "New");
        Assert.NotNull(_filter.Evaluate(M("rtx-3080-10gb"), newBox));
        var likeNew = L(M("rtx-3080-10gb"), "MSI RTX 3080 Ventus 3X 10G OC", 450, 0, "Used - Like New");
        Assert.Null(_filter.Evaluate(M("rtx-3080-10gb"), likeNew));
    }

    [Fact]
    public void Non_USD_Currency_Is_Rejected()
    {
        var l = L(M("rtx-3080-10gb"), "MSI RTX 3080 Ventus 3X", 400, 0, currency: "CAD");
        Assert.NotNull(_filter.Evaluate(M("rtx-3080-10gb"), l));
    }

    [Fact]
    public void Lots_Pass_When_Enabled()
    {
        var opts = new FilterOptions { IncludeMultiCardLots = true, MinTotalFloorUsd = 20m, MsrpFloorFraction = 0.10 };
        var filter = new ListingFilter(Catalog, opts);
        var l = L(M("rtx-3080-10gb"), "2x RTX 3080 Gaming Trio - both working", 700, 20);
        Assert.Null(filter.Evaluate(M("rtx-3080-10gb"), l));
        Assert.Equal(2, l.CardCount);
        Assert.Equal(360m, l.PerCardTotal);
    }

    [Theory]
    [InlineData("2x RTX 3080 Gaming Trio", 2)]
    [InlineData("RTX 3080 x2 both work", 2)]
    [InlineData("lot of 3 RTX 3060", 3)]
    [InlineData("pair of GTX 1060 6GB", 2)]
    [InlineData("2 pcs RTX 3080", 2)]
    [InlineData("MSI RTX 3080 Gaming Trio with 3x fans", 1)]
    [InlineData("RTX 3080 Dual 2 fan OC", 1)]
    [InlineData("RTX 3080 with 2x 8pin power", 1)]
    [InlineData("RTX 3080 3x DisplayPort 1x HDMI", 1)]
    [InlineData("MSI GeForce RTX 3080 Ventus 3X", 1)]
    [InlineData("MSI RTX 3080 Ventus 3X 10G OC", 1)]
    [InlineData("Gigabyte RTX 3080 Gaming OC 10GB works perfectly", 1)]
    [InlineData("2x NVIDIA GeForce RTX 3080 Gaming Trio", 2)]
    [InlineData("ASUS RTX 3060 Gaming X 12GB", 1)]
    public void Lot_Detection(string title, int expected)
    {
        Assert.Equal(expected, ListingFilter.DetectCardCount(title));
    }

    [Fact]
    public void Default_Exclusions_Cover_The_Major_Junk_Categories()
    {
        var joined = string.Join("\n", ListingFilter.DefaultExclusions);
        foreach (var keyword in new[]
                 {
                     @"broken", @"for parts", @"untested", @"as[- ]is", @"bracket only", @"box only",
                     @"laptop", @"p10[246]", @"water ?-?block", @"3d printed", @"dummy", @"riser",
                     @"issues?", @"no fans?\b", @"reball|reflow", @"crash", @"throttl",
                 })
        {
            Assert.Contains(keyword, joined);
        }
    }
}
