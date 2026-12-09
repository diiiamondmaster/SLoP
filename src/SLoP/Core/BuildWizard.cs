using System;
using System.Collections.Generic;
using System.Linq;

namespace SLoP.Core;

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

/// <summary>v7.3: the wizard's three entry modes. Guided is the plain-language
/// three-build flow, Pro is the performance-map flow with full slot control, and
/// Classic keeps the original four-archetype results page.</summary>
public enum WizardMode { Classic, Guided, Pro }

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
    /// <summary>v7.3: which flow produced this request (Classic / Guided / Pro).</summary>
    public WizardMode Mode { get; set; } = WizardMode.Classic;
    /// <summary>v7.3 Guided: the games the user picked (display + explanation copy).</summary>
    public List<string> Games { get; set; } = new();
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
    // v6.0: the default target is the sensible entry point - 1080p at 90-120Hz -
    // not 1440p at 144-180Hz (the owner's ask).
    public string MonitorResolution { get; set; } = "1080p";   // 1080p | 1440p | 4K
    public string RefreshTier { get; set; } = "90-120";        // 60-75 | 90-120 | 144-180 | 240+
    /// <summary>v6.0: requirements-first mode - ignore the budget and simply do
    /// the minimum that hits the resolution/refresh target (the owner's
    /// "not worry about price" button).</summary>
    public bool RequirementsFirst { get; set; }
    /// <summary>v6.0: monitor panel preference - "any" or "oled".</summary>
    public string PanelPreference { get; set; } = "any";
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
    /// <summary>v6.0: extra game-storage target in TB (0 = no extra storage).
    /// The fill is budget-aware: the solver takes the most capacity it can fit
    /// in the budget remaining after the core build, from up to 4 drives.
    /// The type is chosen separately: SSD (fast game loads), HDD (bulk), or both.</summary>
    public int GameStorageTb { get; set; }
    public bool GameStorageAllowSsd { get; set; } = true;
    public bool GameStorageAllowHdd { get; set; } = true;
    [Obsolete("Use GameStorageAllowSsd/AllowHdd instead.")]
    public string GameStorageTypes { get; set; } = "both";
    /// <summary>Maximum number of drives the game-storage fill may split into
    /// (capped at 4 - what any reasonable motherboard offers).</summary>
    public int GameStorageMaxDrives { get; set; } = 4;

    /// <summary>Listing ids banned this session by the Exclude buttons -
    /// re-solving promotes backup #2 immediately.</summary>
    public HashSet<string> ExcludedItemIds { get; set; } = new();

    public WizardRequest Clone() => new()
    {
        Mode = Mode,
        Games = new List<string>(Games),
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
        GameStorageAllowSsd = GameStorageAllowSsd,
        GameStorageAllowHdd = GameStorageAllowHdd,
        GameStorageMaxDrives = GameStorageMaxDrives,
        RequirementsFirst = RequirementsFirst,
        PanelPreference = PanelPreference,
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

    /// <summary>v6.0: the minimum GPU score the target display actually needs.
    /// The owner's report: an $800 "Max FPS 1440p" build led with a GTX 1070 Ti-class
    /// card, which cannot deliver 1440p at 144-180Hz. The floor anchors the scale
    /// (GTX 1080 Ti = 100): a 1080p/60-75 target needs ~30, 1440p/144-180 ~92,
    /// 4K/144 ~151. The solver refuses builds below it when anything at-or-above
    /// exists, and warns when nothing meets it.</summary>
    public static double MinGpuScore(string resolution, string refreshTier) =>
        30.0 * (resolution switch { "1080p" => 1.0, "4K" => 2.8, _ => 1.7 })
             * (refreshTier switch { "60-75" => 1.0, "90-120" => 1.35, "144-180" => 1.8, _ => 2.4 });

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
            // v6.0: the wizard picks real coolers, cases and monitors too.
            .Concat(LaptopCatalog.AllSeries.Select(s => s.Id))
            .ToList();
        var raw = db.LatestSnapshotsBatch(ids, 8);
        var listings = new Dictionary<string, List<ListingSnapshotRow>>();
        foreach (var (id, rows) in raw)
        {
            // v6.1.2 (owner report): LIVE listings only - the wizard priced an
            // ended 2TB HDD the parts browser could not find. A past end date
            // means the listing is really gone (BIN listings roll their end
            // date forward); unparseable/missing dates count as live, exactly
            // like the parts lists judge liveness.
            var clean = rows
                .Where(r => string.IsNullOrEmpty(r.Flag) && r.Total > 0 && r.IsLive)
                .OrderBy(r => r.Total)
                .Take(ListingsPerPart + 2)
                .ToList();
            if (clean.Count > 0) listings[id] = clean;
        }
        var trend = db.LatestPoints(null).ToDictionary(p => p.ModelId, p => p.TrendUsd);
        return new WizardMarket { Listings = listings, TrendUsd = trend };
    }

    public List<ListingSnapshotRow> ListingsFor(string id) =>
        // v6.1.2: live rows only - the solver, the backups and the peek all read
        // through this one accessor, so an ended listing can never be priced,
        // linked or offered as a backup again (the owner's 2TB HDD report).
        Listings.TryGetValue(id, out var l) ? l.Where(r => r.IsLive).ToList() : new List<ListingSnapshotRow>();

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
    /// <summary>v6.3: motherboards - DIMM slot count parsed from the title/aspects
    /// (0 = unstated). RAM picks with more sticks than this are never chosen.</summary>
    public int RamSlots;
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
    /// <summary>v6.0: the platform's remaining upgrade window
    /// (WizardSolver.LongevityScore - socket generation x memory generation).</summary>
    public double LongevityScore { get; set; }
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
    /// <summary>v6.0: up to three more builds with different GPUs that also hit
    /// the target - the owner's "more varied builds" ask.</summary>
    public List<BuildCandidate> Alternates = new();
    public List<string> Warnings = new();
    public List<string> Pivots = new();

    public List<BuildCandidate> AllBuilds => new[] { Balanced, MaxFps, Platform, Stretch }
        .Where(b => b != null).Cast<BuildCandidate>().ToList();
}

/// <summary>v7.3: one row of the performance-target matrix - the cheapest build
/// that lands inside the requested performance band. <see cref="IsExact"/> is
/// false when no build exists inside the band and the row shows the nearest
/// build above it instead.</summary>
public sealed class WizardMatrixRow
{
    public double TargetScore { get; set; }
    public string TargetLabel { get; set; } = "";
    public BuildCandidate? Build { get; set; }
    public double TotalUsd => Build?.TotalUsd ?? 0;
    public double SystemScore => Build?.SystemScore ?? 0;
    public double ValueScore => Build?.ValueScore ?? 0;
    public bool IsExact { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>v7.3: the Pro-mode performance map. <see cref="Pareto"/> is the
/// cheapest build at each performance level (no dominated builds); <see
/// cref="Rows"/> is the performance-target matrix; <see cref="Builds"/> is the
/// full candidate list the chart can fall back to.</summary>
public sealed class WizardMatrix
{
    public List<WizardMatrixRow> Rows { get; set; } = new();
    public List<BuildCandidate> Pareto { get; set; } = new();
    public List<BuildCandidate> Builds { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

/// <summary>v7.3: the Guided-mode result - three plain-language builds and the
/// explanation copy that makes them useful to someone who does not know what a
/// socket is.</summary>
public sealed class GuidedBuildResult
{
    public BuildCandidate? Good { get; set; }
    public BuildCandidate? Better { get; set; }
    public BuildCandidate? Best { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<string> Games { get; set; } = new();

    public List<BuildCandidate> AllBuilds => new[] { Good, Better, Best }
        .Where(b => b != null).Cast<BuildCandidate>().ToList();
}

/// <summary>v7.3: the explanation layer - why a build was chosen, what the next
/// tier buys, the compatibility checks that passed, and how much used-part risk
/// the priced listings carry. Pure functions over a solved build; no solver
/// state is touched.</summary>
public static class BuildExplainer
{
    public static List<string> Why(BuildCandidate b)
    {
        var bits = new List<string>();
        if (b.Parts.TryGetValue(WizardSlot.Gpu, out var gpu) && gpu.State != SlotState.Ignore)
            bits.Add($"The {ShortName(gpu.Name)} is the main performance driver - it sets the frame-rate ceiling in games.");
        if (b.Parts.TryGetValue(WizardSlot.Cpu, out var cpu) && cpu.State != SlotState.Ignore)
            bits.Add($"The {ShortName(cpu.Name)} keeps the GPU fed without becoming the bottleneck.");
        if (b.Parts.TryGetValue(WizardSlot.Ram, out var ram) && ram.State != SlotState.Ignore)
            bits.Add($"{ram.Detail} is enough for the games you picked plus a browser and Discord.");
        if (b.Parts.TryGetValue(WizardSlot.Psu, out var psu) && psu.State == SlotState.Need)
        {
            var watts = FirstNumber(psu.Detail);
            if (watts > 0)
            {
                var gpuTdp = b.Parts.TryGetValue(WizardSlot.Gpu, out var g) ? FirstNumber(g.Detail) : 0;
                var cpuTdp = b.Parts.TryGetValue(WizardSlot.Cpu, out var c) ? FirstNumber(c.Detail) : 0;
                var need = WizardSolver.PsuMinWatts(gpuTdp, cpuTdp);
                if (watts >= need) bits.Add($"The {watts}W PSU has {watts - need}W of headroom over the {need}W minimum.");
            }
        }
        if (bits.Count == 0) bits.Add("Every priced part is the cheapest clean live listing that fits the build.");
        return bits;
    }

    public static string WhatYouGiveUp(BuildCandidate b, BuildCandidate? next)
    {
        if (next == null) return "This is the strongest build in the map - there is no higher tier to compare against.";
        var dPrice = next.TotalUsd - b.TotalUsd;
        if (dPrice <= 0) return $"{ShortName(next.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Name ?? "the next build")} is actually cheaper - compare the parts before buying.";
        var dScore = next.SystemScore - b.SystemScore;
        var pct = b.SystemScore > 0 ? dScore / b.SystemScore * 100 : 0;
        return $"${dPrice:0} more buys about {pct:0}% more performance ({b.SystemScore:0} -> {next.SystemScore:0}).";
    }

    public static List<string> Compatibility(BuildCandidate b)
    {
        var checks = new List<string>();
        if (b.Parts.TryGetValue(WizardSlot.Cpu, out var cpu) && b.Parts.TryGetValue(WizardSlot.Motherboard, out var mobo))
            checks.Add($"CPU socket {cpu.Detail} matches the motherboard ({mobo.Detail}).");
        if (b.Parts.TryGetValue(WizardSlot.Ram, out var ram) && b.Parts.TryGetValue(WizardSlot.Cpu, out var cpu2))
            checks.Add($"RAM generation matches the CPU's memory controller ({ram.Detail}).");
        if (b.Parts.TryGetValue(WizardSlot.Psu, out var psu))
        {
            var watts = FirstNumber(psu.Detail);
            var gpuTdp = b.Parts.TryGetValue(WizardSlot.Gpu, out var g) ? FirstNumber(g.Detail) : 0;
            var cpuTdp = b.Parts.TryGetValue(WizardSlot.Cpu, out var c) ? FirstNumber(c.Detail) : 0;
            var need = WizardSolver.PsuMinWatts(gpuTdp, cpuTdp);
            if (watts > 0) checks.Add($"PSU {watts}W covers the {need}W minimum with headroom.");
        }
        if (checks.Count == 0) checks.Add("No hard compatibility conflicts were found in the priced parts.");
        return checks;
    }

    public static string UsedRisk(BuildCandidate b)
    {
        int clean = 0, flagged = 0, total = 0;
        foreach (var p in b.Parts.Values)
        {
            if (p.State != SlotState.Need || p.Listings.Count == 0) continue;
            total++;
            if (p.Listings.Any(l => string.IsNullOrEmpty(l.Flag))) clean++;
            else flagged++;
        }
        return total == 0
            ? "No priced listings to assess."
            : $"{clean} of {total} priced parts have a clean live listing; {flagged} only have review-queue listings. Check the review notes before buying.";
    }

    private static int FirstNumber(string text)
    {
        var digits = new string((text ?? "").TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : 0;
    }

    private static string ShortName(string name) =>
        (name ?? "").Replace("GeForce ", "").Replace("Radeon ", "").Replace("Intel ", "");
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
    /// <summary>v6.0: the platform's remaining upgrade window (see LongevityScore).</summary>
    public double LongevityScore;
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

        // v6.0: requirements-first mode ignores the budget entirely - the archetypes
        // then do the MINIMUM that hits the target.
        var maxBudget = req.RequirementsFirst ? double.MaxValue : req.BudgetUsd * WizardRequest.GraceSlack;
        var builds = EnumerateBuilds(ctx, maxBudget);
        ctx.EnumeratedBuilds = builds;
        var strict = builds.Where(b => b.TotalUsd <= req.BudgetUsd).ToList();

        // v6.0: the target floor. A build below the minimum GPU score for the
        // selected resolution/refresh cannot deliver the target, so it is only a
        // fallback when NOTHING at-or-above the floor exists.
        var floor = PairingTarget.MinGpuScore(req.MonitorResolution, req.RefreshTier);
        var gpuInBuild = req.Slots[WizardSlot.Gpu] != SlotState.Ignore;
        if (gpuInBuild)
        {
            var meeting = builds.Where(b => b.GpuScore >= floor).ToList();
            if (meeting.Count > 0) builds = meeting;
            else res.Warnings.Add(
                $"No build within {(req.RequirementsFirst ? "the catalog" : $"${req.BudgetUsd:0}")} meets the {req.MonitorResolution} {req.RefreshTier}Hz target " +
                $"(needs GPU score {floor:0}+, GTX 1080 Ti = 100). The closest builds are shown - raise the budget or lower the target.");
        }
        if (req.RequirementsFirst)
            res.Warnings.Add("Requirements-first: the budget is ignored - these builds do the minimum that hits the target.");

        // 1. Balanced sweet spot: requirements-first = the CHEAPEST build that hits
        //    the target; otherwise the best price-to-performance inside the budget.
        res.Balanced = req.RequirementsFirst
            ? builds.OrderBy(b => b.TotalUsd).FirstOrDefault()
            : strict
                .OrderByDescending(b => b.ValueScore)
                .ThenByDescending(b => b.SystemScore)
                .ThenBy(b => b.TotalUsd)
                .FirstOrDefault();

        // 2. Max FPS / GPU-heavy: pushes the window toward maximum GPU power.
        //    v6.0: archetypes are DISTINCT - the owner's "same result every time"
        //    report. Each later archetype skips builds that share the balanced
        //    build's GPU (and so reads as a genuinely different option).
        res.MaxFps = DistinctFrom(builds
            .OrderByDescending(b => b.GpuScore)
            .ThenByDescending(b => b.SystemScore), res.Balanced)
            .FirstOrDefault();

        // 3. Platform longevity (v6.0: actually calculated). The old rule ordered
        //    by raw CPU strength, so cheap Xeon x79/x99 boards won at the low end -
        //    dead platforms. The longevity score rates the platform's remaining
        //    upgrade window (socket generation x memory generation); AM5/LGA1851
        //    lead, x79/x99/LGA115x sink.
        res.Platform = DistinctFrom(strict
            .OrderByDescending(b => b.LongevityScore)
            .ThenByDescending(b => b.EffectiveCpu)
            .ThenByDescending(b => b.SystemScore), res.Balanced, res.MaxFps)
            .FirstOrDefault();

        // 4. Smart Stretch: +5-8% over budget, highlighting major tier jumps
        //    (+15% or more GPU_Score over the best in-budget GPU).
        var bestStrictGpu = strict.Select(b => b.GpuScore).DefaultIfEmpty(0).Max();
        res.Stretch = DistinctFrom(builds
            .Where(b => b.TotalUsd > req.BudgetUsd && b.TotalUsd <= req.BudgetUsd * WizardRequest.GraceSlack)
            .Where(b => b.GpuScore >= 1.15 * Math.Max(1, bestStrictGpu))
            .OrderByDescending(b => b.GpuScore), res.Balanced, res.MaxFps, res.Platform)
            .FirstOrDefault();

        // v6.0: alternates - up to three more builds with DIFFERENT GPUs that also
        // hit the target, so the results page shows a spread instead of the same
        // build in four costumes. Best value first.
        var chosenGpus = res.AllBuilds
            .Where(b => b != null)
            .Select(b => b!.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Id ?? "")
            .Where(id => id.Length > 0).ToHashSet();
        foreach (var alt in strict
            .Where(b => b.Parts.TryGetValue(WizardSlot.Gpu, out var g) && !chosenGpus.Contains(g.Id))
            .OrderByDescending(b => b.ValueScore).ThenBy(b => b.TotalUsd))
        {
            if (res.Alternates.Count >= 3) break;
            var labelled = Label(alt, "alt", $"Alternate {res.Alternates.Count + 1}",
                "A different GPU that also hits your target - a different direction at a similar price.");
            res.Alternates.Add(labelled);
            chosenGpus.Add(alt.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Id ?? "");
        }

        // Each archetype slot gets its own clone (the same build may win two
        // archetypes; the labels and warning lists must stay independent).
        res.Balanced = Label(res.Balanced, "balanced", "Balanced sweet spot",
            "The best price-to-performance build that fits your budget - it does not try to spend every dollar.");
        res.MaxFps = Label(res.MaxFps, "max-fps", "Max FPS / GPU-heavy",
            "Pushes the CPU-GPU pairing window toward maximum GPU power.");
        res.Platform = Label(res.Platform, "platform", "Platform longevity",
            "The platform with the longest remaining upgrade window - modern sockets and DDR5 outlive dead x79/x99 boards.");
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

    /// <summary>v7.3 Guided mode: three plain-language builds (Good / Better /
    /// Best) from the same enumeration. "Good" is the cheapest build that still
    /// clears the resolution/refresh floor; "Better" is the best value inside the
    /// budget; "Best" is the strongest build inside the budget's 8% grace. The
    /// explanations in <see cref="BuildExplainer"/> turn the three into a
    /// decision instead of a parts list.</summary>
    public GuidedBuildResult SolveGuided(WizardRequest req)
    {
        var res = new GuidedBuildResult();
        var ctx = new SolveContext(req, _gpus, _cpus, _market);
        var builds = EnumerateBuilds(ctx, Math.Max(5000, req.BudgetUsd * 1.25));
        if (builds.Count == 0)
        {
            res.Warnings.Add("No complete build could be assembled from the live listings. Run a scan first or raise the budget.");
            return res;
        }

        var floor = PairingTarget.MinGpuScore(req.MonitorResolution, req.RefreshTier);
        var meeting = builds.Where(b => b.GpuScore >= floor).ToList();
        var pool = meeting.Count > 0 ? meeting : builds;
        if (meeting.Count == 0)
            res.Warnings.Add($"No build clears the {req.MonitorResolution} {req.RefreshTier}Hz floor (GPU score {floor:0}) - the closest builds are shown.");

        var strict = pool.Where(b => b.TotalUsd <= req.BudgetUsd).ToList();
        var good = pool.Where(b => b.TotalUsd <= req.BudgetUsd * 0.85)
                       .OrderBy(b => b.TotalUsd).FirstOrDefault()
                   ?? pool.OrderBy(b => b.TotalUsd).FirstOrDefault();
        var better = strict.OrderByDescending(b => b.ValueScore)
                           .ThenByDescending(b => b.SystemScore)
                           .FirstOrDefault()
                       ?? pool.OrderBy(b => b.TotalUsd).FirstOrDefault();
        var best = pool.Where(b => b.TotalUsd <= req.BudgetUsd * WizardRequest.GraceSlack
                                    && b.SystemScore > (better?.SystemScore ?? 0))
                       .OrderByDescending(b => b.SystemScore)
                       .FirstOrDefault() ?? better;

        res.Good = Label(good, "guided-good", "Good - the smart minimum",
            "The cheapest build that still clears your target. It plays the games you picked; it just does not try to overspend.");
        res.Better = Label(better, "guided-better", "Better - the one most people should buy",
            "The best price-to-performance inside your budget - the balanced pick.");
        res.Best = Label(best, "guided-best", "Best - the stretch",
            "The strongest build inside the budget's 8% grace. Buy this when the extra frame rate is worth the money.");
        foreach (var b in res.AllBuilds)
            foreach (var w in res.Warnings)
                if (!b.Warnings.Contains(w)) b.Warnings.Add(w);
        return res;
    }

    /// <summary>v7.3 Pro mode: the performance-target matrix and the Pareto
    /// frontier. For each requested performance mark the cheapest build inside
    /// the tolerance band is returned; when nothing lands in the band the
    /// nearest build above it is shown and flagged <see cref="WizardMatrixRow.IsExact"/>.
    /// The Pareto list is the cheapest build at every performance level - a
    /// build is dropped as soon as another build is both cheaper and faster.</summary>
    public WizardMatrix SolveMatrix(WizardRequest req, double[]? marks = null, double tolerance = 0.10)
    {
        marks ??= new double[] { 60, 90, 120, 150, 200, 260, 330, 420, 550, 700 };
        var matrix = new WizardMatrix();
        var ctx = new SolveContext(req, _gpus, _cpus, _market);
        var builds = EnumerateBuilds(ctx, 25000);
        matrix.Builds = builds;
        if (builds.Count == 0)
        {
            matrix.Warnings.Add("No complete build could be assembled from the live listings. Run a scan first.");
            return matrix;
        }

        double bestScore = -1;
        foreach (var b in builds.OrderBy(b => b.TotalUsd))
        {
            if (b.SystemScore > bestScore + 0.5)
            {
                matrix.Pareto.Add(b);
                bestScore = b.SystemScore;
            }
        }

        foreach (var mark in marks)
        {
            var inBand = builds
                .Where(b => b.SystemScore >= mark * (1 - tolerance) && b.SystemScore <= mark * (1 + tolerance))
                .OrderBy(b => b.TotalUsd)
                .FirstOrDefault();
            if (inBand != null)
            {
                matrix.Rows.Add(new WizardMatrixRow
                {
                    TargetScore = mark, TargetLabel = $"{mark:0}", Build = inBand, IsExact = true,
                });
                continue;
            }
            var above = builds.Where(b => b.SystemScore >= mark * (1 - tolerance))
                              .OrderBy(b => b.TotalUsd).FirstOrDefault();
            if (above != null)
                matrix.Rows.Add(new WizardMatrixRow
                {
                    TargetScore = mark, TargetLabel = $"{mark:0}", Build = above, IsExact = false,
                    Note = $"nearest above: score {above.SystemScore:0}",
                });
        }
        return matrix;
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

    /// <summary>Skip builds that are effectively identical to one of the chosen
    /// archetypes - same GPU AND same CPU AND same board - so each archetype card
    /// reads as a genuinely different option without starving the Platform archetype
    /// of the one GPU that fits the budget (v6.0: the owner's "same results every
    /// time" + the same-GPU-different-platform case).</summary>
    private static IEnumerable<BuildCandidate> DistinctFrom(
        IEnumerable<BuildCandidate> ordered, params BuildCandidate?[] chosen)
    {
        var keys = chosen.Where(c => c != null)
            .Select(c => c!.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Id ?? "")
            .Where(id => id.Length > 0)
            .Select(g => chosen.Where(c => c != null)
                .Select(c => (c!.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Id ?? "",
                              c.Parts.GetValueOrDefault(WizardSlot.Cpu)?.Id ?? "",
                              c.Parts.GetValueOrDefault(WizardSlot.Motherboard)?.Id ?? "")))
            .SelectMany(x => x)
            .ToHashSet();
        return ordered.Where(b => !keys.Contains((
            b.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Id ?? "",
            b.Parts.GetValueOrDefault(WizardSlot.Cpu)?.Id ?? "",
            b.Parts.GetValueOrDefault(WizardSlot.Motherboard)?.Id ?? "")));
    }

    /// <summary>The platform's remaining upgrade window (v6.0): socket
    /// generation x memory generation. Modern sockets with DDR5 lead; dead
    /// sockets (x79/x99/LGA115x) sink no matter how strong the Xeon is.</summary>
    public static double LongevityScore(BuildCandidate b)
    {
        var socket = (b.Parts.GetValueOrDefault(WizardSlot.Motherboard)?.Detail
                      ?? b.Parts.GetValueOrDefault(WizardSlot.Cpu)?.Detail ?? "").ToUpperInvariant();
        var socketScore = socket switch
        {
            var s when s.Contains("AM5") => 3.0,
            var s when s.Contains("1851") => 2.7,
            var s when s.Contains("AM4") => 2.2,
            var s when s.Contains("1700") => 2.0,
            var s when s.Contains("1200") => 1.0,
            var s when s.Contains("1151 V2") => 0.7,
            _ => 0.4,      // x79/x99/1150/1155/1151 v1/3647: end-of-life platforms
        };
        var memScore = socket switch
        {
            var s when s.Contains("AM5") || s.Contains("1851") => 1.3,   // DDR5
            var s when s.Contains("AM4") || s.Contains("1700") || s.Contains("1200") => 1.0,   // DDR4
            _ => 0.5,      // DDR3 boards, mixed server platforms
        };
        return socketScore * memScore;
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
            // v6.3: a 2-slot board must never receive a 4-stick kit. The board
            // pick (when one exists) carries its DIMM slot count from the title
            // or the item aspects; unknown boards keep the old behavior.
            var moboSlots = b.Parts.TryGetValue(WizardSlot.Motherboard, out var moboForRam)
                ? moboForRam.RamSlots : 0;
            var ram = cpu != null ? ctx.RamPickForCpu(cpu, moboSlots) : null;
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

        // ---- Game storage (v6.0): budget-aware fill from up to 4 drives ----
        if (req.GameStorageTb > 0 && req.GameStorageAllowSsd || req.GameStorageTb > 0 && req.GameStorageAllowHdd)
        {
            // v6.0: the fill tries to FIT the budget. The core build is already
            // priced; the game storage takes the most capacity it can in what
            // remains, and warns (never silently drops) when the full target
            // does not fit or the budget is ignored on purpose.
            var remaining = req.RequirementsFirst ? double.MaxValue : req.BudgetUsd - b.TotalUsd;
            var gs = ctx.GameStoragePick(remaining);
            if (gs == null)
                b.Warnings.Add($"Game storage: no live listings can reach {req.GameStorageTb}TB within {req.GameStorageMaxDrives} drive(s).");
            else b.Parts[WizardSlot.GameStorage] = gs;
        }
        else if (req.GameStorageTb > 0)
        {
            b.Warnings.Add("Game storage: tick SSD or HDD (or both) as the storage type.");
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
            b.Parts[WizardSlot.Cooler] = ctx.CoolerPick(cpu?.Socket, cpu?.TdpW ?? 65);
        else if (req.Slots[WizardSlot.Cooler] == SlotState.Owned)
            b.Parts[WizardSlot.Cooler] = ctx.OwnedCoolerPick();

        // v6.0: the case must fit the board's form factor and hold the drives.
        var boardForm = b.Parts.TryGetValue(WizardSlot.Motherboard, out var moboPick)
            ? ctx.MoboFormFactor(moboPick) : "";
        var driveCount = 1 + (b.Parts.ContainsKey(WizardSlot.GameStorage)
            ? b.Parts[WizardSlot.GameStorage].CombinedListings : 0);
        if (req.Slots[WizardSlot.Case] == SlotState.Need)
            b.Parts[WizardSlot.Case] = ctx.CasePick(boardForm, driveCount);
        else if (req.Slots[WizardSlot.Case] == SlotState.Owned)
            b.Parts[WizardSlot.Case] = ctx.OwnedCasePick();

        // v6.0: the monitor purchase is a real, priced pick that matches the
        // target display (size band x resolution x refresh tier x panel family).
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
        b.LongevityScore = LongevityScore(b);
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

    /// <summary>True for Xeon CPUs (E5/E3/Scalable families). v6.1.2: x79/x99
    /// sockets host BOTH Xeons and consumer i7 Extremes, so ECC/RDIMM gating can
    /// no longer key off the socket alone - the owner caught the wizard pairing
    /// an i7-5820K with registered ECC DDR4, which cannot work.</summary>
    public static bool IsXeon(CpuModel cpu) =>
        cpu.Id.StartsWith("cpu-e5-", StringComparison.OrdinalIgnoreCase) ||
        cpu.Id.StartsWith("cpu-e3-", StringComparison.OrdinalIgnoreCase) ||
        cpu.Id.StartsWith("cpu-silver-", StringComparison.OrdinalIgnoreCase) ||
        cpu.Id.StartsWith("cpu-gold-", StringComparison.OrdinalIgnoreCase) ||
        cpu.Id.StartsWith("cpu-platinum-", StringComparison.OrdinalIgnoreCase) ||
        cpu.Name.Contains("Xeon", StringComparison.OrdinalIgnoreCase);

    /// <summary>v6.3 (owner spec: "ECC should only be for LGA 2011 and LGA
    /// 2011 v3, and only the Xeons, and nothing else"): registered ECC is allowed
    /// only on Xeon parts of those two sockets. LGA 3647 Scalables are excluded
    /// from the wizard entirely below - they physically require registered
    /// memory, which would violate the rule.</summary>
    public static bool RdimmAllowed(CpuModel cpu) =>
        IsXeon(cpu) && SocketKey(cpu.Socket) is "LGA 2011" or "LGA 2011-3";

    /// <summary>E5 v3/v4 Xeons (X99) officially take registered DDR4 only -
    /// unbuffered kits are tried just as a flagged fallback, never silently.</summary>
    public static bool RdimmPreferred(CpuModel cpu) =>
        IsXeon(cpu) && SocketKey(cpu.Socket) == "LGA 2011-3";

    /// <summary>No wizard platform requires RDIMM by socket any more (the LGA
    /// 3647 Scalables are out of the candidate pool).</summary>
    public static bool RdimmRequired(string cpuSocket) => false;

    /// <summary>The coolest CPU each cooler class is rated for (the catalog's
    /// max TDP per variant): air 220W, 240mm AIO 250W, 280mm 280W, 360mm 320W.</summary>
    public static int CoolerMaxTdp(string seriesId) => seriesId switch
    {
        var s when s.EndsWith("240") => 250,
        var s when s.EndsWith("280") => 280,
        var s when s.EndsWith("360") => 320,
        _ => 220,
    };

    /// <summary>Cooler-mount families (v6.1.2): sockets that share physical
    /// mounting hardware, so a cooler sold for one fits all of them.
    /// LGA 1150/1151/1155/1156/1200 share the 75x75mm spacing; LGA
    /// 2011/2011-3/2066 share the square ILM; LGA 1700/1851 share 78x78;
    /// AMD kept the AM4 bracket on AM5.</summary>
    private static readonly string[][] CoolerMountFamilies =
    {
        new[] { "1150", "1151", "1155", "1156", "1200", "115X" },
        new[] { "2011", "2011-3", "2066" },
        new[] { "1700", "1851" },
        new[] { "AM4", "AM5" },
        new[] { "AM3", "AM3+", "AM2", "AM2+" },
        new[] { "TR4", "STRX4", "TR5" },
    };

    private static string CoolerMountFamily(string token)
    {
        foreach (var fam in CoolerMountFamilies)
            if (fam.Contains(token)) return fam[0];
        return token;
    }

    /// <summary>v6.1.2 socket fit: a cooler listing's socket list must cover
    /// the CPU socket, with the physical mount families applied - an
    /// "AM4/AM5" cooler fits AM5, an 115x cooler fits 1150/1151/1200, a
    /// 2011 bracket fits 2011-3. An AMD bracket NEVER fits an Intel socket
    /// and vice versa (the owner's "AM4 coolers stuck onto other sockets"
    /// report). An empty cooler list is treated as universal (most tower
    /// coolers ship with every mount) and the pick carries a "verify"
    /// warning.</summary>
    public static bool CoolerSocketFits(string coolerSockets, string cpuSocket)
    {
        if (string.IsNullOrWhiteSpace(coolerSockets) || string.IsNullOrWhiteSpace(cpuSocket)) return true;
        var want = SocketToken(cpuSocket);
        if (want.Length == 0) return true;
        var wantFam = CoolerMountFamily(want);
        foreach (var raw in coolerSockets.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = SocketToken(raw);
            if (t.Length == 0) continue;
            if (t == want || CoolerMountFamily(t) == wantFam) return true;
        }
        return false;
    }

    /// <summary>Normalizes one socket label to a bare mount token
    /// ("LGA 1151 v1" -> "1151", "AM4 (X570)" -> "AM4").</summary>
    private static string SocketToken(string socket)
    {
        var s = socket.ToUpperInvariant().Replace("LGA", "").Replace(" ", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"V[12]$", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\((?:X\d+|X399)\)", "");
        return s.Trim();
    }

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
        var allShown = res.AllBuilds.Concat(res.Alternates).ToList();

        // 1. Refresh trade-off (sheet 4.5): one refresh tier down lowers the
        //    CPU pairing target. v6.1.2: fires at EVERY tier with the numbers
        //    spelled out (the old <0.9 gate only fired at 240Hz+, so the drawer
        //    was usually empty boilerplate - the owner's "what if is still
        //    broken" report).
        if (req.RefreshTier != "60-75" && balanced != null)
        {
            var lower = RefreshTierDown(req.RefreshTier);
            var targetNow = ctx.TargetCpuCgs(balanced.GpuScore);
            var targetDown = PairingTarget.Target(balanced.GpuScore, req.MonitorResolution, lower, req.SettingsSlider);
            if (targetDown < targetNow * 0.95)
                pivots.Add($"What if: dropping the monitor one refresh tier ({req.RefreshTier}Hz -> {lower}Hz) lowers the CPU pairing target from {targetNow:0} to {targetDown:0} CGS - a cheaper CPU could fund a bigger GPU.");
        }

        // 2. Xeon E5 server bundle pivot: when a SHOWN build landed on an E5
        //    chip (not just the platform archetype), point at the alternative
        //    explicitly.
        if (allShown.Any(b => b.Parts.GetValueOrDefault(WizardSlot.Cpu)?.Id.StartsWith("cpu-e5-",
                StringComparison.Ordinal) == true))
            pivots.Add("What if: a Xeon E5 platform (x99 board + cheap DDR4 RDIMM pulls) - huge multi-tasking score per dollar, weaker gaming consistency than the mainstream picks.");

        // 3. Minor-defect monitor panels (the sheet's unlock-cheap-specs toggle).
        if (!req.AllowMinorDefectPanels && req.Slots[WizardSlot.Monitor] == SlotState.Need)
            pivots.Add("What if: enabling minor-defect panels - barely noticeable stuck pixels or thin lines unlock much higher monitor specs for cheap. Tip: check local resale/thrift stores for $10-20 secondary 1080p monitors.");

        // 4. The stretch, quantified - and when no stretch exists within the 8%
        //    grace, the next real GPU tier beyond it (v6.1.2: "what would a bit
        //    more budget buy" is the question the drawer exists to answer).
        if (res.Stretch != null && balanced != null)
            pivots.Add($"What if: {res.Stretch.TotalUsd - req.BudgetUsd:+0;-0} dollars over budget buys the {res.Stretch.GpuScore:0}-score GPU (vs {balanced.GpuScore:0}) - a {(res.Stretch.GpuScore / Math.Max(1, balanced.GpuScore) - 1) * 100:0}% tier jump.");
        else if (balanced != null && !req.RequirementsFirst)
        {
            var bestStrictGpu = balanced.GpuScore;
            var next = ctx.BuildsBeyondBudget(res, 1.15 * Math.Max(1, bestStrictGpu));
            if (next != null)
                pivots.Add($"What if: {next.TotalUsd - req.BudgetUsd:+$0;-0} dollars more ({next.TotalUsd:0} total) buys the {next.GpuScore:0}-score GPU (vs {bestStrictGpu:0}) - the next real tier jump past the 8% grace.");
        }

        // 5. Unspent budget, quantified (v6.1.2): when the best build leaves a
        //    real margin, say what it could fund at live prices.
        if (balanced != null && !req.RequirementsFirst && req.BudgetUsd - balanced.TotalUsd >= 40)
        {
            var leftover = req.BudgetUsd - balanced.TotalUsd;
            var nextRamStep = ctx.NextRamStepPrice(balanced);
            if (nextRamStep is { } step)
                pivots.Add($"What if: the balanced build leaves ${leftover:0} unspent - doubling RAM to {step.Gb}GB is +${step.Price:0} at live prices.");
            else
                pivots.Add($"What if: the balanced build leaves ${leftover:0} unspent - a bigger boot drive or the better PSU tier are the usual homes for it.");
        }

        if (balanced == null && res.MaxFps == null)
            pivots.Add("No build fits this budget - try a higher budget, or set the parts you already own to OWNED.");

        return pivots.Take(4).ToList();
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

        /// <summary>v6.1.2 what-if data: every build the solver enumerated under
        /// the grace-slack budget, set once by Solve. Lets the pivots answer
        /// "what would a bit more budget buy" with a REAL build.</summary>
        public List<BuildCandidate> EnumeratedBuilds { get; set; } = new();

        /// <summary>The cheapest build beyond the budget + grace whose GPU is a
        /// real tier up (min score given) - the quantified "what if I spent a
        /// little more" pivot. Null when nothing qualifies.</summary>
        public BuildCandidate? BuildsBeyondBudget(WizardResult res, double minGpuScore)
        {
            var overBy = Req.BudgetUsd * WizardRequest.GraceSlack;
            return EnumeratedBuilds
                .Where(b => b.GpuScore >= minGpuScore && b.TotalUsd > overBy)
                .OrderBy(b => b.TotalUsd)
                .FirstOrDefault();
        }

        /// <summary>v6.1.2 what-if data: the live price of the NEXT RAM step
        /// (double the requested capacity) for the given build's CPU, using the
        /// same ECC/RDIMM gates as the pick itself. Null when that capacity has
        /// no live listing.</summary>
        public (int Gb, double Price)? NextRamStepPrice(BuildCandidate build)
        {
            var cpu = build.Parts.TryGetValue(WizardSlot.Cpu, out var c) ? FindCpu(c.Id) : null;
            if (cpu == null) return null;
            var families = RamFamiliesFor(cpu.MemType);
            var allowReg = RdimmAllowed(cpu);
            var requireReg = RdimmRequired(cpu.Socket);
            var nextGb = Req.RamCapacityGb * 2;
            if (nextGb > 256) return null;
            var maxSticks = build.Parts.TryGetValue(WizardSlot.Motherboard, out var mobo) ? mobo.RamSlots : 0;
            var pick = RamPickAtCapacity(families, allowReg, requireReg, nextGb, maxSticks);
            return pick != null ? (nextGb, pick.EffectivePrice) : null;
        }

        // ---- candidate pools ----

        public List<GpuCand> GpuCandidates() => _gpuPool ??= _gpus.Models
            .Where(m => m.DefaultEnabled)
            .Select(m => (m, price: LivePrice(m.Id)))
            .Where(t => t.price is > 0 && PerfScores.GpuScore(t.m) > 0)
            .Select(t => new GpuCand(t.m, t.price!.Value, PerfScores.GpuScore(t.m)))
            .OrderByDescending(c => c.Score)
            .ToList();

        public List<CpuCand> CpuCandidates() => _cpuPool ??= _cpus.Models
            // v6.3: LGA 3647 Scalables physically require registered ECC memory,
            // which the owner restricts to LGA 2011 / 2011-3 Xeons. Leave them out
            // of the wizard rather than pair them with memory they cannot run.
            .Where(m => SocketKey(m.Socket) != "LGA 3647")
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
        /// <summary>v6.0: a real cooler pick. Cheapest listing whose socket list
        /// covers the CPU socket (universal coolers count, with a hint), preferring
        /// air for <= 150W TDP and AIOs above; ARGB rides as an attribute.</summary>
        public PartPick? CoolerPick(string? cpuSocket, int cpuTdpW)
            => _coolerPick ??= CoolerPickUncached(cpuSocket, cpuTdpW);

        private PartPick? CoolerPickUncached(string? cpuSocket, int cpuTdpW)
        {
            var socket = cpuSocket?.ToUpperInvariant() ?? "";
            PartPick? best = null;
            var bestPrice = double.MaxValue;
            foreach (var ser in PartsCatalog.CoolerSeries)
            {
                // Air first for <= 150W; AIO above (the class' maxTdpW handles it).
                var maxTdp = CoolerMaxTdp(ser.Id);
                if (cpuTdpW > maxTdp) continue;               // this class cannot cool the CPU
                foreach (var l in ListingsFor(ser.Id).Take(6))
                {
                    var sockets = PartListing.AttrOf(l.Attrs, "sockets") ?? "";
                    if (!CoolerSocketFits(sockets, socket)) continue;
                    if ((double)l.Total < bestPrice)
                    {
                        bestPrice = (double)l.Total;
                        // v6.1.2 (owner report: "AM4 coolers stuck onto other
                        // sockets"): the card's listings and backups are the
                        // SOCKET-FITTING ones only - the price, the linked listing
                        // and every backup now describe the same platform.
                        var fitting = ListingsFor(ser.Id)
                            .Where(x => CoolerSocketFits(PartListing.AttrOf(x.Attrs, "sockets") ?? "", socket))
                            .OrderBy(x => x.Total)
                            .ToList();
                        best = new PartPick
                        {
                            Slot = WizardSlot.Cooler, State = SlotState.Need, Id = ser.Id,
                            Name = ser.Name, Detail = sockets.Length > 0 ? sockets : "universal fit",
                            PriceUsd = bestPrice, Listings = fitting,
                        };
                    }
                }
                if (best != null && cpuTdpW <= 150 && ser.TypeId == "air") break;
            }
            if (best == null)
                best = new PartPick
                {
                    Slot = WizardSlot.Cooler, State = SlotState.Need, PriceUsd = null,
                    Name = "CPU cooler", Detail = Req.AllowUsedAio ? "Air or used AIO allowed" : "Air cooling only (default)",
                    Warnings = { "No compatible cooler in the current listings - remember to source one separately." },
                };
            else if (PartListing.AttrOf(best.Chosen?.Attrs, "sockets") is not { Length: > 0 })
                best.Warnings.Add("Cooler socket fit not stated in the title - verify before buying.");
            return best;
        }

        public PartPick OwnedCoolerPick() => _ownedCoolerPick ??= new PartPick
        {
            Slot = WizardSlot.Cooler, State = SlotState.Owned, PriceUsd = 0,
            Name = "Your CPU cooler", Detail = "Owned - cooler fit hooks are null-safe",
        };
        private PartPick? _ownedCoolerPick;

        /// <summary>v6.0: a real case pick. The case must FIT the board (an ATX case
        /// fits ATX and smaller; an mATX case does not fit a full ATX board) and -
        /// when known - have a 3.5"/2.5" bay budget for the boot + game drives.</summary>
        public PartPick? CasePick(string? boardForm, int drivesNeeded)
            => _casePick ??= CasePickUncached(boardForm, drivesNeeded);

        private PartPick? CasePickUncached(string? boardForm, int drivesNeeded)
        {
            PartPick? best = null;
            var bestPrice = double.MaxValue;
            foreach (var ser in PartsCatalog.CaseSeries)
            {
                var t = PartsCatalog.CaseType(ser.Id.Replace("case-", ""));
                if (t == null) continue;
                if (boardForm is { Length: > 0 } bf && !t.FitsBoards.Contains(bf)) continue;
                // v6.1.2: one bay-budget predicate shared by the pick and its
                // backups, so the linked listing is always one that fits.
                bool Fits(ListingSnapshotRow l)
                {
                    var b35 = PartListing.AttrOf(l.Attrs, "bays35");
                    var b25 = PartListing.AttrOf(l.Attrs, "bays25");
                    return !(int.TryParse(b35, out var n35) && int.TryParse(b25, out var n25) && n35 + n25 < drivesNeeded);
                }
                foreach (var l in ListingsFor(ser.Id).Take(6))
                {
                    if (!Fits(l)) continue;
                    if ((double)l.Total < bestPrice)
                    {
                        bestPrice = (double)l.Total;
                        var spec = $"{(PartListing.AttrOf(l.Attrs, "form") is { Length: > 0 } f ? f : ser.CapacityLabel)}" +
                                   $"{(PartListing.AttrOf(l.Attrs, "bays35") is { Length: > 0 } ? $" - {PartListing.AttrOf(l.Attrs, "bays35")}x 3.5\"" : "")}" +
                                   $"{(PartListing.AttrOf(l.Attrs, "bays25") is { Length: > 0 } ? $", {PartListing.AttrOf(l.Attrs, "bays25")}x 2.5\"" : "")}" +
                                   $"{(PartListing.AttrOf(l.Attrs, "glass") is { Length: > 0 } ? " - glass" : "")}";
                        best = new PartPick
                        {
                            Slot = WizardSlot.Case, State = SlotState.Need, Id = ser.Id,
                            Name = ser.Name, Detail = spec, PriceUsd = bestPrice,
                            Listings = ListingsFor(ser.Id).Where(Fits).OrderBy(x => x.Total).ToList(),
                        };
                    }
                }
            }
            return best ?? new PartPick
            {
                Slot = WizardSlot.Case, State = SlotState.Need, PriceUsd = null,
                Name = "PC case", Detail = "No fitting case in the current listings",
                Warnings = { "No case with the right form factor is live - budget for one separately." },
            };
        }
        private PartPick? _casePick;

        public PartPick OwnedCasePick() => _ownedCasePick ??= new PartPick
        {
            Slot = WizardSlot.Case, State = SlotState.Owned, PriceUsd = 0,
            Name = "Your case", Detail = "Owned - GPU length / cooler height checks pass when unknown",
        };
        private PartPick? _ownedCasePick;

        /// <summary>v6.0: a real monitor pick. The series must match the requested
        /// size band and resolution (OLED only when the request asks for it); the
        /// cheapest listing whose refresh meets the target tier wins. Dead-pixel
        /// units are skipped unless "minor defects allowed" is ticked.</summary>
        public PartPick? MonitorPick() => _monitorPick ??= MonitorPickUncached();

        private PartPick? MonitorPickUncached()
        {
            var sizeBand = Req.MonitorSizeIn <= 26 ? 24 : Req.MonitorSizeIn <= 30 ? 27 : 32;
            var minHz = Req.RefreshTier switch { "60-75" => 60, "90-120" => 90, "144-180" => 144, _ => 200 };
            var oled = Req.PanelPreference == "oled";
            var seriesId = $"mon-{sizeBand}-{Req.MonitorResolution.ToLowerInvariant()}{(oled ? "-oled" : "")}";
            // v6.1.2: the pick's listings/backups are the ones that actually
            // meet the refresh + defect rules (the card linked the wrong panel
            // before - the price came from a matched listing, the link did not).
            bool Fits(ListingSnapshotRow l) =>
                (!int.TryParse(PartListing.AttrOf(l.Attrs, "hz"), out var hz) || hz >= minHz) &&
                (Req.AllowMinorDefectPanels || !(l.Flag ?? "").Contains("dead pixel"));
            PartPick? best = null;
            var bestPrice = double.MaxValue;
            foreach (var l in ListingsFor(seriesId).Take(10))
            {
                if (!Fits(l)) continue;
                if ((double)l.Total < bestPrice)
                {
                    bestPrice = (double)l.Total;
                    best = new PartPick
                    {
                        Slot = WizardSlot.Monitor, State = SlotState.Need, Id = seriesId,
                        Name = PartsCatalog.Find(seriesId)?.Name ?? "Monitor",
                        Detail = $"{Req.MonitorResolution}" +
                                 $"{(int.TryParse(PartListing.AttrOf(l.Attrs, "hz"), out var hz) ? $" {hz}Hz" : "")}" +
                                 $"{(PartListing.AttrOf(l.Attrs, "panel") is { Length: > 0 } p ? $" {p}" : "")}",
                        PriceUsd = bestPrice, Listings = ListingsFor(seriesId).Where(Fits).OrderBy(x => x.Total).ToList(),
                    };
                }
            }
            if (best != null && !int.TryParse(PartListing.AttrOf(best.Chosen?.Attrs, "hz"), out _) && minHz > 60)
                best.Warnings.Add("refresh rate not stated in the title - verify it meets the target before buying.");
            if (best == null)
                best = new PartPick
                {
                    Slot = WizardSlot.Monitor, State = SlotState.Need, PriceUsd = null,
                    Name = $"{Req.MonitorSizeIn}\" {Req.MonitorResolution} {Req.RefreshTier}Hz" +
                           (Req.MonitorCount > 1 ? $" x{Req.MonitorCount}" : ""),
                    Detail = MultiMonitorModeLabelOf(Req.MultiMonitorMode),
                    Warnings = { "No matching monitor is live at the target size/resolution/refresh - the resolution/refresh still drives the pairing." },
                };
            return best;
        }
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

        /// <summary>The motherboard pick's board form factor (ATX/mATX/ITX) from
        /// its live listing's form attribute - the case pick needs it (v6.0).</summary>
        public string MoboFormFactor(PartPick mobo)
        {
            var ff = PartListing.AttrOf(mobo.Listings.FirstOrDefault()?.Attrs, "form")
                      ?? mobo.Listings.FirstOrDefault()?.FormFactor;
            return ff is { Length: > 0 } f ? (f.Contains("ATX") && !f.Contains("m") ? "ATX" : f.Contains("ITX") ? "ITX" : "mATX") : "";
        }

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
            var listings = ListingsFor(best.Id);
            // v6.0: the board's form factor rides the pick (the case must fit it).
            var chosen = listings.FirstOrDefault();
            var ff = PartListing.AttrOf(chosen?.Attrs, "form") ?? chosen?.FormFactor;
            var slots = PartListing.AttrOf(chosen?.Attrs, "ramslots");
            return new PartPick
            {
                Slot = WizardSlot.Motherboard, State = SlotState.Need, Id = best.Id,
                Name = best.Name,
                Detail = $"Socket {best.CapacityLabel}" + (ff is { Length: > 0 } ? $" - {ff}" : "") +
                         (int.TryParse(slots, out var slotN) ? $" - {slotN} RAM slots" : ""),
                PriceUsd = bestPrice, Listings = listings,
                RamSlots = int.TryParse(slots, out var slotCount) ? slotCount : 0,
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

        public PartPick? RamPickForCpu(CpuModel cpu, int maxSticks = 0)
        {
            var cacheKey = cpu.Id + "|" + maxSticks;
            if (_ramPickCache.TryGetValue(cacheKey, out var cachedRam)) return cachedRam;
            var pick = RamPickForCpuUncached(cpu, maxSticks);
            _ramPickCache[cacheKey] = pick;
            return pick;
        }

        private PartPick? RamPickForCpuUncached(CpuModel cpu, int maxSticks = 0)
        {
            var families = RamFamiliesFor(cpu.MemType);
            // v6.1.2 (owner report: "ECC RAM with non-Xeon x79/x99 CPUs"): the
            // RDIMM gate is CPU-aware, not socket-aware - the i7 Extremes on
            // x79/x99 get consumer DIMMs only. X99 Xeons (E5 v3/v4) officially
            // take registered DDR4, so registered is tried FIRST there and an
            // unbuffered fallback carries an explicit warning.
            var allowReg = RdimmAllowed(cpu);
            var preferReg = RdimmPreferred(cpu);
            var requireReg = RdimmRequired(cpu.Socket);

            // Capacity step-down ladder (sheet 4.2): 128 -> 64 -> 32 -> 16 -> 8.
            var ladder = new List<int>();
            for (var cap = Req.RamCapacityGb; cap >= 8; cap /= 2) ladder.Add(cap);

            if (preferReg && !requireReg)
            {
                // Registered-only pass first (the cheap server pulls the platform
                // is about); consumer DIMMs only as a warned fallback.
                foreach (var capacity in ladder)
                {
                    var pick = RamPickAtCapacity(families, allowReg: true, requireReg: true, capacityGb: capacity, maxSticks);
                    if (pick != null)
                    {
                        if (capacity != Req.RamCapacityGb)
                            pick.Warnings.Add($"Stepped down to {capacity}GB - no live listings could build {Req.RamCapacityGb}GB for this platform.");
                        return pick;
                    }
                }
                foreach (var capacity in ladder)
                {
                    var pick = RamPickAtCapacity(families, allowReg: false, requireReg: false, capacityGb: capacity, maxSticks);
                    if (pick != null)
                    {
                        if (capacity != Req.RamCapacityGb)
                            pick.Warnings.Add($"Stepped down to {capacity}GB - no live listings could build {Req.RamCapacityGb}GB for this platform.");
                        pick.Warnings.Add("No live registered DDR4 at this capacity - this unbuffered kit is a fallback. E5 v3/v4 Xeons officially take registered memory; verify before buying.");
                        return pick;
                    }
                }
                return null;
            }

            foreach (var capacity in ladder)
            {
                var pick = RamPickAtCapacity(families, allowReg, requireReg, capacity, maxSticks);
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
        private PartPick? RamPickAtCapacity(string[] families, bool allowReg, bool requireReg, int capacityGb, int maxSticks = 0)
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
                    if (maxSticks > 0 && sticks > maxSticks) continue;   // v6.3: 2-slot board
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
                    // v6.1.2: the card links and backs up ONLY 2-stick kits -
                    // the price, the linked listing and the backups now describe
                    // the same kit (it used to link the cheapest listing of the
                    // series, which could be a single stick).
                    PriceUsd = (double)best.l.Total,
                    Listings = ListingsFor(best.s.Id).Where(x => x.Sticks is null or 2).OrderBy(x => x.Total).ToList(),
                };
            }
            if (fourStick.Count > 0)
            {
                var best = fourStick.OrderBy(x => x.l.Total).First();
                return new PartPick
                {
                    Slot = WizardSlot.Ram, State = SlotState.Need, Id = best.s.Id,
                    Name = best.s.Name, Detail = $"{best.s.TypeName} - {best.s.CapacityLabel} (4x{capacityGb / 4}GB)",
                    PriceUsd = (double)best.l.Total,
                    Listings = ListingsFor(best.s.Id).Where(x => x.Sticks is null or >= 4).OrderBy(x => x.Total).ToList(),
                };
            }
            // v6.0 fix (owner report): "I selected 32GB and it wanted two 32GB sticks".
            // Before giving up on the requested capacity, try TWO HALF-CAPACITY singles
            // (2x16GB for a 32GB target, same speed) - the intended dual-channel fill
            // even when no 2x kit exists at this capacity.
            if (_ramByCapacity != null && maxSticks != 1)
            {
                // v7.4: the half-capacity fallback used to try DDR3/DDR4/DDR5 in a
                // fixed order regardless of the CPU. That is how an X99 Xeon (DDR4)
                // ended up with a DDR3 Reg ECC kit in the build. Only the CPU's
                // allowed families are eligible now.
                foreach (var family in families)
                {
                    var half = CombinedHalfCapacitySingles(family, capacityGb);
                    if (half != null) return half;
                }
            }

            // A single full-capacity stick does satisfy the capacity - with a clear
            // single-channel warning (better than nothing, never a doubled one).
            if (oneStick.Count > 0)
            {
                var best = oneStick.OrderBy(x => x.l.Total).First();
                return new PartPick
                {
                    Slot = WizardSlot.Ram, State = SlotState.Need, Id = best.s.Id,
                    Name = best.s.Name, Detail = $"{best.s.TypeName} - {best.s.CapacityLabel} (1x{capacityGb}GB)",
                    PriceUsd = (double)best.l.Total,
                    Listings = ListingsFor(best.s.Id).Where(x => x.Sticks is null or 1).OrderBy(x => x.Total).ToList(),
                    Warnings = new List<string> { "Only a single-stick listing is live at this capacity - dual channel needs a second stick." },
                };
            }
            return null;
        }

        /// <summary>Two HALF-capacity single-stick listings that together build the
        /// requested capacity (2x16GB for a 32GB target). Both must state the same
        /// speed; matching titles (the same pull twice) win ties. Null when the half
        /// capacity has no 1x listings.</summary>
        private PartPick? CombinedHalfCapacitySingles(string family, int capacityGb)
        {
            var halfGb = capacityGb / 2;
            if (halfGb < 4) return null;
            _ramByCapacity ??= PartsCatalog.RamSeries
                .GroupBy(s => s.CapacityGb)
                .ToDictionary(g => g.Key, g => g.ToList());
            if (!_ramByCapacity.TryGetValue(halfGb, out var halfSeries)) return null;

            var candidates = new List<(PartSeries s, ListingSnapshotRow l)>();
            foreach (var s in halfSeries)
            {
                if (FamilyOf(s.TypeId) != family) continue;
                foreach (var l in ListingsFor(s.Id))
                    if (!l.Sticks.HasValue || l.Sticks == 1)
                        candidates.Add((s, l));
            }
            if (candidates.Count < 2) return null;

            // Same speed first when stated (the owner's "same speed stick" ask);
            // unknown speeds still pair (real listings often omit MT/s).
            var bySpeed = candidates
                .Where(x => (x.l.SpeedMt ?? 0) > 0)
                .GroupBy(x => x.l.SpeedMt ?? 0)
                .OrderBy(g => g.Key)
                .SelectMany(g => g)
                .ToList();
            if (bySpeed.Count < 2) bySpeed = candidates;
            var pair = bySpeed.OrderBy(x => x.l.Total).ThenBy(x => x.l.Title).Take(2).ToList();
            var s1 = pair[0].s;
            var listings = new List<ListingSnapshotRow> { pair[0].l, pair[1].l };
            return new PartPick
            {
                Slot = WizardSlot.Ram, State = SlotState.Need, Id = s1.Id,
                Name = s1.Name, Detail = $"{s1.TypeName} - {capacityGb}GB (two 1x{halfGb}GB" +
                    ((pair[0].l.SpeedMt ?? 0) > 0 ? $" @ {pair[0].l.SpeedMt}MT/s" : "") + ")",
                PriceUsd = (double)(pair[0].l.Total + pair[1].l.Total), Listings = listings,
                CombinedListings = 2,
                Warnings = new List<string> { "Two separate 1x listings combined (dual channel)." },
            };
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
            // generation, and RDIMM sticks only belong on Xeon server platforms
            // (v6.1.2: the CPU-aware gate - an owned Reg ECC kit is rejected
            // for the i7 Extremes that share the x79/x99 sockets too).
            var isReg = s.TypeId.EndsWith("-reg", StringComparison.Ordinal);
            if (isReg && !RdimmAllowed(cpu)) return null;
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
        public PartPick? GameStoragePick(double remainingBudget = double.MaxValue)
        {
            // The budget-dependent fill is re-evaluated per build (the remaining
            // budget differs per candidate); only the unlimited variant caches.
            if (remainingBudget >= double.MaxValue)
            {
                if (_gameStorageResolved) return _gameStorage;
                _gameStorage = GameStoragePickUncached(remainingBudget);
                _gameStorageResolved = true;
                return _gameStorage;
            }
            return GameStoragePickUncached(remainingBudget);
        }

        private PartPick? GameStoragePickUncached(double remainingBudget)
        {
            if (Req.GameStorageTb <= 0) return null;
            if (!Req.GameStorageAllowSsd && !Req.GameStorageAllowHdd) return null;
            var targetGb = Req.GameStorageTb * 1000.0;
            var allowSsd = Req.GameStorageAllowSsd;
            var allowHdd = Req.GameStorageAllowHdd;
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

            // v6.0: budget-aware. Combos that reach the target are preferred; within
            // the remaining budget the most capacity wins, otherwise the most that
            // DOES fit (the target is stepped down, with a warning on the pick), and
            // only when nothing at all fits does the cheapest full-target combo win
            // with an over-budget warning.
            var all = EnumerateGameStorageAll(candidates, targetGb, maxDrives);
            if (all.Count == 0) return null;
            var fits = all.Where(c => c.cost <= remainingBudget).ToList();
            (List<(string type, int capacityGb, double total, string seriesId, string itemId, string title)> combo, double cost, double capacity, double ssdGb) best;
            if (fits.Count > 0)
            {
                // Cheapest combo that reaches the target; among combos within 10%
                // of the cheapest, prefer the most SSD capacity (v6.0: the owner
                // wants the target fitted, not the max capacity squeezed in).
                var minFit = fits.Min(c => c.cost);
                best = fits
                    .Where(c => c.cost <= minFit * 1.10)
                    .OrderByDescending(c => c.ssdGb)
                    .ThenBy(c => c.cost)
                    .First();
            }
            else
                best = all.OrderBy(c => c.cost).First();
            var (combo, cost, _, _) = best;
            var ssdTb = combo.Where(c => c.type == "sata-ssd").Sum(c => c.capacityGb) / 1000.0;
            var capacityTb = combo.Sum(c => c.capacityGb) / 1000.0;
            var steppedDown = capacityTb + 0.05 < Req.GameStorageTb;   // did not reach the target
            var overBudget = cost > remainingBudget;
            var warnings = new List<string>();
            if (steppedDown)
                warnings.Add($"Stepped down to {capacityTb:0.#}TB - the full {Req.GameStorageTb}TB did not fit in {(remainingBudget < 0 ? 0 : remainingBudget):0} of budget left.");
            if (overBudget)
                warnings.Add("The full target only fits over budget - raise the budget or lower the target.");
            return new PartPick
            {
                Slot = WizardSlot.GameStorage, State = SlotState.Need, Id = "game-storage",
                Name = $"Game storage {capacityTb:0.#}TB ({combo.Count} drive{(combo.Count > 1 ? "s" : "")})",
                Detail = $"{capacityTb:0.#}TB total, {ssdTb:0.#}TB SSD - {string.Join(" + ", combo.Select(c => c.title))}",
                PriceUsd = cost,
                Listings = combo.Select(c => new ListingSnapshotRow
                {
                    ItemId = c.itemId, Title = c.title, Total = c.total, Flag = "",
                    Rank = 1, Url = "https://www.ebay.com/", CapacityGb = c.capacityGb,
                }).ToList(),
                CombinedListings = combo.Count,
                Warnings = warnings,
            };
        }

        /// <summary>Every drive combo up to <paramref name="maxDrives"/> that reaches the
        /// target, with its total capacity, SSD capacity and cost - the caller picks
        /// by budget (v6.0: the fill must try to FIT, not just to optimize).</summary>
        private static List<(List<(string type, int capacityGb, double total, string seriesId, string itemId, string title)> combo, double cost, double capacity, double ssdGb)> EnumerateGameStorageAll(
            List<(string type, int capacityGb, double total, string seriesId, string itemId, string title)> candidates,
            double targetGb, int maxDrives)
        {
            var pool = candidates.OrderBy(c => c.total).Take(40).ToList();
            var all = new List<(List<(string, int, double, string, string, string)> combo, double cost, double capacity, double ssdGb)>();
            void Search(int start, List<(string type, int capacityGb, double total, string seriesId, string itemId, string title)> cur, double cap, double cost, double ssd)
            {
                if (cur.Count > 0 && cap >= targetGb)
                {
                    all.Add((new List<(string, int, double, string, string, string)>(cur.Select(c => (c.type, c.capacityGb, c.total, c.seriesId, c.itemId, c.title))), cost, cap, ssd));
                    return;
                }
                if (cur.Count >= maxDrives) return;
                for (int i = start; i < pool.Count; i++)
                {
                    var c = pool[i];
                    if (cur.Any(x => x.itemId == c.itemId)) continue;
                    cur.Add(c);
                    Search(i + 1, cur, cap + c.capacityGb, cost + c.total, ssd + (c.type == "sata-ssd" ? c.capacityGb : 0));
                    cur.RemoveAt(cur.Count - 1);
                }
            }
            Search(0, new(), 0, 0, 0);
            return all;
        }

        [Obsolete("Use EnumerateGameStorageAll; the budget-aware caller picks the winner.")]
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
            return GameStoragePick(double.MaxValue)?.EffectivePrice ?? 0;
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
