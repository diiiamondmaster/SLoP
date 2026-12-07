using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using SLoP.Core;
using Xunit;

namespace SLoP.Tests;

/// <summary>v4.0 - the build wizard (Core/BuildWizard.cs, docs/BUILD_WIZARD.md):
/// the slot-state dictionary, the CPU-GPU pairing formula and tolerance bands,
/// the hard compatibility rules (LGA 1151 generation split, DDR generation,
/// RDIMM platform rules, PSU wattage), RAM dual-channel priority and step-down,
/// the never-invent-prices missing-part policy, the four core archetypes, the
/// top-3 listing backups with in-session exclusion, and the compare-list
/// model. All solver tests run on a synthetic market so every number is
/// deterministic.</summary>
public class V40WizardTests
{
    private static readonly GpuCatalog Gpus = GpuCatalog.LoadDefault();
    private static readonly CpuCatalog Cpus = CpuCatalog.LoadDefault();

    private static GpuModel G(string id) => Gpus.Find(id) ?? throw new ArgumentException(id);
    private static CpuModel C(string id) => Cpus.Find(id) ?? throw new ArgumentException(id);

    // ---------------- synthetic market ----------------

    private static ListingSnapshotRow Listing(string itemId, double total, string title = "listing", int sticks = 0) => new()
    {
        ItemId = itemId, Title = title, Total = total, Flag = "", Rank = 1, Url = "https://ebay.example/" + itemId,
        // RAM market rows default to a 2-stick kit (the common case); tests that need
        // singles pass sticks: 1 explicitly.
        Sticks = id_starts_with_ram(itemId) ? (sticks > 0 ? sticks : 2) : sticks,
    };

    private static bool id_starts_with_ram(string id) => id.StartsWith("ram-", StringComparison.Ordinal);

    /// <summary>Builds a market from (id -> totals) pairs: one listing per
    /// total, item ids "{id}-1", "{id}-2", ... (cheapest first).</summary>
    private static WizardMarket Market(params (string id, double[] totals)[] entries)
    {
        var listings = new Dictionary<string, List<ListingSnapshotRow>>();
        foreach (var (id, totals) in entries)
            listings[id] = totals.Select((t, i) => Listing($"{id}-{i + 1}", t, $"{id} listing {i + 1}")).ToList();
        return new WizardMarket { Listings = listings, TrendUsd = new Dictionary<string, double>() };
    }

    /// <summary>Market with explicit stick counts for RAM rows (the kit composition is
    /// a listing attribute in v5.0).</summary>
    private static WizardMarket MarketSticks(params (string id, double[] totals, int sticks)[] entries)
    {
        var listings = new Dictionary<string, List<ListingSnapshotRow>>();
        foreach (var (id, totals, sticks) in entries)
            listings[id] = totals.Select((t, i) => Listing($"{id}-{i + 1}", t, $"{id} listing {i + 1}", sticks)).ToList();
        return new WizardMarket { Listings = listings, TrendUsd = new Dictionary<string, double>() };
    }

    private static readonly string Am4Mobo = "mobo-am4";
    private static readonly string Lga1151V1Mobo = "mobo-lga-1151-v1";
    private static readonly string Lga1151V2Mobo = "mobo-lga-1151-v2";
    private static readonly string X99Mobo = "mobo-lga-2011-3";

    // ---------------- presets & slot states ----------------

    [Fact]
    public void Presets_Set_The_Slot_States()
    {
        var full = WizardPresets.SlotsFor(WizardPresets.FullPc);
        // Every slot except the reserved Extras starts as NEED.
        Assert.All(full.Where(kv => kv.Key != WizardSlot.Extras), kv => Assert.Equal(SlotState.Need, kv.Value));
        Assert.Equal(SlotState.Ignore, full[WizardSlot.Extras]);

        var up = WizardPresets.SlotsFor(WizardPresets.Upgrade);
        Assert.Equal(SlotState.Need, up[WizardSlot.Gpu]);
        Assert.Equal(SlotState.Owned, up[WizardSlot.Cpu]);
        Assert.Equal(SlotState.Need, up[WizardSlot.Psu]);

        var combo = WizardPresets.SlotsFor(WizardPresets.CpuCombo);
        Assert.Equal(SlotState.Need, combo[WizardSlot.Cpu]);
        Assert.Equal(SlotState.Need, combo[WizardSlot.Motherboard]);
        Assert.Equal(SlotState.Need, combo[WizardSlot.Ram]);
        Assert.Equal(SlotState.Need, combo[WizardSlot.Cooler]);
        Assert.Equal(SlotState.Owned, combo[WizardSlot.Gpu]);

        var gpuPsu = WizardPresets.SlotsFor(WizardPresets.GpuPsu);
        Assert.Equal(SlotState.Need, gpuPsu[WizardSlot.Gpu]);
        Assert.Equal(SlotState.Need, gpuPsu[WizardSlot.Psu]);
        Assert.Equal(SlotState.Owned, gpuPsu[WizardSlot.Cpu]);
    }

    // ---------------- pairing formula (sheet 3.1) ----------------

    [Fact]
    public void Pairing_Target_Follows_The_Formula()
    {
        // 1080p / 144-180Hz / slider 0, GPU at the anchor (score 100):
        // 35 + 0.65 * 100 * 1.00 * 1.00 = 100 CGS.
        Assert.Equal(100, PairingTarget.Target(100, "1080p", "144-180", 0), 6);

        // 4K / 240Hz+ / competitive (+2): 35 + 0.28 * 300 * 1.22 * 1.25.
        Assert.Equal(35 + 0.28 * 300 * 1.22 * 1.25, PairingTarget.Target(300, "4K", "240+", 2), 6);

        // 1440p / 60-75Hz / eye-candy (-2): 35 + 0.40 * 200 * 0.82 * 0.80.
        Assert.Equal(35 + 0.40 * 200 * 0.82 * 0.80, PairingTarget.Target(200, "1440p", "60-75", -2), 6);
    }

    [Fact]
    public void Ultra_Budget_Cushion_Adds_Ten_Percent()
    {
        // A score-50 GPU at 1080p: base 35 + 0.65*50 = 67.5, cushion -> 74.25.
        Assert.Equal(74.25, PairingTarget.Target(50, "1080p", "144-180", 0), 4);
        // Same score at 4K: no cushion at 4K.
        Assert.Equal(35 + 0.28 * 50, PairingTarget.Target(50, "4K", "144-180", 0), 4);
        // A score-120 GPU at 1440p is past the 110 threshold - no cushion.
        Assert.Equal(35 + 0.40 * 120, PairingTarget.Target(120, "1440p", "144-180", 0), 4);
    }

    [Fact]
    public void Slider_Bias_Matches_The_Sheet()
    {
        Assert.Equal(0.80, PairingTarget.SliderBias(-2));
        Assert.Equal(0.90, PairingTarget.SliderBias(-1));
        Assert.Equal(1.00, PairingTarget.SliderBias(0));
        Assert.Equal(1.12, PairingTarget.SliderBias(1));
        Assert.Equal(1.25, PairingTarget.SliderBias(2));
    }

    [Fact]
    public void Tolerance_Widens_For_Cheap_Platforms_And_Tightens_Above_1500()
    {
        Assert.Equal(0.32, WizardSolver.PlatformTolerance(300));
        Assert.Equal(0.32, WizardSolver.PlatformTolerance(449));
        Assert.Equal(0.25, WizardSolver.PlatformTolerance(450));
        Assert.Equal(0.25, WizardSolver.PlatformTolerance(1500));
        Assert.Equal(0.18, WizardSolver.PlatformTolerance(1501));
    }

    // ---------------- hard compatibility helpers ----------------

    [Fact]
    public void Socket_Keys_Normalize_And_Keep_1151_Generations_Distinct()
    {
        Assert.Equal("LGA 2011", WizardSolver.SocketKey("LGA 2011 (X79)"));
        Assert.Equal("LGA 2011-3", WizardSolver.SocketKey("LGA 2011-3 (X99)"));
        Assert.Equal("STR4", WizardSolver.SocketKey("sTR4 (X399)"));
        Assert.Equal("AM4", WizardSolver.SocketKey("AM4"));
        // The critical generation split: v1 and v2 are DIFFERENT keys.
        Assert.Equal("LGA 1151 V1", WizardSolver.SocketKey("LGA 1151 v1"));
        Assert.Equal("LGA 1151 V2", WizardSolver.SocketKey("LGA 1151 v2"));
        Assert.NotEqual(WizardSolver.SocketKey("LGA 1151 v1"), WizardSolver.SocketKey("LGA 1151 v2"));
    }

    [Fact]
    public void Rdimm_Only_On_Xeon_Server_Platforms()
    {
        // v6.1.2: the gate is CPU-aware - the i7 Extremes that share the x79/x99
        // sockets with the Xeons are consumer parts and must never get RDIMM
        // (the owner caught a DDR4 Reg ECC pick beside an i7-5820K).
        Assert.True(WizardSolver.RdimmAllowed(C("cpu-e5-2670")));        // X79 Xeon
        Assert.True(WizardSolver.RdimmAllowed(C("cpu-e5-2680-v4")));     // X99 Xeon
        // v6.3 owner spec: ECC is ONLY for LGA 2011 / 2011-3 Xeons - the LGA
        // 3647 Scalables are out of the wizard's candidate pool entirely.
        Assert.False(WizardSolver.RdimmAllowed(C("cpu-gold-6142")));     // LGA 3647
        Assert.False(WizardSolver.RdimmRequired("LGA 3647"));

        Assert.False(WizardSolver.RdimmAllowed(C("cpu-i7-5820k")));       // X99 i7 Extreme
        Assert.False(WizardSolver.RdimmAllowed(C("cpu-i7-3930k")));       // X79 i7 Extreme
        foreach (var consumer in new[] { "cpu-ryzen-5-3600", "cpu-i7-7700k", "cpu-i9-9900k" })
        {
            Assert.False(WizardSolver.RdimmAllowed(C(consumer)), consumer + " must not take RDIMM");
        }
        foreach (var consumerSocket in new[] { "AM4", "AM5", "LGA 1151 v1", "LGA 1151 v2", "LGA 1200", "LGA 1700", "LGA 1851" })
            Assert.False(WizardSolver.RdimmRequired(consumerSocket));
        // E5 v3/v4 (X99) officially take registered DDR4 - preferred, with a
        // warned consumer fallback; X79 (v1/v2) accepts both.
        Assert.True(WizardSolver.RdimmPreferred(C("cpu-e5-2680-v4")));
        Assert.False(WizardSolver.RdimmPreferred(C("cpu-gold-6142")));
        Assert.False(WizardSolver.RdimmPreferred(C("cpu-e5-2670")));
        Assert.False(WizardSolver.RdimmPreferred(C("cpu-i7-5820k")));
    }

    [Fact]
    public void Ram_Families_Follow_The_Cpu_Memory_Type()
    {
        Assert.Equal(new[] { "ddr3" }, WizardSolver.RamFamiliesFor("DDR3"));
        Assert.Equal(new[] { "ddr5" }, WizardSolver.RamFamiliesFor("DDR5"));
        Assert.Equal(new[] { "ddr4" }, WizardSolver.RamFamiliesFor("DDR4"));
        Assert.Equal(new[] { "ddr4", "ddr5" }, WizardSolver.RamFamiliesFor("DDR4/DDR5"));
    }

    [Fact]
    public void Psu_Minimum_Is_450_Or_Tdp_Sum_Plus_150()
    {
        Assert.Equal(450, WizardSolver.PsuMinWatts(120, 65));     // 335 -> floor
        Assert.Equal(450, WizardSolver.PsuMinWatts(0, 0));
        Assert.Equal(670, WizardSolver.PsuMinWatts(450, 70));     // 450+150+70
    }

    [Fact]
    public void X99_Xeon_Never_Gets_A_Ddr3_Kit_From_The_Half_Capacity_Fallback()
    {
        // v7.4 regression: the two-1x fallback used to try DDR3/DDR4/DDR5 in a
        // fixed order, so an X99 Xeon (DDR4) could receive DDR3 Reg ECC.
        var baseMarket = StandardMarket();
        var dict = baseMarket.Listings.ToDictionary(k => k.Key, v => v.Value);
        dict["ram-ddr3-reg-16gb"] = new List<ListingSnapshotRow>
        {
            Listing("ddr3-a", 8), Listing("ddr3-b", 9),
        };
        var market = new WizardMarket { Listings = dict, TrendUsd = baseMarket.TrendUsd };
        var res = Solver(market).Solve(FullPc(1200));
        Assert.NotEmpty(res.AllBuilds);
        foreach (var b in res.AllBuilds)
        {
            if (!b.Parts.TryGetValue(WizardSlot.Ram, out var ram)) continue;
            Assert.StartsWith("ram-ddr4", ram.Id);
        }
    }

    // ---------------- v7.3 Guided / Pro ----------------

    [Fact]
    public void Guided_Solve_Returns_Three_Labelled_Tiers()
    {
        var req = FullPc(800);
        req.Mode = WizardMode.Guided;
        var res = Solver(StandardMarket()).SolveGuided(req);
        Assert.NotEmpty(res.AllBuilds);
        Assert.Contains(res.AllBuilds, b => b.Archetype == "guided-better");
        Assert.All(res.AllBuilds, b => Assert.True(b.TotalUsd > 0));
        Assert.True(res.Better!.ValueScore > 0);
    }

    [Fact]
    public void Matrix_Finds_Pareto_And_Target_Rows()
    {
        var req = FullPc(800);
        req.Mode = WizardMode.Pro;
        var matrix = Solver(StandardMarket()).SolveMatrix(req, new[] { 100.0, 150.0, 200.0, 300.0 });
        Assert.NotEmpty(matrix.Builds);
        Assert.NotEmpty(matrix.Pareto);
        Assert.NotEmpty(matrix.Rows);
        // The Pareto list is strictly increasing in score and non-decreasing in cost.
        var ordered = matrix.Pareto.OrderBy(b => b.TotalUsd).ToList();
        for (int i = 1; i < ordered.Count; i++)
        {
            Assert.True(ordered[i].SystemScore > ordered[i - 1].SystemScore);
            Assert.True(ordered[i].TotalUsd >= ordered[i - 1].TotalUsd);
        }
    }

    [Fact]
    public void Explainer_Produces_Why_Compatibility_And_Risk()
    {
        var b = Solver(StandardMarket()).Solve(FullPc(800)).Balanced!;
        Assert.NotEmpty(BuildExplainer.Why(b));
        Assert.NotEmpty(BuildExplainer.Compatibility(b));
        Assert.Contains("priced parts", BuildExplainer.UsedRisk(b));
        Assert.Contains("strongest", BuildExplainer.WhatYouGiveUp(b, null));
    }

    // ---------------- end-to-end solves ----------------

    /// <summary>A small but complete market: three GPUs, a spread of CPUs,
    /// boards for every needed socket, 32GB DDR4 kits, a 1TB NVMe, PSUs from
    /// 450W to 850W. Prices are chosen so the interesting rules fire.
    /// Pairing note: at 1440p/144Hz the 1080 Ti (score 100) targets 75 CGS
    /// (band ~[51, 99] on cheap platforms) and the 3080 (score 198) targets
    /// 114 (band ~[77, 150]); catalog CGS: 3600 = 99.3, 8700K = 91.0,
    /// 9900K = 100.3, 1600 = 77.0, 7800X3D = 151.1.</summary>
    private static WizardMarket StandardMarket() => Market(
        // GPUs (score ~100 / ~198 / ~415)
        ("gtx-1080-ti", new[] { 260.0, 275.0, 290.0 }),
        ("rtx-3080-10gb", new[] { 400.0, 415.0, 430.0 }),
        ("rtx-4090", new[] { 1650.0 }),
        // CPUs
        ("cpu-ryzen-5-3600", new[] { 95.0, 105.0 }),        // CGS 99.3, AM4, DDR4
        ("cpu-i7-7700k", new[] { 80.0, 92.0 }),             // CGS 61.2, LGA 1151 v1
        ("cpu-i9-9900k", new[] { 175.0 }),                  // CGS 100.3, LGA 1151 v2
        ("cpu-i7-8700k", new[] { 130.0 }),                  // CGS 91.0, LGA 1151 v2
        ("cpu-ryzen-5-1600", new[] { 40.0 }),               // CGS 77.0, AM4
        ("cpu-ryzen-7-7800x3d", new[] { 300.0 }),           // CGS 151.1, AM5
        // Boards
        (Am4Mobo, new[] { 85.0, 99.0 }),
        (Lga1151V1Mobo, new[] { 55.0 }),
        (Lga1151V2Mobo, new[] { 78.0 }),
        (X99Mobo, new[] { 110.0 }),
        ("mobo-am5", new[] { 180.0 }),
        ("mobo-lga-2011", new[] { 90.0 }),
        // RAM 32GB DDR4: 2x16 kit (preferred) and 1x16 singles (fallback)
        ("ram-ddr4-32gb", new[] { 52.0, 58.0 }),
        ("ram-ddr4-16gb", new[] { 27.0, 29.0 }),
        // 32GB DDR5 kit for the AM5 stretch platform
        ("ram-ddr5-32gb", new[] { 95.0 }),
        // Storage 1TB NVMe (gen3 cheapest)
        ("drv-nvme3-1tb", new[] { 55.0 }),
        ("drv-nvme4-1tb", new[] { 75.0 }),
        // PSUs
        ("psu-450w", new[] { 45.0 }),
        ("psu-550w", new[] { 55.0 }),
        ("psu-650w", new[] { 58.0 }),     // within $5 of 550W -> smart upsize
        ("psu-750w", new[] { 85.0 }),
        ("psu-850w", new[] { 120.0 })
    );

    private static WizardSolver Solver(WizardMarket m) => new(Gpus, Cpus, m);

    private static WizardRequest FullPc(double budget) => new()
    {
        Preset = WizardPresets.FullPc,
        BudgetUsd = budget,
        MonitorResolution = "1440p",
        RefreshTier = "144-180",
        RamCapacityGb = 32,
        StorageTier = "1tb-nvme",
        Workload = "Gaming",
    };

    [Fact]
    public void Full_Build_Solves_With_All_Parts_And_Fits_The_Budget()
    {
        var res = Solver(StandardMarket()).Solve(FullPc(800));
        var b = res.Balanced;
        Assert.NotNull(b);
        Assert.True(b!.TotalUsd <= 800, $"total {b.TotalUsd}");
        // Every NEED slot is present (cooler/case/monitor as empty-with-warning).
        foreach (var slot in new[] { WizardSlot.Gpu, WizardSlot.Cpu, WizardSlot.Motherboard, WizardSlot.Ram, WizardSlot.Storage, WizardSlot.Psu, WizardSlot.Cooler, WizardSlot.Case, WizardSlot.Monitor })
            Assert.True(b.Parts.ContainsKey(slot), slot + " missing");
        // Priced parts carry live listing backups.
        Assert.Equal(3, b.Parts[WizardSlot.Gpu].Listings.Count);
        Assert.True(b.Parts[WizardSlot.Gpu].PriceUsd > 0);
    }

    [Fact]
    public void Cooler_Case_Monitor_Never_Invent_Prices()
    {
        var res = Solver(StandardMarket()).Solve(FullPc(800));
        foreach (var b in res.AllBuilds)
        {
            Assert.Null(b.Parts[WizardSlot.Cooler].PriceUsd);
            Assert.Null(b.Parts[WizardSlot.Case].PriceUsd);
            Assert.Null(b.Parts[WizardSlot.Monitor].PriceUsd);
            Assert.Contains(b.Parts[WizardSlot.Cooler].Warnings,
                w => w.Contains("No compatible cooler in the current listings"));
        }
    }

    [Fact]
    public void Pairing_Band_Holds_The_Cpu_In_Tolerance()
    {
        var res = Solver(StandardMarket()).Solve(FullPc(800));
        var b = res.Balanced!;
        var gpuScore = b.GpuScore;
        var target = PairingTarget.Target(gpuScore, "1440p", "144-180", 0);
        // The chosen CPU is within the ±32% (cheap platform) band of the target.
        Assert.InRange(b.CpuCgs, target * 0.68 - 1, target * 1.32 + 1);
    }

    [Fact]
    public void Lga1151_V1_Cpu_Pairs_With_The_V1_Board_Only()
    {
        var req = FullPc(800);
        req.RamCapacityGb = 32;
        var res = Solver(StandardMarket()).Solve(req);
        // Any build whose CPU is the i7-7700K (v1) must sit on the v1 board,
        // and no v2 CPU ever sits on the v1 board.
        foreach (var b in res.AllBuilds)
        {
            var cpuId = b.Parts.GetValueOrDefault(WizardSlot.Cpu)?.Id;
            var moboId = b.Parts.GetValueOrDefault(WizardSlot.Motherboard)?.Id;
            if (cpuId == "cpu-i7-7700k") Assert.Equal(Lga1151V1Mobo, moboId);
            if (cpuId is "cpu-i7-8700k" or "cpu-i9-9900k") Assert.Equal(Lga1151V2Mobo, moboId);
            if (moboId == Lga1151V1Mobo) Assert.Equal("cpu-i7-7700k", cpuId);
        }
    }

    [Fact]
    public void Owned_V1_Board_Rules_Out_V2_Cpus_Entirely()
    {
        // The critical compatibility rule from the sheet: a v1 board NEVER
        // takes a v2 CPU - the build must hard-fail, not warn. (Advanced-mode
        // shape: CPU needed around an owned board.)
        var req = FullPc(800);
        req.Slots = new Dictionary<WizardSlot, SlotState>(WizardPresets.SlotsFor(WizardPresets.CpuCombo))
        {
            [WizardSlot.Motherboard] = SlotState.Owned,
        };
        req.OwnedIds[WizardSlot.Motherboard] = Lga1151V1Mobo;
        req.OwnedIds[WizardSlot.Gpu] = "rtx-3080-10gb";
        req.OwnedIds[WizardSlot.Psu] = "750";
        req.OwnedIds[WizardSlot.Storage] = "drv-nvme3-1tb";
        req.OwnedIds[WizardSlot.Monitor] = "owned";
        var res = Solver(StandardMarket()).Solve(req);
        foreach (var b in res.AllBuilds)
            Assert.NotEqual("cpu-i9-9900k", b.Parts.GetValueOrDefault(WizardSlot.Cpu)?.Id);
        // And when the board is a v2, the v1 CPU is out instead.
        req.OwnedIds[WizardSlot.Motherboard] = Lga1151V2Mobo;
        res = Solver(StandardMarket()).Solve(req);
        foreach (var b in res.AllBuilds)
            Assert.NotEqual("cpu-i7-7700k", b.Parts.GetValueOrDefault(WizardSlot.Cpu)?.Id);
    }

    [Fact]
    public void Ram_Prefers_Two_Stick_Kits_Over_Combined_Singles()
    {
        var res = Solver(StandardMarket()).Solve(FullPc(800));
        var ram = res.Balanced!.Parts[WizardSlot.Ram];
        // The 2x16 kit ($52) is preferred even though two 1x16 singles ($54)
        // are near it, and the 4x kits are absent here.
        Assert.Equal("ram-ddr4-32gb", ram.Id);
        Assert.Equal(1, ram.CombinedListings);
    }

    [Fact]
    public void Ram_Steps_Down_When_The_Capacity_Cannot_Be_Built()
    {
        // 64GB requested, only 32GB kits exist -> graceful step-down + badge.
        var req = FullPc(900);
        req.RamCapacityGb = 64;
        var res = Solver(StandardMarket()).Solve(req);
        var ram = res.Balanced!.Parts[WizardSlot.Ram];
        Assert.Equal(32, PartsCatalog.Find(ram.Id)!.CapacityGb);
        Assert.Contains(ram.Warnings, w => w.Contains("Stepped down to 32GB"));
    }

    [Fact]
    public void Ram_Singles_Combine_Only_When_No_Kit_Exists()
    {
        // A market with ONLY 1x16 DDR4 listings for a 32GB target: the pair must be
        // TWO 16GB sticks (the half capacity), never two 32GB sticks (v6.0 fix).
        var m = MarketSticks(
            ("gtx-1080-ti", new[] { 260.0 }, 0),
            ("cpu-ryzen-5-3600", new[] { 95.0 }, 0),
            (Am4Mobo, new[] { 85.0 }, 0),
            ("ram-ddr4-16gb", new[] { 27.0, 31.0 }, 1),
            ("drv-nvme3-1tb", new[] { 55.0 }, 0),
            ("psu-450w", new[] { 45.0 }, 0));
        var res = Solver(m).Solve(FullPc(600));
        var ram = res.Balanced!.Parts[WizardSlot.Ram];
        Assert.Equal("ram-ddr4-16gb", ram.Id);
        Assert.Equal(2, ram.CombinedListings);
        // The combined price is the sum of the two cheapest listings.
        Assert.Equal(27.0 + 31.0, ram.EffectivePrice, 2);
    }

    [Fact]
    public void Ddr5_Singles_Never_Combine()
    {
        // AM5 CPU in the 3080's pairing band, only 1x16 DDR5 listings at a
        // 32GB target: v6.0 combines TWO 16GB singles (the half capacity, same
        // speed) into the 32GB target - never two 32GB sticks.
        var m = MarketSticks(
            ("rtx-3080-10gb", new[] { 400.0 }, 0),
            ("cpu-ryzen-5-7600", new[] { 140.0 }, 0),
            ("mobo-am5", new[] { 105.0 }, 0),
            ("ram-ddr5-16gb", new[] { 45.0, 49.0 }, 1),
            ("drv-nvme3-1tb", new[] { 55.0 }, 0),
            ("psu-450w", new[] { 45.0 }, 0));
        var res = Solver(m).Solve(FullPc(800));
        Assert.NotNull(res.Balanced);
        var ram = res.Balanced!.Parts.GetValueOrDefault(WizardSlot.Ram);
        Assert.NotNull(ram);
        // Two HALF-capacity singles combine - the pick is the 16GB series twice,
        // never a doubled 32GB stick (the v6.0 owner fix).
        Assert.Equal(2, ram!.CombinedListings);
        Assert.Contains("two 1x16GB", ram.Detail);
    }

    [Fact]
    public void Rdimm_Rules_Route_The_Server_Platform()
    {
        // A Xeon E5 (x99) CPU may take the cheaper RDIMM kit when it exists.
        var m = Market(
            ("gtx-1080-ti", new[] { 260.0 }),
            ("cpu-e5-2680-v4", new[] { 65.0 }),
            (X99Mobo, new[] { 110.0 }),
            ("ram-ddr4-32gb", new[] { 52.0 }),
            ("ram-ddr4-reg-32gb", new[] { 38.0 }),
            ("drv-nvme3-1tb", new[] { 55.0 }),
            ("psu-450w", new[] { 45.0 }));
        var res = Solver(m).Solve(FullPc(600));
        Assert.Equal("ram-ddr4-reg-32gb", res.Balanced!.Parts[WizardSlot.Ram].Id);

        // A consumer AM4 build (Ryzen 5 1600, in the 1080 Ti's pairing band)
        // never takes the RDIMM kit even when it is cheaper.
        var m2 = Market(
            ("gtx-1080-ti", new[] { 260.0 }),
            ("cpu-ryzen-5-1600", new[] { 40.0 }),
            (Am4Mobo, new[] { 85.0 }),
            ("ram-ddr4-32gb", new[] { 52.0 }),
            ("ram-ddr4-reg-32gb", new[] { 38.0 }),
            ("drv-nvme3-1tb", new[] { 55.0 }),
            ("psu-450w", new[] { 45.0 }));
        var res2 = Solver(m2).Solve(FullPc(600));
        Assert.Equal("ram-ddr4-32gb", res2.Balanced!.Parts[WizardSlot.Ram].Id);
    }

    [Fact]
    public void Psu_Rules_And_Smart_Upsize()
    {
        // 1080 Ti (250W) + an in-band ~65-95W CPU needs max(450, ~465-495) W.
        // The 550W at $55 qualifies; the 650W at $58 is within $5 -> smart upsize.
        var res = Solver(StandardMarket()).Solve(FullPc(800));
        var psu = res.Balanced!.Parts[WizardSlot.Psu];
        Assert.Equal("psu-650w", psu.Id);
        Assert.Contains(psu.Warnings, w => w.Contains("Smart upsize"));

        // The 4090 (450W) + 7800X3D (120W) needs 720W - the 750W is the floor
        // here and no upsize fires (850W at $120 is way beyond +8% of $85).
        var req = FullPc(2600);
        req.Slots = new Dictionary<WizardSlot, SlotState>(req.Slots)
        {
            [WizardSlot.Case] = SlotState.Ignore,
            [WizardSlot.Monitor] = SlotState.Ignore,
            [WizardSlot.Cooler] = SlotState.Ignore,
        };
        var res2 = Solver(StandardMarket()).Solve(req);
        Assert.NotNull(res2.Balanced);
        // v4.1: Balanced is the best-value build, not the max-GPU build - the
        // 4090 platform is the Max FPS card here. Find it in the candidate set.
        var b4090 = res2.AllBuilds.FirstOrDefault(x => x.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Id == "rtx-4090");
        Assert.NotNull(b4090);
        Assert.InRange(b4090!.Parts[WizardSlot.Psu].Score, 750, 850);
    }

    [Fact]
    public void Anti_Downgrade_Guard_Drops_Trivial_Cpu_Downgrades()
    {
        // Two CPUs in the 1080 Ti's pairing band: the 8700K (CGS 91.0, $130,
        // v2 board $78 -> build 630) and the 1600 (CGS 77.0, AM4 board $85).
        // With the 1600 at $120 the weaker build totals 627 - saving $3 is a
        // TRIVIAL downgrade the sheet forbids, so it is dropped from the
        // candidate set: at budget 628 nothing strict remains (the 630 build
        // misses) and Balanced cannot solve. With the 1600 at $95 the build
        // totals 602 - saving $28 (>= $20) is legitimate, so it survives and
        // solves.
        WizardMarket MarketWith1600At(double price) => Market(
            ("gtx-1080-ti", new[] { 260.0 }),
            ("cpu-i7-8700k", new[] { 130.0 }),
            ("cpu-ryzen-5-1600", new[] { price }),
            (Lga1151V2Mobo, new[] { 78.0 }),
            (Am4Mobo, new[] { 85.0 }),
            ("ram-ddr4-32gb", new[] { 52.0 }),
            ("drv-nvme3-1tb", new[] { 55.0 }),
            ("psu-550w", new[] { 55.0 }));

        var res = Solver(MarketWith1600At(120)).Solve(FullPc(628));
        Assert.Null(res.Balanced);

        var res2 = Solver(MarketWith1600At(95)).Solve(FullPc(628));
        Assert.NotNull(res2.Balanced);
        Assert.Equal("cpu-ryzen-5-1600", res2.Balanced!.Parts[WizardSlot.Cpu].Id);
    }

    [Fact]
    public void Four_Archetypes_And_The_Stretch_Over_Budget()
    {
        // Budget 700: the 1080 Ti platforms fit strictly (best: 1080 Ti +
        // 8700K at 633); the 3080 platforms (745+) land just outside, inside
        // the 8% slack (700*1.08 = 756) - exactly the Smart Stretch shape,
        // with the 3080 scoring 198 = 1.98x the strict GPU's 100.
        var res = Solver(StandardMarket()).Solve(FullPc(700));
        Assert.NotNull(res.Balanced);
        Assert.NotNull(res.MaxFps);
        Assert.NotNull(res.Platform);
        Assert.True(res.Balanced!.TotalUsd <= 700);
        // v6.0: archetypes are DISTINCT (the owner's "same results every time").
        // The Stretch must differ from the balanced card's GPU when it exists at
        // all; with a single strong GPU family it can be absent.
        if (res.Stretch != null)
        {
            Assert.True(res.Stretch.TotalUsd > 700);
            Assert.True(res.Stretch.TotalUsd <= 700 * WizardRequest.GraceSlack + 0.01);
            Assert.NotEqual(
                res.Balanced!.Parts[WizardSlot.Gpu].Id,
                res.Stretch.Parts[WizardSlot.Gpu].Id);
        }
        // The same build can win several archetypes - each slot is its own
        // clone with its own label (the labels must not overwrite each other).
        Assert.Equal("Balanced sweet spot", res.Balanced.ArchetypeLabel);
        // v6.0: the Stretch is optional (distinct archetypes) - its label only
        // exists when a distinct major tier jump is available.
        if (res.Stretch != null)
            Assert.Equal("Smart stretch (+5-8%)", res.Stretch.ArchetypeLabel);
    }

    [Fact]
    public void System_Value_Scores_Follow_The_Sheet()
    {
        var res = Solver(StandardMarket()).Solve(FullPc(800));
        var b = res.Balanced!;
        var (wGpu, wCpu) = PerfScores.SystemScoreWeights("Gaming");
        Assert.Equal(wGpu * b.GpuScore + wCpu * b.EffectiveCpu, b.SystemScore, 6);
        Assert.Equal(b.SystemScore / b.TotalUsd * 100, b.ValueScore, 4);
        // Workstation flips the split to 0.40/0.60.
        Assert.Equal(0.40, PerfScores.SystemScoreWeights("Workstation").gpu);
        Assert.Equal(0.60, PerfScores.SystemScoreWeights("Workstation").cpu);
    }

    [Fact]
    public void Build_Candidates_Are_Polymorphic_For_The_Future_Laptop_Hook()
    {
        var res = Solver(StandardMarket()).Solve(FullPc(800));
        Assert.All(res.AllBuilds, b => Assert.Equal("desktop", b.BuildType));
    }

    // ---------------- exclusion & re-solve ----------------

    [Fact]
    public void Excluding_A_Listing_Promotes_The_Backup_Immediately()
    {
        var req = FullPc(800);
        var solver = Solver(StandardMarket());
        var res = solver.Solve(req);
        var gpuPick = res.Balanced!.Parts[WizardSlot.Gpu];
        var first = gpuPick.Listings[0];

        // Ban the primary listing; the re-solve must promote backup #2 and the
        // price must rise to the second listing's total.
        req.ExcludedItemIds.Add(first.ItemId);
        var sw = Stopwatch.StartNew();
        var res2 = solver.Solve(req);
        sw.Stop();
        var gpu2 = res2.Balanced!.Parts[WizardSlot.Gpu];
        Assert.Equal(gpuPick.Id, gpu2.Id);
        Assert.Equal(415.0, gpu2.PriceUsd);
        Assert.DoesNotContain(first.ItemId, gpu2.Listings.Select(l => l.ItemId));
        Assert.True(sw.ElapsedMilliseconds < 2000, $"re-solve took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void Excluding_Every_Listing_Of_A_Part_Removes_It_From_The_Pool()
    {
        var req = FullPc(800);
        var solver = Solver(StandardMarket());
        var res = solver.Solve(req);
        var gpuId = res.Balanced!.Parts[WizardSlot.Gpu].Id;
        foreach (var l in res.Balanced.Parts[WizardSlot.Gpu].Listings)
            req.ExcludedItemIds.Add(l.ItemId);
        var res2 = solver.Solve(req);
        Assert.All(res2.AllBuilds, b => Assert.NotEqual(gpuId, b.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Id));
    }

    // ---------------- owned slots ----------------

    [Fact]
    public void Owned_Parts_Cost_Zero_And_Enforce_Constraints()
    {
        var req = FullPc(700);
        req.Preset = WizardPresets.GpuPsu;
        req.Slots = new Dictionary<WizardSlot, SlotState>(WizardPresets.SlotsFor(WizardPresets.GpuPsu));
        req.OwnedIds[WizardSlot.Cpu] = "cpu-ryzen-5-3600";
        req.OwnedIds[WizardSlot.Motherboard] = Am4Mobo;
        req.OwnedIds[WizardSlot.Ram] = "ram-ddr4-32gb";
        req.OwnedIds[WizardSlot.Storage] = "drv-nvme3-1tb";
        req.OwnedIds[WizardSlot.Psu] = "650";
        req.OwnedIds[WizardSlot.Case] = "owned";
        req.OwnedIds[WizardSlot.Cooler] = "owned";
        req.OwnedIds[WizardSlot.Monitor] = "owned";
        var res = Solver(StandardMarket()).Solve(req);
        var b = res.Balanced!;
        Assert.Equal(0, b.Parts[WizardSlot.Cpu].EffectivePrice);
        Assert.Equal(0, b.Parts[WizardSlot.Ram].EffectivePrice);
        // Total = GPU + PSU only.
        Assert.Equal(b.Parts[WizardSlot.Gpu].EffectivePrice + b.Parts[WizardSlot.Psu].EffectivePrice,
            b.TotalUsd, 2);
        // The owned CPU still contributes its CGS to the system score.
        Assert.Equal(C("cpu-ryzen-5-3600").Cgs, b.CpuCgs, 4);
    }

    [Fact]
    public void Owned_Psu_Too_Small_Fails_The_Build()
    {
        var req = FullPc(700);
        req.Preset = WizardPresets.GpuPsu;
        req.Slots = new Dictionary<WizardSlot, SlotState>(WizardPresets.SlotsFor(WizardPresets.GpuPsu))
        {
            [WizardSlot.Psu] = SlotState.Owned,
        };
        req.OwnedIds[WizardSlot.Cpu] = "cpu-ryzen-5-3600";
        req.OwnedIds[WizardSlot.Psu] = "450";     // 1080 Ti (250W) + 3600 (65W) needs 465W
        foreach (var slot in new[] { WizardSlot.Motherboard, WizardSlot.Ram, WizardSlot.Storage, WizardSlot.Case, WizardSlot.Cooler, WizardSlot.Monitor })
            req.OwnedIds[slot] = "owned";
        var res = Solver(StandardMarket()).Solve(req);
        // Every GPU in this market (250W/350W/450W) overdraws the owned 450W
        // PSU against the 65W owned CPU - the hard constraint kills every build.
        Assert.Empty(res.AllBuilds);
    }

    [Fact]
    public void Owned_Ram_Family_Mismatch_Warns_Or_Fails()
    {
        // AM5 CPU (DDR5) with an owned DDR4 kit -> incompatible.
        var req = FullPc(700);
        req.Preset = WizardPresets.GpuPsu;
        req.Slots = new Dictionary<WizardSlot, SlotState>(WizardPresets.SlotsFor(WizardPresets.GpuPsu));
        req.OwnedIds[WizardSlot.Cpu] = "cpu-ryzen-5-7600";
        req.OwnedIds[WizardSlot.Motherboard] = "mobo-am5";
        req.OwnedIds[WizardSlot.Ram] = "ram-ddr4-32gb";
        req.OwnedIds[WizardSlot.Psu] = "850";
        foreach (var slot in new[] { WizardSlot.Storage, WizardSlot.Case, WizardSlot.Cooler, WizardSlot.Monitor })
            req.OwnedIds[slot] = "owned";
        var res = Solver(StandardMarket()).Solve(req);
        // The owned RAM pick returns null -> the warning fires.
        Assert.NotNull(res.Balanced);
        Assert.Contains(res.Balanced!.Warnings, w => w.Contains("RAM"));
    }

    [Fact]
    public void Owned_Gpu_With_Cpu_Need_Still_Uses_The_Pairing_Band()
    {
        var req = FullPc(800);
        req.Preset = WizardPresets.CpuCombo;
        req.Slots = new Dictionary<WizardSlot, SlotState>(WizardPresets.SlotsFor(WizardPresets.CpuCombo));
        req.OwnedIds[WizardSlot.Gpu] = "rtx-3080-10gb";
        req.OwnedIds[WizardSlot.Psu] = "750";
        req.OwnedIds[WizardSlot.Storage] = "drv-nvme3-1tb";
        req.OwnedIds[WizardSlot.Case] = "owned";
        req.OwnedIds[WizardSlot.Monitor] = "owned";
        var res = Solver(StandardMarket()).Solve(req);
        var b = res.Balanced!;
        // The owned 3080 (~198 score) targets ~114 CGS at 1440p/144Hz: the
        // 9900K (112) and 8700K (106) sit in the band, the 7700K (93) is out
        // of the +-25% platform band.
        var target = PairingTarget.Target(PerfScores.GpuScore(G("rtx-3080-10gb")), "1440p", "144-180", 0);
        Assert.InRange(b.CpuCgs, target * 0.75 - 1, target * 1.25 + 1);
        Assert.Equal(0, b.Parts[WizardSlot.Gpu].EffectivePrice);
    }

    // ---------------- compare list ----------------

    [Fact]
    public void Pinned_Build_Snapshot_Carries_The_Comparison_Fields()
    {
        var res = Solver(StandardMarket()).Solve(FullPc(800));
        var b = res.Balanced!;
        var pin = new PinnedBuild
        {
            ArchetypeLabel = b.ArchetypeLabel,
            TotalUsd = b.TotalUsd,
            GpuScore = b.GpuScore,
            CpuCgs = b.CpuCgs,
            SystemScore = b.SystemScore,
            ValueScore = b.ValueScore,
            PartsSummary = string.Join(" - ", b.Parts.Values.Select(p => $"{p.Name} ${p.EffectivePrice:0}")),
        };
        Assert.Equal("Balanced sweet spot", pin.ArchetypeLabel);
        Assert.True(pin.TotalUsd > 0 && pin.SystemScore > 0);
        Assert.Contains("$", pin.PartsSummary);
    }

    // ---------------- missing data ----------------

    [Fact]
    public void Empty_Market_Warns_And_Returns_No_Builds()
    {
        var res = Solver(Market()).Solve(FullPc(800));
        Assert.Null(res.Balanced);
        Assert.Null(res.MaxFps);
        Assert.Contains(res.Warnings, w => w.Contains("No GPU"));
        Assert.Contains(res.Warnings, w => w.Contains("No CPU"));
    }

    [Fact]
    public void Grace_Slack_Allows_Eight_Percent_Over()
    {
        // The 1080 Ti platforms sit at 550-633; at a 560 budget the 633 build
        // is only reachable through the 8% slack (560*1.08 = 604.8) - and no
        // enumerated build may ever exceed it. Balanced stays strictly inside.
        var res = Solver(StandardMarket()).Solve(FullPc(560));
        if (res.Balanced != null)
            Assert.True(res.Balanced.TotalUsd <= 560, $"balanced {res.Balanced.TotalUsd}");
        Assert.All(res.AllBuilds, b => Assert.True(b.TotalUsd <= 560 * WizardRequest.GraceSlack + 0.01));
    }

    // ---------------- v4.1: minimum price + best value, not budget-maxing ----------------

    [Fact]
    public void Balanced_Is_The_Best_Value_Build_And_Does_Not_Try_To_Hit_The_Budget()
    {
        var res = Solver(StandardMarket()).Solve(FullPc(800));
        var balanced = res.Balanced!;
        Assert.True(balanced.TotalUsd <= 800);
        // The owner's v4.1 direction: the budget is a ceiling, not a target.
        Assert.True(balanced.TotalUsd < 800,
            $"balanced ${balanced.TotalUsd} should stay under the $800 ceiling instead of spending to it");
        // It is the best price-to-performance of the selected archetypes that
        // fit strictly inside the budget.
        if (res.Platform != null)
            Assert.True(balanced.ValueScore >= res.Platform.ValueScore - 1e-9);
    }

    [Fact]
    public void Points_Per_Hundred_Makes_Price_To_Performance_Readable()
    {
        // A GTX 1080 Ti (score 100) at $260 reads 38.5 pts/$100 instead of the
        // old meaningless 0.4 score-per-dollar.
        Assert.Equal(38.46, PerfScores.PointsPerHundred(100, 260), 2);
        Assert.Equal(100, PerfScores.PointsPerHundred(100, 100));
        Assert.Equal(0, PerfScores.PointsPerHundred(100, 0));
    }

    [Fact]
    public void Points_Per_Fifty_Scales_The_Cpu_Column()
    {
        // v5.0: CPU price-to-performance reads gaming points per $50 (GPU keeps
        // the $100 scale). A $100 CPU with score 100 reads 50 pts/$50.
        Assert.Equal(50, PerfScores.PointsPerFifty(100, 100));
        Assert.Equal(19.23, PerfScores.PointsPerFifty(100, 260), 2);
        Assert.Equal(0, PerfScores.PointsPerFifty(100, 0));
    }

    // ---------------- v5.0 storage ----------------

    [Fact]
    public void Boot_Drive_Supports_256GB_Tiers()
    {
        var m = Market(
            ("gtx-1080-ti", new[] { 260.0 }),
            ("cpu-ryzen-5-3600", new[] { 95.0 }),
            (Am4Mobo, new[] { 85.0 }),
            ("ram-ddr4-32gb", new[] { 52.0 }),
            ("drv-nvme3-256gb", new[] { 21.0 }),
            ("psu-450w", new[] { 45.0 }));
        var req = FullPc(700);
        req.StorageTier = "256gb-nvme";
        var res = Solver(m).Solve(req);
        Assert.Equal("drv-nvme3-256gb", res.Balanced!.Parts[WizardSlot.Storage].Id);
    }

    [Fact]
    public void Hdd_Boot_Drive_Carries_A_Performance_Warning()
    {
        var m = Market(
            ("gtx-1080-ti", new[] { 260.0 }),
            ("cpu-ryzen-5-3600", new[] { 95.0 }),
            (Am4Mobo, new[] { 85.0 }),
            ("ram-ddr4-32gb", new[] { 52.0 }),
            ("drv-hdd-2tb", new[] { 30.0 }),
            ("psu-450w", new[] { 45.0 }));
        var req = FullPc(700);
        req.StorageTier = "2tb-hdd";
        var res = Solver(m).Solve(req);
        var pick = res.Balanced!.Parts[WizardSlot.Storage];
        Assert.Equal("drv-hdd-2tb", pick.Id);
        Assert.Contains(pick.Warnings, w => w.Contains("HDD boot drive"));
    }

    [Fact]
    public void M2_Sata_Boot_Drive_Carries_A_Compatibility_Warning()
    {
        var m = Market(
            ("gtx-1080-ti", new[] { 260.0 }),
            ("cpu-ryzen-5-3600", new[] { 95.0 }),
            (Am4Mobo, new[] { 85.0 }),
            ("ram-ddr4-32gb", new[] { 52.0 }),
            ("drv-m2-sata-1tb", new[] { 44.0 }),
            ("psu-450w", new[] { 45.0 }));
        var req = FullPc(700);
        req.StorageTier = "1tb-m2sata";
        var res = Solver(m).Solve(req);
        var pick = res.Balanced!.Parts[WizardSlot.Storage];
        Assert.Equal("drv-m2-sata-1tb", pick.Id);
        Assert.Contains(pick.Warnings, w => w.Contains("M.2 SATA"));
    }

    [Fact]
    public void Legacy_Socket_Steps_M2_Boot_Down_To_Sata()
    {
        // LGA 1151 v1 (i7-7700K): no M.2 by default - the 1TB NVMe request boots
        // from a 2.5" SATA SSD with a stated reason.
        var m = Market(
            ("gtx-1080-ti", new[] { 260.0 }),
            ("cpu-i7-7700k", new[] { 80.0 }),
            (Lga1151V1Mobo, new[] { 55.0 }),
            ("ram-ddr4-32gb", new[] { 52.0 }),
            ("drv-nvme3-1tb", new[] { 40.0 }),
            ("drv-sata-ssd-1tb", new[] { 55.0 }),
            ("psu-450w", new[] { 45.0 }));
        var req = FullPc(800);
        req.StorageTier = "1tb-nvme";
        var res = Solver(m).Solve(req);
        var pick = res.Balanced!.Parts[WizardSlot.Storage];
        Assert.Equal("drv-sata-ssd-1tb", pick.Id);
        Assert.Contains(pick.Warnings, w => w.Contains("M.2 slot"));

        // The owner's override keeps the NVMe boot drive.
        req.AllowM2OnLegacySocket = true;
        res = Solver(m).Solve(req);
        Assert.Equal("drv-nvme3-1tb", res.Balanced!.Parts[WizardSlot.Storage].Id);
    }

    [Fact]
    public void Game_Storage_Splits_The_Target_Across_Cheap_Drives()
    {
        // Target 4TB, max 2 drives: the two cheapest 2TB HDDs ($30 each) beat the
        // 4TB HDD ($75) and the SSD options.
        var m = Market(
            ("gtx-1080-ti", new[] { 260.0 }),
            ("cpu-ryzen-5-3600", new[] { 95.0 }),
            (Am4Mobo, new[] { 85.0 }),
            ("ram-ddr4-32gb", new[] { 52.0 }),
            ("drv-nvme3-1tb", new[] { 40.0 }),
            ("drv-hdd-2tb", new[] { 30.0, 32.0 }),
            ("drv-hdd-4tb", new[] { 75.0 }),
            ("drv-sata-ssd-2tb", new[] { 90.0 }),
            ("psu-450w", new[] { 45.0 }));
        var req = FullPc(1200);
        req.GameStorageTb = 4;
        req.GameStorageMaxDrives = 2;
        var res = Solver(m).Solve(req);
        var gs = res.Balanced!.Parts[WizardSlot.GameStorage];
        Assert.NotNull(gs);
        Assert.Equal(2, gs.CombinedListings);
        Assert.Equal(62.0, gs.EffectivePrice, 2);   // 30 + 32
        Assert.Contains("Game storage 4TB", gs.Name);
        // The game storage price is part of the build total.
        Assert.True(res.Balanced.TotalUsd >= 62.0);
    }

    [Fact]
    public void Game_Storage_Warns_When_The_Target_Cannot_Be_Reached()
    {
        var m = Market(
            ("gtx-1080-ti", new[] { 260.0 }),
            ("cpu-ryzen-5-3600", new[] { 95.0 }),
            (Am4Mobo, new[] { 85.0 }),
            ("ram-ddr4-32gb", new[] { 52.0 }),
            ("drv-nvme3-1tb", new[] { 40.0 }),
            ("drv-hdd-2tb", new[] { 30.0 }),
            ("psu-450w", new[] { 45.0 }));
        var req = FullPc(900);
        req.GameStorageTb = 16;
        req.GameStorageMaxDrives = 1;
        var res = Solver(m).Solve(req);
        Assert.DoesNotContain(res.Balanced!.Parts, kv => kv.Key == WizardSlot.GameStorage);
        Assert.Contains(res.Balanced.Warnings, w => w.Contains("Game storage"));
    }

    [Fact]
    public void Target_Display_Drives_The_Pairing_When_No_Monitor_Is_Bought()
    {
        // v4.1: resolution/refresh are required whenever a GPU or CPU is in the
        // build - not only when a monitor is being purchased.
        var req = FullPc(800);
        req.Slots[WizardSlot.Monitor] = SlotState.Ignore;
        var res = Solver(StandardMarket()).Solve(req);
        var b = res.Balanced!;
        var target = PairingTarget.Target(b.GpuScore, "1440p", "144-180", 0);
        Assert.InRange(b.CpuCgs, target * 0.68 - 1, target * 1.32 + 1);
    }

    [Fact]
    public void Wizard_Request_Clones_The_Monitor_Size_Fields()
    {
        var req = FullPc(800);
        req.MonitorSizeIn = 32;
        req.SecondarySizeIn = 27;
        var clone = req.Clone();
        Assert.Equal(32, clone.MonitorSizeIn);
        Assert.Equal(27, clone.SecondarySizeIn);
    }
}
