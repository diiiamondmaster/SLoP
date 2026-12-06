using System;
using System.Collections.Generic;
using System.Linq;

namespace SLoP.Core;

/// <summary>What one scan run covers (v2.2). A null list means "every enabled
/// target of that kind"; a non-null list is an explicit subset (partial scan).</summary>
public sealed class ScanRequest
{
    public string Trigger { get; init; } = "manual";
    /// <summary>True when this is a priority-ranked PARTIAL scan (the day budget can
    /// no longer fit a full sweep, so only the highest-yield targets run).</summary>
    public bool IsPartial { get; init; }
    public List<GpuModel>? GpuModels { get; init; }
    public List<RamScanGroup>? RamGroups { get; init; }
    /// <summary>Drive scan groups (v3.2): one per (drive type x capacity) - the scan
    /// unit for drives, so the NVMe gen split adds no searches.</summary>
    public List<DriveScanGroup>? DriveGroups { get; init; }
    /// <summary>Non-drive part series (PSUs, motherboards, coolers, cases, monitors).</summary>
    public List<PartSeries>? PartSeries { get; init; }
    /// <summary>v6.0: gaming-laptop scan groups (one per GPU family).</summary>
    public List<LaptopScanGroup>? LaptopGroups { get; init; }
    public List<CpuModel>? CpuModels { get; init; }

    /// <summary>How many targets this request covers (progress denominator).</summary>
    public int TargetCount =>
        (GpuModels?.Count ?? 0) + (RamGroups?.Count ?? 0) + (DriveGroups?.Count ?? 0) + (PartSeries?.Count ?? 0) + (CpuModels?.Count ?? 0) + (LaptopGroups?.Count ?? 0);

    public string Describe() => IsPartial
        ? $"priority partial ({TargetCount} targets)"
        : Trigger;
}

/// <summary>One candidate target for a priority partial scan, with its yield data.</summary>
public sealed class ScanTarget
{
    public required string Id { get; init; }
    public required string Kind { get; init; }        // "gpu" | "ram-group" | "part" | "cpu"
    public required string Name { get; init; }
    /// <summary>Estimated API calls for one sweep of this target (from its own history).</summary>
    public double EstCalls { get; init; }
    /// <summary>Priority score: results-changed-per-call, with a staleness boost for
    /// targets that have not been scanned in a while (and a big explore bonus for
    /// never-scanned targets, so the tool learns about them first).</summary>
    public double Priority { get; init; }
}

/// <summary>
/// Ranks scan targets by what the accumulated per-target accounting says about them
/// and turns the day's leftover API budget into priority-ranked PARTIAL scans.
///
/// User spec (v2.2): keep the %-of-day usage target, but "start keeping track of
/// what results change for each call, then rank these by scan priority. When the
/// tool thinks it can't fit any more full scans in the daily budget, it runs scans
/// one at a time based on priority."
///
/// Yield = cumulative result changes / cumulative API calls per target, recorded in
/// the target_stats table by every scan (ScanService). The planner orders targets by
/// yield x staleness and greedily packs the ones that fit the remaining budget.
/// </summary>
public sealed class ScanPlanner
{
    /// <summary>Priority for never-scanned targets: a modest explore bonus (about the
    /// yield of a healthy target), so unmeasured targets rank like 1.5-yield ones on
    /// day one, but genuinely high-yield measured targets outrank them.</summary>
    private const double ExplorePriority = 1.5;
    /// <summary>Assumed cost of one target that has no accounting history yet.</summary>
    private const double DefaultEstCalls = 12;
    /// <summary>A partial scan is only worth firing when at least this much budget
    /// is left (a single search + a few verifications).</summary>
    public const int MinPartialBudget = 25;

    private readonly Db _db;
    private readonly Func<AppSettings> _settings;
    private readonly GpuCatalog _gpuCatalog;

    public ScanPlanner(Db db, Func<AppSettings> settings, GpuCatalog gpuCatalog)
    {
        _db = db;
        _settings = settings;
        _gpuCatalog = gpuCatalog;
    }

    /// <summary>Every enabled scan target with its priority score, ranked best-first.</summary>
    public List<ScanTarget> RankedTargets()
    {
        var settings = _settings();
        var stats = _db.AllTargetStats();
        var targets = new List<ScanTarget>();
        var now = DateTime.UtcNow;

        void Add(string id, string kind, string name)
        {
            stats.TryGetValue(id, out var st);
            var est = st is { Scans: > 0 } s ? (double)s.Calls / s.Scans : DefaultEstCalls;
            double priority;
            if (st is not { Scans: > 0 } seen)
            {
                priority = ExplorePriority;                     // never scanned: modest explore bonus
            }
            else
            {
                // Yield: results changed per API call - the user's ranking metric.
                var yield_ = (double)seen.Changes / Math.Max(1, seen.Calls);
                // Staleness: a target quiet for two days eventually resurfaces
                // (x2 at 48h, x3 at 96h, capped at x3).
                var hoursIdle = seen.LastScanUtc is { } t ? (now - t).TotalHours : 48;
                var staleness = 1.0 + Math.Min(2.0, hoursIdle / 24.0);
                priority = yield_ * staleness;
            }
            targets.Add(new ScanTarget { Id = id, Kind = kind, Name = name, EstCalls = Math.Max(1, est), Priority = priority });
        }

        if (settings.ScanGpus)
            foreach (var m in _gpuCatalog.Models.Where(m => !settings.DisabledModels.Contains(m.Id)))
                Add(m.Id, "gpu", m.Name);
        if (settings.ScanRam)
            foreach (var g in PartsCatalog.RamGroups)
                Add(g.Id, "ram-group", g.Name);
        // v6.0: the new sourcing categories.
        if (settings.ScanCoolers)
            foreach (var s in PartsCatalog.CoolerSeries)
                Add(s.Id, "part", s.Name);
        if (settings.ScanCases)
            foreach (var s in PartsCatalog.CaseSeries)
                Add(s.Id, "part", s.Name);
        if (settings.ScanMonitors)
            foreach (var s in PartsCatalog.MonitorSeries)
                Add(s.Id, "part", s.Name);
        if (settings.ScanLaptops)
            foreach (var g in PartsCatalog.LaptopGroups)
                Add(g.Id, "laptop-group", g.Name);
        // v3.2: drives scan by GROUP (type x capacity) - the gen-split series ride
        // inside the group, so the NVMe rework adds zero searches.
        if (settings.ScanDrives)
            foreach (var g in PartsCatalog.DriveGroups)
                Add(g.Id, "drive-group", g.Name);
        foreach (var s in PartsCatalog.All.Where(s => s.Kind switch
        {
            PartKind.Psu => settings.ScanPsus,
            PartKind.Motherboard => settings.ScanMotherboards,
            PartKind.Charger => settings.ScanChargers,
            _ => false,
        }))
            Add(s.Id, "part", s.Name);
        if (settings.ScanCpus)
            foreach (var c in CpuCatalog.LoadDefault().Models.Where(m => !settings.DisabledModels.Contains(m.Id)))
                Add(c.Id, "cpu", c.Name);

        return targets.OrderByDescending(t => t.Priority).ToList();
    }

    /// <summary>Builds the next priority partial scan for the remaining budget:
    /// the highest-priority targets whose combined estimated cost fits. Returns null
    /// when the budget is too small to be worth a scan.</summary>
    public ScanRequest? BuildPriorityScan(int budgetCalls)
    {
        if (budgetCalls < MinPartialBudget) return null;

        var ranked = RankedTargets();
        var chosen = new List<ScanTarget>();
        double spent = 0;
        foreach (var t in ranked)
        {
            if (spent + t.EstCalls > budgetCalls) continue;   // doesn't fit - try smaller ones
            chosen.Add(t);
            spent += t.EstCalls;
            if (spent > budgetCalls * 0.9) break;             // use most (not all) of the budget
        }
        if (chosen.Count == 0)
        {
            // Nothing fit individually. If the single top target roughly fits with a
            // safety margin, run it alone; otherwise the budget is truly spent.
            var top = ranked.FirstOrDefault();
            if (top != null && top.EstCalls <= budgetCalls + DefaultEstCalls)
                chosen.Add(top);
            else
                return null;
        }

        return new ScanRequest
        {
            Trigger = $"priority {chosen.Count} targets",
            IsPartial = true,
            GpuModels = chosen.Where(t => t.Kind == "gpu").Select(t => _gpuCatalog.Find(t.Id)).Where(m => m != null).Select(m => m!).ToList(),
            RamGroups = chosen.Where(t => t.Kind == "ram-group").Select(t => PartsCatalog.RamGroups.FirstOrDefault(g => g.Id == t.Id)).Where(g => g != null).Select(g => g!).ToList(),
            DriveGroups = chosen.Where(t => t.Kind == "drive-group").Select(t => PartsCatalog.DriveGroups.FirstOrDefault(g => g.Id == t.Id)).Where(g => g != null).Select(g => g!).ToList(),
            PartSeries = chosen.Where(t => t.Kind == "part").Select(t => PartsCatalog.Find(t.Id)).Where(s => s != null).Select(s => s!).ToList(),
            LaptopGroups = chosen.Where(t => t.Kind == "laptop-group")
                .Select(t => PartsCatalog.LaptopGroups.FirstOrDefault(g => g.Id == t.Id))
                .Where(g => g != null).Select(g => g!).ToList(),
            CpuModels = chosen.Where(t => t.Kind == "cpu").Select(t => CpuCatalog.LoadDefault().Models.FirstOrDefault(m => m.Id == t.Id)).Where(m => m != null).Select(m => m!).ToList(),
        };
    }
}
