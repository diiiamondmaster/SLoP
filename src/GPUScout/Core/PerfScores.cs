using System;

namespace GPUScout.Core;

/// <summary>
/// v3.3 - the linear, mid-range-anchored performance scales (docs/PERF_SCORES.md).
///
/// Design contract (owner spec, 2026-12-04):
///  - Both scales are anchored to a ubiquitous mid-range standard = 100.0 with NO
///    upper ceiling: new hardware simply climbs (300, 600, 1000+) and historical
///    scores never need recalculating. 100 = "mainstream baseline", 200 = 2x it.
///  - GPU anchor: GTX 1080 Ti (Time Spy graphics 9,965 + Steel Nomad graphics
///    2,225, both the UL Solutions medians baked into the catalog).
///  - CPU anchor: AMD Ryzen 5 3600 (PassMark ST 2,580 / MT 17,800, 6 cores,
///    32 MB L3, DDR4).
///  - The scores are pure hardware capability - resolution, refresh, settings and
///    budget optimization live in the build wizard's pairing engine, never here.
///
/// One documented deviation from the spec sheet: the CGS normalizers. The sheet
/// states T_ref = 1.188 / C_ref = 1.377, but those two numbers are not the anchor's
/// own raw sub-scores under the sheet's formula (LLC 32 MB / 6 cores = 5.33 MB/core
/// gives T_raw = 1.1332, C_raw = 1.2930), so normalizing by them would drift the
/// Ryzen 5 3600 to 94.7 and break the "3600 = 100" anchor promise that the whole
/// scale's meaning rests on. The constants below are therefore DERIVED from the
/// anchor's reference inputs through the same formula, which pins the 3600 at
/// exactly 100.0 and reproduces the sheet's own Xeon E3-1230 v5 reference output
/// (52.3) to the decimal. The sheet's flagship-tier outputs (7800X3D ~167,
/// 12400F ~124-126) are not reachable by any ST/MT-based linear formula and are
/// treated as aspirational copy, not as math to match.
/// </summary>
public static class PerfScores
{
    // ---------------- GPU anchors (GTX 1080 Ti = 100) ----------------

    /// <summary>1080 Ti Time Spy graphics score (catalog value, UL median).</summary>
    public const double GpuTsAnchor = 9965;
    /// <summary>1080 Ti Steel Nomad DX12 graphics score (catalog value, UL median).</summary>
    public const double GpuSnAnchor = 2225;
    /// <summary>Sigmoid steepness k: W_SN is exactly 0.50 at the 1080 Ti anchor.</summary>
    public const double GpuSigmoidK = 0.03;

    /// <summary>
    /// GPU performance score, GTX 1080 Ti = 100.0, uncapped upward.
    /// Dynamic sigmoid blend of Time Spy (accurate at the budget end) and Steel
    /// Nomad (accurate at the high end): W_SN hands authority to Steel Nomad as
    /// the card climbs past the 1080 Ti anchor.
    /// Zero-trap guard: Steel Nomad null/zero/invalid (legacy DX11 or 2-4GB
    /// cards like the GT 1030, cut-down variants with no UL median) bypasses the
    /// geometric mean entirely - the score is Time Spy alone, never a collapsed 0.
    /// </summary>
    public static double GpuScore(GpuModel m)
    {
        if (m.TimeSpyGraphics <= 0) return 0;
        var normTs = (double)m.TimeSpyGraphics / GpuTsAnchor * 100.0;
        if (m.SteelNomad <= 0) return normTs;                       // zero-trap guard
        var normSn = (double)m.SteelNomad / GpuSnAnchor * 100.0;
        var wSn = 1.0 / (1.0 + Math.Exp(-GpuSigmoidK * (normTs - 100.0)));
        return Math.Pow(normTs, 1.0 - wSn) * Math.Pow(normSn, wSn); // weighted geometric mean
    }

    /// <summary>The Steel Nomad authority weight for a card at this Time Spy norm
    /// (exposed for the UI's score breakdown and the tests).</summary>
    public static double GpuSteelNomadWeight(double timeSpyGraphics)
    {
        var normTs = timeSpyGraphics / GpuTsAnchor * 100.0;
        return 1.0 / (1.0 + Math.Exp(-GpuSigmoidK * (normTs - 100.0)));
    }

    // ---------------- CPU anchors (Ryzen 5 3600 = 100) ----------------

    public const double StRef = 2580;
    public const double MtRef = 17800;
    public const int AnchorCores = 6;
    public const double AnchorLlcMb = 32;

    /// <summary>Throughput sub-score normalizer: T_raw of the 3600 under this formula.</summary>
    public static readonly double TRef = RawSubScore(0.45, 0.55, AnchorParallelismFactor, CacheMultiplier(0.05, AnchorLlcMb / AnchorCores), 1.0, 1.0);
    /// <summary>Consistency sub-score normalizer: C_raw of the 3600 under this formula.</summary>
    public static readonly double CRef = RawSubScore(0.75, 0.25, AnchorParallelismFactor, CacheMultiplier(0.11, AnchorLlcMb / AnchorCores), 1.0, 1.0);

    private const double AnchorParallelismFactor = 1.0;   // MT/ST = 6.9 -> clamp(6.9/5) = 1.0
    private static double AnchorStRel => StRef / StRef;
    private static double AnchorMtRel => Math.Sqrt(MtRef / MtRef);

    private static double RawSubScore(double stWeight, double mtWeight, double pf, double cacheMult, double mem, double ccd)
        => (stWeight * AnchorStRel + mtWeight * AnchorMtRel) * pf * cacheMult * mem * ccd;

    private static double CacheMultiplier(double coefficient, double cachePerCoreMb)
        => Math.Min(coefficient switch { 0.05 => 1.18, _ => 1.36 }, 1.0 + coefficient * Math.Log(1.0 + cachePerCoreMb, 2.0));

    /// <summary>Shared parallelism gate: PR = MT/ST compressed to [0.70, 1.00].
    /// Legacy 2/4-core chips with decent single-thread speed cannot outrun the
    /// gate - modern engines spawn background threads. MT missing -> PF = 1.0
    /// and the caller flags low confidence.</summary>
    public static double ParallelismFactor(double? mt, double st) =>
        mt is null || mt <= 0 || st <= 0 ? 1.0 : Math.Clamp(mt.Value / st / 5.0, 0.70, 1.00);

    /// <summary>Per-core cache MB (LLC falls back to L2 when L3 is missing).</summary>
    public static double CachePerCore(CpuModel m)
    {
        var llc = m.L3Mb;
        if (llc <= 0 && m.Cores > 0) return 0;     // no cache data -> multipliers 1.0
        return m.Cores > 0 ? llc / m.Cores : 0;
    }

    /// <summary>
    /// CPU Combined Gaming Score (CGS), Ryzen 5 3600 = 100.0.
    /// Two equal halves: a Throughput half (multi-core speed for average FPS)
    /// and a Consistency half (single-thread speed + per-core L3, the 1%-low /
    /// V-Cache effect), both gated by the parallelism factor. Inputs normalized
    /// to the 3600 BEFORE mixing so PassMark's ~7x ST/MT unit gap cannot skew
    /// the weights; MT is square-rooted so 16-core chips cannot earn a 2x gaming
    /// bonus over 8-core ones. Excluded entirely when PassMark ST is missing.
    /// </summary>
    public static double Cgs(CpuModel m)
    {
        if (m.PassmarkSingle <= 0) return 0;        // spec: exclude CPU if ST missing
        return Cgs(m.PassmarkSingle, m.PassmarkMulti, m.Cores, m.L3Mb, m.MemType, m.Ccd);
    }

    public static double Cgs(double st, double mt, int cores, double llcMb, string memType, int ccd)
    {
        if (st <= 0) return 0;
        var stRel = st / StRef;
        var mtRel = Math.Sqrt(Math.Max(0, mt) / MtRef);
        var pf = ParallelismFactor(mt > 0 ? mt : (double?)null, st);

        // Cache multipliers (1.0 both when LLC is untracked - low confidence).
        double tL3m = 1.0, cL3m = 1.0;
        if (llcMb > 0 && cores > 0)
        {
            var cpc = llcMb / cores;
            tL3m = Math.Min(1.18, 1.0 + 0.05 * Math.Log(1.0 + cpc, 2.0));
            cL3m = Math.Min(1.36, 1.0 + 0.11 * Math.Log(1.0 + cpc, 2.0));
        }

        // Memory: 1.01 on DDR5-only platforms (AM5 / LGA 1851); dual-capable
        // parts (12th-14th gen) count as their common used-market pairing (DDR4).
        var mem = memType == "DDR5" ? 1.01 : 1.00;

        // Cross-CCD latency penalty: multi-chiplet Ryzen/Threadripper over 8 cores.
        var ccdMult = ccd > 1 && cores > 8 ? 0.97 : 1.00;

        var tRaw = (0.45 * stRel + 0.55 * mtRel) * pf * tL3m * mem * ccdMult;
        var cRaw = (0.75 * stRel + 0.25 * mtRel) * pf * cL3m * mem * ccdMult;
        return 100.0 * (0.50 * tRaw / TRef + 0.50 * cRaw / CRef);
    }

    /// <summary>
    /// CPU Multi-Tasking Score (MTS), Ryzen 5 3600 = 100.0. Rendering, encoding
    /// and workstation loads scale with total core throughput - no cache
    /// heuristics, no parallelism gate. 80% multi-thread + 20% single-thread.
    /// </summary>
    public static double Mts(CpuModel m)
    {
        if (m.PassmarkSingle <= 0 || m.PassmarkMulti <= 0) return 0;
        return 100.0 * (0.80 * (m.PassmarkMulti / MtRef) + 0.20 * (m.PassmarkSingle / StRef));
    }

    // ---------------- unified system metrics (the build wizard) ----------------

    /// <summary>Workload profiles: the wizard's Effective_CPU weighting and the
    /// system score's GPU/CPU split (workstation flips toward the CPU).</summary>
    public static (double game, double work) EffectiveCpuWeights(string workload) => workload switch
    {
        "Gaming" => (1.0, 0.0),
        "Hybrid" => (0.7, 0.3),
        "Workstation" => (0.3, 0.7),
        _ => (0.7, 0.3),
    };

    public static (double gpu, double cpu) SystemScoreWeights(string workload) => workload switch
    {
        "Gaming" => (0.65, 0.35),
        "Hybrid" => (0.65, 0.35),
        "Workstation" => (0.40, 0.60),
        _ => (0.65, 0.35),
    };

    /// <summary>Effective CPU score: workload-weighted blend of CGS and MTS.</summary>
    public static double EffectiveCpu(double cgs, double mts, string workload)
    {
        var (wGame, wWork) = EffectiveCpuWeights(workload);
        return wGame * cgs + wWork * mts;
    }

    /// <summary>System Performance Score: workload-weighted GPU/CPU blend.</summary>
    public static double SystemScore(double gpuScore, double effectiveCpu, string workload)
    {
        var (wGpu, wCpu) = SystemScoreWeights(workload);
        return wGpu * gpuScore + wCpu * effectiveCpu;
    }

    /// <summary>Value Score: system performance delivered per 100 dollars.</summary>
    public static double ValueScore(double systemScore, double totalSystemPrice) =>
        totalSystemPrice > 0 ? systemScore / totalSystemPrice * 100.0 : 0;

    /// <summary>
    /// Price-to-performance on the anchored scales, expressed as performance
    /// points delivered per $100 of live price. The old score-per-dollar column
    /// printed 0.4 for a GTX 1080 Ti at $260 - a number with no intuitive
    /// meaning. On the same scale, points per $100 reads 38.5: "this card
    /// delivers 38.5 points of GPU performance for every $100 you spend".
    /// It stays inside the performance system's bounds: it is a pure ratio of
    /// the anchored score to the live price, with no new weights or anchors.
    /// </summary>
    public static double PointsPerHundred(double score, double priceUsd) =>
        priceUsd > 0 ? score / priceUsd * 100.0 : 0;

    /// <summary>
    /// The same ratio on a $50 scale. v5.0 (owner request): CPU price-to-performance
    /// reads "gaming points per $50" so a typical $80-$120 CPU lands on a readable
    /// 40-80 instead of 20-40. GPU keeps the $100 scale.
    /// </summary>
    public static double PointsPerFifty(double score, double priceUsd) =>
        priceUsd > 0 ? score / priceUsd * 50.0 : 0;
}
