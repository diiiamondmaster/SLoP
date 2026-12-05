using System;
using System.Collections.Generic;
using System.Linq;

namespace GPUScout.Core;

/// <summary>
/// v4.0 - the dynamic PC build wizard, hardware scorer and price optimizer
/// (docs/BUILD_WIZARD.md, the owner's implementation sheet).
///
/// Core principles enforced here (owner spec, 2026-12-04):
///  1. ZERO arbitrary dollar carve-outs - every allocation is driven by live
///     database prices (the cheapest clean listing per part), never hardcoded
///     category budgets.
///  2. Uncapped, mid-range-anchored scoring - GPU score and CPU CGS/MTS come
///     from PerfScores (1080 Ti = 100 / Ryzen 5 3600 = 100, no ceiling).
///  3. Hard binary constraints (socket, LGA 1151 generation, DDR generation,
///     RDIMM rules, PSU wattage) are strict pass/fail - never mixed into the
///     performance math.
///  4. Never invent prices for missing parts - RAM steps down gracefully,
///     cooler/case/monitor slots stay empty with a clear warning.
///
/// The whole solver is synchronous and in-memory over the market snapshot
/// loaded once per wizard run, so a re-solve after an Exclude click is
/// effectively instant (the sheet demands &lt;50ms).
/// </summary>
public enum SlotState { Need, Owned, Ignore }

/// <summary>The wizard's ten slots (the sheet's slot-state dictionary).</summary>
public enum WizardSlot
{
    Gpu, Cpu, Motherboard, Ram, Storage, GameStorage, Psu, Case, Cooler, Monitor, Extras,
}

/// <summary>Build goal presets (Step 1) - each sets a default slot-state map.</summary>
public static class WizardPresets
{
    public const string FullPc = "full";
    public const string Upgrade = "upgrade";
    public const string CpuCombo = "cpu-combo";
    public const string GpuPsu = "gpu-psu";

    public static readonly (string id, string label, string hint)[] All =
    {
        (FullPc, "Full PC build", "Every slot picked and priced from live listings"),
        (Upgrade, "Upgrade existing PC", "New GPU, storage and PSU around the parts you already own"),
        (CpuCombo, "CPU + mobo + RAM combo", "A new platform base (plus a cooler) around your GPU"),
        (GpuPsu, "GPU + PSU upgrade", "The classic GPU upgrade path with a PSU sized for it"),
    };

    /// <summary>The preset's default slot states. OWNED entries expect the user
    /// to lock their part in Step 2 (the wizard proceeds with price $0).</summary>
    public static Dictionary<WizardSlot, SlotState> SlotsFor(string preset) => preset switch
    {
        Upgrade => new Dictionary<WizardSlot, SlotState>
        {
            [WizardSlot.Gpu] = SlotState.Need,
            [WizardSlot.Cpu] = SlotState.Owned,
            [WizardSlot.Motherboard] = SlotState.Owned,
            [WizardSlot.Ram] = SlotState.Owned,
            [WizardSlot.Storage] = SlotState.Need,
            [WizardSlot.Psu] = SlotState.Need,
            [WizardSlot.Case] = SlotState.Owned,
            [WizardSlot.Cooler] = SlotState.Owned,
            [WizardSlot.Monitor] = SlotState.Owned,
            [WizardSlot.Extras] = SlotState.Ignore,
        },
        CpuCombo => new Dictionary<WizardSlot, SlotState>
        {
            [WizardSlot.Gpu] = SlotState.Owned,
            [WizardSlot.Cpu] = SlotState.Need,
            [WizardSlot.Motherboard] = SlotState.Need,
            [WizardSlot.Ram] = SlotState.Need,
            [WizardSlot.Storage] = SlotState.Owned,
            [WizardSlot.Psu] = SlotState.Owned,
            [WizardSlot.Case] = SlotState.Owned,
            [WizardSlot.Cooler] = SlotState.Need,
            [WizardSlot.Monitor] = SlotState.Owned,
            [WizardSlot.Extras] = SlotState.Ignore,
        },
        GpuPsu => new Dictionary<WizardSlot, SlotState>
        {
            [WizardSlot.Gpu] = SlotState.Need,
            [WizardSlot.Cpu] = SlotState.Owned,
            [WizardSlot.Motherboard] = SlotState.Owned,
            [WizardSlot.Ram] = SlotState.Owned,
            [WizardSlot.Storage] = SlotState.Owned,
            [WizardSlot.Psu] = SlotState.Need,
            [WizardSlot.Case] = SlotState.Owned,
            [WizardSlot.Cooler] = SlotState.Owned,
            [WizardSlot.Monitor] = SlotState.Owned,
            [WizardSlot.Extras] = SlotState.Ignore,
        },
        _ => new Dictionary<WizardSlot, SlotState>   // FullPc
        {
            [WizardSlot.Gpu] = SlotState.Need,
            [WizardSlot.Cpu] = SlotState.Need,
            [WizardSlot.Motherboard] = SlotState.Need,
            [WizardSlot.Ram] = SlotState.Need,
            [WizardSlot.Storage] = SlotState.Need,
            [WizardSlot.Psu] = SlotState.Need,
            [WizardSlot.Case] = SlotState.Need,
            [WizardSlot.Cooler] = SlotState.Need,
            [WizardSlot.Monitor] = SlotState.Need,
            [WizardSlot.Extras] = SlotState.Ignore,
        },
    };
}

/// <summary>One run's inputs (Steps 1-3 of the sheet's wizard flow).</summary>
public sealed class WizardRequest
{
    public string Preset { get; set; } = WizardPresets.FullPc;
    public bool Advanced { get; set; }
    public Dictionary<WizardSlot, SlotState> Slots { get; set; } = WizardPresets.SlotsFor(WizardPresets.FullPc);

    /// <summary>Step 2: the locked owned part per slot - a catalog model id
    /// (GPU/CPU), a part-series id (mobo/RAM/storage) or a wattage like "650"
    /// for the owned PSU. The owned monitor carries free-form resolution /
    /// refresh instead (the Monitor* fields).</summary>
    public Dictionary<WizardSlot, string> OwnedIds { get; set; } = new();

    // Step 3 - budget & slack.
    public double BudgetUsd { get; set; } = 800;
    /// <summary>The solver searches up to Budget * 1.08 (the sheet's graceful
    /// slack: one great listing slightly over budget is not hidden).</summary>
    public static double GraceSlack => 1.08;

    // Step 3 - workload & the unified settings/priority slider (-2..+2).
    public string Workload { get; set; } = "Gaming";      // Gaming | Hybrid | Workstation
    public int SettingsSlider { get; set; }

    // Step 3 - RAM capacity (GB), with the step-down fallback.
    public int RamCapacityGb { get; set; } = 32;

    // Step 3 - cooling preference (shown when CPU or Cooler is active).
    /// <summary>Allow used AIO liquid coolers (opt-in; pump wear risk vs
    /// thermal headroom). No cooler listings are tracked yet, so this only
    /// feeds the slot's display copy and the future cooler data hook.</summary>
    public bool AllowUsedAio { get; set; }

    // Step 3 - monitor configuration (shown when Monitor is Need or Owned).
    public string MonitorResolution { get; set; } = "1440p";   // 1080p | 1440p | 4K
    public string RefreshTier { get; set; } = "144-180";       // 60-75 | 90-120 | 144-180 | 240+
    public bool AllowMinorDefectPanels { get; set; }
    public int MonitorCount { get; set; } = 1;
    /// <summary>Multi-monitor match mode (the sheet's 4 modes; meaningful once
    /// monitors are a tracked category - the state machine is ready for it).</summary>
    public string MultiMonitorMode { get; set; } = "size-res"; // size | size-res | trifecta | custom
    /// <summary>Primary monitor size in inches (display-only; the sheet's size
    /// matching input). The solver never prices monitors.</summary>
    public int MonitorSizeIn { get; set; } = 27;
    /// <summary>Secondary display size in inches for the custom per-display mode.</summary>
    public int SecondarySizeIn { get; set; } = 24;

    // Step 3 - storage preference (shown when Storage is Need; the sheet leaves
    // the exact pick to the solver, which cannot price "storage" abstractly).
    public string StorageTier { get; set; } = "1tb-nvme";      // 256gb-nvme | 512gb-nvme | 1tb-nvme | 2tb-nvme | 256gb-sata | 512gb-sata | 1tb-sata | 256gb-m2sata | 1tb-m2sata | 2tb-hdd | 4tb-hdd
    /// <summary>v5.0: allow an M.2 boot drive on a legacy socket (LGA 1150/1151 v1/
    /// 1155). Off by default - most of those boards have no M.2 slot, so the solver
    /// steps the boot drive down to a 2.5" SATA SSD and says why.</summary>
    public bool AllowM2OnLegacySocket { get; set; }
    /// <summary>v5.0: extra game-storage target in TB (0 = no extra storage).
    /// The solver fills it from 1-4 cheap 2.5" SATA SSD / HDD listings, balanced
    /// toward SSD when the price is close.</summary>
    public int GameStorageTb { get; set; }
    /// <summary>Which drive types the game-storage fill may use: "ssd", "hdd" or "both".</summary>
    public string GameStorageTypes { get; set; } = "both";
    /// <summary>Maximum number of drives the game-storage fill may split into (1-4).</summary>
    public int GameStorageMaxDrives { get; set; } = 2;

    /// <summary>Listing ids banned this session by the Exclude buttons -
    /// re-solving promotes backup #2 immediately.</summary>
    public HashSet<string> ExcludedItemIds { get; set; } = new();

    public WizardRequest Clone() => new()
    {
        Preset = Preset,
        Advanced = Advanced,
        Slots = new Dictionary<WizardSlot, SlotState>(Slots),
        OwnedIds = new Dictionary<WizardSlot, string>(OwnedIds),
        BudgetUsd = BudgetUsd,
        Workload = Workload,
        SettingsSlider = SettingsSlider,
        RamCapacityGb = RamCapacityGb,
        AllowUsedAio = AllowUsedAio,
        MonitorResolution = MonitorResolution,
        RefreshTier = RefreshTier,
        AllowMinorDefectPanels = AllowMinorDefectPanels,
        MonitorCount = MonitorCount,
        MultiMonitorMode = MultiMonitorMode,
        MonitorSizeIn = MonitorSizeIn,
        SecondarySizeIn = SecondarySizeIn,
        StorageTier = StorageTier,
        AllowM2OnLegacySocket = AllowM2OnLegacySocket,
        GameStorageTb = GameStorageTb,
        GameStorageTypes = GameStorageTypes,
        GameStorageMaxDrives = GameStorageMaxDrives,
        ExcludedItemIds = new HashSet<string>(ExcludedItemIds),
    };

    /// <summary>Owned PSU wattage (0 = not stated; an unknown owned PSU is
    /// treated as sufficient - never a fabricated number, only a pass).</summary>
    public int OwnedPsuWatts =>
        OwnedIds.TryGetValue(WizardSlot.Psu, out var id) &&
        int.TryParse(id.TrimEnd('w', 'W'), out var w) ? w : 0;
}

/// <summary>
/// The sheet's CPU-GPU pairing formula (3.1): Target_CPU (CGS) =
/// 35.0 + Slope_res * GPU_Score * M_hz * B_slider, with the ultra-budget
/// cushion (+10%) for weak GPUs at 1080p/1440p (budget users drop settings to
/// Low/Medium, keeping CPU load and frame rates elevated).
/// </summary>
public static class PairingTarget
{
    public static double SlopeFor(string resolution) => resolution switch
    {
        "1080p" => 0.65,
        "4K" => 0.28,
        _ => 0.40,      // 1440p
    };

    public static double HzFactor(string refreshTier) => refreshTier switch
    {
        "60-75" => 0.82,
        "90-120" => 0.92,
        "240+" => 1.22,
        _ => 1.00,      // 144-180
    };

    /// <summary>The settings/priority slider's bias (the sheet's -2..+2 map).</summary>
    public static double SliderBias(int slider) => slider switch
    {
        -2 => 0.80,
        -1 => 0.90,
        1 => 1.12,
        2 => 1.25,
        _ => 1.00,
    };

    public static double Target(double gpuScore, string resolution, string refreshTier, int slider)
    {
        var target = 35.0 + SlopeFor(resolution) * gpuScore * HzFactor(refreshTier) * SliderBias(slider);
        if ((resolution == "1080p" && gpuScore < 60) || (resolution == "1440p" && gpuScore < 110))
            target *= 1.10;     // ultra-budget cushion
        return target;
    }
}

/// <summary>A live market snapshot the solver works over: the clean listings
/// and trend averages of every tracked model/series, loaded once per run.</summary>
public sealed class WizardMarket
{
    /// <summary>Clean snapshots per model/series id, sorted by landed total
    /// ascending (cheapest first).</summary>
    public IReadOnlyDictionary<string, List<ListingSnapshotRow>> Listings { get; init; } =
        new Dictionary<string, List<ListingSnapshotRow>>();

    /// <summary>The recorded trend average per id (context display; the solver
    /// prices off the actual live listings).</summary>
    public IReadOnlyDictionary<string, double> TrendUsd { get; init; } =
        new Dictionary<string, double>();

    public const int ListingsPerPart = 3;   // the sheet's top-3 backups

    /// <summary>Loads the wizard market from the database in one batched pass
    /// (clean rows only - flagged rows never count toward anything).</summary>
    public static WizardMarket FromDb(Db db, GpuCatalog gpus, CpuCatalog cpus)
    {
        var ids = gpus.Models.Select(m => m.Id)
            .Concat(cpus.Models.Select(m => m.Id))
            .Concat(PartsCatalog.All.Select(s => s.Id))
            .ToList();
        var raw = db.LatestSnapshotsBatch(ids, 8);
        var listings = new Dictionary<string, List<ListingSnapshotRow>>();
        foreach (var (id, rows) in raw)
        {
            var clean = rows
                .Where(r => string.IsNullOrEmpty(r.Flag) && r.Total > 0)
                .OrderBy(r => r.Total)
                .Take(ListingsPerPart + 2)
                .ToList();
            if (clean.Count > 0) listings[id] = clean;
        }
        var trend = db.LatestPoints().ToDictionary(p => p.ModelId, p => p.TrendUsd);
        return new WizardMarket { Listings = listings, TrendUsd = trend };
    }

    public List<ListingSnapshotRow> ListingsFor(string id) =>
        Listings.TryGetValue(id, out var l) ? l : new List<ListingSnapshotRow>();

    /// <summary>The cheapest live clean listing for the id, or null.</summary>
    public ListingSnapshotRow? PrimaryFor(string id) => ListingsFor(id).FirstOrDefault();

    /// <summary>The live price (cheapest clean listing total) for the id, or null
    /// when nothing live exists - the solver never falls back to a made-up
    /// number (the sheet's never-invent-prices rule).</summary>
    public double? LivePrice(string id) => PrimaryFor(id)?.Total;
}

/// <summary>One solved slot inside a build candidate.</summary>
public sealed class PartPick
{
    public WizardSlot Slot;
    public SlotState State;
    /// <summary>GPU/CPU model id or part-series id ("" when the slot is empty).</summary>
    public string Id = "";
    /// <summary>Human name for the card header.</summary>
    public string Name = "";
    /// <summary>Card subtitle: socket / capacity / wattage / spec line.</summary>
    public string Detail = "";
    /// <summary>Price of the primary listing (0 for OWNED; null = slot left
    /// empty because no live listing exists - never invented).</summary>
    public double? PriceUsd;
    /// <summary>Top-3 live listings (the backups behind the Exclude button).</summary>
    public List<ListingSnapshotRow> Listings = new();
    /// <summary>Index into Listings of the currently shown pick.</summary>
    public int ChosenIndex;
    /// <summary>Display hint: 2 when this pick combines two separate 1x RAM
    /// listings (the price is already the combined sum - never multiplied
    /// again by EffectivePrice).</summary>
    public int CombinedListings = 1;
    /// <summary>Performance figure for the card (GPU score / CGS / watts...).</summary>
    public double Score;
    public string ScoreLabel = "";
    /// <summary>Per-slot warnings (RAM step-down, single-listing x2, ...).</summary>
    public List<string> Warnings = new();

    public ListingSnapshotRow? Chosen =>
        Listings.Count > 0 ? Listings[Math.Clamp(ChosenIndex, 0, Listings.Count - 1)] : null;

    /// <summary>The price that enters the budget math: the primary listing's
    /// landed total (already the combined sum for paired RAM singles), $0 for
    /// owned, 0 for an empty slot (which carries a warning instead).</summary>
    public double EffectivePrice => PriceUsd ?? 0;
}

/// <summary>One complete solved build - the polymorphic candidate the future
/// laptop mini-wizard plugs into (BuildType "desktop" | "laptop").</summary>
public sealed class BuildCandidate
{
    public string BuildType = "desktop";
    public string Archetype = "";       // balanced | max-fps | platform | stretch
    public string ArchetypeLabel = "";
    public string ArchetypeHint = "";
    public Dictionary<WizardSlot, PartPick> Parts = new();
    /// <summary>Run-level + slot warnings (cooler missing, no data for a slot...).</summary>
    public List<string> Warnings = new();

    public double TotalUsd => Parts.Values.Where(p => p.State == SlotState.Need).Sum(p => p.EffectivePrice);
    public double GpuScore => Parts.TryGetValue(WizardSlot.Gpu, out var g) ? g.Score : 0;
    public double CpuCgs => Parts.TryGetValue(WizardSlot.Cpu, out var c) ? c.Score : 0;
    public double CpuMts { get; set; }

    /// <summary>Effective CPU (workload blend of CGS/MTS) - set at solve time.</summary>
    public double EffectiveCpu { get; set; }
    /// <summary>System Performance Score (workload-weighted GPU/CPU blend).</summary>
    public double SystemScore { get; set; }
    /// <summary>Value Score: system performance per $100 of total price.</summary>
    public double ValueScore => TotalUsd > 0 ? SystemScore / TotalUsd * 100 : 0;

    /// <summary>A shallow copy with its own label/warning lists - the same
    /// build can win several archetypes, and each archetype slot needs its own
    /// identity (the compare tray pins per-archetype cards).</summary>
    public BuildCandidate Clone() => new()
    {
        BuildType = BuildType,
        Parts = new Dictionary<WizardSlot, PartPick>(Parts),
        Warnings = new List<string>(Warnings),
        CpuMts = CpuMts,
        EffectiveCpu = EffectiveCpu,
        SystemScore = SystemScore,
    };
}

/// <summary>The solver's output: the four core archetypes (any may be null when
/// impossible), the contextual what-if pivots and the run-level warnings.</summary>
public sealed class WizardResult
{
    public BuildCandidate? Balanced;
    public BuildCandidate? MaxFps;
    public BuildCandidate? Platform;
    public BuildCandidate? Stretch;
    public List<string> Warnings = new();
    public List<string> Pivots = new();

    public List<BuildCandidate> AllBuilds => new[] { Balanced, MaxFps, Platform, Stretch }
        .Where(b => b != null).Cast<BuildCandidate>().ToList();
}

/// <summary>A pinned build in the session compare tray (the sheet: builds stay
/// comparable across multiple wizard runs without losing state).</summary>
public sealed class PinnedBuild
{
    public DateTime PinnedAtUtc = DateTime.UtcNow;
    public string ArchetypeLabel = "";
    public string RequestSummary = "";
    public double TotalUsd;
    public double GpuScore;
    public double CpuCgs;
    public double SystemScore;
    public double ValueScore;
    /// <summary>One line: "GPU RTX 3080 $240 - CPU i7-8700 $150 - ...".</summary>
    public string PartsSummary = "";
}

/// <summary>
/// The slot-state solver. Deterministic, synchronous, in-memory; every budget
/// decision is driven by the live prices in the market snapshot.
/// </summary>
public sealed class WizardSolver
{
    private readonly GpuCatalog _gpus;
    private readonly CpuCatalog _cpus;
    private readonly WizardMarket _market;

    /// <summary>The market snapshot the solver runs over. The wizard's part
    /// "peek" overlay reads it to show similar parts and the live listing
    /// backups without re-querying the database.</summary>
    public WizardMarket Market => _market;

    public WizardSolver(GpuCatalog gpus, CpuCatalog cpus, WizardMarket market)
    {
        _gpus = gpus;
        _cpus = cpus;
        _market = market;
    }

    public WizardResult Solve(WizardRequest req)
    {
        var res = new WizardResult();
        var ctx = new SolveContext(req, _gpus, _cpus, _market);
        var slots = req.Slots;

        if (slots[WizardSlot.Gpu] == SlotState.Need && ctx.GpuCandidates().Count == 0)
            res.Warnings.Add("No GPU has a live clean listing in the database yet - run a scan first.");
        if (slots[WizardSlot.Cpu] == SlotState.Need && ctx.CpuCandidates().Count == 0)
            res.Warnings.Add("No CPU has a live clean listing in the database yet - run a scan first.");

        // Enumerate the complete builds within budget + slack, then select the
        // four archetypes from the same candidate set.
        var builds = EnumerateBuilds(ctx, maxBudget: req.BudgetUsd * WizardRequest.GraceSlack);
        var strict = builds.Where(b => b.TotalUsd <= req.BudgetUsd).ToList();

        // 1. Balanced sweet spot: the BEST PRICE-TO-PERFORMANCE build that fits
        //    strictly inside the budget. v4.1 owner direction: the solver must try
        //    to hit the minimum price that satisfies the selected specs, not the
        //    budget number - so the default card is the best value, not the most
        //    expensive build that still fits.
        res.Balanced = strict
            .OrderByDescending(b => b.ValueScore)
            .ThenByDescending(b => b.SystemScore)
            .ThenBy(b => b.TotalUsd)
            .FirstOrDefault();

        // 2. Max FPS / GPU-heavy: pushes the window toward maximum GPU power.
        res.MaxFps = builds.OrderByDescending(b => b.GpuScore)
            .ThenByDescending(b => b.SystemScore).FirstOrDefault();

        // 3. Platform / CPU longevity: the stronger CPU/mobo/RAM base.
        res.Platform = strict.OrderByDescending(b => b.EffectiveCpu)
            .ThenByDescending(b => b.SystemScore).FirstOrDefault();

        // 4. Smart Stretch: +5-8% over budget, highlighting major tier jumps
        //    (+15% or more GPU_Score over the best in-budget GPU).
        var bestStrictGpu = strict.Select(b => b.GpuScore).DefaultIfEmpty(0).Max();
        res.Stretch = builds
            .Where(b => b.TotalUsd > req.BudgetUsd && b.TotalUsd <= req.BudgetUsd * WizardRequest.GraceSlack)
            .Where(b => b.GpuScore >= 1.15 * Math.Max(1, bestStrictGpu))
            .OrderByDescending(b => b.GpuScore).FirstOrDefault();

        // Each archetype slot gets its own clone (the same build may win two
        // archetypes; the labels and warning lists must stay independent).
        res.Balanced = Label(res.Balanced, "balanced", "Balanced sweet spot",
            "The best price-to-performance build that fits your budget - it does not try to spend every dollar.");
        res.MaxFps = Label(res.MaxFps, "max-fps", "Max FPS / GPU-heavy",
            "Pushes the CPU-GPU pairing window toward maximum GPU power.");
        res.Platform = Label(res.Platform, "platform", "Platform / CPU longevity",
            "A stronger CPU, motherboard and RAM base that will outlive two GPU upgrades.");
        res.Stretch = Label(res.Stretch, "stretch", "Smart stretch (+5-8%)",
            "A major tier jump just outside budget - within the 8% grace slack.");

        foreach (var b in res.AllBuilds)
        {
            foreach (var w in res.Warnings)
                if (!b.Warnings.Contains(w)) b.Warnings.Add(w);
            ctx.AddBalanceWarnings(b);
        }

        res.Pivots = BuildPivots(ctx, res);
        return res;
    }

    /// <summary>Clones the build for one archetype slot and labels it.</summary>
    private static BuildCandidate? Label(BuildCandidate? b, string key, string label, string hint)
    {
        if (b == null) return null;
        var clone = b.Clone();
        clone.Archetype = key;
        clone.ArchetypeLabel = label;
        clone.ArchetypeHint = hint;
        return clone;
    }

    // ---------------- build enumeration ----------------

    /// <summary>Every complete build whose total fits maxBudget, GPU-score
    /// ordered. The CPU choice per GPU respects the pairing band and the hard
    /// compatibility rules; the anti-downgrade guard filters trivial CPU
    /// downgrades afterwards.</summary>
    private List<BuildCandidate> EnumerateBuilds(SolveContext ctx, double maxBudget)
    {
        var list = new List<BuildCandidate>();
        var gpuState = ctx.Req.Slots[WizardSlot.Gpu];
        var cpuState = ctx.Req.Slots[WizardSlot.Cpu];

        if (gpuState == SlotState.Need && cpuState == SlotState.Need)
        {
            // Early budget prune: a pair whose prices plus the cheapest possible
            // platform cannot fit maxBudget is never completed (the demo-scale
            // market enumerates ~2,300 pairs; this cut keeps the solve fast).
            var minPlatform = ctx.MinPlatformBound();
            foreach (var gpu in ctx.GpuCandidates())
            {
                // (Score-ordered pool: a cheaper GPU can still follow a pricier
                // one, so this is a per-GPU skip, not a break.)
                if (gpu.PriceUsd + minPlatform > maxBudget) continue;
                foreach (var cpu in PairingBandCpus(ctx, gpu.Model))
                {
                    if (gpu.PriceUsd + cpu.PriceUsd + minPlatform > maxBudget) continue;
                    var b = CompleteBuild(ctx, gpu.Model, cpu.Model, maxBudget);
                    if (b != null) list.Add(b);
                }
            }
        }
        else if (gpuState == SlotState.Need)
        {
            // CPU owned or ignored: the PSU sizing (and the balance warning) is
            // the only place the CPU enters the GPU's build.
            foreach (var gpu in ctx.GpuCandidates())
            {
                var b = CompleteBuild(ctx, gpu.Model, ctx.OwnedCpu(), maxBudget);
                if (b != null) list.Add(b);
            }
        }
        else if (cpuState == SlotState.Need)
        {
            // GPU owned: its score still sets the pairing band for the CPUs.
            var ownedGpu = ctx.OwnedGpu();
            foreach (var cpu in ownedGpu != null ? PairingBandCpus(ctx, ownedGpu) : ctx.CpuCandidates())
            {
                var b = CompleteBuild(ctx, ownedGpu, cpu.Model, maxBudget);
                if (b != null) list.Add(b);
            }
        }
        else
        {
            var b = CompleteBuild(ctx, ctx.OwnedGpu(), ctx.OwnedCpu(), maxBudget);
            if (b != null) list.Add(b);
        }

        // Dedup one build per (GPU, CPU) - first one wins (they are identical).
        var seen = new HashSet<(string gpu, string cpu)>();
        var dedup = new List<BuildCandidate>();
        foreach (var b in list)
            if (seen.Add((b.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Id ?? "",
                          b.Parts.GetValueOrDefault(WizardSlot.Cpu)?.Id ?? "")))
                dedup.Add(b);

        // Anti-downgrade guard (sheet 3.2): on the same GPU, a weaker CPU is
        // only acceptable when it saves >= $20 OR >= 12% of the platform cost
        // (or, in the stretch archetype, funds a GPU tier). Trivial-savings
        // downgrades are dropped here.
        var filtered = new List<BuildCandidate>();
        foreach (var group in dedup.GroupBy(b => b.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Id ?? ""))
        {
            var ordered = group.OrderByDescending(b => b.CpuCgs).ToList();
            filtered.AddRange(ordered.Where(b =>
            {
                var stronger = ordered.FirstOrDefault(o => o.CpuCgs > b.CpuCgs);
                if (stronger == null) return true;
                var savings = stronger.TotalUsd - b.TotalUsd;
                return savings >= 20 || savings >= 0.12 * Math.Max(1, PlatformCost(stronger));
            }));
        }
        return filtered.OrderByDescending(b => b.GpuScore).ThenBy(b => b.TotalUsd).ToList();
    }

    private static double PlatformCost(BuildCandidate b) =>
        (b.Parts.TryGetValue(WizardSlot.Cpu, out var c) ? c.EffectivePrice : 0) +
        (b.Parts.TryGetValue(WizardSlot.Motherboard, out var m) ? m.EffectivePrice : 0) +
        (b.Parts.TryGetValue(WizardSlot.Ram, out var r) ? r.EffectivePrice : 0);

    /// <summary>The CPU-GPU pairing band (sheet 3.1/3.2): the constant-floor
    /// linear-slope target with dynamic tolerance. CPUs without a CGS are not
    /// candidates at all. The platform-cost estimate (CPU + board + RAM) is
    /// cached per CPU - it only depends on the CPU, and computing it once per
    /// GPU pair is what kept a full solve in the hundreds of milliseconds.</summary>
    private static List<SolveContext.CpuCand> PairingBandCpus(SolveContext ctx, GpuModel gpu)
    {
        var target = ctx.TargetCpuCgs(PerfScores.GpuScore(gpu));
        var result = new List<SolveContext.CpuCand>();
        foreach (var c in ctx.CpuCandidates())
        {
            var platform = ctx.PlatformEstimate(c.Model);
            var tol = PlatformTolerance(platform);
            var ratio = c.Cgs / Math.Max(1, target);
            if (ratio >= 1 - tol && ratio <= 1 + tol) result.Add(c);
        }
        return result.OrderByDescending(c => c.Cgs).ToList();
    }

    /// <summary>Tolerance around the pairing target: ±25%, widened to ±32% for
    /// cheap platforms (the deep Xeon/legacy deals), tightened to ±18% above
    /// $1,500 (sheet 3.2).</summary>
    public static double PlatformTolerance(double platformCostUsd) =>
        platformCostUsd < 450 ? 0.32 : platformCostUsd > 1500 ? 0.18 : 0.25;

    // ---------------- platform completion ----------------

    /// <summary>Completes one build around a (possibly owned/absent) GPU and
    /// CPU: motherboard by socket, RAM at capacity with step-down, the storage
    /// tier, PSU sizing with smart upsize, and the cooler/case/monitor
    /// missing-part policy. Returns null when the build cannot fit maxBudget
    /// or an owned part hard-fails compatibility.</summary>
    private BuildCandidate? CompleteBuild(SolveContext ctx, GpuModel? gpu, CpuModel? cpu, double maxBudget)
    {
        var b = new BuildCandidate { BuildType = "desktop" };
        var req = ctx.Req;

        // ---- GPU ----
        if (req.Slots[WizardSlot.Gpu] == SlotState.Need && gpu != null)
            b.Parts[WizardSlot.Gpu] = ctx.PickForGpu(gpu);
        else if (req.Slots[WizardSlot.Gpu] == SlotState.Owned && gpu != null)
            b.Parts[WizardSlot.Gpu] = ctx.OwnedGpuPick(gpu);
        // Ignore: no entry at all (contributes nothing to score or budget).

        // ---- CPU ----
        if (req.Slots[WizardSlot.Cpu] == SlotState.Need && cpu != null)
            b.Parts[WizardSlot.Cpu] = ctx.PickForCpu(cpu);
        else if (req.Slots[WizardSlot.Cpu] == SlotState.Owned && cpu != null)
            b.Parts[WizardSlot.Cpu] = ctx.OwnedCpuPick(cpu);

        // Hard compatibility: an OWNED motherboard pins the CPU socket (and
        // with it the LGA 1151 generation - v1 boards never take v2 CPUs).
        if (req.Slots[WizardSlot.Motherboard] == SlotState.Owned)
        {
            var ownedSocket = ctx.OwnedMoboSocket();
            if (ownedSocket != null && cpu != null && SocketKey(ownedSocket) != SocketKey(cpu.Socket))
                return null;   // strict pass/fail, never a scoring penalty
        }

        // ---- Motherboard ----
        if (req.Slots[WizardSlot.Motherboard] == SlotState.Need)
        {
            var mobo = cpu != null ? ctx.MoboPickForCpu(cpu) : null;
            if (mobo == null)
                b.Warnings.Add(cpu == null
                    ? "Motherboard: no CPU to pick a socket for - set the CPU slot to NEED or OWNED."
                    : $"Motherboard: no live board listing for {cpu.Socket}.");
            else b.Parts[WizardSlot.Motherboard] = mobo;
        }
        else if (req.Slots[WizardSlot.Motherboard] == SlotState.Owned)
        {
            b.Parts[WizardSlot.Motherboard] = ctx.OwnedMoboPick();
        }

        // ---- RAM (hard DDR-generation + RDIMM rules, step-down fallback) ----
        if (req.Slots[WizardSlot.Ram] == SlotState.Need)
        {
            var ram = cpu != null ? ctx.RamPickForCpu(cpu) : null;
            if (ram == null)
                b.Warnings.Add("RAM: no live listing can build the requested capacity (even after stepping down).");
            else b.Parts[WizardSlot.Ram] = ram;
        }
        else if (req.Slots[WizardSlot.Ram] == SlotState.Owned)
        {
            var ram = ctx.OwnedRamPick(cpu);
            if (ram == null)
                b.Warnings.Add("RAM: the owned kit's family is not compatible with the chosen CPU's memory generation.");
            else b.Parts[WizardSlot.Ram] = ram;
        }

        // ---- Storage ----
        if (req.Slots[WizardSlot.Storage] == SlotState.Need)
        {
            var bootSocket = cpu?.Socket ?? (req.OwnedIds.TryGetValue(WizardSlot.Motherboard, out var ownedMobo)
                ? PartsCatalog.Find(ownedMobo)?.CapacityLabel : null);
            var st = ctx.StoragePick(bootSocket);
            if (st == null)
                b.Warnings.Add("Storage: no live listing for the requested tier.");
            else b.Parts[WizardSlot.Storage] = st;
        }
        else if (req.Slots[WizardSlot.Storage] == SlotState.Owned)
        {
            if (ctx.OwnedStoragePick() is { } stOwned)
                b.Parts[WizardSlot.Storage] = stOwned;
        }

        // ---- Game storage (v5.0): extra bulk capacity, 1-4 cheap drives ----
        if (req.GameStorageTb > 0)
        {
            var gs = ctx.GameStoragePick();
            if (gs == null)
                b.Warnings.Add($"Game storage: no live listings can reach {req.GameStorageTb}TB within {req.GameStorageMaxDrives} drive(s).");
            else b.Parts[WizardSlot.GameStorage] = gs;
        }

        // ---- PSU (450W floor, GPU_TDP + CPU_TDP + 150W, smart upsize) ----
        if (req.Slots[WizardSlot.Psu] == SlotState.Need)
        {
            var psu = ctx.PsuPick(gpu?.TdpW ?? 0, cpu?.TdpW ?? 0);
            if (psu == null)
                b.Warnings.Add($"PSU: no qualifying listing found (needs {PsuMinWatts(gpu?.TdpW ?? 0, cpu?.TdpW ?? 0)}W+).");
            else b.Parts[WizardSlot.Psu] = psu;
        }
        else if (req.Slots[WizardSlot.Psu] == SlotState.Owned)
        {
            var psu = ctx.OwnedPsuPick(gpu, cpu);
            if (psu == null) return null;   // owned PSU cannot feed this GPU+CPU
            b.Parts[WizardSlot.Psu] = psu;
        }

        // ---- Cooler / case / monitor: request-constant picks (built once per
        //      solve, shared by every candidate - thousands of pairs would
        //      otherwise re-allocate identical cards). ----
        if (req.Slots[WizardSlot.Cooler] == SlotState.Need)
            b.Parts[WizardSlot.Cooler] = ctx.CoolerPick();
        else if (req.Slots[WizardSlot.Cooler] == SlotState.Owned)
            b.Parts[WizardSlot.Cooler] = ctx.OwnedCoolerPick();

        if (req.Slots[WizardSlot.Case] == SlotState.Need)
            b.Parts[WizardSlot.Case] = ctx.CasePick();
        else if (req.Slots[WizardSlot.Case] == SlotState.Owned)
            b.Parts[WizardSlot.Case] = ctx.OwnedCasePick();

        // The monitor's resolution/refresh drives the CPU-GPU pairing; the
        // purchase itself is untracked (never-invent-prices keeps the slot empty).
        if (req.Slots[WizardSlot.Monitor] == SlotState.Need)
            b.Parts[WizardSlot.Monitor] = ctx.MonitorPick();
        else if (req.Slots[WizardSlot.Monitor] == SlotState.Owned)
            b.Parts[WizardSlot.Monitor] = ctx.OwnedMonitorPick();

        // ---- Extras: reserved slot, never priced ----
        if (req.Slots[WizardSlot.Extras] == SlotState.Need)
            b.Warnings.Add("Extras: no tracked category yet - ignored in this solve.");

        // Scores + budget gate: at least one priced NEED slot and total within
        // the max budget (the strict <= budget filter happens at selection).
        b.SystemScore = ComputeSystemScore(ctx, b);
        if (b.Parts.Values.Any(p => p.State == SlotState.Need && p.PriceUsd != null) &&
            b.TotalUsd <= maxBudget)
            return b;
        return null;
    }

    private static double ComputeSystemScore(SolveContext ctx, BuildCandidate b)
    {
        var cpuModel = b.Parts.TryGetValue(WizardSlot.Cpu, out var c) ? ctx.FindCpu(c.Id) : null;
        b.CpuMts = cpuModel?.Mts ?? 0;
        b.EffectiveCpu = PerfScores.EffectiveCpu(b.CpuCgs, b.CpuMts, ctx.Req.Workload);
        return PerfScores.SystemScore(b.GpuScore, b.EffectiveCpu, ctx.Req.Workload);
    }

    /// <summary>PSU floor: the sheet's 450W minimum and GPU+CPU+150W rule.</summary>
    public static int PsuMinWatts(int gpuTdpW, int cpuTdpW) => Math.Max(450, gpuTdpW + cpuTdpW + 150);

    // ---------------- socket / memory helpers ----------------

    /// <summary>Normalizes a socket label for CPU&lt;-&gt;board matching: CPU
    /// catalog sockets carry chipset suffixes ("LGA 2011 (X79)") while board
    /// series use the plain socket ("LGA 2011"). The LGA 1151 generations stay
    /// distinct - the wizard's critical compatibility split.</summary>
    public static string SocketKey(string socket)
    {
        var s = socket.Trim();
        var paren = s.IndexOf('(');
        if (paren > 0) s = s[..paren].Trim();
        return s.ToUpperInvariant();
    }

    /// <summary>RDIMM is allowed only on the Xeon server platforms (LGA 2011 /
    /// 2011-3 per the sheet, plus LGA 3647 whose boards only take registered
    /// memory). Every consumer platform - AM4, AM5, LGA 115x v1/v2, LGA 1700,
    /// 1851, Xeon E3 - takes normal DIMMs only.</summary>
    public static bool RdimmAllowed(string cpuSocket) =>
        SocketKey(cpuSocket) is "LGA 2011" or "LGA 2011-3" or "LGA 3647";

    public static bool RdimmRequired(string cpuSocket) => SocketKey(cpuSocket) == "LGA 3647";

    /// <summary>The DDR families a CPU's MemType allows ("DDR4/DDR5"
    /// dual-capable parts accept either generation).</summary>
    public static string[] RamFamiliesFor(string memType) => memType switch
    {
        "DDR3" => new[] { "ddr3" },
        "DDR5" => new[] { "ddr5" },
        "DDR4/DDR5" => new[] { "ddr4", "ddr5" },
        _ => new[] { "ddr4" },
    };

    // ---------------- what-if pivots ----------------

    private static List<string> BuildPivots(SolveContext ctx, WizardResult res)
    {
        var pivots = new List<string>();
        var req = ctx.Req;
        var balanced = res.Balanced;

        // 1. Refresh trade-off (sheet 4.5): one refresh tier down lowers the
        //    CPU pairing target - a cheaper CPU could fund a GPU tier.
        if (req.RefreshTier != "60-75" && balanced != null)
        {
            var lower = RefreshTierDown(req.RefreshTier);
            var targetNow = ctx.TargetCpuCgs(balanced.GpuScore);
            var targetDown = PairingTarget.Target(balanced.GpuScore, req.MonitorResolution, lower, req.SettingsSlider);
            if (targetDown < targetNow * 0.9)
                pivots.Add($"What if: dropping the monitor one refresh tier ({req.RefreshTier}Hz -> {lower}Hz) lowers the CPU pairing target from {targetNow:0} to {targetDown:0} CGS - a cheaper CPU could fund a bigger GPU.");
        }

        // 2. Xeon E5 server bundle pivot: when the platform archetype landed on
        //    an E5 chip, point at the alternative explicitly.
        if (res.Platform != null &&
            res.Platform.Parts.GetValueOrDefault(WizardSlot.Cpu)?.Id is { } cpuId &&
            cpuId.StartsWith("cpu-e5-", StringComparison.Ordinal))
            pivots.Add("What if: a Xeon E5 platform (x99 board + cheap DDR4 RDIMM pulls) - huge multi-tasking score per dollar, weaker gaming consistency than the mainstream picks.");

        // 3. Minor-defect monitor panels (the sheet's unlock-cheap-specs toggle).
        if (!req.AllowMinorDefectPanels && req.Slots[WizardSlot.Monitor] == SlotState.Need)
            pivots.Add("What if: enabling minor-defect panels - barely noticeable stuck pixels or thin lines unlock much higher monitor specs for cheap. Tip: check local resale/thrift stores for $10-20 secondary 1080p monitors.");

        // 4. The stretch, quantified.
        if (res.Stretch != null && balanced != null)
            pivots.Add($"What if: {res.Stretch.TotalUsd - req.BudgetUsd:+0;-0} dollars over budget buys the {res.Stretch.GpuScore:0}-score GPU (vs {balanced.GpuScore:0}) - a {(res.Stretch.GpuScore / Math.Max(1, balanced.GpuScore) - 1) * 100:0}% tier jump.");
        else if (balanced == null && res.MaxFps == null)
            pivots.Add("No build fits this budget - try a higher budget, or set the parts you already own to OWNED.");

        return pivots.Take(3).ToList();
    }

    private static string RefreshTierDown(string tier) => tier switch
    {
        "240+" => "144-180",
        "144-180" => "90-120",
        "90-120" => "60-75",
        _ => "60-75",
    };

    // ---------------- solve context ----------------

    /// <summary>Per-run state: the request, the catalogs, the market and the
    /// candidate pools precomputed with their live (exclusion-filtered) prices.</summary>
    private sealed class SolveContext
    {
        public readonly WizardRequest Req;
        private readonly GpuCatalog _gpus;
        private readonly CpuCatalog _cpus;
        private readonly WizardMarket _market;

        public sealed record GpuCand(GpuModel Model, double PriceUsd, double Score);
        public sealed record CpuCand(CpuModel Model, double PriceUsd, double Cgs);

        private List<GpuCand>? _gpuPool;
        private List<CpuCand>? _cpuPool;

        public SolveContext(WizardRequest req, GpuCatalog gpus, CpuCatalog cpus, WizardMarket market)
        {
            Req = req;
            _gpus = gpus;
            _cpus = cpus;
            _market = market;
        }

        // ---- exclusion-aware market access (cached per solve: the exclusion
        //      set is fixed for the whole Solve call) ----

        private readonly Dictionary<string, List<ListingSnapshotRow>> _listingsCache = new();

        public List<ListingSnapshotRow> ListingsFor(string id)
        {
            if (_listingsCache.TryGetValue(id, out var cached)) return cached;
            var list = _market.ListingsFor(id).Where(l => !Req.ExcludedItemIds.Contains(l.ItemId)).ToList();
            _listingsCache[id] = list;
            return list;
        }

        public double? LivePrice(string id)
        {
            var l = ListingsFor(id).FirstOrDefault();
            return l?.Total;
        }

        public CpuModel? FindCpu(string id) => _cpus.Find(id);

        // ---- candidate pools ----

        public List<GpuCand> GpuCandidates() => _gpuPool ??= _gpus.Models
            .Where(m => m.DefaultEnabled)
            .Select(m => (m, price: LivePrice(m.Id)))
            .Where(t => t.price is > 0 && PerfScores.GpuScore(t.m) > 0)
            .Select(t => new GpuCand(t.m, t.price!.Value, PerfScores.GpuScore(t.m)))
            .OrderByDescending(c => c.Score)
            .ToList();

        public List<CpuCand> CpuCandidates() => _cpuPool ??= _cpus.Models
            .Select(m => (m, price: LivePrice(m.Id)))
            .Where(t => t.price is > 0 && t.m.Cgs > 0)
            .Select(t => new CpuCand(t.m, t.price!.Value, t.m.Cgs))
            .OrderByDescending(c => c.Cgs)
            .ToList();

        public GpuModel? OwnedGpu() =>
            Req.OwnedIds.TryGetValue(WizardSlot.Gpu, out var id) ? _gpus.Find(id) : null;

        public CpuModel? OwnedCpu() =>
            Req.OwnedIds.TryGetValue(WizardSlot.Cpu, out var id) ? _cpus.Find(id) : null;

        // ---- pairing math ----

        public double TargetCpuCgs(double gpuScore) =>
            PairingTarget.Target(gpuScore, Req.MonitorResolution, Req.RefreshTier, Req.SettingsSlider);

        // ---- per-slot picks ----

        private readonly Dictionary<string, PartPick> _gpuPickCache = new();

        public PartPick PickForGpu(GpuModel gpu)
        {
            if (_gpuPickCache.TryGetValue(gpu.Id, out var cached)) return cached;
            var price = LivePrice(gpu.Id)!;
            var pick = new PartPick
            {
                Slot = WizardSlot.Gpu, State = SlotState.Need, Id = gpu.Id,
                Name = gpu.Name,
                Detail = $"{gpu.VramGb}GB {gpu.VramType} - {gpu.TdpW}W - {gpu.Series}",
                PriceUsd = price, Score = PerfScores.GpuScore(gpu), ScoreLabel = "score",
                Listings = ListingsFor(gpu.Id),
            };
            _gpuPickCache[gpu.Id] = pick;
            return pick;
        }

        private readonly Dictionary<string, PartPick> _cpuPickCache = new();

        public PartPick PickForCpu(CpuModel cpu)
        {
            if (_cpuPickCache.TryGetValue(cpu.Id, out var cached)) return cached;
            var price = LivePrice(cpu.Id)!;
            var pick = new PartPick
            {
                Slot = WizardSlot.Cpu, State = SlotState.Need, Id = cpu.Id,
                Name = cpu.Name,
                Detail = $"{cpu.Socket} - {cpu.Cores}C / {cpu.L3Mb:0.#}MB LLC / {cpu.MemType} / {cpu.TdpW}W",
                PriceUsd = price, Score = cpu.Cgs, ScoreLabel = "CGS",
                Listings = ListingsFor(cpu.Id),
            };
            _cpuPickCache[cpu.Id] = pick;
            return pick;
        }

        public PartPick OwnedGpuPick(GpuModel gpu) => new()
        {
            Slot = WizardSlot.Gpu, State = SlotState.Owned, Id = gpu.Id,
            Name = gpu.Name, Detail = $"{gpu.VramGb}GB {gpu.VramType} - {gpu.TdpW}W",
            PriceUsd = 0, Score = PerfScores.GpuScore(gpu), ScoreLabel = "score",
        };

        public PartPick OwnedCpuPick(CpuModel cpu) => new()
        {
            Slot = WizardSlot.Cpu, State = SlotState.Owned, Id = cpu.Id,
            Name = cpu.Name,
            Detail = $"{cpu.Socket} - {cpu.Cores}C / {cpu.L3Mb:0.#}MB LLC / {cpu.MemType} / {cpu.TdpW}W",
            PriceUsd = 0, Score = cpu.Cgs, ScoreLabel = "CGS",
        };

        // ---- request-constant picks ----

        private PartPick? _coolerPick;
        public PartPick CoolerPick() => _coolerPick ??= new PartPick
        {
            Slot = WizardSlot.Cooler, State = SlotState.Need, PriceUsd = null,
            Name = "CPU cooler", Detail = Req.AllowUsedAio ? "Air or used AIO allowed" : "Air cooling only (default)",
            Warnings = { "No compatible cooler found in current listings - remember to source one separately." },
        };

        public PartPick OwnedCoolerPick() => _ownedCoolerPick ??= new PartPick
        {
            Slot = WizardSlot.Cooler, State = SlotState.Owned, PriceUsd = 0,
            Name = "Your CPU cooler", Detail = "Owned - cooler fit hooks are null-safe",
        };
        private PartPick? _ownedCoolerPick;

        public PartPick CasePick() => _casePick ??= new PartPick
        {
            Slot = WizardSlot.Case, State = SlotState.Need, PriceUsd = null,
            Name = "PC case", Detail = "Not tracked by the scanner",
            Warnings = { "Cases are not scanned yet - budget for one separately." },
        };
        private PartPick? _casePick;

        public PartPick OwnedCasePick() => _ownedCasePick ??= new PartPick
        {
            Slot = WizardSlot.Case, State = SlotState.Owned, PriceUsd = 0,
            Name = "Your case", Detail = "Owned - GPU length / cooler height checks pass when unknown",
        };
        private PartPick? _ownedCasePick;

        public PartPick MonitorPick() => _monitorPick ??= new PartPick
        {
            Slot = WizardSlot.Monitor, State = SlotState.Need, PriceUsd = null,
            Name = $"{Req.MonitorSizeIn}\" {Req.MonitorResolution} {Req.RefreshTier}Hz" +
                   (Req.MonitorCount > 1 ? $" x{Req.MonitorCount}" : ""),
            Detail = MultiMonitorModeLabelOf(Req.MultiMonitorMode),
            Warnings = { "Monitors are not scanned yet - your resolution/refresh choice still drives the CPU-GPU pairing below." },
        };
        private PartPick? _monitorPick;

        public PartPick OwnedMonitorPick() => _ownedMonitorPick ??= new PartPick
        {
            Slot = WizardSlot.Monitor, State = SlotState.Owned, PriceUsd = 0,
            Name = $"Your monitor ({Req.MonitorResolution}, {Req.RefreshTier}Hz)",
            Detail = "Owned - sets the pairing target",
        };
        private PartPick? _ownedMonitorPick;

        private static string MultiMonitorModeLabelOf(string mode) => mode switch
        {
            "size" => "Match across displays: size only",
            "trifecta" => "Match across displays: size + resolution + refresh",
            "custom" => "Custom per-display slots",
            _ => "Match across displays: size + resolution",
        };

        public string? OwnedMoboSocket() =>
            Req.OwnedIds.TryGetValue(WizardSlot.Motherboard, out var id)
                ? PartsCatalog.Find(id)?.CapacityLabel : null;

        public PartPick OwnedMoboPick()
        {
            var s = Req.OwnedIds.TryGetValue(WizardSlot.Motherboard, out var id) ? PartsCatalog.Find(id) : null;
            return new PartPick
            {
                Slot = WizardSlot.Motherboard, State = SlotState.Owned, Id = s?.Id ?? "",
                Name = s?.Name ?? "Your motherboard", Detail = s != null ? $"Socket {s.CapacityLabel}" : "",
                PriceUsd = 0,
            };
        }

        /// <summary>Cheapest live board price for the CPU's socket (null when the
        /// socket has no live listing) - the pairing tolerance's platform input.</summary>
        public double? CheapestMobo(string cpuSocket)
        {
            var key = SocketKey(cpuSocket);
            foreach (var s in PartsCatalog.MotherboardSeries)
                if (SocketKey(s.CapacityLabel) == key && LivePrice(s.Id) is { } p)
                    return p;
            return null;
        }

        private readonly Dictionary<string, PartPick?> _moboPickCache = new();

        public PartPick? MoboPickForCpu(CpuModel cpu)
        {
            if (_moboPickCache.TryGetValue(cpu.Id, out var cachedMobo)) return cachedMobo;
            var pick = MoboPickForCpuUncached(cpu);
            _moboPickCache[cpu.Id] = pick;
            return pick;
        }

        private PartPick? MoboPickForCpuUncached(CpuModel cpu)
        {
            var key = SocketKey(cpu.Socket);
            PartSeries? best = null;
            double bestPrice = double.MaxValue;
            foreach (var s in PartsCatalog.MotherboardSeries)
            {
                if (SocketKey(s.CapacityLabel) != key) continue;
                if (LivePrice(s.Id) is not { } p) continue;
                if (p < bestPrice) { bestPrice = p; best = s; }
            }
            if (best == null) return null;
            return new PartPick
            {
                Slot = WizardSlot.Motherboard, State = SlotState.Need, Id = best.Id,
                Name = best.Name, Detail = $"Socket {best.CapacityLabel}",
                PriceUsd = bestPrice, Listings = ListingsFor(best.Id),
            };
        }

        // ---- RAM ----

        /// <summary>RAM estimate for a CPU at the requested capacity (the
        /// pairing tolerance's platform input); null when unbuildable.</summary>
        public double? RamEstimate(CpuModel cpu) => RamPickForCpu(cpu)?.EffectivePrice;

        private readonly Dictionary<string, double> _platformEstimate = new();

        /// <summary>CPU + cheapest board + RAM at the requested capacity, cached
        /// per CPU id (the pairing band is evaluated per GPU x CPU pair, and the
        /// estimate only depends on the CPU - recomputing it per pair is what
        /// made a full solve take hundreds of milliseconds).</summary>
        private double? _minPlatform;

        /// <summary>The cheapest possible platform around any CPU: cheapest
        /// live board + cheapest live RAM at the requested capacity + 450W PSU
        /// + the storage tier. Used only as an early budget-prune bound.</summary>
        public double MinPlatformBound()
        {
            if (_minPlatform is { } cached) return cached;
            double min = 0;
            foreach (var s in PartsCatalog.MotherboardSeries)
                if (LivePrice(s.Id) is { } p) { min += p; break; }
            min += RamEstimateMin();
            foreach (var s in PartsCatalog.PsuSeries)
                if (s.WattageW >= 450 && LivePrice(s.Id) is { } p) { min += p; break; }
            min += StoragePick(null)?.EffectivePrice ?? 0;
            min += GameStorageEstimateMin();
            _minPlatform = min;
            return min;
        }

        /// <summary>Cheapest live RAM of any allowed family at the requested
        /// capacity, ignoring the CPU-specific DDR generation (a lower bound).</summary>
        private double RamEstimateMin()
        {
            _ramByCapacity ??= PartsCatalog.RamSeries
                .GroupBy(s => s.CapacityGb)
                .ToDictionary(g => g.Key, g => g.ToList());
            if (!_ramByCapacity.TryGetValue(Req.RamCapacityGb, out var series)) return 0;
            double min = double.MaxValue;
            foreach (var s in series)
                if (LivePrice(s.Id) is { } p && p < min) min = p;
            return min == double.MaxValue ? 0 : min;
        }

        public double PlatformEstimate(CpuModel cpu)
        {
            if (_platformEstimate.TryGetValue(cpu.Id, out var cached)) return cached;
            var platform = cpu.Id.Length == 0 ? 0
                : (LivePrice(cpu.Id) ?? 0) + (CheapestMobo(cpu.Socket) ?? 0) + (RamEstimate(cpu) ?? 0);
            _platformEstimate[cpu.Id] = platform;
            return platform;
        }

        private readonly Dictionary<string, PartPick?> _ramPickCache = new();

        public PartPick? RamPickForCpu(CpuModel cpu)
        {
            if (_ramPickCache.TryGetValue(cpu.Id, out var cachedRam)) return cachedRam;
            var pick = RamPickForCpuUncached(cpu);
            _ramPickCache[cpu.Id] = pick;
            return pick;
        }

        private PartPick? RamPickForCpuUncached(CpuModel cpu)
        {
            var families = RamFamiliesFor(cpu.MemType);
            var allowReg = RdimmAllowed(cpu.Socket);
            var requireReg = RdimmRequired(cpu.Socket);

            // Capacity step-down ladder (sheet 4.2): 128 -> 64 -> 32 -> 16 -> 8.
            var ladder = new List<int>();
            for (var cap = Req.RamCapacityGb; cap >= 8; cap /= 2) ladder.Add(cap);

            foreach (var capacity in ladder)
            {
                var pick = RamPickAtCapacity(families, allowReg, requireReg, capacity);
                if (pick != null)
                {
                    if (capacity != Req.RamCapacityGb)
                        pick.Warnings.Add($"Stepped down to {capacity}GB - no live listings could build {Req.RamCapacityGb}GB for this platform.");
                    return pick;
                }
            }
            return null;
        }

        private Dictionary<int, List<PartSeries>>? _ramByCapacity;

        /// <summary>The cheapest live RAM at one capacity for the allowed families.
        /// v5.0: kit composition is a listing attribute, so dual-channel priority
        /// (sheet 4.2) is applied over the live listings - a 2-stick kit first, then
        /// a 4-stick kit, then (DDR3/DDR4 only) two separate 1x listings. Never two
        /// 1x DDR5 listings.</summary>
        private PartPick? RamPickAtCapacity(string[] families, bool allowReg, bool requireReg, int capacityGb)
        {
            var twoStick = new List<(PartSeries s, ListingSnapshotRow l)>();
            var fourStick = new List<(PartSeries s, ListingSnapshotRow l)>();
            var oneStick = new List<(PartSeries s, ListingSnapshotRow l)>();

            _ramByCapacity ??= PartsCatalog.RamSeries
                .GroupBy(s => s.CapacityGb)
                .ToDictionary(g => g.Key, g => g.ToList());
            if (!_ramByCapacity.TryGetValue(capacityGb, out var seriesAtCapacity)) return null;

            foreach (var s in seriesAtCapacity)
            {
                var isReg = s.TypeId.EndsWith("-reg", StringComparison.Ordinal);
                if (requireReg && !isReg) continue;               // LGA 3647: registered only
                if (isReg && !allowReg) continue;                 // consumer: normal only
                if (!families.Contains(FamilyOf(s.TypeId))) continue;

                foreach (var l in ListingsFor(s.Id))
                {
                    var sticks = l.Sticks ?? 1;
                    if (sticks == 2) twoStick.Add((s, l));
                    else if (sticks >= 4) fourStick.Add((s, l));
                    else oneStick.Add((s, l));
                }
            }

            if (twoStick.Count > 0)
            {
                var best = twoStick.OrderBy(x => x.l.Total).First();
                return new PartPick
                {
                    Slot = WizardSlot.Ram, State = SlotState.Need, Id = best.s.Id,
                    Name = best.s.Name, Detail = $"{best.s.TypeName} - {best.s.CapacityLabel} (2x{capacityGb / 2}GB)",
                    PriceUsd = (double)best.l.Total, Listings = ListingsFor(best.s.Id),
                };
            }
            if (fourStick.Count > 0)
            {
                var best = fourStick.OrderBy(x => x.l.Total).First();
                return new PartPick
                {
                    Slot = WizardSlot.Ram, State = SlotState.Need, Id = best.s.Id,
                    Name = best.s.Name, Detail = $"{best.s.TypeName} - {best.s.CapacityLabel} (4x{capacityGb / 4}GB)",
                    PriceUsd = (double)best.l.Total, Listings = ListingsFor(best.s.Id),
                };
            }
            if (oneStick.Count > 0)
            {
                var best = oneStick.OrderBy(x => x.l.Total).First();
                var family = FamilyOf(best.s.TypeId);
                var listings = ListingsFor(best.s.Id);
                // Two separate 1x listings: DDR3/DDR4 only (never DDR5, per the sheet).
                // Only a combined pair counts as dual-channel capacity - a lone single
                // stick is never presented as the requested capacity (never a doubled
                // DDR5 price, per the sheet).
                if (family is "ddr3" or "ddr4" && listings.Count >= 2)
                {
                    return new PartPick
                    {
                        Slot = WizardSlot.Ram, State = SlotState.Need, Id = best.s.Id,
                        Name = best.s.Name, Detail = $"{best.s.TypeName} - {best.s.CapacityLabel} (two 1x listings)",
                        PriceUsd = (double)(listings[0].Total + listings[1].Total), Listings = listings,
                        CombinedListings = 2,
                        Warnings = new List<string> { "Two separate 1x listings combined (dual channel)." },
                    };
                }
            }
            return null;
        }

        private static string FamilyOf(string typeId) => typeId.EndsWith("-reg", StringComparison.Ordinal)
            ? typeId[..^4]
            : typeId;

        public PartPick? OwnedRamPick(CpuModel? cpu)
        {
            var s = Req.OwnedIds.TryGetValue(WizardSlot.Ram, out var id) ? PartsCatalog.Find(id) : null;
            if (s == null) return null;
            var pick = new PartPick
            {
                Slot = WizardSlot.Ram, State = SlotState.Owned, Id = s.Id,
                Name = s.Name, Detail = s.CapacityLabel, PriceUsd = 0,
            };
            if (cpu == null) return pick;
            // Hard constraints: the owned family must match the CPU's memory
            // generation, and RDIMM sticks only belong on server platforms.
            var isReg = s.TypeId.EndsWith("-reg", StringComparison.Ordinal);
            if (isReg && !RdimmAllowed(cpu.Socket)) return null;
            if (!isReg && RdimmRequired(cpu.Socket)) return null;
            if (!RamFamiliesFor(cpu.MemType).Contains(FamilyOf(s.TypeId))) return null;
            return pick;
        }

        // ---- storage ----

        private readonly Dictionary<string, PartPick?> _storageBySocket = new();

        /// <summary>The boot drive for a build on <paramref name="socket"/> (null =
        /// no CPU/motherboard yet - the cheapest tier wins). v5.0: M.2 boot drives
        /// step down to a 2.5" SATA SSD on legacy sockets unless the owner overrides.</summary>
        public PartPick? StoragePick(string? socket)
        {
            var key = socket ?? "";
            if (_storageBySocket.TryGetValue(key, out var cached)) return cached;
            var pick = StoragePickUncached(socket);
            _storageBySocket[key] = pick;
            return pick;
        }

        /// <summary>Legacy sockets whose boards almost never carry an M.2 slot:
        /// LGA 1150, LGA 1151 v1 (6th/7th gen) and LGA 1155. LGA 1151 v2 (300-series)
        /// and newer are excluded - those boards routinely do have M.2.</summary>
        public static bool LegacyNoM2Socket(string? socket)
        {
            if (string.IsNullOrEmpty(socket)) return false;
            var s = socket.ToUpperInvariant();
            return s.Contains("1150") || s.Contains("1155") || s.Contains("1151 V1") || s.Contains("1156");
        }

        private PartPick? StoragePickUncached(string? socket)
        {
            var (type, capLabel) = Req.StorageTier switch
            {
                "256gb-nvme" => ("nvme", "256GB"),
                "512gb-nvme" => ("nvme", "512GB"),
                "2tb-nvme" => ("nvme", "2TB"),
                "256gb-sata" => ("sata-ssd", "256GB"),
                "512gb-sata" => ("sata-ssd", "512GB"),
                "1tb-sata" => ("sata-ssd", "1TB"),
                "256gb-m2sata" => ("m2-sata", "256GB"),
                "1tb-m2sata" => ("m2-sata", "1TB"),
                "2tb-hdd" => ("hdd", "2TB"),
                "4tb-hdd" => ("hdd", "4TB"),
                _ => ("nvme", "1TB"),
            };
            var isM2 = type is "nvme" or "m2-sata";

            // v5.0: no M.2 boot drive on a legacy board unless the owner overrides.
            if (isM2 && LegacyNoM2Socket(socket) && !Req.AllowM2OnLegacySocket)
            {
                var sata = CheapestDrive("sata-ssd", capLabel)
                           ?? CheapestDrive("sata-ssd", NextCapacity(capLabel));
                if (sata != null)
                {
                    sata.Warnings.Add($"This platform ({socket}) rarely has an M.2 slot - boot drive stepped down to a 2.5\" SATA SSD. Tick 'My board has an M.2 slot' to override.");
                    return sata;
                }
                return null;
            }

            var pick = CheapestDrive(type, capLabel) ?? CheapestDrive(type, NextCapacity(capLabel));
            if (pick != null)
            {
                if (type == "hdd")
                    pick.Warnings.Add("HDD boot drive: much slower boot and load times than an SSD - fine for bulk storage, painful as the system drive.");
                else if (type == "m2-sata")
                    pick.Warnings.Add("M.2 SATA boot drive: confirm the board has an M.2 SATA (B-key/M-key SATA) slot - many M.2 slots are NVMe-only.");
                return pick;
            }
            return null;
        }

        /// <summary>The next capacity up in the same drive type (256 -> 512 -> 1TB -> 2TB).</summary>
        private static string NextCapacity(string capLabel) => capLabel switch
        {
            "256GB" => "512GB",
            "512GB" => "1TB",
            "1TB" => "2TB",
            _ => capLabel,
        };

        private PartPick? CheapestDrive(string type, string capLabel)
        {
            PartPick? best = null;
            double bestPrice = double.MaxValue;
            foreach (var s in PartsCatalog.DriveSeries)
            {
                if (s.TypeId != type) continue;
                if (!s.CapacityLabel.Equals(capLabel, StringComparison.OrdinalIgnoreCase)) continue;
                if (LivePrice(s.Id) is not { } p) continue;
                if (p < bestPrice)
                {
                    bestPrice = p;
                    best = new PartPick
                    {
                        Slot = WizardSlot.Storage, State = SlotState.Need, Id = s.Id,
                        Name = s.Name, Detail = s.CapacityLabel, PriceUsd = p,
                        Listings = ListingsFor(s.Id),
                    };
                }
            }
            return best;
        }

        public PartPick? OwnedStoragePick()
        {
            var s = Req.OwnedIds.TryGetValue(WizardSlot.Storage, out var id) ? PartsCatalog.Find(id) : null;
            if (s == null) return null;
            return new PartPick
            {
                Slot = WizardSlot.Storage, State = SlotState.Owned, Id = s.Id,
                Name = s.Name, Detail = s.CapacityLabel, PriceUsd = 0,
            };
        }

        // ---- game storage (v5.0) ----

        private PartPick? _gameStorage;
        private bool _gameStorageResolved;

        /// <summary>Extra game-storage bundle: 1-4 cheap 2.5" SATA SSD / HDD
        /// listings that reach the requested capacity. Lowest total cost wins;
        /// among combos within 10% of the cheapest, the one with the most SSD
        /// capacity wins (the "lower priority than performance, but still
        /// balanced" rule). Null when the target cannot be reached.</summary>
        public PartPick? GameStoragePick()
        {
            if (_gameStorageResolved) return _gameStorage;
            _gameStorage = GameStoragePickUncached();
            _gameStorageResolved = true;
            return _gameStorage;
        }

        private PartPick? GameStoragePickUncached()
        {
            if (Req.GameStorageTb <= 0) return null;
            var targetGb = Req.GameStorageTb * 1000.0;
            var allowSsd = Req.GameStorageTypes is "ssd" or "both";
            var allowHdd = Req.GameStorageTypes is "hdd" or "both";
            var maxDrives = Math.Clamp(Req.GameStorageMaxDrives, 1, 4);

            // Candidate listings: the cheapest few per (type, capacity) series.
            var candidates = new List<(string type, int capacityGb, double total, string seriesId, string itemId, string title)>();
            foreach (var s in PartsCatalog.DriveSeries)
            {
                if (s.TypeId == "sata-ssd" && !allowSsd) continue;
                if (s.TypeId == "hdd" && !allowHdd) continue;
                if (s.TypeId is not ("sata-ssd" or "hdd")) continue;
                foreach (var l in ListingsFor(s.Id).Take(6))
                {
                    var cap = l.CapacityGb is { } c && c > 0 ? c : s.CapacityGb;
                    candidates.Add((s.TypeId, (int)cap, l.Total, s.Id, l.ItemId ?? "", l.Title ?? ""));
                }
            }
            if (candidates.Count == 0) return null;

            var best = EnumerateGameStorage(candidates, targetGb, maxDrives);
            if (best == null) return null;
            var (combo, cost) = best.Value;
            var names = combo.Select(c => $"{c.title} (${c.total:F0})").ToList();
            var ssdTb = combo.Where(c => c.type == "sata-ssd").Sum(c => c.capacityGb) / 1000.0;
            return new PartPick
            {
                Slot = WizardSlot.GameStorage, State = SlotState.Need, Id = "game-storage",
                Name = $"Game storage {Req.GameStorageTb}TB ({combo.Count} drive{(combo.Count > 1 ? "s" : "")})",
                Detail = $"{combo.Sum(c => c.capacityGb) / 1000.0:0.#}TB total, {ssdTb:0.#}TB SSD - {string.Join(" + ", combo.Select(c => c.title))}",
                PriceUsd = cost,
                Listings = combo.Select(c => new ListingSnapshotRow
                {
                    ItemId = c.itemId, Title = c.title, Total = c.total, Flag = "",
                    Rank = 1, Url = "https://www.ebay.com/", CapacityGb = c.capacityGb,
                }).ToList(),
                CombinedListings = combo.Count,
                Warnings = new List<string>(),
            };
        }

        /// <summary>Enumerates drive combos up to <paramref name="maxDrives"/> that
        /// reach the target; cheapest wins, with an SSD-balance tie-break inside 10%.</summary>
        private static (List<(string type, int capacityGb, double total, string seriesId, string itemId, string title)> combo, double cost)? EnumerateGameStorage(
            List<(string type, int capacityGb, double total, string seriesId, string itemId, string title)> candidates,
            double targetGb, int maxDrives)
        {
            // Keep the cheapest ~40 candidates so the combination search stays tiny.
            var pool = candidates.OrderBy(c => c.total).Take(40).ToList();
            var best = new List<(List<(string, int, double, string, string, string)> combo, double cost, double ssdGb)>();
            void Search(int start, List<(string type, int capacityGb, double total, string seriesId, string itemId, string title)> cur, double cap, double cost)
            {
                if (cur.Count > 0 && cap >= targetGb)
                {
                    var ssd = cur.Where(c => c.type == "sata-ssd").Sum(c => c.capacityGb);
                    best.Add((new List<(string, int, double, string, string, string)>(cur.Select(c => (c.type, c.capacityGb, c.total, c.seriesId, c.itemId, c.title))), cost, ssd));
                    return;
                }
                if (cur.Count >= maxDrives) return;
                for (int i = start; i < pool.Count; i++)
                {
                    var c = pool[i];
                    if (cur.Any(x => x.itemId == c.itemId)) continue;
                    cur.Add(c);
                    Search(i + 1, cur, cap + c.capacityGb, cost + c.total);
                    cur.RemoveAt(cur.Count - 1);
                }
            }
            Search(0, new(), 0, 0);
            if (best.Count == 0) return null;
            var minCost = best.Min(b => b.cost);
            var balanced = best.Where(b => b.cost <= minCost * 1.10)
                .OrderByDescending(b => b.ssdGb).ThenBy(b => b.cost).First();
            return (balanced.combo, balanced.cost);
        }

        /// <summary>Cheapest possible game-storage fill (the budget-prune bound).</summary>
        private double GameStorageEstimateMin()
        {
            if (Req.GameStorageTb <= 0) return 0;
            return GameStoragePick()?.EffectivePrice ?? 0;
        }

        // ---- PSU ----

        private readonly Dictionary<(int gpuTdp, int cpuTdp), PartPick?> _psuCache = new();

        public PartPick? PsuPick(int gpuTdp, int cpuTdp)
        {
            var key = (gpuTdp, cpuTdp);
            if (_psuCache.TryGetValue(key, out var cachedPsu)) return cachedPsu;
            var pick = PsuPickUncached(gpuTdp, cpuTdp);
            _psuCache[key] = pick;
            return pick;
        }

        private PartPick? PsuPickUncached(int gpuTdp, int cpuTdp)
        {
            var minW = PsuMinWatts(gpuTdp, cpuTdp);
            PartPick? min = null;
            double minPrice = double.MaxValue;
            int minWatts = 0;
            foreach (var s in PartsCatalog.PsuSeries)
            {
                if (s.WattageW < minW) continue;
                if (LivePrice(s.Id) is not { } p) continue;
                if (p < minPrice) { minPrice = p; min = ToPick(s, p); minWatts = s.WattageW; }
            }
            if (min == null) return null;

            // Smart upsize (sheet 4.4): a 650-850W unit within $5 (or +8%) of
            // the minimum qualifying PSU becomes the default pick.
            foreach (var s in PartsCatalog.PsuSeries)
            {
                if (s.WattageW is < 650 or > 850) continue;
                if (s.WattageW <= minWatts) continue;
                if (LivePrice(s.Id) is not { } p) continue;
                if (p <= minPrice + 5 || p <= minPrice * 1.08)
                {
                    var up = ToPick(s, p);
                    up.Warnings.Add($"Smart upsize: {s.WattageW}W within ${p - minPrice:0.##} of the {minWatts}W minimum.");
                    return up;
                }
            }
            return min;
        }

        private PartPick ToPick(PartSeries s, double price) => new()
        {
            Slot = WizardSlot.Psu, State = SlotState.Need, Id = s.Id,
            Name = s.Name, Detail = $"{s.WattageW}W", PriceUsd = price,
            Score = s.WattageW, ScoreLabel = "W",
            Listings = ListingsFor(s.Id),
        };

        /// <summary>Owned PSU: $0, but a hard constraint - it must feed the
        /// GPU+CPU (min-watts rule) or the build fails. Unknown wattage passes
        /// (null-safe: never a fabricated number).</summary>
        public PartPick? OwnedPsuPick(GpuModel? gpu, CpuModel? cpu)
        {
            var watts = Req.OwnedPsuWatts;
            if (watts <= 0) return new PartPick
            {
                Slot = WizardSlot.Psu, State = SlotState.Owned, PriceUsd = 0,
                Name = "Your PSU", Detail = "Wattage unknown - treated as sufficient",
            };
            var need = PsuMinWatts(gpu?.TdpW ?? 0, cpu?.TdpW ?? 0);
            if (watts < need) return null;
            return new PartPick
            {
                Slot = WizardSlot.Psu, State = SlotState.Owned, PriceUsd = 0,
                Name = $"Your PSU ({watts}W)", Detail = $"{watts}W covers the {need}W requirement",
                Score = watts, ScoreLabel = "W",
            };
        }

        // ---- cross-slot warnings ----

        /// <summary>Balance check when the CPU is owned and the GPU is being
        /// picked: a pairing target far above the owned CPU is bottleneck risk.</summary>
        public void AddBalanceWarnings(BuildCandidate b)
        {
            var ownedCpu = OwnedCpu();
            var gpuPick = b.Parts.GetValueOrDefault(WizardSlot.Gpu);
            if (ownedCpu != null && gpuPick != null && gpuPick.State == SlotState.Need)
            {
                var target = TargetCpuCgs(gpuPick.Score);
                if (ownedCpu.Cgs < target * (1 - PlatformTolerance(300)))
                    b.Warnings.Add($"Pairing: the owned {ownedCpu.Name} ({ownedCpu.Cgs:0} CGS) is below the {target:0} CGS target for this GPU at {Req.MonitorResolution}/{Req.RefreshTier}Hz - bottleneck risk.");
            }
        }
    }
}
