using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GPUScout.Core;
using Xunit;
using Xunit.Abstractions;

namespace GPUScout.Tests;

// ================================ catalog ================================

public class PartsCatalogTests
{
    [Fact]
    public void Catalog_Has_Expected_Series_Counts()
    {
        // DDR3 5 + DDR3 ECC 4 + DDR4 8 + DDR4 ECC 5 + DDR5 9 = 31 RAM series
        Assert.Equal(31, PartsCatalog.RamSeries.Count());
        // HDD 6 + SATA SSD 4 + Gen3 4 + Gen4 4 + Gen5 3 + M.2 SATA 4 = 25 drive series
        // (256GB tiers everywhere except Gen5 - no 256GB Gen5 product exists).
        Assert.Equal(25, PartsCatalog.DriveSeries.Count());
        Assert.Equal(56, PartsCatalog.All.Count);
        Assert.Equal(PartsCatalog.All.Count, PartsCatalog.All.Select(s => s.Id).Distinct().Count());
    }

    [Fact]
    public void Ssd_Families_Track_The_256Gb_Tier()
    {
        Assert.Equal("256GB SATA SSD", PartsCatalog.Find("drv-sata-ssd-256gb")!.SearchQuery);
        Assert.Equal("256GB NVMe SSD", PartsCatalog.Find("drv-nvme3-256gb")!.SearchQuery);
        Assert.Equal("256GB NVMe Gen4", PartsCatalog.Find("drv-nvme4-256gb")!.SearchQuery);
        Assert.Equal("256GB M.2 SATA SSD", PartsCatalog.Find("drv-m2-sata-256gb")!.SearchQuery);
        Assert.Null(PartsCatalog.Find("drv-nvme5-256gb"));   // no such product tier
        // 240 and 256GB drives both land in the 256GB bucket.
        Assert.True(PartsCatalog.CapacityMatches(256, 240));
        Assert.True(PartsCatalog.CapacityMatches(256, 256));
        Assert.False(PartsCatalog.CapacityMatches(256, 512));
    }

    [Fact]
    public void PerTb_Converts_For_Display()
    {
        // $1.85/GB -> $1,850/TB (1 TB = 1000 GB storage convention).
        Assert.Equal(1850, PartsCatalog.PerTb(1.85), 0);
        Assert.Equal(55, PartsCatalog.PerTb(0.055), 0);
    }

    [Fact]
    public void Ram_Series_Queries_Are_Sensible()
    {
        Assert.Equal("DDR4 3200", PartsCatalog.Find("ram-ddr4-3200")!.SearchQuery);
        Assert.Equal("DDR3 1600 ECC registered", PartsCatalog.Find("ram-ddr3-ecc-1600")!.SearchQuery);
        Assert.Equal("DDR4 3200 ECC RDIMM", PartsCatalog.Find("ram-ddr4-ecc-3200")!.SearchQuery);
        Assert.Equal("DDR5 6000", PartsCatalog.Find("ram-ddr5-6000")!.SearchQuery);
    }

    [Fact]
    public void Drive_Series_Queries_And_Buckets()
    {
        Assert.Equal("2TB SATA hard drive", PartsCatalog.Find("drv-hdd-2tb")!.SearchQuery);
        Assert.Equal("1TB SATA SSD", PartsCatalog.Find("drv-sata-ssd-1tb")!.SearchQuery);
        Assert.Equal("1TB NVMe Gen4", PartsCatalog.Find("drv-nvme4-1tb")!.SearchQuery);
        Assert.Equal("1TB NVMe Gen5", PartsCatalog.Find("drv-nvme5-1tb")!.SearchQuery);
        Assert.Equal("512GB M.2 SATA SSD", PartsCatalog.Find("drv-m2-sata-512gb")!.SearchQuery);
        // 480/500/512GB all match the 512GB bucket; 960/1000/1024GB the 1TB bucket.
        Assert.True(PartsCatalog.CapacityMatches(512, 480));
        Assert.True(PartsCatalog.CapacityMatches(512, 500));
        Assert.True(PartsCatalog.CapacityMatches(512, 512));
        Assert.False(PartsCatalog.CapacityMatches(512, 256));
        Assert.True(PartsCatalog.CapacityMatches(1000, 1024));
        Assert.True(PartsCatalog.CapacityMatches(2000, 2048));
        Assert.False(PartsCatalog.CapacityMatches(2000, 1000));
    }

    [Fact]
    public void AdjustedPerGb_Weights_Speed_By_Family()
    {
        var ddr4 = PartsCatalog.RamType("ddr4")!;
        // DDR4: base 2133, weight 5%: 3600 vs 2133 = +68.8% speed -> 3.44% value bonus.
        var slow = PartsCatalog.AdjustedPerGb(ddr4, 2133, 2.00);
        var fast = PartsCatalog.AdjustedPerGb(ddr4, 3600, 2.00);
        Assert.Equal(2.00, slow, 5);
        Assert.True(fast < slow);
        Assert.InRange(slow - fast, 0.03, 0.08);

        var ddr5 = PartsCatalog.RamType("ddr5")!;
        // DDR5 weight (7.5%) is heavier than DDR3's (2.5%) for the same relative jump.
        var ddr3 = PartsCatalog.RamType("ddr3")!;
        // 7200 vs base 4800 = +50% speed -> 3.75% value bonus: a $2.075/GB 7200 kit
        // ranks as if it cost $2.00/GB.
        var adj = PartsCatalog.AdjustedPerGb(ddr5, 7200, 2.075);
        Assert.Equal(2.0, adj, 5);
        Assert.True(PartsCatalog.AdjustedPerGb(ddr3, 1600, 1.0) > PartsCatalog.AdjustedPerGb(ddr3, 2133, 1.0));
    }
}

// ================================ RAM parser ================================

public class RamParserTests
{
    private static RamParse P(string title) => PartListingParser.ParseRam(title);

    [Fact]
    public void Parses_Simple_Single_Stick()
    {
        var p = P("SK hynix 4GB DDR4-3200 1Rx16 Laptop SO-DIMM HMA851S6DJR6N-XN");
        Assert.Equal(4, p.DdrGeneration);
        Assert.Equal(3200, p.SpeedMt);
        Assert.Equal(4, p.TotalGb);
        Assert.Equal(1, p.Sticks);
        Assert.False(p.RegisteredEcc);
    }

    [Fact]
    public void Parses_Kit_Totals_Over_PerStick_Tokens()
    {
        var p = P("Corsair Vengeance LPX DDR4 DIMM 8GB (2x4GB) 2400MHz Memory RAM");
        Assert.Equal(8, p.TotalGb);
        Assert.Equal(2, p.Sticks);
        Assert.Equal(2400, p.SpeedMt);

        var q = P("Samsung 4GB (4x1GB) RAM DDR4 3200MHz M471A5244CB0");
        Assert.Equal(4, q.TotalGb);
        Assert.Equal(4, q.Sticks);

        var r = P("TEAMGROUP T-Force Vulcan 16GB (1x16GB) RAM DDR5 6000MHz FLRD516G6000HC38ABK");
        Assert.Equal(16, r.TotalGb);
        Assert.Equal(1, r.Sticks);
        Assert.Equal(5, r.DdrGeneration);
        Assert.Equal(6000, r.SpeedMt);
    }

    [Fact]
    public void Parses_Kit_Without_Explicit_Total()
    {
        var p = P("2x 8GB Micron DDR4-3200 SODIMM 16GB Kit Laptop RAM PC4-25600");
        Assert.Equal(16, p.TotalGb);
        Assert.Equal(2, p.Sticks);
        var q = P("[Lot of 2] ADATA XPG 8GB DDR4-2400 CL16 AX4U240038G16-BSZ 16GB Kit");
        Assert.Equal(16, q.TotalGb);
        Assert.Equal(2, q.Sticks);
    }

    [Fact]
    public void Parses_Lot_Of_Three_As_Unsupported()
    {
        var p = P("24GB Kit Lot Of 3 8GB Micron DDR3-1600 PC3-12800U UDIMM Desktop MT16JTF1G64AZ");
        Assert.Equal(24, p.TotalGb);
        Assert.True(p.SticksUnsupported);
    }

    [Fact]
    public void Parses_Server_Registered_Ecc()
    {
        var p = P("Samsung 8GB DDR3L-1600 PC3L-12800R 2Rx4 ECC Registered Server RAM RDIMM");
        Assert.Equal(3, p.DdrGeneration);
        Assert.True(p.RegisteredEcc);
        Assert.True(p.EccMentioned);
        Assert.Equal(1600, p.SpeedMt);

        var q = P("Kingston KSM32RS8/8MRR 8GB DDR4-3200 ECC RDIMM Registered Server RAM 1Rx8");
        Assert.Equal(4, q.DdrGeneration);
        Assert.True(q.RegisteredEcc);
        Assert.Equal(3200, q.SpeedMt);
    }

    [Fact]
    public void NonECC_Wording_Does_Not_Count_As_Ecc()
    {
        var p = P("Samsung 4GB DDR4 PC4-3200AA Non-ECC 288pin M378A5244CB0-CWE");
        Assert.False(p.EccMentioned);
        Assert.False(p.RegisteredEcc);
    }

    [Fact]
    public void Pc_Token_Speeds_Snap_To_Standard()
    {
        Assert.Equal(1600, P("Hynix 4GB DDR3 PC3-12800 Desktop Ram").SpeedMt);       // 12800/8 = 1600
        Assert.Equal(1333, P("4GB PC3-10600 DDR3").SpeedMt);                          // 10600/8 = 1325 -> 1333
        Assert.Equal(2666, P("Timetec 16GB KIT (2x8GB) DDR4 2666MHz (PC4-2666V) PC4-21300 SODIMM").SpeedMt);
        Assert.Equal(6000, P("Klevv Fit V 16GB DDR5 6000 PC5 48000 Memory Ram").SpeedMt);
        Assert.Equal(6000, P("1x16GB Patriot Viper DDR5 PC5-6000 Desktop RAM").SpeedMt);
        Assert.Equal(3200, P("Micron 8GB DDR4-25600 ECC UDIMM Memory").SpeedMt);      // wide form /8
    }

    [Fact]
    public void Conflicting_Speeds_Are_Ambiguous()
    {
        // Real listing: seller wrote DDR5-6000 but the PC5-57600 token means 7200.
        var p = P("G. SKILL Trident Z5 RGB 32GB PC5-57600 DDR5-6000 Memory");
        Assert.True(p.SpeedAmbiguous);
    }

    [Fact]
    public void Wrong_Generations_Are_Flagged()
    {
        Assert.True(P("Kingston 2GB DDR2 800 PC2-6400 Desktop RAM").WrongGeneration);
        Assert.True(P("8GB LPDDR4 module soldered").WrongGeneration);
        Assert.Equal(0, P("DELL 3147 RAM 4 GB 1RXB Service tag").DdrGeneration);
    }
}

// ================================ drive parser ================================

public class DriveParserTests
{
    private static DriveParse D(string title) => PartListingParser.ParseDrive(title);

    [Fact]
    public void Parses_Gen_From_Explicit_Tokens()
    {
        Assert.Equal(4, D("KingSpec XG 7000 2TB M.2 2280 PCIe Gen4 SSD").PcieGen);
        Assert.Equal(4, D("Crucial P5 Plus 1TB PCIe 4.0 x4 NVMe SSD").PcieGen);
        Assert.Equal(5, D("Crucial T700 2TB PCIe Gen5 NVMe M.2 SSD").PcieGen);
        Assert.Equal(3, D("WD Green SN350 1TB NVMe Gen3 M.2 SSD").PcieGen);
    }

    [Fact]
    public void Parses_Gen_From_Known_Models()
    {
        Assert.Equal(4, D("Samsung 980 PRO 1TB NVMe M.2 2280 SSD").ModelGen);
        Assert.Equal(4, D("WD_Black SN850X NVMe SSD 1TB").ModelGen);
        Assert.Equal(4, D("Samsung 990 PRO 1TB NVMe SSD").ModelGen);
        Assert.Equal(3, D("Samsung PM981 256GB M.2 PCIe NVMe SSD").ModelGen);
        Assert.Equal(3, D("Crucial P3 Plus 1TB NVMe M.2 SSD").ModelGen);   // P3 Plus is Gen3!
        Assert.Equal(3, D("Intel 660p 1TB M.2 NVMe SSD").ModelGen);
        Assert.Equal(0, D("KingSpec XG 7000 2TB M.2 2280 PCIe Gen4 SSD").ModelGen); // explicit token anyway
    }

    [Fact]
    public void Gen_Tokens_Beat_Model_Table()
    {
        var d = D("WD SN770 1TB NVMe Gen3 SSD");
        Assert.Equal(3, d.PcieGen);   // token says 3, model says 4 -> explicit token wins at the filter
    }

    [Fact]
    public void Detects_Interfaces()
    {
        Assert.True(D("Seagate ST1000DM003 1TB 3.5\" SATA HDD 7200RPM").IsHdd);
        Assert.False(D("Seagate ST1000DM003 1TB 3.5\" SATA HDD 7200RPM").IsSsd);
        Assert.True(D("Samsung 850 EVO 250GB SSD SATA III 2.5\"").IsSsd);
        Assert.True(D("Samsung 850 EVO 250GB SSD SATA III 2.5\"").IsSata);
        Assert.False(D("Samsung 850 EVO 250GB SSD SATA III 2.5\"").IsNvme);
        Assert.True(D("Dell 0WX4N 256GB SATA M.2 2280 SSD").IsM2Sata);
        Assert.False(D("WD Black SN850X 1TB NVMe M.2 SSD").IsM2Sata);
        Assert.True(D("Seagate Constellation ES.3 ST4000NM0023 4TB SAS HDD").IsSas);
        Assert.True(D("Apple MacBook Pro 512GB SSD").AppleProprietary);
    }

    [Fact]
    public void Parses_Capacities_In_TB_And_GB()
    {
        Assert.Equal(2000, D("KingSpec XG 7000 2TB M.2 2280 PCIe Gen4 SSD").CapacityGb);
        Assert.Equal(1000, D("WD 1Tb SSD Green Sn350 Nvme").CapacityGb);
        Assert.Equal(512, D("Samsung 980 PRO 512GB NVMe SSD").CapacityGb);
        Assert.Equal(500, D("HP 500GB 2.5\" SATA HDD").CapacityGb);
    }

    [Fact]
    public void Multi_Capacity_Pick_Lists_Are_Ambiguous()
    {
        Assert.True(D("Internal 2.5\" 3.5\" SATA HDD 250GB 320GB 500GB 1TB 2TB 3TB 4TB CCTV DVR").CapacityAmbiguous);
        Assert.True(D("128 256 512 GB 1TB SSD for Dell OptiPlex 7050 Desktop").CapacityAmbiguous);
        Assert.True(D("SSD, M2, Hard Drive For BACKUP/WINDOWS Lot | GB-TB | Choose").CapacityAmbiguous);
        Assert.True(D("13\" MacBook Pro A1708 128GB,256GB, 512GB SSD PCIe flash Drive Storage").CapacityAmbiguous);
    }
}

// ================================ parts filter ================================

public class PartFilterTests
{
    private readonly PartListingFilter _filter = new(new PartFilterOptions());
    private readonly ITestOutputHelper _out;
    public PartFilterTests(ITestOutputHelper output) => _out = output;

    private static PartSeries S(string id) =>
        PartsCatalog.Find(id) ?? throw new ArgumentException($"no series {id}");

    private static ListingCandidate L(string title, decimal price, decimal? ship = 0m,
        string condition = "Used", string category = "Memory (RAM) | Computers/Tablets & Networking",
        int feedback = 500, double pct = 99.2) => new()
    {
        ItemId = "t1", Title = title, Price = price, Shipping = ship, Currency = "USD",
        Condition = condition, PrimaryCategory = category, Seller = "seller",
        SellerFeedbackScore = feedback, SellerFeedbackPct = pct,
    };

    private PartListing? Eval(string seriesId, string title, decimal price, decimal? ship = 0m,
        string category = "Memory (RAM) | Computers/Tablets & Networking") =>
        _filter.Evaluate(S(seriesId), L(title, price, ship, category: category), null);

    // ---- RAM: clean listings from the live corpus ----

    [Fact]
    public void Ram_Consumer_Single_Stick_Is_Clean()
    {
        var p = Eval("ram-ddr4-3200", "SK hynix 4GB DDR4-3200 1Rx16 Laptop SO-DIMM HMA851S6DJR6N-XN", 9.99m);
        Assert.NotNull(p);
        Assert.Equal("", p.FlagReason);
        Assert.Equal(4, p.CapacityGb);
        Assert.Equal(1, p.Sticks);
        Assert.Equal(2.50, p.PerGb, 2);
    }

    [Fact]
    public void Ram_Kit_2x8_Counts_As_16GB_Two_Sticks()
    {
        var p = Eval("ram-ddr4-2666", "Micron 16GB (2x8GB) PC4-21300 DDR4-2666MHZ Memory Ram Kit MTA8ATF1G64HZ-2G6D1", 54.99m, 4.99m);
        Assert.NotNull(p);
        Assert.Equal("", p.FlagReason);
        Assert.Equal(16, p.CapacityGb);
        Assert.Equal(2, p.Sticks);
        Assert.Equal(3.75, p.PerGb, 2);
    }

    [Fact]
    public void Ram_Speed_Must_Match_The_Series()
    {
        // 2400MHz kit inside the 3200 series -> belongs to another series, not junk
        Assert.Null(Eval("ram-ddr4-3200", "Corsair Vengeance LPX DDR4 DIMM 8GB (2x4GB) 2400MHz Memory RAM", 12.00m));
        Assert.NotNull(Eval("ram-ddr4-2400", "Corsair Vengeance LPX DDR4 DIMM 8GB (2x4GB) 2400MHz Memory RAM", 12.00m));
    }

    [Fact]
    public void Ram_Server_Sticks_Only_Match_The_Ecc_Series()
    {
        var title = "Kingston KSM32RS8/8MRR 8GB DDR4-3200 ECC RDIMM Registered Server RAM 1Rx8";
        Assert.Null(Eval("ram-ddr4-3200", title, 20.00m));
        var p = Eval("ram-ddr4-ecc-3200", title, 20.00m);
        Assert.NotNull(p);
        Assert.Equal("", p.FlagReason);
    }

    [Fact]
    public void Ram_EccUdimm_Is_Rejected_From_Both_Buckets()
    {
        var t = "New Micron 8GB 1Rx8 PC4-3200 DDR4-25600 ECC UDIMM Memory MTA9ASF1G72AZ-3G2E2ZI";
        Assert.Null(Eval("ram-ddr4-3200", t, 44.95m));
        Assert.Null(Eval("ram-ddr4-ecc-3200", t, 44.95m));
    }

    [Fact]
    public void Ram_FourStick_Kits_Respect_The_Toggle()
    {
        var title = "16GB Kit 4x 4GB PC4-2400T DDR4-2400 288-Pin Desktop RAM Samsung";
        var on = new PartListingFilter(new PartFilterOptions { Include4StickKits = true });
        var off = new PartListingFilter(new PartFilterOptions { Include4StickKits = false });

        var clean = on.Evaluate(S("ram-ddr4-2400"), L(title, 49.99m), null);
        Assert.NotNull(clean);
        Assert.Equal("", clean.FlagReason);
        Assert.Equal(4, clean.Sticks);

        var rejected = off.Evaluate(S("ram-ddr4-2400"), L(title, 49.99m), null);
        Assert.NotNull(rejected);
        Assert.NotNull(rejected.RejectReason);
        Assert.Contains("4-stick", rejected.RejectReason);
    }

    [Fact]
    public void Ram_Junk_From_Live_Data_Is_Rejected()
    {
        // GPUs caught by a DDR5 query
        Assert.Null(Eval("ram-ddr5-6000", "HP NVIDIA Quadro 6000 6GB DDR5 PCIE Video Card 612953-001", 32.00m));
        // Motherboards caught by a speed query
        Assert.Null(Eval("ram-ddr4-4000", "ASUS EX-B760M-V7 B760 LGA1700 DDR5 7200MHz Motherboard", 98.41m));
        Assert.Null(Eval("ram-ddr4-4000", "Dell Inspiron 15 3582 Motherboard Intel Celeron N4000 LA-G094P DDR4", 24.29m));
        // Box-only listings
        Assert.Null(Eval("ram-ddr5-6000", "BOX ONLY V-Color Manta XSky DDR5 32GB (2x16GB) 6000MT/s CL30 RGB RAM", 9.99m));
        // Wrong generation
        Assert.Null(Eval("ram-ddr4-3200", "Hynix 4GB DDR3 1600MHz PC3-12800 Desktop Ram Memory", 2.08m));
        // Whole system
        Assert.Null(Eval("ram-ddr4-3200", "HP t430 Thin Client | 4GB DDR4 | 32GB eMMC | Intel N4000 | Tested", 59.00m));
    }

    [Fact]
    public void Ram_Scam_Price_Is_Rejected_By_Per_Gb_Bounds()
    {
        // $3 for 32GB = $0.09/GB, below the DDR4 floor of $0.15/GB
        var p = Eval("ram-ddr4-3200", "Samsung 32GB DDR4-3200 PC4-25600 SODIMM", 3.00m);
        Assert.NotNull(p);
        Assert.NotNull(p.RejectReason);
        // ...and a $999 single 8GB stick is above the ceiling
        var q = Eval("ram-ddr4-3200", "Samsung 8GB DDR4-3200 PC4-25600 SODIMM", 999.00m);
        Assert.NotNull(q);
        Assert.NotNull(q.RejectReason);
    }

    [Fact]
    public void Ram_UnknownShipping_And_NewSeller_Are_Flagged_Not_Rejected()
    {
        var p = _filter.Evaluate(S("ram-ddr4-3200"), L("SK hynix 8GB DDR4-3200 SODIMM", 19.99m, null, feedback: 0, pct: 0), null);
        Assert.NotNull(p);
        Assert.Equal("", p.RejectReason ?? "");
        Assert.Contains("shipping cost not exposed", p.FlagReason);
        Assert.Contains("seller has 0 feedback", p.FlagReason);
    }

    // ---- drives ----

    [Fact]
    public void Drive_Hdd_Clean()
    {
        var p = Eval("drv-hdd-4tb", "WD WD40EFRX WD Red 4TB 5400RPM NAS SATA 3.5 Hard Drive",
            59.00m, 0m, category: "Internal Hard Disk Drives | Drives, Storage & Blank Media");
        Assert.NotNull(p);
        Assert.Equal("", p.FlagReason);
        Assert.Equal(4000, p.CapacityGb);
        Assert.Equal(0.0148, p.PerGb, 3);
    }

    [Fact]
    public void Drive_Junk_From_Live_Data_Is_Rejected()
    {
        string cat = "Internal Hard Disk Drives | Drives, Storage & Blank Media";
        Assert.Null(Eval("drv-hdd-4tb", "KG1CH Dell 4TB 7.2K SAS 3.5\" HDD Tray Only", 13.99m, 0m, cat));      // SAS + tray
        Assert.Null(Eval("drv-hdd-2tb", "Seagate 3.5 inch 9ZM275-080 Drive 2TB SAS HDD ST2000NM0023", 17.99m, 0m, cat));
        Assert.Null(Eval("drv-hdd-4tb", "Western HDD PCB hard drive circuit board SATA Cap. 4TB WD40PURX", 13.90m, 6.00m, cat)); // PCB
        Assert.Null(Eval("drv-hdd-4tb", "Hard Drives 2TB 3TB 4TB 500GB Lot of options HP Western Digital", 15.00m, 0m, cat));    // pick list
        Assert.Null(Eval("drv-hdd-4tb", "WD WD40EFRX WD Red 4TB NAS SATA - PARTS ONLY, DEAD", 30.00m, 5.99m, cat));
        Assert.Null(Eval("drv-sata-ssd-1tb", "1TB HDD/SSD 2.5\" SATA Hard Drive Laptop with Windows 11 Pro Installed UEFI", 17.99m, 0m, cat));
        Assert.Null(Eval("drv-sata-ssd-1tb", "Cisco A03-D1TBSATA 7.2K SATA 1TB 2.5'' Tray only", 6.00m, 0m, cat));
        Assert.Null(Eval("drv-nvme4-1tb", "Box Only - Crucial T500 PRO SSD 1TB PCIe - BOX, PACKAGING, and MANUAL ONLY, No SSD", 9.99m, 0m, cat));
        Assert.Null(Eval("drv-nvme4-2tb", "880242-001 HP 2TB 2.5\" NVMe SSD Tray Only 651699-003 ***Pulled***", 24.99m, 0m, cat));
        Assert.Null(Eval("drv-nvme4-1tb", "HP 844779-001 L32771-001 Dual M.2 to PCIE SSD Adapter Kit", 19.99m, 0m, cat));
        Assert.Null(Eval("drv-nvme4-1tb", "SSK 250GB Portable External NVME SSD, up to 1050MB/s", 49.46m, 0m, cat));
        Assert.Null(Eval("drv-nvme4-1tb", "Apple MacBook Pro iMac Samsung MZ-DPC128T 128GB SSD", 23.88m, 0m, cat));
        Assert.Null(Eval("drv-nvme4-1tb", "128GB-2TB M.2 NVME PCIE SSD Drive Upgrade for Dell Inspiron 5477", 45.00m, 4.50m, cat));
        Assert.Null(Eval("drv-sata-ssd-1tb", "SSD, M2, Hard Drive For BACKUP/WINDOWS Lot | GB-TB | Choose | Fast Ship", 25.99m, 7.00m, cat));
    }

    [Fact]
    public void Drive_Capacity_Must_Match_The_Bucket()
    {
        string cat = "Solid State Drives | Drives, Storage & Blank Media";
        Assert.Null(Eval("drv-nvme4-512gb", "Samsung PM961 256GB M.2 PCIe NVMe Internal SSD", 33.95m, 0m, cat));
        var p = Eval("drv-nvme3-1tb", "Kioxia BG4 1TB NVMe Solid State Drive SSD 2230", 42.00m, 0m, cat);
        Assert.NotNull(p);   // unmarked NVMe defaults to Gen3
    }

    [Fact]
    public void Drive_Gen4_Requires_Evidence()
    {
        string cat = "Solid State Drives | Drives, Storage & Blank Media";
        // Explicit token
        Assert.NotNull(Eval("drv-nvme4-2tb", "KingSpec XG 7000 2TB M.2 2280 PCIe Gen4 SSD", 59.99m, 0m, cat));
        // Known model (980 PRO = Gen4), no token
        Assert.NotNull(Eval("drv-nvme4-1tb", "Samsung 980 PRO 1TB NVMe M.2 2280 SSD", 69.00m, 0m, cat));
        // Same drive in the Gen3 series: model table says Gen4 -> does not belong
        Assert.Null(Eval("drv-nvme3-1tb", "Samsung 980 PRO 1TB NVMe M.2 2280 SSD", 69.00m, 0m, cat));
        // Unknown model without a gen token defaults to Gen3 only
        Assert.Null(Eval("drv-nvme4-1tb", "Ramaxel AM620 1TB M.2 80mm Solid State Drive RPITJ256MEE10WX", 40.00m, 0m, cat));
        // P3 Plus is Gen3 despite sounding new
        Assert.Null(Eval("drv-nvme4-1tb", "Crucial P3 Plus 1TB NVMe M.2 SSD", 55.00m, 0m, cat));
        Assert.NotNull(Eval("drv-nvme3-1tb", "Crucial P3 Plus 1TB NVMe M.2 SSD", 55.00m, 0m, cat));
    }

    [Fact]
    public void Drive_M2Sata_Bucket()
    {
        string cat = "Solid State Drives | Drives, Storage & Blank Media";
        var p = Eval("drv-m2-sata-512gb", "Dell 0WX4N 512GB SATA M.2 2280 SSD", 33.00m, 0m, cat);
        Assert.NotNull(p);
        // NVMe drives never land in the M.2 SATA bucket and vice versa
        Assert.Null(Eval("drv-m2-sata-512gb", "Samsung 980 PRO 512GB NVMe M.2 SSD", 40.00m, 0m, cat));
        Assert.Null(Eval("drv-sata-ssd-512gb", "Dell 0WX4N 512GB SATA M.2 2280 SSD", 33.00m, 0m, cat));
    }

    [Fact]
    public void Drive_Ssd_2210_Hdd_Tokens_Separate()
    {
        string cat = "Internal Hard Disk Drives | Drives, Storage & Blank Media";
        Assert.Null(Eval("drv-sata-ssd-2tb", "Seagate Barracuda 2TB 3.5\" SATA HDD 7200RPM", 24.00m, 0m, cat));
        Assert.NotNull(Eval("drv-hdd-2tb", "Seagate Barracuda 2TB 3.5\" SATA HDD 7200RPM", 24.00m, 0m, cat));
    }

    [Fact]
    public void Drive_MultiPack_Is_Rejected()
    {
        string cat = "Solid State Drives | Drives, Storage & Blank Media";
        Assert.Null(Eval("drv-nvme4-1tb", "3x 1TB NVMe Gen4 SSD lot", 150.00m, 0m, cat));
        Assert.Null(Eval("drv-nvme4-1tb", "2x 512GB NVMe Gen4 SSD", 80.00m, 0m, cat));
        // ...but "Gen 4 x4" phrasing must NOT count as a multi-pack
        Assert.NotNull(Eval("drv-nvme4-1tb", "Crucial P5 Plus 1TB PCIe 4.0 x4 NVMe M.2 SSD", 64.00m, 0m, cat));
    }

    [Fact]
    public void Wrong_Category_Is_Rejected()
    {
        Assert.Null(Eval("ram-ddr4-3200", "SK hynix 8GB DDR4-3200 SODIMM", 19.99m,
            category: "Graphics/Video Cards | Computers/Tablets & Networking"));
        // Laptop replacement parts legitimately contain RAM/SSD pulls
        var ok = Eval("ram-ddr4-3200", "SK hynix 8GB DDR4-3200 SODIMM", 19.99m,
            category: "Other Laptop Replacement Parts | Computers/Tablets & Networking");
        Assert.NotNull(ok);
    }

    [Fact]
    public void VerifyItemDetails_Catches_Wrong_Categories()
    {
        Assert.NotNull(PartListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Motherboards"));
        Assert.Null(PartListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Memory (RAM)"));
        Assert.Null(PartListingFilter.VerifyItemDetails(""));   // unknown never rejects
    }
}

// ================================ pipeline (mock server) ================================

/// <summary>A mock eBay server whose search results can be programmed per query.</summary>
public sealed class PartsMockServer : IDisposable
{
    private readonly HttpListener _listener = new();
    public string BaseUrl { get; }
    public Dictionary<string, List<object>> ResultsByQuery { get; } = new();
    public Dictionary<string, decimal> ItemShipping { get; } = new();
    public Dictionary<string, string> ItemCategory { get; } = new();

    public PartsMockServer()
    {
        var port = 21000 + new Random().Next(0, 900);
        BaseUrl = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add($"{BaseUrl}/");
        _listener.Start();
        _ = Task.Run(() =>
        {
            try
            {
                while (_listener.IsListening)
                {
                    var ctx = _listener.GetContext();
                    _ = Handle(ctx);
                }
            }
            catch { }
        });
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url!.AbsolutePath;
        if (path.EndsWith("/oauth2/token"))
        {
            await WriteJson(ctx, @"{""access_token"":""mock-parts-token"",""expires_in"":7200,""token_type"":""Bearer""}");
            return;
        }
        if (path.EndsWith("/item_summary/search"))
        {
            var query = ctx.Request.QueryString["q"] ?? "";
            List<object>? items = null;
            foreach (var (k, v) in ResultsByQuery)
                if (query.Contains(k, StringComparison.OrdinalIgnoreCase)) { items = v; break; }
            await WriteJson(ctx, JsonSerializer.Serialize(new { itemSummaries = items ?? new List<object>(), total = 0 }));
            return;
        }
        if (path.Contains("/buy/browse/v1/item/"))
        {
            var id = path[(path.LastIndexOf("/item/") + "/item/".Length)..];
            object? shippingOptions = ItemShipping.TryGetValue(id, out var shipCost)
                ? new[] { new { shippingCost = new { value = shipCost.ToString("0.00"), currency = "USD" } } }
                : null;
            var cat = ItemCategory.TryGetValue(id, out var c)
                ? c
                : "Computers/Tablets & Networking|Computer Components & Parts|Memory (RAM)";
            await WriteJson(ctx, JsonSerializer.Serialize(new
            {
                itemId = id,
                title = "fetched",
                categoryPath = cat,
                localizedAspects = Array.Empty<object>(),
                shippingOptions,
            }));
            return;
        }
        ctx.Response.StatusCode = 404;
        await WriteJson(ctx, "{}");
    }

    private static async Task WriteJson(HttpListenerContext ctx, string json)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentType = "application/json";
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();
    }

    public void Dispose()
    {
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
    }
}

public class PartPipelineTests : IDisposable
{
    private readonly PartsMockServer _server = new();
    private readonly string _dbPath;
    private readonly Db _db;
    private readonly ITestOutputHelper _out;
    public PartPipelineTests(ITestOutputHelper output)
    {
        _out = output;
        _dbPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"gpuscout-parts-{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { System.IO.File.Delete(_dbPath); } catch { }
        _server.Dispose();
    }

    private static object Item(string id, string title, string price, string ship,
        string category = "Computers/Tablets & Networking|Computer Components & Parts|Memory (RAM)") => new
    {
        itemId = id,
        title,
        itemWebUrl = $"https://www.ebay.com/itm/{id}",
        price = new { value = price, currency = "USD" },
        shippingOptions = string.IsNullOrEmpty(ship)
            ? Array.Empty<object>()
            : new object[] { new { shippingCost = new { value = ship, currency = "USD" } } },
        condition = "Used",
        conditionId = "3000",
        seller = new { username = "seller" + id, feedbackPercentage = "99.5%", feedbackScore = 900 },
        categories = category.Split('|').Select(c => new { categoryId = "1", categoryName = c.Trim() }).ToArray(),
        itemEndDate = "2026-12-30T00:00:00Z",
        itemLocation = new { postalCode = "10001", country = "US" },
    };

    [Fact]
    public async Task Parts_Scan_Records_AvgLow3_And_Snapshots()
    {
        _server.ResultsByQuery["DDR4 3200"] = new List<object>
        {
            Item("r1", "SK hynix 16GB (2x8GB) DDR4 3200MHz SODIMM Kit PC4-25600", "28.00", "0.00"),
            Item("r2", "Samsung 16GB Kit (2x8GB) DDR4-3200 PC4-25600 Desktop RAM", "30.00", "5.00"),
            Item("r3", "Crucial 16GB (2x8GB) DDR4 3200MHz Desktop Memory Kit", "36.00", "0.00"),
            Item("r4", "Micron 8GB DDR4-3200 SODIMM", "22.00", "0.00"),
            Item("rjunk", "BOX ONLY Corsair Vengeance DDR4 3200 32GB (2x16GB) Kit", "9.99", "0.00"),
            Item("rspeed", "Corsair Vengeance LPX 8GB (2x4GB) 2400MHz DDR4", "12.00", "0.00"),
        };
        _server.ResultsByQuery["DDR5 6000"] = new List<object>
        {
            Item("d1", "TeamGroup T-Force Vulcan 16GB (1x16GB) RAM DDR5 6000MHz", "54.00", "0.00"),
        };
        _server.ResultsByQuery["1TB NVMe Gen4"] = new List<object>
        {
            Item("v1", "Samsung 980 PRO 1TB NVMe Gen4 M.2 SSD", "62.00", "0.00",
                "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives"),
            Item("v2", "WD Black SN850X 1TB NVMe Gen4 M.2 SSD", "66.00", "4.00",
                "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives"),
            Item("v3", "Crucial P5 Plus 1TB PCIe 4.0 x4 NVMe M.2 SSD", "69.00", "0.00",
                "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives"),
            Item("v4", "KingSpec 1TB NVMe Gen4 M.2 SSD - tested", "58.00", "6.00",
                "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives"),
            Item("vjunk", "Box Only - Crucial T500 PRO SSD 1TB PCIe Gen4 - No SSD", "9.99", "0.00",
                "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives"),
        };

        var settings = new AppSettings
        {
            EbayAppId = "app", EbayCertId = "cert", ApiBaseUrl = _server.BaseUrl,
            ScanGpus = false, ScanRam = true, ScanDrives = true,
            DisabledModels = GpuCatalog.LoadDefault().Models.Select(m => m.Id).ToList(),
        };
        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => settings);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var summary = await scanner.RunScanAsync("test", null, cts);

        Assert.True(summary.ModelsErr == 0, string.Join("; ", summary.Errors));

        // RAM: avg of lowest 3 clean $/GB: r1=1.750, r2=2.1875, r3=2.25, r4=2.75 -> lowest 3 = 1.75, 2.1875, 2.25
        var ram = _db.RecentAverages("ram-ddr4-3200", 1, 5);
        Assert.Single(ram);
        Assert.Equal((1.75 + 2.1875 + 2.25) / 3, ram[0], 3);
        // lowest listing recorded on the point
        var ramPoint = _db.LatestPoints().Single(p => p.ModelId == "ram-ddr4-3200");
        Assert.Equal("r1", ramPoint.Low1ItemId);
        Assert.Equal(1.75, ramPoint.Low1PerGb ?? 0, 2);
        // snapshots carry the kit attributes
        var snaps = _db.LatestSnapshots("ram-ddr4-3200", 10);
        Assert.Contains(snaps, s => s.ItemId == "r1" && s.Sticks == 2 && s.CapacityGb == 16);
        Assert.DoesNotContain(snaps, s => s.ItemId == "rjunk" || s.ItemId == "rspeed");

        // DDR5 6000 with a single listing: avg of 1 = that listing's $/GB
        var ddr5 = _db.LatestPoints().Single(p => p.ModelId == "ram-ddr5-6000");
        Assert.Equal(54.0 / 16, ddr5.AvgLow3, 3);

        // Drives: avg of lowest 3 totals: v1=62, v4=58+6=64, v3=69 -> (62+64+69)/3
        var nvme = _db.LatestPoints().Single(p => p.ModelId == "drv-nvme4-1tb");
        Assert.Equal((62 + 64 + 69) / 3.0, nvme.AvgLow3, 2);
        Assert.Equal(62, nvme.Low1Total);
        var drvSnaps = _db.LatestSnapshots("drv-nvme4-1tb", 10);
        Assert.DoesNotContain(drvSnaps, s => s.ItemId == "vjunk");

        // The empty RAM/drive series that were queried but returned nothing are simply empty.
        Assert.DoesNotContain(_db.LatestPoints(), p => p.ModelId == "ram-ddr3-1066");
    }

    [Fact]
    public async Task Deep_Verify_Patches_Shipping_And_Promotes()
    {
        // Search omits shipping for r1; the single-item endpoint reveals $6 -> clean after patch.
        _server.ResultsByQuery["DDR4 3200"] = new List<object>
        {
            Item("r1", "SK hynix 16GB (2x8GB) DDR4 3200MHz SODIMM Kit", "28.00", ""),
            Item("r2", "Samsung 16GB Kit (2x8GB) DDR4-3200 Desktop RAM", "30.00", "5.00"),
            Item("r3", "Crucial 16GB (2x8GB) DDR4 3200MHz Memory Kit", "36.00", "0.00"),
        };
        _server.ItemShipping["r1"] = 6.00m;

        var settings = new AppSettings
        {
            EbayAppId = "app", EbayCertId = "cert", ApiBaseUrl = _server.BaseUrl,
            ScanGpus = false, ScanRam = true, ScanDrives = false,
            DisabledModels = GpuCatalog.LoadDefault().Models.Select(m => m.Id).ToList(),
        };
        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => settings);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await scanner.RunScanAsync("test", null, cts);

        var point = _db.LatestPoints().Single(p => p.ModelId == "ram-ddr4-3200");
        // r1 total is now 34.00 ($28 + $6 ship) = $2.125/GB - still the cheapest per GB? r2=35/16=2.1875, r3=36/16=2.25
        Assert.Equal("r1", point.Low1ItemId);
        Assert.Equal(34.00, point.Low1Total, 2);
        Assert.Equal(2.125, point.Low1PerGb ?? 0, 3);
    }

    [Fact]
    public async Task FourStick_Toggle_Skips_Kits_At_Scan_Time()
    {
        _server.ResultsByQuery["DDR4 2400"] = new List<object>
        {
            Item("k1", "16GB Kit 4x 4GB PC4-2400T DDR4-2400 288-Pin Desktop RAM", "40.00", "0.00"),
            Item("k2", "16GB Kit (2x8GB) DDR4 2400MHz Desktop RAM", "34.00", "0.00"),
            Item("k3", "8GB DDR4 2400 PC4-19200 Desktop RAM", "18.00", "0.00"),
        };

        var settings = new AppSettings
        {
            EbayAppId = "app", EbayCertId = "cert", ApiBaseUrl = _server.BaseUrl,
            ScanGpus = false, ScanRam = true, ScanDrives = false, RamInclude4StickKits = false,
            DisabledModels = GpuCatalog.LoadDefault().Models.Select(m => m.Id).ToList(),
        };
        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => settings);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await scanner.RunScanAsync("test", null, cts);

        var snaps = _db.LatestSnapshots("ram-ddr4-2400", 10);
        Assert.DoesNotContain(snaps, s => s.ItemId == "k1");   // 4-stick kit skipped
        Assert.Contains(snaps, s => s.ItemId == "k2" && s.Sticks == 2);
        Assert.Contains(snaps, s => s.ItemId == "k3" && s.Sticks == 1);
        // avg-low-3 falls back to the remaining two: 34/16=2.125, 18/8=2.25
        var point = _db.LatestPoints().Single(p => p.ModelId == "ram-ddr4-2400");
        Assert.Equal((2.125 + 2.25) / 2, point.AvgLow3, 3);
    }

    [Fact]
    public async Task Scan_Category_Toggles_Work()
    {
        _server.ResultsByQuery["1TB NVMe Gen4"] = new List<object>
        {
            Item("v1", "Samsung 980 PRO 1TB NVMe Gen4 M.2 SSD", "62.00", "0.00",
                "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives"),
        };
        var settings = new AppSettings
        {
            EbayAppId = "app", EbayCertId = "cert", ApiBaseUrl = _server.BaseUrl,
            ScanGpus = false, ScanRam = false, ScanDrives = true,
            DisabledModels = GpuCatalog.LoadDefault().Models.Select(m => m.Id).ToList(),
        };
        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => settings);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await scanner.RunScanAsync("test", null, cts);

        Assert.Contains(_db.LatestPoints(), p => p.ModelId == "drv-nvme4-1tb");
        Assert.DoesNotContain(_db.LatestPoints(), p => p.ModelId.StartsWith("ram-"));
    }
}

// ============================ v1.6: dollar trend + batch reads ============================

public class DbV16Tests : IDisposable
{
    private readonly string _dbPath;
    private readonly Db _db;

    public DbV16Tests()
    {
        _dbPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"gpuscout-db16-{Guid.NewGuid():N}.db");
        _db = new Db(_dbPath);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { System.IO.File.Delete(_dbPath); } catch { }
    }

    private static PricePoint Point(string modelId, double avg, double? perGb, double? avg3Total, double low1Total = 10) => new()
    {
        RunId = 1, ModelId = modelId, Ts = DateTime.UtcNow, AvgLow3 = avg,
        Low1Total = low1Total, Low1PerGb = perGb, AvgLow3Total = avg3Total,
    };

    [Fact]
    public void TrendUsd_Uses_Dollar_Average_For_Ram_And_AvgLow3_For_Others()
    {
        // RAM row from v1.6+ with the dollar average: wins over everything else.
        Assert.Equal(45, Point("ram-ddr4-3200", avg: 2.0, perGb: 2.0, avg3Total: 45).TrendUsd);
        // RAM row recorded before v1.6 (no avg_low3_total): falls back to the best
        // listing's total so old history still plots in dollars.
        Assert.Equal(39.99, Point("ram-ddr5-6000", avg: 3.1, perGb: 3.1, avg3Total: null, low1Total: 39.99).TrendUsd);
        // Drive row: avg_low3 IS the dollar average already (capacity is fixed per bucket).
        Assert.Equal(64.5, Point("drv-nvme4-1tb", avg: 64.5, perGb: 0.064, avg3Total: null).TrendUsd);
        // GPU row: same.
        Assert.Equal(210, Point("rtx-3080-10gb", avg: 210, perGb: null, avg3Total: null).TrendUsd);
    }

    [Fact]
    public void Ram_Points_Persist_The_Dollar_Average()
    {
        _db.InsertPricePoint(1, Point("ram-ddr4-3200", avg: 1.9, perGb: 1.9, avg3Total: 42.5));
        var loaded = _db.LatestPoints().Single(p => p.ModelId == "ram-ddr4-3200");
        Assert.Equal(1.9, loaded.AvgLow3, 3);
        Assert.Equal(42.5, loaded.AvgLow3Total!.Value, 3);
    }

    [Fact]
    public void LatestSnapshotsBatch_Returns_Latest_Run_For_Each_Model_In_One_Query()
    {
        var t1 = DateTime.UtcNow.AddDays(-2);
        var t2 = DateTime.UtcNow;
        _db.InsertSnapshots(1, "ram-ddr4-3200", t1, new[] { Snap("a", 1, "old") });
        _db.InsertSnapshots(2, "ram-ddr4-3200", t2, new[] { Snap("b", 1, "new1"), Snap("c", 2, "new2") });
        _db.InsertSnapshots(3, "drv-nvme4-1tb", t2, new[] { Snap("d", 1, "drv1") });

        var all = _db.LatestSnapshotsBatch(new[] { "ram-ddr4-3200", "drv-nvme4-1tb", "ram-ddr5-6000" }, 10);
        Assert.Equal(2, all.Count);                       // series without history has no entry
        Assert.Equal(2, all["ram-ddr4-3200"].Count);      // only rows of the LATEST run
        Assert.Equal("new1", all["ram-ddr4-3200"][0].Title);
        Assert.Equal(1, all["ram-ddr4-3200"][0].Rank);
        Assert.Equal("drv1", all["drv-nvme4-1tb"][0].Title);

        var capped = _db.LatestSnapshotsBatch(new[] { "ram-ddr4-3200" }, 1);
        Assert.Single(capped["ram-ddr4-3200"]);
        Assert.Equal("new1", capped["ram-ddr4-3200"][0].Title);
    }

    private static ListingSnapshotRow Snap(string itemId, int rank, string title) => new()
    {
        ItemId = itemId, Rank = rank, Title = title, Price = 10, Ship = 0, Total = 10,
        Url = "https://x", Flag = "",
    };
}
