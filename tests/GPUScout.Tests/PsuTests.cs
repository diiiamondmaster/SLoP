using System;
using System.Linq;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

public class PsuTests
{
    private readonly PartListingFilter _filter = new(new PartFilterOptions());

    private static PartSeries S(string id) =>
        PartsCatalog.Find(id) ?? throw new ArgumentException($"no series {id}");

    private static ListingCandidate L(string title, decimal price, decimal? ship = 0m,
        string condition = "Used", string category = "Power Supplies | Computers/Tablets & Networking",
        int feedback = 500, double pct = 99.2, string conditionId = "3000") => new()
    {
        ItemId = "p1", Title = title, Price = price, Shipping = ship, Currency = "USD",
        Condition = condition, ConditionId = conditionId, PrimaryCategory = category, Seller = "seller",
        SellerFeedbackScore = feedback, SellerFeedbackPct = pct,
    };

    private PartListing? Eval(string seriesId, string title, decimal price, decimal? ship = 0m,
        string category = "Power Supplies | Computers/Tablets & Networking") =>
        _filter.Evaluate(S(seriesId), L(title, price, ship, category: category), null);

    [Fact]
    public void Psu_Series_Are_Common_Wattages()
    {
        Assert.Equal(10, PartsCatalog.PsuSeries.Count());
        foreach (var w in new[] { 400, 450, 500, 550, 600, 650, 750, 850, 1000, 1200 })
            Assert.NotNull(PartsCatalog.Find($"psu-{w}w"));
        // Uncommon wattages are deliberately not tracked.
        Assert.Null(PartsCatalog.Find("psu-700w"));
        Assert.Null(PartsCatalog.Find("psu-1600w"));
        // v3.0: the PSU search query carries the reliable-brand OR group (single-token
        // spellings; the multi-word brands stay local) before the wattage phrase.
        Assert.All(PartsCatalog.PsuSeries, s => Assert.EndsWith("ATX power supply", s.SearchQuery));
        Assert.All(PartsCatalog.PsuSeries, s => Assert.StartsWith("(Corsair", s.SearchQuery));
        Assert.Contains(",EVGA,", PartsCatalog.Find("psu-650w")!.SearchQuery);
        Assert.EndsWith("650W ATX power supply", PartsCatalog.Find("psu-650w")!.SearchQuery);
    }

    [Fact]
    public void Name_Brand_650W_Is_Clean()
    {
        var p = Eval("psu-650w", "Corsair RM650x 650W 80 Plus Gold Fully Modular ATX PSU - tested working", 54.99m, 8.99m);
        Assert.NotNull(p);
        Assert.Equal("", p!.FlagReason);
        Assert.Equal(63.98m, p.Total);   // 54.99 + 8.99
    }

    [Fact]
    public void Every_AllowListed_Brand_Passes()
    {
        foreach (var (pattern, name) in new (string, string)[]
                 {
                     ("Corsair", "Corsair"), ("EVGA SuperNOVA", "EVGA"), ("Seasonic FOCUS", "Seasonic"),
                     ("be quiet! Straight Power", "be quiet!"), ("Thermaltake", "Thermaltake"),
                     ("Cooler Master", "Cooler Master"), ("SilverStone", "SilverStone"),
                     ("FSP", "FSP"), ("XFX", "XFX"), ("NZXT", "NZXT"), ("Antec", "Antec"),
                     ("Phanteks", "Phanteks"), ("Fractal Design", "Fractal"), ("Lian Li", "Lian Li"),
                     ("Super Flower", "Super Flower"), ("Enermax", "Enermax"), ("ASUS ROG", "ASUS"),
                     ("Gigabyte", "Gigabyte"), ("AORUS", "Gigabyte"), ("MSI", "MSI"),
                     ("ARCTIC", "ARCTIC"), ("Rosewill", "Rosewill"),
                 })
        {
            var p = Eval("psu-650w", $"{pattern} 650W ATX power supply tested", 49.99m);
            Assert.NotNull(p);
            Assert.Equal("", p!.FlagReason);
        }
    }

    [Fact]
    public void No_Name_And_Server_Supplies_Are_Rejected()
    {
        // No brand in the title -> reliability gate rejects.
        Assert.Null(Eval("psu-650w", "650W Power Supply ATX - tested working", 24.99m));
        // Server / switch supplies (live corpus).
        Assert.Null(Eval("psu-650w", "Cisco UCSC-PSU-650W V02 650W Power Supply P/N 341-0490-02 A0", 34.99m));
        Assert.Null(Eval("psu-650w", "PS-2651-1-LF UCSC-PSU-650W 650W Server Power Supply CISCO", 29.99m));
        Assert.Null(Eval("psu-650w", "AcBel FSC012 650W 80 Plus Platinum Server Power Supply", 39.99m));
        Assert.Null(Eval("psu-650w", "Dell 650W Power Supply for OptiPlex", 24.99m));
        Assert.Null(Eval("psu-650w", "OMEGA 650ATX Desktop Computer Power Supply (Max 650W)", 14.99m));
        Assert.Null(Eval("psu-650w", "GAMEMAX GP-650 650W Max Power Supply 80 Plus Bronze", 24.99m));
        Assert.Null(Eval("psu-650w", "Chicony CPB09-031A 80 Plus Gold 650W Switching Power Supply", 24.99m));
        Assert.Null(Eval("psu-650w", "Delta Electronics EDPS-645AB 650W JUNIPER Switching Power Supply", 44.99m));
        Assert.Null(Eval("psu-650w", "SuperMicro PWS-651-1R 650Watt Power Supply", 29.99m));
    }

    [Fact]
    public void Wattage_Must_Match_The_Bucket()
    {
        Assert.Null(Eval("psu-850w", "Corsair RM650x 650W 80 Plus Gold", 74.99m));   // 650 in an 850 bucket
        Assert.NotNull(Eval("psu-650w", "Corsair RM650x 650W 80 Plus Gold", 54.99m));
        // No stated wattage -> cannot be attributed.
        Assert.Null(Eval("psu-650w", "Corsair RM series fully modular power supply", 49.99m));
    }

    [Fact]
    public void Modular_Without_Cables_Is_Rejected()
    {
        Assert.Null(Eval("psu-650w", "Corsair RM650x 650W fully modular - no cables included", 34.99m));
        Assert.Null(Eval("psu-650w", "EVGA 650 GQ modular, cables not included", 29.99m));
        Assert.Null(Eval("psu-750w", "Seasonic FOCUS GX-750 modular without cables", 39.99m));
        // With cables (or non-modular) is fine.
        Assert.NotNull(Eval("psu-650w", "Corsair RM650x 650W fully modular with cables", 54.99m));
        Assert.NotNull(Eval("psu-650w", "Corsair CX650 650W non modular ATX PSU", 39.99m));
    }

    [Fact]
    public void Cables_And_Accessory_Products_Are_Rejected()
    {
        Assert.Null(Eval("psu-650w", "Corsair modular cable kit for RM650x Type 4", 24.99m));
        Assert.Null(Eval("psu-650w", "Corsair RM650x replacement fan 120mm", 12.99m));
        Assert.Null(Eval("psu-650w", "PSU cables only - Corsair Type 3 24-pin + PCIe", 19.99m));
        Assert.Null(Eval("psu-650w", "Corsair RM650x dust cover grill", 9.99m));
    }

    [Fact]
    public void Dead_And_Untested_Units_Are_Rejected()
    {
        Assert.Null(Eval("psu-650w", "Corsair RM650x 650W - for parts, blown fuse", 14.99m));
        Assert.Null(Eval("psu-650w", "Corsair RM650x 650W untested, sold as-is", 24.99m));
        Assert.Null(Eval("psu-650w", "EVGA 650 BQ 650W - powers on but fan dead", 19.99m));
        // "Tested working" is the norm.
        Assert.NotNull(Eval("psu-650w", "Corsair RM650x 650W tested working", 54.99m));
    }

    [Fact]
    public void Non_Atx_Form_Factors_Are_Rejected()
    {
        Assert.Null(Eval("psu-750w", "Corsair SF750 750W SFX power supply", 89.99m));
        Assert.Null(Eval("psu-650w", "Dell 650W TFX power supply", 24.99m));
        Assert.Null(Eval("psu-1000w", "HP 1000W redundant server PSU 1U", 59.99m));
        // Unstated form factor (most listings) passes.
        Assert.NotNull(Eval("psu-750w", "Corsair RM750x 750W 80 Plus Gold", 64.99m));
    }

    [Fact]
    public void Multi_Packs_Are_Rejected()
    {
        Assert.Null(Eval("psu-650w", "2x Corsair RM650x 650W PSUs lot", 99.99m));
        Assert.Null(Eval("psu-650w", "Lot of 2 EVGA 650W power supplies", 79.99m));
    }

    [Fact]
    public void Scam_Prices_Are_Rejected()
    {
        // $3 for a name-brand 650W unit is not a real data point.
        var p = Eval("psu-650w", "Corsair RM650x 650W tested working", 3.00m);
        Assert.NotNull(p);
        Assert.NotNull(p!.RejectReason);
        // ...and neither is a $900 one.
        var q = Eval("psu-650w", "Corsair RM650x 650W tested working", 900.00m);
        Assert.NotNull(q);
        Assert.NotNull(q!.RejectReason);
    }

    [Fact]
    public void Multi_Wattage_DropDown_Listings_Become_Variation_Candidates()
    {
        var p = Eval("psu-650w", "Corsair RMx Series 650W 750W 850W - choose your wattage", 74.99m);
        Assert.NotNull(p);
        Assert.Equal(0, p!.CapacityGb);
        Assert.Contains("multi-wattage", p.FlagReason);

        // A variant label ("750W") attributes the selection with its own price.
        var l = L("Corsair RMx Series 650W 750W 850W - choose your wattage", 89.99m);
        l.VariantLabel = "750W";
        l.IsVariant = true;
        var vp = _filter.Evaluate(S("psu-750w"), l, null);
        Assert.NotNull(vp);
        Assert.Equal(89.99m, vp!.Total);
    }

    [Fact]
    public void Unknown_Shipping_Is_Visible_Not_Flagged()
    {
        // v3.0: unknown shipping is no longer a review-queue flag - the listing is
        // clean and visible; ScanService keeps it out of the price statistics.
        var p = _filter.Evaluate(S("psu-650w"),
            L("Corsair RM650x 650W tested working", 54.99m, null), null);
        Assert.NotNull(p);
        Assert.Equal("", p!.RejectReason ?? "");
        Assert.Equal("", p.FlagReason);
        Assert.True(p.Candidate.ShippingUnknown);
    }

    [Fact]
    public void Server_Psu_Categories_Are_Rejected()
    {
        Assert.Null(Eval("psu-650w", "Cisco UCSC-PSU-650W 650W Power Supply", 34.99m,
            category: "Server Power Supplies | Enterprise Networking, Servers"));
        var ok = Eval("psu-650w", "Corsair RM650x 650W tested working", 54.99m,
            category: "Computers/Tablets & Networking|Computer Components & Parts|Power Supplies");
        Assert.NotNull(ok);
    }
}
