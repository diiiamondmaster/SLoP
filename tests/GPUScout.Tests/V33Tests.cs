using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

/// <summary>v3.3 - the linear, mid-range-anchored performance scales
/// (Core/PerfScores.cs, docs/PERF_SCORES.md):
///  - GPU score: dynamic sigmoid blend of Time Spy and Steel Nomad graphics
///    scores, GTX 1080 Ti = 100, uncapped upward, zero-trap guard when no
///    Steel Nomad median exists;
///  - CPU CGS (gaming) and MTS (multi-tasking): Ryzen 5 3600 = 100, the
///    parallelism gate, cache multipliers, memory and CCD effects.
///
/// Reference outputs: the owner's score sheet values that the formula itself
/// reproduces (they pin the anchor-derived normalizers - see PerfScores.cs's
/// note on the sheet's 1.188/1.377 constants drifting the anchor off 100).
/// </summary>
public class V33ScoreTests
{
    private static readonly GpuCatalog Gpus = GpuCatalog.LoadDefault();
    private static readonly CpuCatalog Cpus = CpuCatalog.LoadDefault();

    private static GpuModel G(string id) => Gpus.Find(id) ?? throw new ArgumentException(id);
    private static CpuModel C(string id) => Cpus.Find(id) ?? throw new ArgumentException(id);

    // ---------------- GPU score ----------------

    [Fact]
    public void Gpu_Anchor_Catalog_Values_Match_The_Formula_Constants()
    {
        var ti = G("gtx-1080-ti");
        Assert.Equal(PerfScores.GpuTsAnchor, ti.TimeSpyGraphics);
        Assert.Equal(PerfScores.GpuSnAnchor, ti.SteelNomad);
    }

    [Fact]
    public void Gpu_Anchor_Is_Exactly_100()
    {
        // Norm_TS = Norm_SN = 100, W_SN = 0.50 -> geometric mean(100, 100) = 100.
        Assert.Equal(100.0, PerfScores.GpuScore(G("gtx-1080-ti")), 6);
    }

    [Fact]
    public void Gpu_Sigmoid_Weight_Is_Half_At_The_Anchor()
    {
        Assert.Equal(0.5, PerfScores.GpuSteelNomadWeight(PerfScores.GpuTsAnchor), 6);
        // Budget end: ~0.067 at Norm 12 (the sheet's GT 1030 tier).
        Assert.InRange(PerfScores.GpuSteelNomadWeight(1088), 0.05, 0.09);
        // Flagships: > 0.999 at Norm 330+ (the sheet's 4090 tier).
        Assert.True(PerfScores.GpuSteelNomadWeight(35500) > 0.999);
    }

    [Fact]
    public void Gpu_Zero_Trap_Guard_No_Steel_Nomad_Falls_Back_To_Time_Spy()
    {
        var gt1030 = G("gt-1030");
        Assert.Equal(0, gt1030.SteelNomad);
        var expected = (double)gt1030.TimeSpyGraphics / PerfScores.GpuTsAnchor * 100.0;
        Assert.Equal(expected, PerfScores.GpuScore(gt1030), 6);
        // The zero trap is the reason the guard exists: a missing SN must never
        // collapse a valid card to 0 through 0^W.
        Assert.True(PerfScores.GpuScore(gt1030) > 0);
    }

    [Theory]
    [InlineData("rtx-3080-10gb", 195, 200)]        // sheet: high-end 1440p ~199
    [InlineData("rtx-4090", 405, 425)]             // sheet: ~420, uncapped
    [InlineData("rx-7900-xtx", 295, 320)]
    [InlineData("rtx-3060-12gb", 75, 92)]          // mid-range anchor neighborhood
    [InlineData("gtx-1060-6gb", 35, 50)]           // sheet: budget 1080p ~45
    [InlineData("gt-1030", 9, 13)]                 // sheet: ultra-low ~12
    public void Gpu_Score_Tiers_Match_The_Sheet(string id, double min, double max)
    {
        var s = PerfScores.GpuScore(G(id));
        Assert.InRange(s, min, max);
    }

    [Fact]
    public void Gpu_Score_Is_Uncapped_And_Monotonic_Across_The_Catalog()
    {
        var byScore = Gpus.Models.OrderByDescending(PerfScores.GpuScore).ToList();
        Assert.Equal("rtx-4090", byScore[0].Id);
        Assert.True(PerfScores.GpuScore(byScore[0]) > 400, "no plateau at the top");
        // Strict ordering sanity for well-known ladders.
        Assert.True(PerfScores.GpuScore(G("rtx-4090")) > PerfScores.GpuScore(G("rx-7900-xtx")));
        Assert.True(PerfScores.GpuScore(G("rtx-3080-ti")) > PerfScores.GpuScore(G("rtx-3080-10gb")));
        Assert.True(PerfScores.GpuScore(G("gtx-1080-ti")) > PerfScores.GpuScore(G("gtx-1080")));
        Assert.True(PerfScores.GpuScore(G("gtx-1060-6gb")) > PerfScores.GpuScore(G("gt-1030")));
        // V-Cache era flagships stay under their raw raster ranking - SN's 4K
        // authority vs Time Spy's ceiling.
        Assert.True(PerfScores.GpuScore(G("rx-7900-xtx")) > PerfScores.GpuScore(G("rtx-3090")));
    }

    [Fact]
    public void Gpu_Catalog_Steel_Nomad_Coverage_And_Data_Quality()
    {
        // 69 of 78 models carry an official UL median (docs/PERF_SCORES.md).
        Assert.InRange(Gpus.Models.Count(m => m.SteelNomad > 0), 60, 78);
        // Every model with an SN median also has a Time Spy score, and the SN
        // median is a plausible graphics score (no swapped columns).
        Assert.All(Gpus.Models.Where(m => m.SteelNomad > 0), m =>
        {
            Assert.True(m.TimeSpyGraphics > 0, $"{m.Name} has SN but no TS");
            Assert.InRange(m.SteelNomad, 50, 20000);
        });
        // The cut-down VRAM variants deliberately have NO family median.
        Assert.Equal(0, G("gtx-1060-3gb").SteelNomad);
        Assert.Equal(0, G("rtx-3050-6gb").SteelNomad);
        Assert.Equal(0, G("rtx-3060-8gb").SteelNomad);
    }

    // ---------------- CPU CGS ----------------

    [Fact]
    public void Cpu_Anchor_Fed_Reference_Inputs_Scores_Exactly_100()
    {
        // ST 2580 / MT 17800 / 6C / 32MB / DDR4 / 1 CCD through the public API.
        Assert.Equal(100.0, PerfScores.Cgs(2580, 17800, 6, 32, "DDR4", 1), 9);
    }

    [Theory]
    [InlineData("cpu-ryzen-5-3600", 100.0, 1.5)]     // the anchor itself
    [InlineData("cpu-e3-1230-v5", 52.3, 0.5)]        // sheet reference output
    [InlineData("cpu-e5-2680-v4", 79.4, 0.5)]        // sheet reference output
    [InlineData("cpu-ryzen-5-1600", 77.0, 0.5)]      // sheet reference output
    [InlineData("cpu-e5-2670-v2", 65.4, 0.5)]        // sheet reference output
    [InlineData("cpu-i5-12400f", 110, 15)]
    [InlineData("cpu-ryzen-7-7800x3d", 140, 20)]
    public void Cpu_Cgs_Reference_Outputs(string id, double expected, double tol)
    {
        Assert.InRange(PerfScores.Cgs(C(id)), expected - tol, expected + tol);
    }

    [Fact]
    public void Cpu_Mts_Anchor_And_Reference_Outputs()
    {
        Assert.Equal(100.0, 100.0 * (0.80 * (17800 / PerfScores.MtRef) + 0.20 * (2580 / PerfScores.StRef)), 6);
        Assert.InRange(PerfScores.Mts(C("cpu-ryzen-5-3600")), 98.5, 101.5);
        // The sheet's MTS reference outputs.
        Assert.InRange(PerfScores.Mts(C("cpu-e5-2670-v2")), 60, 66);
        Assert.InRange(PerfScores.Mts(C("cpu-ryzen-5-1600")), 68, 74);
        // Xeon E5-2680 v4: nearly a 3600 in productivity (sheet: ~95) despite
        // scoring ~79 in gaming - the two-scale split working as designed.
        Assert.InRange(PerfScores.Mts(C("cpu-e5-2680-v4")), 88, 96);
    }

    [Fact]
    public void Cpu_Missing_SingleThread_Excludes_The_Model()
    {
        Assert.Equal(0, PerfScores.Cgs(0, 12000, 8, 32, "DDR4", 1));
        var m = new CpuModel { PassmarkSingle = 0, PassmarkMulti = 12000, Cores = 8, L3Mb = 32, MemType = "DDR4", Ccd = 1 };
        Assert.Equal(0, m.Cgs);
        Assert.Equal(0, m.Mts);
    }

    [Fact]
    public void Cpu_Parallelism_Factor_Clamps_And_Gates()
    {
        // PR = MT/ST. PR >= 5 -> PF 1.0; legacy PR 3.62 -> 0.724.
        Assert.Equal(1.0, PerfScores.ParallelismFactor(17800, 2580), 6);
        Assert.Equal(0.7243, PerfScores.ParallelismFactor(7942, 2193), 3);
        Assert.Equal(0.70, PerfScores.ParallelismFactor(3000, 2193), 6);   // clamped floor
        Assert.Equal(1.0, PerfScores.ParallelismFactor(null, 2193), 6);    // MT missing: PF 1.0
        // The gate is why E3-1230 v5 (solid ST, 4C) lands at 52 instead of 70+.
        Assert.InRange(PerfScores.Cgs(C("cpu-e3-1230-v5")), 50, 55);
    }

    [Fact]
    public void Cpu_V_Cache_Bonus_And_Multi_CCD_Penalty()
    {
        // 5800X3D vs 5800X: same ST ballpark, 3x per-core cache -> higher CGS.
        Assert.True(C("cpu-ryzen-7-5800x3d").Cgs > C("cpu-ryzen-7-5800x").Cgs,
            "V-Cache must lift the gaming score");
        // V-Cache generations where the effect is unambiguous: the X3D chips
        // beat their same-core siblings on gaming despite lower clocks; MTS
        // stays with the raw clocks - the two scales split gaming from
        // productivity.
        Assert.True(C("cpu-ryzen-7-9800x3d").Cgs > C("cpu-ryzen-7-9700x").Cgs);
        Assert.True(C("cpu-ryzen-9-9950x3d").Cgs > C("cpu-ryzen-9-9950x").Cgs);
        Assert.True(C("cpu-ryzen-9-7900x").Mts > C("cpu-ryzen-7-7800x3d").Mts);
        // Multi-CCD penalty: 12C 2-CCD 5900X vs a hypothetical single-CCD twin.
        var x = C("cpu-ryzen-9-5900x");
        var singleDie = PerfScores.Cgs(x.PassmarkSingle, x.PassmarkMulti, x.Cores, x.L3Mb, x.MemType, 1);
        Assert.Equal(singleDie * 0.97, PerfScores.Cgs(x.PassmarkSingle, x.PassmarkMulti, x.Cores, x.L3Mb, x.MemType, 2), 4);
    }

    [Fact]
    public void Cpu_Ddr5_Memory_Multiplier()
    {
        // Same silicon, DDR5-only platform vs DDR4: +1%.
        var ddr4 = PerfScores.Cgs(2580, 17800, 6, 32, "DDR4", 1);
        var ddr5 = PerfScores.Cgs(2580, 17800, 6, 32, "DDR5", 1);
        Assert.Equal(1.01, ddr5 / ddr4, 4);
        // Dual-capable parts (12th-14th gen) count as their common pairing.
        var dual = PerfScores.Cgs(2580, 17800, 6, 32, "DDR4/DDR5", 1);
        Assert.Equal(ddr4, dual, 6);
    }

    [Fact]
    public void Cpu_Score_Ordering_Sanity()
    {
        Assert.True(C("cpu-i9-14900k").Cgs > C("cpu-i5-12400f").Cgs);
        Assert.True(C("cpu-ryzen-7-9800x3d").Cgs > C("cpu-ryzen-5-3600").Cgs);
        Assert.True(C("cpu-i7-8700k").Cgs > C("cpu-i7-7700k").Cgs);
        // Workstation shape: 22C E5-2699 v4 MTS towers over its CGS.
        Assert.True(C("cpu-e5-2699-v4").Mts > C("cpu-e5-2699-v4").Cgs * 1.3);
    }

    [Fact]
    public void Cpu_Catalog_Spec_Columns_Are_Complete()
    {
        Assert.All(Cpus.Models, m =>
        {
            Assert.True(m.Cores > 0, $"{m.Name} cores");
            Assert.True(m.L3Mb > 0, $"{m.Name} L3");
            Assert.Contains(m.MemType, new[] { "DDR3", "DDR4", "DDR5", "DDR4/DDR5" });
            Assert.True(m.TdpW >= 30, $"{m.Name} TDP");
            Assert.True(m.Ccd >= 1, $"{m.Name} CCD");
        });
        // The anchor CPU's reference inputs are the spec's exact constants.
        var a = C("cpu-ryzen-5-3600");
        Assert.Equal(6, a.Cores);
        Assert.Equal(32, a.L3Mb);
        Assert.Equal("DDR4", a.MemType);
    }

    // ---------------- unified system metrics ----------------

    [Fact]
    public void System_Metrics_Weighting()
    {
        // Effective CPU: gaming 1.0/0.0, hybrid 0.7/0.3, workstation 0.3/0.7.
        Assert.Equal(120, PerfScores.EffectiveCpu(120, 80, "Gaming"), 6);
        Assert.Equal(120 * 0.7 + 80 * 0.3, PerfScores.EffectiveCpu(120, 80, "Hybrid"), 6);
        Assert.Equal(120 * 0.3 + 80 * 0.7, PerfScores.EffectiveCpu(120, 80, "Workstation"), 6);
        // System score: 0.65/0.35 gaming, 0.40/0.60 workstation.
        Assert.Equal(0.65 * 200 + 0.35 * 120, PerfScores.SystemScore(200, 120, "Gaming"), 6);
        Assert.Equal(0.40 * 200 + 0.60 * 120, PerfScores.SystemScore(200, 120, "Workstation"), 6);
        // Value score: performance per 100 dollars (150 perf / $200 = 75).
        Assert.Equal(75.0, PerfScores.ValueScore(150, 200), 6);
        Assert.Equal(0, PerfScores.ValueScore(150, 0), 6);
    }
}

/// <summary>Source-level checks for the v3.3 UI: the metric explanation buttons
/// next to the performance category headers and the hint style that renders
/// them (the same parse-the-XAML approach as UiWiringTests).</summary>
public class V33UiTests
{
    private static string? FindRepoFile(params string[] rel)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 9 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(rel.Prepend(dir.FullName).ToArray());
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    [Fact]
    public void Hint_Button_Style_Exists()
    {
        var app = FindRepoFile("src", "GPUScout", "App.axaml");
        if (app == null) return;
        var src = File.ReadAllText(app);
        Assert.Contains("Button.hint", src);
        Assert.Contains("Button.hint:pointerover", src);
    }

    [Theory]
    [InlineData("Views", "DealsPage.axaml", 3)]    // Score/$, Score, Time Spy
    [InlineData("Views", "CpuListPage.axaml", 3)]  // Gaming/$, Gaming, Work
    public void Every_Performance_Header_Has_An_Explanation_Button(string folder, string page, int expected)
    {
        var file = FindRepoFile("src", "GPUScout", folder, page);
        if (file == null) return;
        var src = File.ReadAllText(file);
        var count = Regex.Matches(src, @"Classes=""hint""").Count;
        Assert.True(count >= expected,
            $"{page} has {count} hint buttons, expected >= {expected} (one per performance column header)");
        // Each hint button opens a Flyout (the explanation), not a bare tooltip.
        var flyouts = Regex.Matches(src, @"<Flyout").Count;
        Assert.True(flyouts >= expected, $"{page}: every hint button must open a Flyout");
    }
}
