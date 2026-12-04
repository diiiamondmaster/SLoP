using System;
using System.Linq;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

public class CpuTests
{
    private static readonly CpuCatalog Catalog = CpuCatalog.LoadDefault();
    private readonly CpuListingFilter _filter = new(Catalog, new CpuFilterOptions());

    private static CpuModel M(string id) => Catalog.Find(id) ?? throw new ArgumentException(id);

    private static ListingCandidate L(string title, decimal price, decimal? ship = 0m,
        string condition = "Used", string conditionId = "3000", string category = "") => new()
    {
        ItemId = "c1", Title = title, Price = price, Shipping = ship, Currency = "USD",
        Condition = condition, ConditionId = conditionId, PrimaryCategory = category, Seller = "s",
        SellerFeedbackScore = 500, SellerFeedbackPct = 99.2,
    };

    [Fact]
    public void Catalog_Has_All_Sockets_With_Passmark_Scores()
    {
        // The 11 sockets the user asked for, plus LGA 1151 (v3.2) split into its
        // two generations (v4.0).
        var expected = new[]
        {
            "LGA 1155", "LGA 1150", "LGA 1151 v1", "LGA 1151 v2", "LGA 1200", "LGA 1700", "LGA 1851",
            "LGA 2011 (X79)", "LGA 2011-3 (X99)", "LGA 3647",
            "AM4", "AM5", "sTR4 (X399)",
        };
        foreach (var s in expected)
            Assert.Contains(s, Catalog.Sockets);

        // Every model has both PassMark scores; multi >= 1000 (user spec: nothing under 1k).
        Assert.All(Catalog.Models, m =>
        {
            Assert.True(m.PassmarkMulti >= 1000, $"{m.Name} multi {m.PassmarkMulti}");
            Assert.True(m.PassmarkSingle > 0, $"{m.Name} missing single");
            Assert.False(string.IsNullOrEmpty(m.Socket));
        });

        // The old sockets are capped per user spec (LGA 1155/1150 limited to ~8 models).
        Assert.InRange(Catalog.Models.Count(m => m.Socket == "LGA 1155"), 5, 12);
        Assert.InRange(Catalog.Models.Count(m => m.Socket == "LGA 1150"), 5, 12);
    }

    [Theory]
    [InlineData("cpu-i7-2600k", "Intel Core i7-2600K SR00C 3.40GHz 8MB Quad-Core LGA1155 Desktop Processor")]
    [InlineData("cpu-i7-2600k", "Intel Core i7-2600K @ 3.40GHz CPU Processor")]
    [InlineData("cpu-i5-12400f", "Intel Core i5-12400F 2.50GHz 6 Core 12 Thread LGA 1700")]
    [InlineData("cpu-ryzen-5-3600", "AMD Ryzen 5 3600 6-Core 3.6GHz AM4 Desktop Processor")]
    [InlineData("cpu-ryzen-7-5800x3d", "AMD Ryzen 7 5800X3D 8-Core AM4 CPU")]
    [InlineData("cpu-ryzen-7-7800x3d", "AMD Ryzen 7 7800X3D Raphael AM5 Processor")]
    [InlineData("cpu-e5-2680-v3", "Intel Xeon E5-2680 v3 SR1XP 12C 2.5GHz 120W LGA2011-3 CPU")]
    [InlineData("cpu-e5-2680-v3", "Intel Xeon E5-2680v3 2.5GHz 12 Core 30MB SR1XP CPU")]
    [InlineData("cpu-e5-2680-v3", "Xeon E5-2680 V3 12-Core 2.50GHz CPU Processor")]
    [InlineData("cpu-e5-2670", "Intel Xeon E5-2670 SR0KX 2.60GHz 8 Core LGA 2011 CPU")]
    [InlineData("cpu-gold-6138", "Intel Xeon Gold 6138 2.0GHz 20 Core LGA 3647 CPU Processor")]
    [InlineData("cpu-threadripper-1950x", "AMD Ryzen Threadripper 1950X 16-Core 3.4GHz sTR4 CPU")]
    [InlineData("cpu-threadripper-2990wx", "AMD Threadripper 2990WX 32-Core Processor X399")]
    [InlineData("cpu-ultra-7-265k", "Intel Core Ultra 7 265K LGA 1851 Unlocked Processor")]
    [InlineData("cpu-ryzen-5-7500f", "AMD Ryzen 5 7500F 6-Core AM5 CPU Processor")]
    public void Real_Cpu_Titles_Match_Their_Model(string id, string title)
    {
        Assert.True(Catalog.TitleMatches(M(id), title), $"no match: {title}");
    }

    [Theory]
    [InlineData("cpu-i7-2600k", "Intel Core i7-2600 SR00C 3.40GHz LGA1155")]           // non-K is a different CPU
    [InlineData("cpu-i5-12400f", "Intel Core i5-12400 2.50GHz 6 Core LGA 1700")]        // non-F
    [InlineData("cpu-i5-12400", "Intel Core i5-12400F 6 Core LGA 1700")]                // F
    [InlineData("cpu-ryzen-5-3600", "AMD Ryzen 5 3600X 6-Core Processor")]               // X variant
    [InlineData("cpu-ryzen-7-5800x", "AMD Ryzen 7 5800X3D 8-Core AM4 CPU")]              // X3D variant
    [InlineData("cpu-ryzen-7-5800x", "AMD Ryzen 7 5700X 8-Core AM4")]                    // different number...
    [InlineData("cpu-e5-2680-v3", "Intel Xeon E5-2680 v4 2.4GHz 14 Core X99 CPU")] // v4
    [InlineData("cpu-e5-2680-v4", "Intel Xeon E5-2680 v3 12-Core CPU")]            // v3
    [InlineData("cpu-e5-2670", "Intel Xeon E5-2670 v2 10-Core LGA 2011")]          // v2
    public void Sibling_Variants_Do_Not_Match(string id, string title)
    {
        Assert.False(Catalog.TitleMatches(M(id), title), $"should not match: {title}");
    }

    [Fact]
    public void Versionless_Xeon_Titles_Go_The_V1_Model()
    {
        // Sellers of v3/v4 chips almost always write the version; a bare "E5-2680"
        // title is the v1 chip.
        Assert.True(Catalog.TitleMatches(M("cpu-e5-2680"), "Intel Xeon E5-2680 2.70GHz 8-Core LGA 2011"));
        Assert.False(Catalog.TitleMatches(M("cpu-e5-2680-v3"), "Intel Xeon E5-2680 2.70GHz 8-Core LGA 2011"));
        // ...but socket evidence identifies v3/v4 chips even without the version.
        Assert.True(Catalog.TitleMatches(M("cpu-e5-2680-v3"), "Xeon E5-2680 12-Core 2.50GHz LGA 2011-3"));
    }

    [Fact]
    public void Working_Cpu_Is_Clean()
    {
        var l = L("Intel Core i7-2600K SR00C 3.40GHz LGA1155 Desktop Processor - tested working", 89.99m, 6.99m);
        Assert.Null(_filter.Evaluate(M("cpu-i7-2600k"), l));
        Assert.Equal("", l.FlagReason);
    }

    [Theory]
    [InlineData("cpu-i7-2600k", "Intel Core i7-2600K - FOR PARTS, bent pins")]
    [InlineData("cpu-i7-2600k", "Intel Core i7-2600K engineering sample ES unlocked")]
    [InlineData("cpu-i7-2600k", "Intel Core i7-2600K QS qualification sample")]
    [InlineData("cpu-ryzen-5-3600", "AMD Wraith Stealth Cooler for Ryzen 5 3600 - NO CPU")]
    [InlineData("cpu-ryzen-5-3600", "AMD Ryzen 5 3600 fan only, no processor included")]
    [InlineData("cpu-ryzen-5-3600", "Lot of 2 AMD Ryzen 5 3600 CPUs")]
    [InlineData("cpu-e5-2680-v3", "Pair of Intel Xeon E5-2680 V3 12-Core processors")]
    [InlineData("cpu-i7-2600k", "Dell OptiPlex with i7-2600K gaming PC desktop computer")]
    [InlineData("cpu-i7-2600k", "Intel Core i7-2600K pulled from working laptop")]
    [InlineData("cpu-ryzen-5-3600", "AMD Ryzen 5 3600 untested")]
    [InlineData("cpu-ryzen-5-3600", "AMD Ryzen 5 3600 broken, no display")]
    public void Junk_Listings_Are_Rejected(string id, string title)
    {
        var verdict = _filter.Evaluate(M(id), L(title, 39.99m));
        Assert.NotNull(verdict);
    }

    [Fact]
    public void Engineering_Samples_Are_Rejected_But_Tray_Cpus_Pass()
    {
        // ES/QS are auction-grade sample chips (user spec: none).
        Assert.NotNull(_filter.Evaluate(M("cpu-e5-2680-v3"), L("Intel Xeon E5-2680 v3 ES 12-Core QS CPU", 44.99m)));
        // "OEM tray" packaging is a normal working chip.
        var l = L("Intel Xeon E5-2680 v3 12-Core OEM tray chip LGA 2011-3", 44.99m);
        Assert.Null(_filter.Evaluate(M("cpu-e5-2680-v3"), l));
    }

    [Fact]
    public void Mobile_Chips_Are_Rejected()
    {
        Assert.NotNull(_filter.Evaluate(M("cpu-i7-2600k"), L("Intel Core i7-2670QM 2.2GHz mobile CPU", 29.99m)));
        Assert.NotNull(_filter.Evaluate(M("cpu-i5-12400f"), L("Intel Core i5-12450H laptop processor", 59.99m)));
        Assert.NotNull(_filter.Evaluate(M("cpu-ryzen-5-3600"), L("AMD Ryzen 5 5600H mobile CPU", 79.99m)));
    }

    [Fact]
    public void Condition_Judged_By_Id_With_Localized_Strings()
    {
        var d = L("Intel Core i7-2600K 3.40GHz CPU", 89.99m, condition: "D'occasion");
        Assert.Null(_filter.Evaluate(M("cpu-i7-2600k"), d));
        var parts = L("Intel Core i7-2600K 3.40GHz CPU", 19.99m, conditionId: "7000");
        Assert.NotNull(_filter.Evaluate(M("cpu-i7-2600k"), parts));
    }

    [Fact]
    public void Seller_Judged_By_Percentage_Only()
    {
        // 1-2 sale personal sellers are fine (buyer protection).
        var low = L("Intel Core i7-2600K 3.40GHz CPU - tested working", 89.99m);
        low.SellerFeedbackScore = 1;
        Assert.Null(_filter.Evaluate(M("cpu-i7-2600k"), low));
        Assert.Equal("", low.FlagReason);
        // Under 50% positive stays out of the stats.
        var bad = L("Intel Core i7-2600K 3.40GHz CPU - tested working", 89.99m);
        bad.SellerFeedbackScore = 30;
        bad.SellerFeedbackPct = 45.0;
        Assert.Null(_filter.Evaluate(M("cpu-i7-2600k"), bad));
        Assert.Contains("seller feedback 45% positive", bad.FlagReason);
    }

    [Fact]
    public void Multi_Model_Pick_List_Detection()
    {
        // The classic pick-list title names several models -> its price is only the
        // cheapest selection and can never be attributed to one model.
        var title = "Intel Core i5-2500K i5-2550K i5-3570K i7-2600K i7-2700K i7-3770K CPU Processor";
        var matched = Catalog.Models.Count(m => m.IncludeRegex is { Length: > 0 } && m.IncludeRegex.Any(r => r.IsMatch(title)));
        Assert.True(matched > 1, $"pick-list matched {matched} models");

        // A single-model title matches exactly one model.
        var single = "Intel Core i7-2600K SR00C 3.40GHz LGA1155 Desktop Processor";
        var one = Catalog.Models.Count(m => m.IncludeRegex is { Length: > 0 } && m.IncludeRegex.Any(r => r.IsMatch(single)));
        Assert.Equal(1, one);
    }

    [Fact]
    public void Variant_Label_Matches_The_Selection_Model()
    {
        // Expanded pick-list selection: the `model` aspect is the match text.
        var l = L("Intel Core i5-2500K i5-3570K i7-2600K i7-2700K i7-3770K LGA 1155 CPU Processor", 46.99m);
        l.VariantLabel = "i7-2600K";
        l.IsVariant = true;
        Assert.Null(_filter.Evaluate(M("cpu-i7-2600k"), l));
        // ...and a different model's variant does not match.
        var other = L("Intel Core i5-2500K i5-3570K i7-2600K CPU Processor", 20.99m);
        other.VariantLabel = "i5-2500K";
        other.IsVariant = true;
        Assert.NotNull(_filter.Evaluate(M("cpu-i7-2600k"), other));
    }

    [Fact]
    public void Lot_Count_Detection()
    {
        Assert.Equal(2, ScanService.DetectCpuCount("Pair of Intel Xeon E5-2680 V3 processors"));
        Assert.Equal(2, ScanService.DetectCpuCount("2x Intel Xeon E5-2680 v3 12-Core CPU"));
        Assert.Equal(3, ScanService.DetectCpuCount("Lot of 3 AMD Ryzen 5 3600 CPUs"));
        Assert.Equal(1, ScanService.DetectCpuCount("Intel Core i7-2600K SR00C quad-core CPU"));
        // "2x 3600" in a title of a single-CPU listing with 2 fans is not a lot of CPUs.
        Assert.Equal(1, ScanService.DetectCpuCount("AMD Ryzen 5 3600 with 2x cooling fans"));
    }

    [Fact]
    public void VerifyCpuItemDetails_Category_Gate()
    {
        Assert.Null(ScanService.VerifyCpuItemDetails("CPUs/Processors"));
        Assert.Null(ScanService.VerifyCpuItemDetails("Server CPUs/Processors"));
        Assert.Null(ScanService.VerifyCpuItemDetails(""));   // unknown never rejects
        Assert.NotNull(ScanService.VerifyCpuItemDetails("CPU Fans & Heat Sinks"));
        Assert.NotNull(ScanService.VerifyCpuItemDetails("Motherboards"));
        Assert.NotNull(ScanService.VerifyCpuItemDetails("Memory (RAM)"));
    }

    [Fact]
    public void Price_To_Performance_Metrics()
    {
        var m = M("cpu-ryzen-7-7800x3d");
        Assert.Equal(m.PassmarkMulti / 350.0, m.MultiPerDollar(350.0), 5);
        Assert.Equal(m.PassmarkSingle / 350.0, m.SinglePerDollar(350.0), 5);
    }
}
