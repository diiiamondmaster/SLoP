using System;
using System.Collections.Generic;
using System.Linq;
using GPUScout.Core;
using Xunit;
using Xunit.Abstractions;

namespace GPUScout.Tests;

/// <summary>v6.1.2 - the four owner reports, each pinned by a regression test:
/// (1) coolers/cases/monitors/laptops invisible in the listing browser/graph
///     (a MainWindow wiring bug - covered by UiWiringTests),
/// (2) the what-if drawer showing empty boilerplate instead of quantified pivots,
/// (3) Reg ECC RAM paired with the non-Xeon i7 Extremes on x79/x99,
/// (4) AM4-only coolers linked to Intel builds (price/listing/backup mismatch)
///     and ended listings priced by the wizard (the 2TB HDD the browser could
///     not find).</summary>
public class V612WizardFixTests
{
    private readonly ITestOutputHelper _out;
    public V612WizardFixTests(ITestOutputHelper o) => _out = o;

    private static readonly GpuCatalog Gpus = GpuCatalog.LoadDefault();
    private static readonly CpuCatalog Cpus = CpuCatalog.LoadDefault();

    private static ListingSnapshotRow Row(string itemId, double total, string title = "listing",
        string attrs = "", string endTime = "", int sticks = 0, string flag = "") => new()
    {
        ItemId = itemId, Title = title, Total = total, Flag = flag, Rank = 1,
        Url = "https://ebay.example/" + itemId, Attrs = attrs, EndTime = endTime,
        Sticks = itemId.StartsWith("ram-", StringComparison.Ordinal) ? (sticks > 0 ? sticks : 2) : sticks,
    };

    private static WizardSolver Solver(IReadOnlyDictionary<string, List<ListingSnapshotRow>> listings) =>
        new(Gpus, Cpus, new WizardMarket
        {
            Listings = listings,
            TrendUsd = new Dictionary<string, double>(),
        });

    // ---------------- ECC with non-Xeon x79/x99 ----------------

    [Fact]
    public void NonXeon_X99_Cpu_Never_Gets_Reg_Ecc_Ram()
    {
        // The i7-5820K (LGA 2011-3, DDR4) shares its socket with Xeons: the
        // cheaper registered-ECC kit must NOT be picked for it.
        var res = Solver(new Dictionary<string, List<ListingSnapshotRow>>
        {
            ["gtx-1080-ti"] = new() { Row("gpu-1", 260) },
            ["cpu-i7-5820k"] = new() { Row("cpu-1", 90) },
            ["mobo-lga-2011-3"] = new() { Row("mb-1", 110) },
            ["ram-ddr4-32gb"] = new() { Row("ram-1", 90) },        // consumer UDIMM, pricier
            ["ram-ddr4-reg-32gb"] = new() { Row("ram-2", 45) },    // Reg ECC, cheaper
            ["drv-nvme3-1tb"] = new() { Row("drv-1", 55) },
            ["psu-650w"] = new() { Row("psu-1", 58) },
            ["cooler-air"] = new() { Row("cl-1", 25, "tower cooler", "sockets=LGA2011-3") },
            ["case-atx"] = new() { Row("cs-1", 55, "ATX case", "form=ATX") },
        }).Solve(new WizardRequest
        {
            Preset = WizardPresets.FullPc,
            BudgetUsd = 900,
            MonitorResolution = "1080p",
            RefreshTier = "60-75",
            RamCapacityGb = 32,
            StorageTier = "1tb-nvme",
            Workload = "Gaming",
        });
        var ram = res.AllBuilds.FirstOrDefault()?.Parts.GetValueOrDefault(WizardSlot.Ram);
        Assert.NotNull(ram);
        Assert.Equal("ram-ddr4-32gb", ram.Id);
        _out.WriteLine($"i7-5820K RAM pick: {ram.Name} ({ram.Detail})");
    }

    [Fact]
    public void Xeon_X99_Prefers_Registered_Ecc()
    {
        // The E5-2680 v4 officially takes registered DDR4: with both families
        // live, the registered kit wins the pick even when the consumer kit is
        // slightly cheaper.
        var res = Solver(new Dictionary<string, List<ListingSnapshotRow>>
        {
            ["gtx-1080-ti"] = new() { Row("gpu-1", 260) },
            ["cpu-e5-2680-v4"] = new() { Row("cpu-1", 60) },
            ["mobo-lga-2011-3"] = new() { Row("mb-1", 110) },
            ["ram-ddr4-32gb"] = new() { Row("ram-1", 48) },
            ["ram-ddr4-reg-32gb"] = new() { Row("ram-2", 52) },
            ["drv-nvme3-1tb"] = new() { Row("drv-1", 55) },
            ["psu-650w"] = new() { Row("psu-1", 58) },
            ["cooler-air"] = new() { Row("cl-1", 25, "tower cooler", "sockets=LGA2011-3") },
            ["case-atx"] = new() { Row("cs-1", 55, "ATX case", "form=ATX") },
        }).Solve(new WizardRequest
        {
            Preset = WizardPresets.FullPc,
            BudgetUsd = 900,
            MonitorResolution = "1080p",
            RefreshTier = "60-75",
            RamCapacityGb = 32,
            StorageTier = "1tb-nvme",
            Workload = "Gaming",
        });
        var ram = res.AllBuilds.FirstOrDefault()?.Parts.GetValueOrDefault(WizardSlot.Ram);
        Assert.NotNull(ram);
        Assert.Equal("ram-ddr4-reg-32gb", ram.Id);
    }

    [Fact]
    public void Xeon_X99_Reg_Fallback_Warns()
    {
        // No registered listing at all: the consumer kit is a FLAGGED fallback,
        // never a silent pick.
        var res = Solver(new Dictionary<string, List<ListingSnapshotRow>>
        {
            ["gtx-1080-ti"] = new() { Row("gpu-1", 260) },
            ["cpu-e5-2680-v4"] = new() { Row("cpu-1", 60) },
            ["mobo-lga-2011-3"] = new() { Row("mb-1", 110) },
            ["ram-ddr4-32gb"] = new() { Row("ram-1", 90) },
            ["drv-nvme3-1tb"] = new() { Row("drv-1", 55) },
            ["psu-650w"] = new() { Row("psu-1", 58) },
            ["cooler-air"] = new() { Row("cl-1", 25, "tower cooler", "sockets=LGA2011-3") },
            ["case-atx"] = new() { Row("cs-1", 55, "ATX case", "form=ATX") },
        }).Solve(new WizardRequest
        {
            Preset = WizardPresets.FullPc,
            BudgetUsd = 900,
            MonitorResolution = "1080p",
            RefreshTier = "60-75",
            RamCapacityGb = 32,
            StorageTier = "1tb-nvme",
            Workload = "Gaming",
        });
        var ram = res.AllBuilds.FirstOrDefault()?.Parts.GetValueOrDefault(WizardSlot.Ram);
        Assert.NotNull(ram);
        Assert.Equal("ram-ddr4-32gb", ram.Id);
        Assert.Contains(ram.Warnings, w => w.Contains("registered", StringComparison.OrdinalIgnoreCase));
    }

    // ---------------- cooler platform matching ----------------

    [Fact]
    public void Intel_Build_Never_Links_An_Am4_Only_Cooler()
    {
        // The air-cooler series pool holds an AM4-only cooler (cheapest) and an
        // Intel 115x cooler. The pick's price, linked listing AND every backup
        // must all fit the CPU socket.
        var res = Solver(new Dictionary<string, List<ListingSnapshotRow>>
        {
            ["gtx-1080-ti"] = new() { Row("gpu-1", 260) },
            ["cpu-i7-7700k"] = new() { Row("cpu-1", 80) },
            ["mobo-lga-1151-v1"] = new() { Row("mb-1", 55) },
            ["ram-ddr4-16gb"] = new() { Row("ram-1", 27) },
            ["drv-nvme3-1tb"] = new() { Row("drv-1", 55) },
            ["psu-650w"] = new() { Row("psu-1", 58) },
            ["cooler-air"] = new()
            {
                Row("cl-1", 18, "AMD AM4 tower cooler", "sockets=AM4"),
                Row("cl-2", 24, "Intel LGA115x tower cooler", "sockets=LGA115X"),
            },
            ["case-atx"] = new() { Row("cs-1", 55, "ATX case", "form=ATX") },
        }).Solve(new WizardRequest
        {
            Preset = WizardPresets.FullPc,
            BudgetUsd = 700,
            MonitorResolution = "1080p",
            RefreshTier = "60-75",
            RamCapacityGb = 16,
            StorageTier = "1tb-nvme",
            Workload = "Gaming",
        });
        var cl = res.AllBuilds.FirstOrDefault()?.Parts.GetValueOrDefault(WizardSlot.Cooler);
        Assert.NotNull(cl);
        Assert.Equal(24, (int)cl.PriceUsd!.Value);
        Assert.NotNull(cl.Chosen);
        Assert.DoesNotContain("AM4", cl.Chosen.Title, StringComparison.Ordinal);
        Assert.All(cl.Listings, l => Assert.True(
            WizardSolver.CoolerSocketFits(PartListing.AttrOf(l.Attrs, "sockets") ?? "", "LGA 1151 v1"),
            $"backup listing '{l.Title}' does not fit the CPU socket"));
        Assert.Equal(1, cl.Listings.Count);
        _out.WriteLine($"cooler: {cl.PriceUsd} chosen={cl.Chosen.Title} backups={cl.Listings.Count}");
    }

    [Fact]
    public void Amd_Build_Never_Links_An_Intel_Only_Cooler()
    {
        // ...and vice versa: the AM4 CPU must not get the Intel-only cooler.
        var res = Solver(new Dictionary<string, List<ListingSnapshotRow>>
        {
            ["gtx-1080-ti"] = new() { Row("gpu-1", 260) },
            ["cpu-ryzen-5-3600"] = new() { Row("cpu-1", 95) },
            ["mobo-am4"] = new() { Row("mb-1", 85) },
            ["ram-ddr4-16gb"] = new() { Row("ram-1", 27) },
            ["drv-nvme3-1tb"] = new() { Row("drv-1", 55) },
            ["psu-650w"] = new() { Row("psu-1", 58) },
            ["cooler-air"] = new()
            {
                Row("cl-1", 18, "Intel LGA115x tower cooler", "sockets=LGA115X"),
                Row("cl-2", 24, "AMD AM4 tower cooler", "sockets=AM4"),
            },
            ["case-atx"] = new() { Row("cs-1", 55, "ATX case", "form=ATX") },
        }).Solve(new WizardRequest
        {
            Preset = WizardPresets.FullPc,
            BudgetUsd = 700,
            MonitorResolution = "1080p",
            RefreshTier = "60-75",
            RamCapacityGb = 16,
            StorageTier = "1tb-nvme",
            Workload = "Gaming",
        });
        var cl = res.AllBuilds.FirstOrDefault()?.Parts.GetValueOrDefault(WizardSlot.Cooler);
        Assert.NotNull(cl);
        Assert.NotNull(cl.Chosen);
        Assert.Contains("AM4", cl.Chosen.Title, StringComparison.Ordinal);
        Assert.All(cl.Listings, l => Assert.True(
            WizardSolver.CoolerSocketFits(PartListing.AttrOf(l.Attrs, "sockets") ?? "", "AM4")));
    }

    [Fact]
    public void Cooler_Socket_Fit_Rules()
    {
        // Empty cooler list = universal (with the verify warning at pick time).
        Assert.True(WizardSolver.CoolerSocketFits("", "LGA 1700"));
        // An AM4-stated cooler does not fit Intel sockets and vice versa.
        Assert.False(WizardSolver.CoolerSocketFits("AM4", "LGA 1700"));
        Assert.False(WizardSolver.CoolerSocketFits("LGA1700", "AM4"));
        // Multi-socket lists match each of their sockets.
        Assert.True(WizardSolver.CoolerSocketFits("AM4,AM5", "AM5"));
        Assert.True(WizardSolver.CoolerSocketFits("LGA1700,AM4", "LGA 1700"));
        // The 115x family covers 1150/1151/1155/1156.
        Assert.True(WizardSolver.CoolerSocketFits("LGA115X", "LGA 1151 v2"));
        Assert.True(WizardSolver.CoolerSocketFits("LGA1150", "LGA 1151 v1"));
    }

    // ---------------- ended listings ----------------

    [Fact]
    public void Wizard_Never_Prices_An_Ended_Listing()
    {
        var ended = DateTime.UtcNow.AddDays(-3).ToString("o");
        var res = Solver(new Dictionary<string, List<ListingSnapshotRow>>
        {
            ["gtx-1080-ti"] = new() { Row("gpu-1", 260) },
            ["cpu-ryzen-5-3600"] = new() { Row("cpu-1", 95) },
            ["mobo-am4"] = new() { Row("mb-1", 85) },
            ["ram-ddr4-16gb"] = new() { Row("ram-1", 27) },
            ["drv-hdd-2tb"] = new()
            {
                Row("drv-1", 25, "2TB SATA hard drive", endTime: ended),  // ended 3 days ago
                Row("drv-2", 34, "2TB SATA hard drive", endTime: ""),   // live
            },
            ["psu-650w"] = new() { Row("psu-1", 58) },
            ["cooler-air"] = new() { Row("cl-1", 25, "tower cooler", "sockets=AM4") },
            ["case-atx"] = new() { Row("cs-1", 55, "ATX case", "form=ATX") },
        }).Solve(new WizardRequest
        {
            Preset = WizardPresets.FullPc,
            BudgetUsd = 700,
            MonitorResolution = "1080p",
            RefreshTier = "60-75",
            RamCapacityGb = 16,
            StorageTier = "2tb-hdd",
            Workload = "Gaming",
        });
        var pick = res.AllBuilds.FirstOrDefault()?.Parts.GetValueOrDefault(WizardSlot.Storage);
        Assert.NotNull(pick);
        Assert.Equal(34, (int)pick.PriceUsd!.Value);
        Assert.All(pick.Listings, l => Assert.True(l.IsLive));
    }

    // ---------------- what-if pivots ----------------

    [Fact]
    public void WhatIf_Pivots_Are_Quantified_And_Present()
    {
        var res = Solver(new Dictionary<string, List<ListingSnapshotRow>>
        {
            ["gtx-1080-ti"] = new() { Row("gpu-1", 260) },
            ["rtx-3080-10gb"] = new() { Row("gpu-2", 400) },
            ["cpu-ryzen-5-3600"] = new() { Row("cpu-1", 95) },
            ["cpu-i9-9900k"] = new() { Row("cpu-2", 175) },
            ["mobo-am4"] = new() { Row("mb-1", 85) },
            ["mobo-lga-1151-v2"] = new() { Row("mb-2", 78) },
            ["ram-ddr4-32gb"] = new() { Row("ram-1", 52) },
            ["ram-ddr4-64gb"] = new() { Row("ram-3", 95) },
            ["drv-nvme3-1tb"] = new() { Row("drv-1", 55) },
            ["psu-650w"] = new() { Row("psu-1", 58) },
            ["cooler-air"] = new() { Row("cl-1", 25, "tower cooler", "sockets=AM4") },
            ["case-atx"] = new() { Row("cs-1", 55, "ATX case", "form=ATX") },
            ["mon-27-1080p"] = new() { Row("mn-1", 90, "27 inch monitor", "inches=27;hz=144;res=1080p") },
        }).Solve(new WizardRequest
        {
            Preset = WizardPresets.FullPc,
            BudgetUsd = 800,
            MonitorResolution = "1440p",
            RefreshTier = "144-180",
            RamCapacityGb = 32,
            StorageTier = "1tb-nvme",
            Workload = "Gaming",
        });
        _out.WriteLine("pivots:");
        foreach (var p in res.Pivots) _out.WriteLine("  * " + p);
        Assert.NotEmpty(res.Pivots);
        // The refresh trade-off is quantified at every tier (used to only fire
        // at 240Hz+): numbers + the tier names must be in the text.
        Assert.Contains(res.Pivots, p =>
            p.Contains("144-180Hz -> 90-120Hz", StringComparison.Ordinal) &&
            p.Contains("CGS", StringComparison.Ordinal));
        // Every pivot is a quantified "what if" - starts with the label.
        Assert.All(res.Pivots, p => Assert.StartsWith("What if:", p, StringComparison.Ordinal));
    }

    [Fact]
    public void WhatIf_Stretch_Or_Beyond_Budget_Is_Quantified()
    {
        // Budget far below the market: the drawer must still say what a bit
        // more money buys instead of nothing at all.
        var res = Solver(new Dictionary<string, List<ListingSnapshotRow>>
        {
            ["gtx-1080-ti"] = new() { Row("gpu-1", 260) },
            ["cpu-ryzen-5-3600"] = new() { Row("cpu-1", 95) },
            ["mobo-am4"] = new() { Row("mb-1", 85) },
            ["ram-ddr4-16gb"] = new() { Row("ram-1", 27) },
            ["drv-nvme3-1tb"] = new() { Row("drv-1", 55) },
            ["psu-650w"] = new() { Row("psu-1", 58) },
            ["cooler-air"] = new() { Row("cl-1", 25, "tower cooler", "sockets=AM4") },
            ["case-atx"] = new() { Row("cs-1", 55, "ATX case", "form=ATX") },
        }).Solve(new WizardRequest
        {
            Preset = WizardPresets.FullPc,
            BudgetUsd = 650,     // the cheapest full build is ~$650... tight
            MonitorResolution = "1080p",
            RefreshTier = "60-75",
            RamCapacityGb = 16,
            StorageTier = "1tb-nvme",
            Workload = "Gaming",
        });
        _out.WriteLine("pivots:");
        foreach (var p in res.Pivots) _out.WriteLine("  * " + p);
        Assert.NotEmpty(res.Pivots);
        Assert.All(res.Pivots, p => Assert.StartsWith("What if:", p, StringComparison.Ordinal));
    }

    // ---------------- monitor pick listing set ----------------

    [Fact]
    public void Monitor_Pick_Listings_Meet_The_Refresh_Target()
    {
        var res = Solver(new Dictionary<string, List<ListingSnapshotRow>>
        {
            ["gtx-1080-ti"] = new() { Row("gpu-1", 260) },
            ["cpu-ryzen-5-3600"] = new() { Row("cpu-1", 95) },
            ["mobo-am4"] = new() { Row("mb-1", 85) },
            ["ram-ddr4-16gb"] = new() { Row("ram-1", 27) },
            ["drv-nvme3-1tb"] = new() { Row("drv-1", 55) },
            ["psu-650w"] = new() { Row("psu-1", 58) },
            ["cooler-air"] = new() { Row("cl-1", 25, "tower cooler", "sockets=AM4") },
            ["case-atx"] = new() { Row("cs-1", 55, "ATX case", "form=ATX") },
            ["mon-27-1080p"] = new()
            {
                Row("mn-1", 70, "27 inch 60Hz office monitor", "inches=27;hz=60;res=1080p"),
                Row("mn-2", 95, "27 inch 144Hz monitor", "inches=27;hz=144;res=1080p"),
            },
        }).Solve(new WizardRequest
        {
            Preset = WizardPresets.FullPc,
            BudgetUsd = 900,
            MonitorResolution = "1080p",
            RefreshTier = "144-180",
            RamCapacityGb = 16,
            StorageTier = "1tb-nvme",
            Workload = "Gaming",
        });
        var mon = res.AllBuilds.FirstOrDefault()?.Parts.GetValueOrDefault(WizardSlot.Monitor);
        Assert.NotNull(mon);
        Assert.Equal(95, (int)mon.PriceUsd!.Value);
        Assert.All(mon.Listings, l =>
            Assert.True(!int.TryParse(PartListing.AttrOf(l.Attrs, "hz"), out var hz) || hz >= 144));
    }

    // ---------------- RAM kit listing set ----------------

    [Fact]
    public void Ram_Kit_Pick_Links_The_Same_Stick_Composition()
    {
        var res = Solver(new Dictionary<string, List<ListingSnapshotRow>>
        {
            ["gtx-1080-ti"] = new() { Row("gpu-1", 260) },
            ["cpu-ryzen-5-3600"] = new() { Row("cpu-1", 95) },
            ["mobo-am4"] = new() { Row("mb-1", 85) },
            ["drv-nvme3-1tb"] = new() { Row("drv-1", 55) },
            ["psu-650w"] = new() { Row("psu-1", 58) },
            ["cooler-air"] = new() { Row("cl-1", 25, "tower cooler", "sockets=AM4") },
            ["case-atx"] = new() { Row("cs-1", 55, "ATX case", "form=ATX") },
            ["ram-ddr4-32gb"] = new()
            {
                Row("ram-1", 45, "32GB (2x16GB) DDR4 kit", sticks: 2),
                Row("ram-2", 70, "32GB (2x16GB) DDR4 kit", sticks: 2),
                Row("ram-3", 30, "32GB DDR4 single stick", sticks: 1),
            },
        }).Solve(new WizardRequest
        {
            Preset = WizardPresets.FullPc,
            BudgetUsd = 800,
            MonitorResolution = "1080p",
            RefreshTier = "60-75",
            RamCapacityGb = 32,
            StorageTier = "1tb-nvme",
            Workload = "Gaming",
        });
        var ram = res.AllBuilds.FirstOrDefault()?.Parts.GetValueOrDefault(WizardSlot.Ram);
        Assert.NotNull(ram);
        // The 2-stick kit wins the pick, and every linked listing/backup is a
        // 2-stick kit - the single-stick listing never appears behind it.
        Assert.Equal(45, (int)ram.PriceUsd!.Value);
        Assert.All(ram.Listings, l => Assert.True(l.Sticks is null or 2));
    }
}
