using System;
using System.Collections.Generic;
using System.Linq;
using SLoP.Core;
using Xunit;

namespace SLoP.Tests;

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
        string condition = "Used", string currency = "USD", int? fbScore = null, double? fbPct = null,
        string category = "", string? conditionId = null)
        => new()
        {
            ItemId = Guid.NewGuid().ToString(),
            Title = title,
            Url = "https://www.ebay.com/itm/123",
            Price = price,
            Shipping = ship,
            Condition = condition,
            // eBay pairs each localized display string with its id; the helper mirrors
            // that so the conditionId path (the v1.7 authority) is exercised.
            ConditionId = conditionId ?? condition.ToLowerInvariant() switch
            {
                "used" => "3000",
                "for parts or not working" => "7000",
                "new" => "1000",
                "seller refurbished" => "2500",
                _ => "3000",
            },
            Currency = currency,
            Seller = "seller",
            SellerFeedbackScore = fbScore,
            SellerFeedbackPct = fbPct,
            PrimaryCategory = category,
            CardCount = ListingFilter.DetectCardCount(title),
        };

    private static GpuModel M(string id) => Catalog.Find(id)!;

    private (string? reject, string flags) Eval(GpuModel m, ListingCandidate l, decimal? market = null)
    {
        var reject = _filter.Evaluate(m, l, market);
        return (reject, l.FlagReason);
    }

    // =====================================================================
    // HARD REJECTS - certain junk
    // =====================================================================

    [Theory]
    [InlineData("NVIDIA GeForce RTX 3080 Gaming Trio X - BROKEN FOR PARTS", 80)]
    [InlineData("RTX 3080 backplate only", 15)]
    [InlineData("RTX 3080 bracket and backplate", 18)]
    [InlineData("Copper backplate for RTX 3080 Ventus", 35)]
    [InlineData("RTX 3080 box only, empty original box", 25)]
    [InlineData("RTX 3080 original retail box (no card)", 25)]
    [InlineData("RTX 3080 waterblock for EK loop", 89)]
    [InlineData("EK water block for RTX 3080 - copper nickel", 95)]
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
    [InlineData("NVIDIA RTX 3080 thermal throttling and shuts down", 230)]
    [InlineData("RTX 3080 PCB only, no cooler", 130)]
    [InlineData("RTX 3080 keychain 3D printed mini replica", 12)]
    [InlineData("RTX 3080 mouse pad gaming XXL desk mat", 14)]
    [InlineData("RTX 3080 sticker decal vinyl skin", 8)]
    [InlineData("RTX 3080 anti-sag support bracket GPU stand", 18)]
    [InlineData("12VHPWR power cable for RTX 3080 4090 braided", 22)]
    [InlineData("RTX 3080 thermal pad set replacement", 16)]
    [InlineData("NVIDIA RTX 3080 digital code instant delivery", 30)]
    [InlineData("RTX 3080 gift card promo voucher", 45)]
    [InlineData("GPU repair service - RTX 3080 reballing service", 60)]
    [InlineData("CMP 30HX mining card 6GB", 75)]
    [InlineData("NVIDIA P106-100 mining GPU 6GB (GTX 1060 chip)", 55)]
    [InlineData("RTX 3080 test card display dummy fake model", 20)]
    public void Certain_Junk_Is_Rejected(string title, decimal price)
    {
        var (reject, _) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"), title, price));
        Assert.NotNull(reject);
    }

    [Theory]
    [InlineData("Gaming PC RTX 3080 i7-12700F 32GB DDR4 1TB SSD", 950)]
    [InlineData("Custom gaming desktop with RTX 3080, Ryzen 7 5800X", 900)]
    [InlineData("Prebuilt gaming PC - RTX 3080, i9, watercooled", 1200)]
    [InlineData("RTX 3080 full system build, complete with case and PSU", 800)]
    [InlineData("Gaming rig with RTX 3080 and monitor, keyboard included", 750)]
    [InlineData("Desktop PC bundle: RTX 3080 + i5 12400F + B660 motherboard", 700)]
    [InlineData("RTX 3080 bundled with Corsair RM850x PSU", 480)]
    [InlineData("Workstation computer RTX 3080 64GB ECC", 1400)]
    public void Whole_PCs_And_Bundles_Are_Rejected(string title, decimal price)
    {
        var (reject, _) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"), title, price));
        Assert.NotNull(reject);
    }

    [Theory]
    [InlineData("RTX 3080, pulled from my gaming PC - tested working", 410)]
    [InlineData("EVGA RTX 3080 FTW3 - pulled from working system", 425)]
    [InlineData("MSI RTX 3080 Ventus - removed from a gaming PC, works", 405)]
    [InlineData("RTX 3080 taken out of my son's desktop, upgraded", 415)]
    [InlineData("ASUS RTX 3080 TUF - out of a working Dell desktop", 420)]
    [InlineData("RTX 3080 pulled from working system, repasted and cleaned", 430)]
    public void Pulled_From_PC_Listings_Are_Not_Pc_Bundles(string title, decimal price)
    {
        var (reject, flags) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"), title, price));
        Assert.Null(reject);
        Assert.Equal("", flags);
    }

    [Theory]
    [InlineData("GTX 1070 vs RTX 3080 - gaming benchmark comparison", 300)]
    [InlineData("RTX 3070 or RTX 3080, pick one - estate sale", 450)]
    [InlineData("NVIDIA RTX 3080 + RTX 3090 combo deal both working", 900)]
    [InlineData("Radeon RX 6800 XT (faster than RTX 3080) - Sapphire", 430)]
    [InlineData("Upgrade your GTX 1080 to this RTX 2080 Super today", 350)]
    public void Other_Model_Leading_Or_Bundle_Is_Rejected(string title, decimal price)
    {
        // For the 3080 target these titles describe a different card / a choice lot.
        var (reject, _) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"), title, price));
        Assert.NotNull(reject);
    }

    [Fact]
    public void Comparison_Title_With_Target_Leading_Is_Flagged_Not_Rejected()
    {
        // Target leads; comparison mention later -> review queue (visible, not counted).
        var (reject, flags) = Eval(M("gtx-1060-6gb"), L(M("gtx-1060-6gb"),
            "GTX 1060 6GB vs GTX 1660 Super - which should you buy?", 200));
        Assert.Null(reject);
        Assert.Contains("mentions", flags);
    }

    [Fact]
    public void Choice_Lot_Leading_With_Smaller_Card_Is_Rejected()
    {
        var (reject, _) = Eval(M("rx-580-8gb"), L(M("rx-580-8gb"),
            "RX 570 8GB / RX 580 8GB choose one price is per card", 100));
        Assert.NotNull(reject);
    }

    [Fact]
    public void Upgrade_Context_Never_Rejects_Or_Flags()
    {
        var (reject, flags) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "Selling my RTX 3080, upgraded from a 3070 - clean card", 415, 0));
        Assert.Null(reject);
        Assert.Equal("", flags);
    }

    // =====================================================================
    // CLEAN - real listings that must NEVER be blocked (zero false positives)
    // =====================================================================

    [Theory]
    [InlineData("MSI GeForce RTX 3080 Ventus 3X 10G OC - tested, works great", 419.99, 12.99)]
    [InlineData("NVIDIA GEFORCE RTX 3080 FOUNDERS EDITION", 410, 0)]
    [InlineData("EVGA RTX 3080 FTW3 Ultra Gaming - pulled from working system", 425, 14.50)]
    [InlineData("Zotac RTX 3080 Trinity - no box, no issues, zero problems", 400, 0)]
    [InlineData("Gigabyte RTX 3080 Gaming OC 10GB - no issues, no mining, repasted", 389, 20)]
    [InlineData("ASUS TUF RTX 3080 10GB - no artifacts, minor coil whine", 399, 0)]
    [InlineData("MSI RTX 3080 SUPRIM X 10G LHR", 435, 15)]
    [InlineData("RTX 3080 10GB graphics card, VRAM 10 GB GDDR6X", 405, 10)]
    [InlineData("RTX 3080 in original box with all accessories", 440, 0)]
    [InlineData("NVIDIA RTX 3080 Founders Edition - complete with box", 445, 12)]
    [InlineData("RTX 3080 - perfect for a new PC build, amazing card", 420, 0)]
    [InlineData("MSI RTX 3080 Gaming Z Trio - great in any system", 418, 10)]
    [InlineData("Gigabyte RTX 3080 Vision OC - white, desktop GPU, works flawlessly", 430, 0)]
    [InlineData("Selling my RTX 3080, upgraded from a 3070 - clean card", 415, 0)]
    [InlineData("RTX 3080 10GB - not a 3080 Ti, not LHR, standard edition", 412, 8)]
    [InlineData("EVGA RTX 3080 XC3 Ultra gaming - 100 MH/s Ethereum miner", 395, 0)]
    [InlineData("ASUS ROG Strix RTX 3080 OC - RGB backplate preinstalled, works", 435, 0)]
    [InlineData("RTX 3080 with ARGB backplate and original box", 428, 0)]
    [InlineData("Zotac RTX 3080 AMP Holo - VR ready, runs cool", 410, 0)]
    [InlineData("NVIDIA RTX 3080 FE - like new, barely used, adult owned", 450, 0)]
    public void Good_Used_Listings_Pass_Clean(string title, decimal price, decimal ship)
    {
        var (reject, flags) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"), title, price, ship));
        Assert.Null(reject);
        Assert.Equal("", flags);
    }

    [Theory]
    [InlineData("Sapphire Nitro+ RX 580 8GB - tested, works perfectly", 95, 10)]
    [InlineData("MSI Radeon RX 580 8GB Gaming X - with original box", 105, 0)]
    [InlineData("XFX RX 580 8GB GTS Black Edition - great condition", 88, 12)]
    [InlineData("PowerColor Red Devil RX 580 8GB - pulled from working rig", 92, 0)]
    [InlineData("Gigabyte RX 580 8GB Gaming - flashed back to stock BIOS", 90, 0)]
    [InlineData("ASUS RX 580 8GB ROG Strix - RGB, back to stock, no mining", 99, 0)]
    public void Rx580_Good_Listings_Pass_Clean(string title, decimal price, decimal ship)
    {
        var (reject, flags) = Eval(M("rx-580-8gb"), L(M("rx-580-8gb"), title, price, ship));
        Assert.Null(reject);
        Assert.Equal("", flags);
    }

    [Theory]
    [InlineData("EVGA GTX 1060 6GB SSC - tested, works great", 110, 0)]
    [InlineData("MSI GTX 1060 6GB Gaming X - excellent condition", 120, 8)]
    [InlineData("ASUS GTX 1060 6GB Dual - pulled from my PC, works", 105, 0)]
    [InlineData("Zotac GTX 1060 6GB Amp Edition with box", 118, 10)]
    [InlineData("Gigabyte GTX 1060 6GB Windforce OC - clean, no mining", 112, 0)]
    public void Gtx1060_Good_Listings_Pass_Clean(string title, decimal price, decimal ship)
    {
        var (reject, flags) = Eval(M("gtx-1060-6gb"), L(M("gtx-1060-6gb"), title, price, ship));
        Assert.Null(reject);
        Assert.Equal("", flags);
    }

    [Fact]
    public void Ti_And_Super_Variants_Do_Not_False_Flag()
    {
        // Matching the 3080 Ti must not flag "mentions 3080" (overlapping mentions are one reference).
        var (reject, flags) = Eval(M("rtx-3080-ti"), L(M("rtx-3080-ti"),
            "EVGA RTX 3080 Ti FTW3 Ultra - tested working", 650, 15));
        Assert.Null(reject);
        Assert.Equal("", flags);

        var (r2, f2) = Eval(Catalog.Find("gtx-1660-super")!, L(Catalog.Find("gtx-1660-super")!,
            "MSI GTX 1660 Super Gaming X - works great", 180, 0));
        Assert.Null(r2);
        Assert.Equal("", f2);
    }

    // =====================================================================
    // FLAG TIER - suspicious but possibly real: visible in review queue, never counted
    // =====================================================================

    [Theory]
    [InlineData("MSI RTX 3080 Ventus 3X 10G OC - UNTESTED, sold as-is", 199)]
    [InlineData("RTX 3080 untested pull, no returns", 190)]
    [InlineData("NVIDIA RTX 3080 Founders Edition as-is", 260)]
    [InlineData("Watercooled RTX 3080 with custom loop, works", 380)]
    [InlineData("RTX 3080 cooler fans spin, selling after upgrade, has screws", 300)]
    [InlineData("Gigabyte RTX 3080 Gaming OC 10GB - used for mining 1 year, repasted", 389)]
    public void Suspicious_Listings_Are_Flagged_Not_Rejected(string title, decimal price)
    {
        var (reject, flags) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"), title, price));
        Assert.Null(reject);
        Assert.NotEqual("", flags);
    }

    [Fact]
    public void Below_Scam_Floor_Is_Flagged_For_Review_Not_Hidden()
    {
        // 3080 MSRP floor = 10% of $499 = $49.98 -> a $44 total listing is flagged, visible
        var (reject, flags) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 40, 4));
        Assert.Null(reject);
        Assert.Contains("scam floor", flags);

        // A $5 580 is junk-tier pricing: flagged, not silently dropped
        var (r2, f2) = Eval(M("rx-580-8gb"), L(M("rx-580-8gb"), "Sapphire RX 580 8GB Pulse", 5, 0));
        Assert.Null(r2);
        Assert.NotEqual("", f2);
    }

    [Fact]
    public void Deep_Discount_Vs_Market_Median_Is_Flagged()
    {
        // Market median $420; a $140 "3080" (33%) is flagged as too-good-to-be-true.
        var (reject, flags) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 140, 0), market: 420m);
        Assert.Null(reject);
        Assert.Contains("market median", flags);

        // A $330 listing (79% of median) is a plausible real deal: clean.
        var (r2, f2) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 330, 0), market: 420m);
        Assert.Null(r2);
        Assert.Equal("", f2);
    }

    [Fact]
    public void Seller_Judged_By_Positive_Percentage_Only()
    {
        // v1.7: the feedback SCORE is not a quality signal - a personal seller with
        // 1-2 sales is perfectly fine (eBay buyer protection), so no flag at all.
        var (reject, flags) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 410, 0, fbScore: 1));
        Assert.Null(reject);
        Assert.Equal("", flags);

        // Zero feedback also stays clean - the deal stays visible either way.
        var (r1, f1) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 410, 0, fbScore: 0));
        Assert.Null(r1);
        Assert.Equal("", f1);

        // v6.4 owner spec: the used-parts norm is 90%+ - 87.2% is a bad-review
        // seller now and gets flagged (visible in the review queue, never hidden).
        var (r2, f2) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 410, 0, fbScore: 3, fbPct: 87.2));
        Assert.Null(r2);
        Assert.Contains("seller feedback 87.2% positive", f2);

        // Above the 90% norm: clean.
        var (r2b, f2b) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 410, 0, fbScore: 3, fbPct: 98.7));
        Assert.Null(r2b);
        Assert.Equal("", f2b);

        // Below the bar: flagged out of the stats (buyers get burned there).
        var (r3, f3) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 410, 0, fbScore: 40, fbPct: 45.0));
        Assert.Null(r3);
        Assert.Contains("seller feedback 45% positive", f3);
    }

    [Fact]
    public void Junk_Ebay_Category_Is_Rejected()
    {
        // Category junk (fans, receivers, LEGO...) is a hard reject in v1.2 - eBay's own
        // category tree is the strongest signal. Odd-but-plausible computer categories pass.
        var (reject, flags) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 410, 0, category: "Video Games & Consoles"));
        Assert.NotNull(reject);
        Assert.Contains("listed under", reject);

        var (r2, f2) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 410, 0, category: "Computer Components & Parts"));
        Assert.Null(r2);
        Assert.Equal("", f2);
    }

    [Fact]
    public void Accessory_Phrasing_Is_Flagged()
    {
        // "for RTX 3080" = almost always an accessory, but flag (not reject) to stay safe.
        var (reject, flags) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "Premium dust cover for MSI RTX 3080 Ventus", 18, 0));
        Assert.Null(reject);
        Assert.Contains("accessory phrasing", flags);

        // "For sale: RTX 3080" must NOT trip the rule.
        var (r2, f2) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "For sale: NVIDIA RTX 3080 Founders Edition", 410, 0));
        Assert.Null(r2);
        Assert.Equal("", f2);
    }

    [Fact]
    public void Refurbished_Condition_Is_Rejected_Not_Used_Tier()
    {
        // v1.7: eBay's conditionId (2500 = Seller refurbished) is the authority -
        // a commercial refurb is not a personal-used card and stays out of the stats.
        var (reject, flags) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 430, 0, condition: "Seller refurbished"));
        Assert.NotNull(reject);
        Assert.Contains("conditionId", reject);

        // Localized Used conditions (French Canadian "D'occasion") count as Used.
        var (r2, f2) = Eval(M("rtx-3080-10gb"), L(M("rtx-3080-10gb"),
            "MSI RTX 3080 Ventus 3X 10G OC", 430, 0, condition: "D'occasion"));
        Assert.Null(r2);
        Assert.Equal("", f2);
    }

    // =====================================================================
    // Conditions / currency / lots
    // =====================================================================

    [Fact]
    public void Non_Used_Conditions_Are_Rejected()
    {
        var parts = L(M("rtx-3080-10gb"), "MSI RTX 3080 Ventus 3X 10G OC", 400, 0, "For parts or not working");
        Assert.NotNull(_filter.Evaluate(M("rtx-3080-10gb"), parts));
        var newBox = L(M("rtx-3080-10gb"), "MSI RTX 3080 Ventus 3X 10G OC", 700, 0, "New");
        Assert.NotNull(_filter.Evaluate(M("rtx-3080-10gb"), newBox));
        var likeNew = L(M("rtx-3080-10gb"), "MSI RTX 3080 Ventus 3X 10G OC", 450, 0, "Used - Like New");
        Assert.Null(_filter.Evaluate(M("rtx-3080-10gb"), likeNew));
        // Used-tier ids with localized display strings pass no matter the language.
        var french = L(M("rtx-3080-10gb"), "MSI RTX 3080 Ventus 3X 10G OC", 450, 0, "D'occasion", conditionId: "3000");
        Assert.Null(_filter.Evaluate(M("rtx-3080-10gb"), french));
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
                     @"broken", @"for parts", @"bracket only", @"box only",
                     @"laptop", @"p10[246]", @"3d printed", @"dummy", @"riser",
                     @"issues?", @"no fans?\b", @"reball|reflow", @"crash", @"throttl",
                     @"\bcmp\b", @"mining contract", @"repair(ing)? service",
                     @"keycap", @"mouse ?-?pad", @"anti[- ]?sag", @"12vhpwr",
                     @"thermal pads?", @"\bdigital\b", @"activation code",
                     @"fans? replacement", @"brackets?\s*(and|&|\+|,)",
                     @"no (vram|memory|gpu core|core|gpu|chip|die|pcb|board", @"without (vram|memory|core|gpu|chip|die|pcb|board)",
                     @"(removed|missing|taken|harvested)", @"\bharvested\b", @"cooler shroud", @"gpu\s+water",
                 })
        {
            Assert.True(joined.Contains(keyword), $"default exclusions missing: {keyword}");
        }
    }

    [Fact]
    public void Legacy_V101_List_Is_Migrated_To_Null()
    {
        var s = new AppSettings { GenericExclusions = ListingFilter.LegacyV101Exclusions.ToList() };
        s.Validate();
        Assert.Null(s.GenericExclusions);
    }

    [Fact]
    public void Custom_Exclusion_List_Is_Preserved()
    {
        // v1.3 semantics: the user's own entries survive (moved to ExtraExclusions so
        // the refreshed defaults apply underneath), stale default entries are dropped.
        var custom = new System.Collections.Generic.List<string> { @"banana", @"watercooled" };
        var s = new AppSettings { GenericExclusions = custom };
        s.Validate();
        Assert.Null(s.GenericExclusions);
        Assert.Equal(2, s.ExtraExclusions.Count);
        Assert.Contains(@"banana", s.ExtraExclusions);
        Assert.Contains(@"watercooled", s.ExtraExclusions);
    }
}
