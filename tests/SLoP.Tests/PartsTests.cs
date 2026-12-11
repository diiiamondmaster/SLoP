using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SLoP.Core;
using Xunit;
using Xunit.Abstractions;

namespace SLoP.Tests;

// ================================ catalog ================================

public class PartsCatalogTests
{
    [Fact]
    public void Ram_Series_Are_Capacity_Based_With_Laptop_Families()
    {
        // v5.0: a series is the TOTAL capacity per family - kit composition and
        // speed are listing attributes, so the old per-stick ids are gone.
        Assert.NotNull(PartsCatalog.Find("ram-ddr4-8gb"));
        Assert.NotNull(PartsCatalog.Find("ram-ddr4-32gb"));
        Assert.NotNull(PartsCatalog.Find("ram-ddr4-64gb"));
        Assert.NotNull(PartsCatalog.Find("ram-ddr5-48gb"));
        Assert.NotNull(PartsCatalog.Find("ram-ddr3-16gb"));
        Assert.NotNull(PartsCatalog.Find("ram-ddr4-sodimm-32gb"));
        Assert.NotNull(PartsCatalog.Find("ram-ddr5-sodimm-16gb"));

        // The per-stick / per-speed ids are gone.
        Assert.Null(PartsCatalog.Find("ram-ddr4-8gbx2-fast"));
        Assert.Null(PartsCatalog.Find("ram-ddr4-3200"));
        Assert.Null(PartsCatalog.Find("ram-ddr5-6000"));

        // Registered ECC sections (v2.1 restore, kept through v2.2): their own families.
        Assert.Null(PartsCatalog.Find("ram-ddr3-ecc-1333"));
        Assert.Null(PartsCatalog.Find("ram-ddr4-ecc-3200"));
        Assert.DoesNotContain(PartsCatalog.RamTypes, t => t.Id.Contains("ecc"));
        Assert.NotNull(PartsCatalog.Find("ram-ddr3-reg-16gb"));
        Assert.NotNull(PartsCatalog.Find("ram-ddr4-reg-64gb"));
        Assert.NotNull(PartsCatalog.Find("ram-ddr5-reg-64gb"));
        Assert.Equal(3, PartsCatalog.RamTypes.Count(t => t.RegisteredEcc));
        Assert.All(PartsCatalog.RamTypes.Where(t => t.RegisteredEcc), t =>
            Assert.True(t.QueryFor(t.TotalGb[0]).Contains("ECC Registered")));

        // Every series id is unique; the series IS the total capacity (v5.0).
        Assert.Equal(PartsCatalog.All.Count, PartsCatalog.All.Select(s => s.Id).Distinct().Count());
        Assert.All(PartsCatalog.RamSeries, s => Assert.Equal($"ram-{s.TypeId}-{s.CapacityGb}gb", s.Id));

        // The scan sweep is per (family x capacity chunk) GROUP, and every group
        // carries the WHOLE family - cross-routing means a listing found by one
        // chunk can belong to any of the family's capacities.
        Assert.All(PartsCatalog.RamGroups, g =>
        {
            Assert.True(g.Series.Count > 0);
            var family = PartsCatalog.RamSeries.Where(s => s.TypeId == g.TypeId).ToList();
            Assert.Equal(family.Count, g.Series.Count);
            Assert.All(family, s => Assert.Contains(g.Series, x => x.Id == s.Id));
        });
        Assert.All(PartsCatalog.RamSeries, s =>
            Assert.Contains(PartsCatalog.RamGroups, g => g.Series.Any(x => x.Id == s.Id)));

        // Live-test regression: laptop families must generate DDR4/DDR5 queries -
        // the old Id[^1] produced "16GB DDRm SODIMM" and the search came back empty.
        Assert.All(PartsCatalog.RamTypes, t =>
        {
            Assert.Matches(@"DDR[345] (SODIMM|RAM|ECC Registered)", t.QueryFor(16));
        });
        Assert.Equal("16GB DDR4 SODIMM", PartsCatalog.RamType("ddr4-sodimm")!.QueryFor(16));
        Assert.Equal("8GB DDR4 RAM", PartsCatalog.RamType("ddr4")!.QueryFor(8));
    }

    [Fact]
    public void Ram_Capacity_Bucket_Match_Is_Tight()
    {
        // v5.0: the series is the TOTAL capacity; near misses (a 2x16GB kit) land in
        // the 32GB bucket, odd sizes match none.
        Assert.True(PartsCatalog.RamCapacityMatches(8, 8));
        Assert.True(PartsCatalog.RamCapacityMatches(16, 16));
        Assert.True(PartsCatalog.RamCapacityMatches(32, 32));
        Assert.False(PartsCatalog.RamCapacityMatches(8, 16));
        Assert.False(PartsCatalog.RamCapacityMatches(16, 12));
    }

    [Fact]
    public void Series_Is_The_Total_Capacity()
    {
        // v5.0: speed and kit composition are LISTING attributes. "DDR4 32GB" is one
        // series whether the kit is 2x16 or 4x8, and a 2400 kit and a 3200 kit share
        // it - the series count collapses and a series' history never fragments.
        var s = PartsCatalog.Find("ram-ddr4-32gb")!;
        Assert.Equal(32, s.CapacityGb);
        Assert.Equal("32GB", s.CapacityLabel);
        Assert.Equal("DDR4 32GB", s.Name);
        Assert.Equal("", s.SpeedBucket);
        Assert.Equal(0, s.Sticks);
        Assert.Equal(0, s.PerStickGb);
    }

    [Fact]
    public void Ram_Searches_Carry_The_Form_Factor_Aspect()
    {
        // v5.1: the item aspect is the authoritative form-factor gate. A title-only
        // gate cannot catch a laptop pull with no laptop word; eBay's aspect can.
        var desktop = PartsCatalog.SpecFor(PartsCatalog.RamGroups.First(g => g.Id == "ramgrp-ddr4-a"));
        Assert.Equal("categoryId:170083,Form Factor:{DIMM}", desktop.AspectFilter);
        var laptop = PartsCatalog.SpecFor(PartsCatalog.RamGroups.First(g => g.Id == "ramgrp-ddr4-sodimm-a"));
        Assert.Equal("categoryId:170083,Form Factor:{SO-DIMM}", laptop.AspectFilter);
        var reg = PartsCatalog.SpecFor(PartsCatalog.RamGroups.First(g => g.Id == "ramgrp-ddr4-reg-a"));
        Assert.Null(reg.AspectFilter);   // server pulls do not map cleanly onto the aspect
    }

    [Fact]
    public void Ram_Hotspot_Queries_Exist()
    {
        // v5.1: the DDR4 16GB kit hotspot and the 32GB DDR4 laptop hole get their own
        // targeted queries on top of the capacity chunks.
        Assert.Contains(PartsCatalog.RamGroups, g => g.SearchQuery == "(2x8GB) DDR4 RAM");
        Assert.Contains(PartsCatalog.RamGroups, g => g.SearchQuery == "(32GB) DDR4 SODIMM");
        Assert.NotNull(PartsCatalog.Find("ram-ddr4-sodimm-32gb"));
    }
}

// ================================ RAM parser ================================

public class RamParserTests
{
    private static RamParse P(string title, string variant = "") => PartListingParser.ParseRam(title, variant);

    [Fact]
    public void Parses_Simple_Single_Stick()
    {
        var p = P("SK hynix 4GB DDR4-3200 1Rx16 Laptop SO-DIMM HMA851S6DJR6N-XN");
        Assert.Equal(4, p.DdrGeneration);
        Assert.Equal(3200, p.SpeedMt);
        Assert.Equal(4, p.TotalGb);
        Assert.Equal(1, p.Sticks);
        Assert.True(p.LaptopDimm);
        Assert.False(p.EccOrServer);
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
    public void Single_Stick_From_A_Bigger_Kit_Is_The_Stick_Not_The_Kit()
    {
        // v1.7 headline fix: the kit the stick came FROM is not what is being sold.
        var p = P("Corsair Vengeance 16GB DDR4-3200 (single stick, from 32GB kit) CMK16GX4M1E3200C16");
        Assert.Equal(16, p.TotalGb);
        Assert.Equal(1, p.Sticks);

        var q = P("HyperX Fury DDR4 (HX424C15FBK4/16) Only 1 Stick 4GB 2400MHz CL15");
        Assert.Equal(4, q.TotalGb);
        Assert.Equal(1, q.Sticks);

        var r = P("SK hynix 8GB 1x8GB pulled from a 16GB kit DDR4 2666");
        Assert.Equal(8, r.TotalGb);
        Assert.Equal(1, r.Sticks);

        // Live-data case: "(1 STICK ONLY)" next to a full kit notation - the kit total
        // (32GB 2x16GB) must divide down to the one stick actually being sold.
        var s = P("(1 STICK ONLY)CORSAIR Vengeance RGB Pro 32GB (2x16GB) DDR4 3200");
        Assert.Equal(16, s.TotalGb);
        Assert.Equal(1, s.Sticks);

        // Plural "sticks only" is a WHOLE kit (RAM without extras) - no division.
        var t = P("32GB (2x16GB) DDR4 3200 sticks only - no retail box");
        Assert.Equal(32, t.TotalGb);
        Assert.Equal(2, t.Sticks);
    }

    [Fact]
    public void Multi_Capacity_Titles_Are_Not_Attributed()
    {
        // Pick lists: no attribution without a variant label (handled by expansion).
        var p = P("Samsung 16GB 32GB 64GB DDR4 3200 Desktop RAM");
        Assert.Equal(0, p.TotalGb);

        // ...but a variant label ("32GB (2x16GB)") fixes the attribution.
        var q = P("Samsung 16GB 32GB 64GB DDR4 3200 Desktop RAM", "32GB (2x16GB)");
        Assert.Equal(32, q.TotalGb);
        Assert.Equal(2, q.Sticks);
    }

    [Fact]
    public void Laptop_Dimm_Markers_Are_Detected()
    {
        Assert.True(P("Hynix 4GB PC4-25600 DDR4-3200MHz 260-Pin SoDIMM 1.2V Memory RAM").LaptopDimm);
        Assert.True(P("Crucial 16GB DDR5 5600 SODIMM laptop memory").LaptopDimm);
        Assert.True(P("Lenovo 8GB DDR4 notebook memory").LaptopDimm);
        Assert.True(P("Samsung 4GB DDR3L 204-pin Chromebook RAM").LaptopDimm);
        Assert.False(P("Corsair Vengeance LPX 32GB (2x16GB) DDR4 3200 Desktop RAM").LaptopDimm);
        Assert.False(P("Corsair Vengeance LPX 32GB (2x16GB) DDR4 3200MHz PC4-25600 UDIMM").LaptopDimm);
    }

    [Fact]
    public void Server_Ecc_Wording_Is_Detected()
    {
        var p = P("Samsung 8GB DDR3L-1600 PC3L-12800R 2Rx4 ECC Registered Server RAM RDIMM");
        Assert.Equal(3, p.DdrGeneration);
        Assert.True(p.EccOrServer);
        Assert.Equal(1600, p.SpeedMt);

        var q = P("Kingston KSM32RS8/8MRR 8GB DDR4-3200 ECC RDIMM Registered Server RAM 1Rx8");
        Assert.True(q.EccOrServer);
    }

    [Fact]
    public void NonECC_Wording_Does_Not_Count_As_Ecc()
    {
        var p = P("Samsung 4GB DDR4 PC4-3200AA Non-ECC 288pin M378A5244CB0-CWE");
        Assert.False(p.EccOrServer);
        Assert.False(p.LaptopDimm);
    }

    [Fact]
    public void Pc_Token_Speeds_Snap_To_Standard()
    {
        Assert.Equal(1600, P("Hynix 4GB DDR3 PC3-12800 Desktop Ram").SpeedMt);       // 12800/8 = 1600
        Assert.Equal(1333, P("4GB PC3-10600 DDR3").SpeedMt);                          // 10600/8 = 1325 -> 1333
        Assert.Equal(2666, P("Timetec 16GB KIT (2x8GB) DDR4 2666MHz (PC4-2666V) PC4-21300 SODIMM").SpeedMt);
        Assert.Equal(6000, P("Klevv Fit V 16GB DDR5 6000 PC5 48000 Memory Ram").SpeedMt);
        Assert.Equal(6000, P("1x16GB Patriot Viper DDR5 PC5-6000 Desktop RAM").SpeedMt);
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
    private static DriveParse D(string title, string variant = "") => PartListingParser.ParseDrive(title, variant);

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
        Assert.True(D("M.2 NVMe SSD 2230 M Key 128GB 256GB OEM").CapacityAmbiguous);
    }

    [Fact]
    public void Variant_Label_Overrides_Ambiguous_Parent()
    {
        var d = D("M.2 NVMe SSD 2230 M Key 128GB 256GB OEM Kioxia WD brands", "256GB");
        Assert.Equal(256, d.CapacityGb);
        Assert.False(d.CapacityAmbiguous);
        // A non-capacity selection ("Adapter Only") is simply unattributable.
        var j = D("M.2 NVMe SSD 2230 M Key 128GB 256GB OEM", "Adapter Only Qty 4 ( NO SSD )");
        Assert.Equal(0, j.CapacityGb);
    }

    [Fact]
    public void Parses_Rpm_And_Sata_Link_Speed()
    {
        Assert.Equal(7200, D("Seagate Barracuda 2TB 3.5\" SATA HDD 7200RPM").Rpm);
        Assert.Equal(7200, D("DELL SEAGATE ST2000NM0001 2TB 7.2K RPM 6Gb SATA").Rpm);      // 7.2K
        Assert.Equal(5400, D("WD Blue 2TB 5400 RPM SATA HDD").Rpm);
        Assert.Equal(5900, D("Seagate Barracuda Green 2TB 5900RPM").Rpm);
        Assert.Equal(0, D("Seagate Barracuda 2TB SATA HDD").Rpm);                          // unstated

        Assert.Equal(6, D("Seagate ST1000DM003 1TB 6Gbps SATA HDD").SataGbps);
        Assert.Equal(6, D("Samsung 850 EVO 250GB SSD SATA III 2.5\"").SataGbps);
        Assert.Equal(6, D("DELL SEAGATE ST2000NM0001 2TB 7.2K RPM 6Gb SATA").SataGbps);
        Assert.Equal(3, D("Old WD 500GB SATA 3.0Gb/s HDD").SataGbps);
        Assert.Equal(3, D("Hitachi 500GB SATA II 3Gbps HDD").SataGbps);
        Assert.Equal(15, D("Ancient 160GB SATA I 1.5Gbps HDD").SataGbps);
        // "SATA 3.5-inch" is a form factor, not SATA III.
        Assert.Equal(0, D("Seagate Barracuda 2TB SATA 3.5\" HDD").SataGbps);
        Assert.Equal(0, D("Seagate Barracuda 2TB SATA HDD").SataGbps);
    }
}

// ================================ parts filter ================================

public class PartFilterTests
{
    private readonly PartListingFilter _filter = new(new PartFilterOptions());

    private static PartSeries S(string id) =>
        PartsCatalog.Find(id) ?? throw new ArgumentException($"no series {id}");

    private static ListingCandidate L(string title, decimal price, decimal? ship = 0m,
        string condition = "Used", string category = "Memory (RAM) | Computers/Tablets & Networking",
        int feedback = 500, double pct = 99.2, string conditionId = "3000") => new()
    {
        ItemId = "t1", Title = title, Price = price, Shipping = ship, Currency = "USD",
        Condition = condition, ConditionId = conditionId, PrimaryCategory = category, Seller = "seller",
        SellerFeedbackScore = feedback, SellerFeedbackPct = pct,
    };

    private PartListing? Eval(string seriesId, string title, decimal price, decimal? ship = 0m,
        string category = "Memory (RAM) | Computers/Tablets & Networking") =>
        _filter.Evaluate(S(seriesId), L(title, price, ship, category: category), null);

    // ---- RAM: clean listings from the live corpus ----

    [Fact]
    public void Ram_Desktop_Single_Stick_Is_Clean()
    {
        var p = Eval("ram-ddr4-32gb", "SK hynix 32GB DDR4-3200 1Rx8 PC4-25600 Desktop Memory", 64.99m);
        Assert.NotNull(p);
        Assert.Equal("", p.FlagReason);
        Assert.Equal(32, p.CapacityGb);
        Assert.Equal(1, p.Sticks);
        Assert.Equal(2.03, p.PerGb, 2);
    }

    [Fact]
    public void Ram_Kit_2x16_Counts_As_32GB_Two_Sticks()
    {
        var p = Eval("ram-ddr4-32gb", "Micron 32GB (2x16GB) PC4-21300 DDR4-2666MHZ Memory Ram Kit", 69.99m, 4.99m);
        Assert.NotNull(p);
        Assert.Equal("", p.FlagReason);
        Assert.Equal(32, p.CapacityGb);
        Assert.Equal(2, p.Sticks);
    }

    [Fact]
    public void Ram_Speed_Is_Not_The_Series_Anymore()
    {
        // v1.7: capacity is the series - a 2400MHz kit is still a 16GB kit.
        var p = Eval("ram-ddr4-16gb", "Corsair Vengeance LPX DDR4 DIMM 16GB (2x8GB) 2400MHz Memory RAM", 22.00m);
        Assert.NotNull(p);
        Assert.Equal(2400, p!.SpeedMt);
    }

    [Fact]
    public void Ram_Laptop_Dimms_Route_To_The_Laptop_Families()
    {
        var title = "SK hynix 16GB (2x8GB) DDR4-3200 SODIMM Laptop Memory Kit PC4-25600";
        Assert.Null(Eval("ram-ddr4-16gb", title, 29.99m));   // desktop family: zero laptop DIMMs
        var p = Eval("ram-ddr4-sodimm-16gb", title, 29.99m);
        Assert.NotNull(p);
        Assert.Equal("", p!.FlagReason);
        Assert.Equal(16, p.CapacityGb);
        Assert.Equal(2, p.Sticks);

        // ...and a desktop kit never lands in the laptop family.
        Assert.Null(Eval("ram-ddr4-sodimm-16gb", "Corsair Vengeance LPX 16GB (2x8GB) DDR4 3200 Desktop RAM", 34.00m));
    }

    [Fact]
    public void Ram_Server_Ecc_Is_Rejected_Outright()
    {
        // v1.7: the ECC families are gone - any ECC/registered wording is junk.
        var title = "Kingston KSM32RS8/8MRR 8GB DDR4-3200 ECC RDIMM Registered Server RAM 1Rx8";
        Assert.Null(Eval("ram-ddr4-8gb", title, 20.00m));
        Assert.Null(Eval("ram-ddr4-sodimm-8gb", title, 20.00m));
        var t = "New Micron 8GB 1Rx8 PC4-3200 DDR4-25600 ECC UDIMM Memory MTA9ASF1G72AZ-3G2E2ZI";
        Assert.Null(Eval("ram-ddr4-8gb", t, 44.95m));
    }

    [Fact]
    public void Ram_FourStick_Kits_Are_Clean_Data()
    {
        // Max-sticks is a VIEW filter now - the scan keeps every kit size.
        var title = "32GB Kit 4x 8GB PC4-2400T DDR4-2400 288-Pin Desktop RAM Samsung";
        var p = Eval("ram-ddr4-32gb", title, 49.99m);
        Assert.NotNull(p);
        Assert.Equal("", p!.FlagReason);
        Assert.Equal(4, p.Sticks);
    }

    [Fact]
    public void Ram_MultiCapacity_Title_Is_Rejected_As_A_Pick_List()
    {
        // v3.1 owner spec: kick out the big multi listings - a pick-capacity title
        // can never be priced honestly by the search response.
        var p = Eval("ram-ddr4-8gb", "Samsung 16GB 32GB 64GB DDR4 3200 Desktop RAM - pick capacity", 25.00m);
        Assert.NotNull(p);
        Assert.Equal(0, p!.CapacityGb);
        Assert.NotNull(p.RejectReason);
        Assert.Contains("multi-capacity", p.RejectReason);
        Assert.Equal("", p.FlagReason);
    }

    [Fact]
    public void Ram_Variant_Label_Attributes_The_Selection()
    {
        var l = L("Samsung 16GB 32GB 64GB DDR4 3200 Desktop RAM - pick capacity", 45.00m);
        l.VariantLabel = "32GB (2x16GB)";
        l.IsVariant = true;
        var p = _filter.Evaluate(S("ram-ddr4-32gb"), l, null);
        Assert.NotNull(p);
        Assert.Equal(32, p!.CapacityGb);
        Assert.Equal(2, p.Sticks);
        Assert.Equal(45.00m, p.Total);
    }

    [Fact]
    public void Ram_Junk_From_Live_Data_Is_Rejected()
    {
        // GPUs caught by a DDR5 query
        Assert.Null(Eval("ram-ddr5-16gb", "HP NVIDIA Quadro 6000 6GB DDR5 PCIE Video Card 612953-001", 32.00m));
        // Motherboards caught by a capacity query
        Assert.Null(Eval("ram-ddr4-32gb", "ASUS EX-B760M-V7 B760 LGA1700 DDR5 7200MHz Motherboard", 98.41m));
        // Box-only listings
        Assert.Null(Eval("ram-ddr5-32gb", "BOX ONLY V-Color Manta XSky DDR5 32GB (2x16GB) 6000MT/s CL30 RGB RAM", 9.99m));
        // Wrong generation
        Assert.Null(Eval("ram-ddr4-8gb", "Hynix 4GB DDR3 1600MHz PC3-12800 Desktop Ram Memory", 2.08m));
        // Whole system
        Assert.Null(Eval("ram-ddr4-8gb", "HP t430 Thin Client | 8GB DDR4 | 32GB eMMC | Intel N4000 | Tested", 59.00m));
    }

    [Fact]
    public void Ram_Scam_Price_Is_Rejected_By_Per_Gb_Bounds()
    {
        var p = Eval("ram-ddr4-32gb", "Samsung 32GB DDR4-3200 PC4-25600 Desktop", 3.00m);
        Assert.NotNull(p);
        Assert.NotNull(p!.RejectReason);
        var q = Eval("ram-ddr4-8gb", "Samsung 8GB DDR4-3200 PC4-25600 Desktop", 999.00m);
        Assert.NotNull(q);
        Assert.NotNull(q!.RejectReason);
    }

    [Fact]
    public void Ram_UnknownShipping_Is_Visible_And_LowPctSeller_Is_Flagged()
    {
        // v1.7: a 1-sale seller is fine (buyer protection) - only the PERCENTAGE
        // matters. v6.4 owner spec: unrated/low-SCORE sellers stay CLEAN; the
        // percentage bar is the used-parts norm (90) instead of the old 50.
        // v3.0: unknown shipping is NOT a flag anymore (the local-pickup report) -
        // the listing stays clean and visible; the price-point gate in ScanService
        // keeps it out of the stats instead.
        var p = _filter.Evaluate(S("ram-ddr4-16gb"),
            L("SK hynix 16GB DDR4-3200 Desktop DIMM", 29.99m, null, feedback: 1, pct: 0), null);
        Assert.NotNull(p);
        Assert.Equal("", p!.RejectReason ?? "");
        Assert.Equal("", p.FlagReason);
        Assert.True(p.Candidate.ShippingUnknown);

        var bad = _filter.Evaluate(S("ram-ddr4-16gb"),
            L("SK hynix 16GB DDR4-3200 Desktop DIMM", 29.99m, 0m, feedback: 60, pct: 45), null);
        Assert.NotNull(bad);
        Assert.Contains("seller feedback 45% positive", bad!.FlagReason);
    }

    [Fact]
    public void Ram_Condition_Judged_By_Id_Not_Localized_Text()
    {
        // French Canadian "Used" with a proper conditionId stays clean.
        var p = _filter.Evaluate(S("ram-ddr4-16gb"),
            L("Samsung 16GB DDR4-3200 Desktop DIMM", 29.99m, 0m, condition: "D'occasion"), null);
        Assert.NotNull(p);
        Assert.Equal("", p!.FlagReason);
        // "Pour pieces" (for parts) is rejected whether or not an id is exposed.
        Assert.Null(_filter.Evaluate(S("ram-ddr4-16gb"),
            L("Samsung 16GB DDR4-3200 - pour pi\u00e8ces", 12.00m, 0m), null));
        // No id + "Neuf" (new) is rejected.
        Assert.Null(_filter.Evaluate(S("ram-ddr4-16gb"),
            L("Samsung 16GB DDR4-3200", 29.99m, 0m, condition: "Neuf", conditionId: ""), null));
    }

    // ---- drives ----

    [Fact]
    public void Drive_Hdd_Clean()
    {
        var p = Eval("drv-hdd-4tb", "Seagate IronWolf 4TB 7200RPM 6Gbps SATA 3.5 Hard Drive",
            59.00m, 0m, category: "Internal Hard Disk Drives | Drives, Storage & Blank Media");
        Assert.NotNull(p);
        Assert.Equal("", p!.FlagReason);
        Assert.Equal(4000, p.CapacityGb);
    }

    [Fact]
    public void Drive_Hdd_Rpm_Floor()
    {
        string cat = "Internal Hard Disk Drives | Drives, Storage & Blank Media";
        // Stated and below 7200 -> rejected.
        Assert.Null(Eval("drv-hdd-2tb", "WD Blue 2TB 5400 RPM SATA HDD", 25.00m, 0m, cat));
        Assert.Null(Eval("drv-hdd-2tb", "Seagate Barracuda Green 2TB 5.9K RPM SATA HDD", 25.00m, 0m, cat));
        // Stated 7200 (also in "7.2K" form) -> clean.
        Assert.NotNull(Eval("drv-hdd-2tb", "Seagate Barracuda 2TB 3.5\" SATA HDD 7200RPM", 24.00m, 0m, cat));
        Assert.NotNull(Eval("drv-hdd-2tb", "DELL 2TB 7.2K RPM 6Gb SATA HDD", 26.00m, 0m, cat));
        // Unstated -> allowed (many sellers never write it).
        Assert.NotNull(Eval("drv-hdd-2tb", "Seagate Barracuda 2TB SATA Hard Drive", 24.00m, 0m, cat));
    }

    [Fact]
    public void Drive_Hdd_Sata_Link_Floor()
    {
        string cat = "Internal Hard Disk Drives | Drives, Storage & Blank Media";
        Assert.Null(Eval("drv-hdd-2tb", "Old 2TB SATA 3.0Gb/s HDD", 20.00m, 0m, cat));
        Assert.Null(Eval("drv-hdd-500gb", "WD 500GB SATA II 3Gbps HDD", 12.00m, 0m, cat));
        Assert.NotNull(Eval("drv-hdd-2tb", "Seagate 2TB 6Gbps SATA HDD 7200RPM", 24.00m, 0m, cat));
        // Unstated link speed -> allowed.
        Assert.NotNull(Eval("drv-hdd-2tb", "Seagate 2TB SATA HDD 7200RPM", 24.00m, 0m, cat));
    }

    [Fact]
    public void Drive_Junk_From_Live_Data_Is_Rejected()
    {
        string cat = "Internal Hard Disk Drives | Drives, Storage & Blank Media";
        Assert.Null(Eval("drv-hdd-4tb", "KG1CH Dell 4TB 7.2K SAS 3.5\" HDD Tray Only", 13.99m, 0m, cat));      // SAS + tray
        Assert.Null(Eval("drv-hdd-2tb", "Seagate 3.5 inch 9ZM275-080 Drive 2TB SAS HDD ST2000NM0023", 17.99m, 0m, cat));
        Assert.Null(Eval("drv-hdd-4tb", "Western HDD PCB hard drive circuit board SATA Cap. 4TB WD40PURX", 13.90m, 6.00m, cat)); // PCB
        Assert.Null(Eval("drv-hdd-4tb", "WD WD40EFRX WD Red 4TB NAS SATA - PARTS ONLY, DEAD", 30.00m, 5.99m, cat));
        Assert.Null(Eval("drv-sata-ssd-1tb", "1TB HDD/SSD 2.5\" SATA Hard Drive Laptop with Windows 11 Pro Installed UEFI", 17.99m, 0m, cat));
        Assert.Null(Eval("drv-sata-ssd-1tb", "Cisco A03-D1TBSATA 7.2K SATA 1TB 2.5'' Tray only", 6.00m, 0m, cat));
        Assert.Null(Eval("drv-nvme3-1tb", "Box Only - Crucial T500 PRO SSD 1TB PCIe - BOX, PACKAGING, and MANUAL ONLY, No SSD", 9.99m, 0m, cat));
        Assert.Null(Eval("drv-nvme3-2tb", "880242-001 HP 2TB 2.5\" NVMe SSD Tray Only 651699-003 ***Pulled***", 24.99m, 0m, cat));
        Assert.Null(Eval("drv-nvme3-1tb", "HP 844779-001 L32771-001 Dual M.2 to PCIE SSD Adapter Kit", 19.99m, 0m, cat));
        Assert.Null(Eval("drv-nvme3-1tb", "SSK 250GB Portable External NVME SSD, up to 1050MB/s", 49.46m, 0m, cat));
        Assert.Null(Eval("drv-nvme3-1tb", "Apple MacBook Pro iMac Samsung MZ-DPC128T 128GB SSD", 23.88m, 0m, cat));
    }

    [Fact]
    public void Drive_MultiCapacity_Title_Is_Rejected_As_A_Pick_List()
    {
        // v3.1 owner spec: multi-option ("drop-down") titles are rejected outright.
        string cat = "Solid State Drives | Drives, Storage & Blank Media";
        var p = Eval("drv-nvme3-1tb", "M.2 NVMe SSD 128GB 256GB 512GB 1TB - choose size", 24.99m, 0m, cat);
        Assert.NotNull(p);
        Assert.Equal(0, p!.CapacityGb);
        Assert.NotNull(p.RejectReason);
        Assert.Contains("multi-capacity", p.RejectReason);
    }

    [Fact]
    public void Drive_Capacity_Must_Match_The_Bucket()
    {
        string cat = "Solid State Drives | Drives, Storage & Blank Media";
        Assert.Null(Eval("drv-nvme3-512gb", "Samsung PM961 256GB M.2 PCIe NVMe Internal SSD", 33.95m, 0m, cat));
        var p = Eval("drv-nvme3-1tb", "Kioxia BG4 1TB NVMe Solid State Drive SSD 2230", 42.00m, 0m, cat);
        Assert.NotNull(p);   // unmarked NVMe defaults to Gen3
    }

    [Fact]
    public void Drive_Gen_Is_An_Attribute_With_Evidence()
    {
        // v3.0: all NVMe generations share one series - the generation is a parsed
        // listing attribute (explicit token > known model > the Gen3 default of the
        // cheap used pool). Conflicting evidence rejects.
        string cat = "Solid State Drives | Drives, Storage & Blank Media";
        Assert.Equal(4, Eval("drv-nvme4-2tb", "KingSpec XG 7000 2TB M.2 2280 PCIe Gen4 SSD", 59.99m, 0m, cat)!.PcieGen);
        Assert.Equal(4, Eval("drv-nvme4-1tb", "Samsung 980 PRO 1TB NVMe M.2 2280 SSD", 69.00m, 0m, cat)!.PcieGen);
        Assert.Equal(3, Eval("drv-nvme3-1tb", "Ramaxel AM620 1TB M.2 80mm Solid State Drive RPITJ256MEE10WX", 40.00m, 0m, cat)!.PcieGen);
        Assert.Equal(3, Eval("drv-nvme3-1tb", "Crucial P3 Plus 1TB NVMe M.2 SSD", 55.00m, 0m, cat)!.PcieGen);
    }

    [Fact]
    public void Drive_M2Sata_Bucket()
    {
        string cat = "Solid State Drives | Drives, Storage & Blank Media";
        var p = Eval("drv-m2-sata-512gb", "Dell 0WX4N 512GB SATA M.2 2280 SSD", 33.00m, 0m, cat);
        Assert.NotNull(p);
        Assert.Null(Eval("drv-m2-sata-512gb", "Samsung 980 PRO 512GB NVMe M.2 SSD", 40.00m, 0m, cat));
        Assert.Null(Eval("drv-sata-ssd-512gb", "Dell 0WX4N 512GB SATA M.2 2280 SSD", 33.00m, 0m, cat));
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
        Assert.Null(Eval("ram-ddr4-16gb", "SK hynix 16GB DDR4-3200 Desktop", 19.99m,
            category: "Graphics/Video Cards | Computers/Tablets & Networking"));
        // Laptop replacement parts legitimately contain RAM/SSD pulls
        var ok = Eval("ram-ddr4-sodimm-16gb", "SK hynix 16GB DDR4-3200 SODIMM", 19.99m,
            category: "Other Laptop Replacement Parts | Computers/Tablets & Networking");
        Assert.NotNull(ok);
    }

    [Fact]
    public void VerifyItemDetails_Catches_Wrong_Categories()
    {
        // v5.0: PSUs and motherboards are scanned categories, so their leaf category
        // is "the part", not junk (the old rule rejected every verified PSU/board).
        Assert.Null(PartListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Motherboards"));
        Assert.Null(PartListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Power Supplies"));
        Assert.Null(PartListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Memory (RAM)"));
        Assert.NotNull(PartListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Fans & Heatsinks"));
        Assert.Null(PartListingFilter.VerifyItemDetails(""));   // unknown never rejects
    }

    [Fact]
    public void Camm_Modules_Are_Rejected()
    {
        // v5.1: CAMM/CAMM2 is a laptop-only module format, not a DIMM or SO-DIMM -
        // it was leaking into the DDR5 series.
        Assert.Null(Eval("ram-ddr5-16gb", "Samsung 16GB CAMM2 DDR5 7467MHz Laptop Memory", 99.00m));
        Assert.Null(Eval("ram-ddr5-16gb", "Micron 32GB DDR5 CAMM Memory Module", 189.00m));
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
    /// <summary>itemId -> variation group id (served by the single-item endpoint).</summary>
    public Dictionary<string, string> ItemVariationGroup { get; } = new();
    /// <summary>groupId -> variant list (served by get_items_by_item_group).</summary>
    public Dictionary<string, List<object>> GroupVariants { get; } = new();
    /// <summary>v3.2: itemId -> deliveryOptions array for the single-item response
    /// (["SELLER_ARRANGED_LOCAL_PICKUP"], ["SHIP_TO_HOME"], or both).</summary>
    public Dictionary<string, string[]> ItemDeliveryOptions { get; } = new();

    /// <summary>v3.2: itemId -> raw item JSON for the single-item endpoint (serves
    /// exact live-captured payload shapes).</summary>
    public Dictionary<string, string> ItemJson { get; } = new();
    /// <summary>v3.2: how many single-item requests the server answered.</summary>
    public int ItemFetchCount { get; private set; }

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
        if (path.EndsWith("/get_items_by_item_group"))
        {
            var gid = ctx.Request.QueryString["item_group_id"] ?? "";
            GroupVariants.TryGetValue(gid, out var variants);
            await WriteJson(ctx, JsonSerializer.Serialize(new { items = variants ?? new List<object>() }));
            return;
        }
        if (path.Contains("/buy/browse/v1/item/"))
        {
            var id = path[(path.LastIndexOf("/item/") + "/item/".Length)..];
            ItemFetchCount++;
            if (ItemJson.TryGetValue(id, out var rawJson))
            {
                await WriteJson(ctx, rawJson);
                return;
            }
            object? shippingOptions = ItemShipping.TryGetValue(id, out var shipCost)
                ? new[] { new { shippingCost = new { value = shipCost.ToString("0.00"), currency = "USD" } } }
                : null;
            var cat = ItemCategory.TryGetValue(id, out var c)
                ? c
                : "Computers/Tablets & Networking|Computer Components & Parts|Memory (RAM)";
            object? primaryItemGroup = ItemVariationGroup.TryGetValue(id, out var gid)
                ? new { itemGroupId = gid, itemGroupType = "SELLER_DEFINED_VARIATIONS" }
                : null;
            // v3.2: the authoritative local-pickup marker, exactly where the live
            // single-item response carries it.
            object? estimatedAvailabilities = ItemDeliveryOptions.TryGetValue(id, out var delivery)
                ? new object[] { new { deliveryOptions = delivery, estimatedAvailabilityStatus = "IN_STOCK" } }
                : null;
            await WriteJson(ctx, JsonSerializer.Serialize(new
            {
                itemId = id,
                title = "fetched",
                categoryPath = cat,
                localizedAspects = Array.Empty<object>(),
                shippingOptions,
                primaryItemGroup,
                estimatedAvailabilities,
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
        _dbPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"slop-parts-{Guid.NewGuid():N}.db");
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
        itemEndDate = "2099-12-30T00:00:00Z",
        itemLocation = new { postalCode = "10001", country = "US" },
    };

    /// <summary>A variant of a multi-variation item, as returned by get_items_by_item_group.</summary>
    private static object Variant(string varId, string title, string size, string price, string ship) => new
    {
        itemId = $"v1|1234|{varId}",
        title,
        itemWebUrl = "https://www.ebay.com/itm/1234",
        price = new { value = price, currency = "USD" },
        shippingOptions = new object[] { new { shippingCost = new { value = ship, currency = "USD" } } },
        condition = "Used",
        conditionId = "3000",
        localizedAspects = new object[]
        {
            new { name = "SIZE", value = size },
            new { name = "Brand", value = "OEM" },
        },
    };

    private static AppSettings Settings(PartsMockServer server, bool ram = true, bool drives = false) => new()
    {
        EbayAppId = "app", EbayCertId = "cert", ApiBaseUrl = server.BaseUrl,
        ScanGpus = false, ScanRam = ram, ScanDrives = drives, ScanCpus = false,
        DisabledModels = GpuCatalog.LoadDefault().Models.Select(m => m.Id).ToList(),
    };

    [Fact]
    public async Task Parts_Scan_Records_AvgLow3_And_Snapshots()
    {
        // v2.2: RAM searches are PER-STICK ("16GB DDR4 RAM"), so the 2x16GB kits are
        // found by the 16GB-stick search and the single 32GB stick by its own.
        _server.ResultsByQuery["(4GB,8GB) DDR4 RAM"] = new List<object>
        {
            Item("r1", "SK hynix 32GB (2x16GB) DDR4 3200MHz Kit PC4-25600", "56.00", "0.00"),
            Item("r2", "Samsung 32GB Kit (2x16GB) DDR4-3200 PC4-25600 Desktop RAM", "62.00", "5.00"),
            Item("r3", "Crucial 32GB (2x16GB) DDR4 3200MHz Desktop Memory Kit", "70.00", "0.00"),
            Item("rjunk", "BOX ONLY Corsair Vengeance DDR4 3200 32GB (2x16GB) Kit", "9.99", "0.00"),
        };
        _server.ResultsByQuery["(16GB,32GB) DDR4 RAM"] = new List<object>
        {
            Item("r4", "Micron 32GB DDR4-3200 1Rx8 Desktop DIMM", "85.00", "0.00"),
        };
        _server.ResultsByQuery["(8GB,16GB,24GB) DDR5 RAM"] = new List<object>
        {
            Item("d1", "TeamGroup T-Force Vulcan 16GB (1x16GB) RAM DDR5 6000MHz", "54.00", "0.00"),
        };
        _server.ResultsByQuery["1TB NVMe SSD"] = new List<object>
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

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => Settings(_server, ram: true, drives: true));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var summary = await scanner.RunScanAsync("test", null, cts);

        Assert.True(summary.ModelsErr == 0, string.Join("; ", summary.Errors));

        // RAM series avg (one series PER kit config now): the 2x16GB 3200 series got
        // the lowest 3 clean totals 56, 67, 70 -> (56+67+70)/3
        var ram = _db.LatestPoints().Single(p => p.ModelId == "ram-ddr4-32gb");
        Assert.Equal(56.00, ram.Low1Total);
        Assert.Equal(64.333, ram.TrendUsd, 2);   // RAM charts track dollars now
        var snaps = _db.LatestSnapshots("ram-ddr4-32gb", 12);
        Assert.Contains(snaps, s => s.ItemId == "r1" && s.Sticks == 2 && s.CapacityGb == 32);
        Assert.DoesNotContain(snaps, s => s.ItemId == "rjunk");

        // v5.0: the single 32GB stick found by the other chunk joins the SAME series -
        // the merged pool has all four clean listings and the price point is the
        // cheapest three of them.
        Assert.Contains(snaps, s => s.ItemId == "r4" && s.Sticks == 1);

        // DDR5 16GB single stick
        var ddr5 = _db.LatestPoints().Single(p => p.ModelId == "ram-ddr5-16gb");
        Assert.Equal(54.0, ddr5.TrendUsd, 3);

        // Drives: avg of lowest 3 CLEAN totals: v1=62, v3=69, v2=66+4=70 -> (62+69+70)/3.
        // v7.9: v4 (KingSpec, 58+6=64) is no longer clean - the brand is not on the
        // reliability list (the owner's data stored such no-name SSDs as clean
        // prices) - so it is flagged for review, and a flagged listing never counts.
        var nvme = _db.LatestPoints().Single(p => p.ModelId == "drv-nvme4-1tb");   // all four mock listings are Gen4 models
        Assert.Equal((62 + 69 + 70) / 3.0, nvme.AvgLow3, 2);
        Assert.Equal(62, nvme.Low1Total);
    }

    [Fact]
    public async Task Deep_Verify_Patches_Shipping_And_Promotes()
    {
        // Search omits shipping for r1; the single-item endpoint reveals $6 -> clean after patch.
        _server.ResultsByQuery["(4GB,8GB) DDR4 RAM"] = new List<object>
        {
            Item("r1", "SK hynix 32GB (2x16GB) DDR4 3200MHz Kit", "56.00", ""),
            Item("r2", "Samsung 32GB Kit (2x16GB) DDR4-3200 Desktop RAM", "62.00", "5.00"),
            Item("r3", "Crucial 32GB (2x16GB) DDR4 3200MHz Memory Kit", "70.00", "0.00"),
        };
        _server.ItemShipping["r1"] = 6.00m;

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => Settings(_server));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await scanner.RunScanAsync("test", null, cts);

        var point = _db.LatestPoints().Single(p => p.ModelId == "ram-ddr4-32gb");
        // r1 total is now 62.00 ($56 + $6 ship) - still the cheapest
        Assert.Equal("r1", point.Low1ItemId);
        Assert.Equal(62.00, point.Low1Total, 2);
    }

    [Fact]
    public async Task MultiVariation_Listing_Is_Rejected_Not_Expanded()
    {
        // v3.1 owner spec ("kick out the big multi listings, they are never worth
        // it"): a "drop-down" 1TB/2TB NVMe listing whose search price is only the
        // 1TB variant is REJECTED outright - the price-point comes from the real
        // single-config listings only. The v2.4/v3.0 per-selection expansion (one
        // extra group call per variation root) is gone.
        _server.ResultsByQuery["1TB NVMe SSD"] = new List<object>
        {
            Item("g1", "OEM NVMe Gen4 M.2 SSD 1TB 2TB - choose capacity", "58.00", "0.00",
                "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives"),
            Item("v2", "Samsung 980 PRO 1TB NVMe Gen4 M.2 SSD", "66.00", "0.00",
                "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives"),
            Item("v3", "WD Black SN850X 1TB NVMe Gen4 M.2 SSD", "69.00", "4.00",
                "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives"),
        };
        _server.ItemVariationGroup["g1"] = "777";     // the item IS a variation root

        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => Settings(_server, ram: false, drives: true));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var summary = await scanner.RunScanAsync("test", null, cts);
        Assert.True(summary.ModelsErr == 0, string.Join("; ", summary.Errors));

        // The 1TB series' price point comes from the real single-config listings
        // only - the pick-list parent never enters, and no ?var= rows exist.
        var point = _db.LatestPoints().Single(p => p.ModelId == "drv-nvme4-1tb");   // Gen4 models
        Assert.Equal("v2", point.Low1ItemId);
        Assert.Equal(66.00, point.Low1Total, 2);
        Assert.DoesNotContain(point.Low1Url, "var=");
        // cheapest totals: v2=66, v3=73 -> the avg of what exists
        Assert.Equal((66 + 73) / 2.0, point.AvgLow3, 2);

        // The multi-option title never reaches ANY series' stats.
        Assert.DoesNotContain(_db.LatestPoints(), p => p.ModelId == "drv-nvme4-2tb");
        Assert.Empty(_db.LatestSnapshots("drv-nvme4-1tb", 12).Where(s => s.ItemId == "g1" && s.Flag.Length == 0));
    }

    [Fact]
    public async Task Scan_Category_Toggles_Work()
    {
        _server.ResultsByQuery["1TB NVMe SSD"] = new List<object>
        {
            Item("v1", "Samsung 980 PRO 1TB NVMe Gen4 M.2 SSD", "62.00", "0.00",
                "Computers/Tablets & Networking|Computer Components & Parts|Solid State Drives"),
        };
        var scanner = new ScanService(GpuCatalog.LoadDefault(), _db, () => Settings(_server, ram: false, drives: true));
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
        _dbPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"slop-db16-{Guid.NewGuid():N}.db");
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
        Assert.Equal(45, Point("ram-ddr4-32gb", avg: 1.4, perGb: 1.4, avg3Total: 45).TrendUsd);
        Assert.Equal(39.99, Point("ram-ddr5-16gb", avg: 3.1, perGb: 3.1, avg3Total: null, low1Total: 39.99).TrendUsd);
        Assert.Equal(64.5, Point("drv-nvme-1tb", avg: 64.5, perGb: 0.064, avg3Total: null).TrendUsd);
        Assert.Equal(210, Point("rtx-3080-10gb", avg: 210, perGb: null, avg3Total: null).TrendUsd);
    }

    [Fact]
    public void Variation_Group_Round_Trips_Through_The_Verification_Cache()
    {
        _db.SavePartVerification("i1", true, "", 5.0, "group-1");
        var cached = _db.GetPartVerification("i1");
        Assert.NotNull(cached);
        Assert.True(cached!.Value.ok);
        Assert.Equal("group-1", cached.Value.variationGroup);

        // Old cached rows (pre-v1.7, no group stored) read back as not-a-variation.
        _db.SavePartVerification("i2", true, "", 3.0);
        var old = _db.GetPartVerification("i2");
        Assert.Null(old!.Value.variationGroup);
    }

    [Fact]
    public void LatestSnapshotsBatch_Returns_Latest_Run_For_Each_Model_In_One_Query()
    {
        var t1 = DateTime.UtcNow.AddDays(-2);
        var t2 = DateTime.UtcNow;
        _db.InsertSnapshots(1, "ram-ddr4-32gb", t1, new[] { Snap("a", 1, "old") });
        _db.InsertSnapshots(2, "ram-ddr4-32gb", t2, new[] { Snap("b", 1, "new1"), Snap("c", 2, "new2") });
        _db.InsertSnapshots(3, "drv-nvme-1tb", t2, new[] { Snap("d", 1, "drv1") });

        var all = _db.LatestSnapshotsBatch(new[] { "ram-ddr4-32gb", "drv-nvme-1tb", "ram-ddr5-16gb" }, 10);
        Assert.Equal(2, all.Count);
        Assert.Equal(2, all["ram-ddr4-32gb"].Count);
        Assert.Equal("new1", all["ram-ddr4-32gb"][0].Title);
        Assert.Equal(1, all["ram-ddr4-32gb"][0].Rank);
        Assert.Equal("drv1", all["drv-nvme-1tb"][0].Title);
    }

    private static ListingSnapshotRow Snap(string itemId, int rank, string title) => new()
    {
        ItemId = itemId, Rank = rank, Title = title, Price = 10, Ship = 0, Total = 10,
        Url = "https://x", Flag = "",
    };
}
