using System;
using System.Linq;
using System.Threading;

namespace SLoP.Core;

/// <summary>
/// Fires scans either at fixed local times (legacy mode) or - by default - paced by
/// eBay API quota usage: the remaining call budget is divided as evenly as possible
/// over the remaining quota-day, so scans spread out and the target fraction of the
/// daily limit is spent exactly by reset time (verified limit: 5,000 calls/day per
/// application).
///
/// Quota pacing math, re-evaluated every tick (self-correcting after manual scans):
///   budget     = dailyLimit x targetFraction - usedToday      (call budget left)
///   scansLeft  = budget / estimatedScanCost                    (>= 1, or "none today")
///   nextScan   = now + (resetUtc - now) / scansLeft           (even spacing)
///
/// v2.2 PRIORITY PARTIALS (user spec): once the remaining budget can no longer fit a
/// full scan, the scheduler does not sit idle until reset - it asks the
/// <see cref="ScanPlanner"/> for the highest-yield targets (ranked by results-changed
/// per API call, tracked per target in target_stats) and fires PARTIAL scans, one at
/// a time, until the leftover budget is spent. The %-of-day target is untouched.
///
/// v2.3 LEARNING GATE (user spec: "make sure that the smart scanner isn't too strong,
/// and that it only takes effect after 10 or more whole scans"): priority partials
/// only engage once at least 10 COMPLETE whole scans have been recorded - before
/// that the per-target yield data is too thin to rank sensibly and the scheduler
/// simply waits for the quota reset. Partials never count toward the 10.
///
/// v2.1.1: the 10%-per-hour burst cap gate is gone - scans run at full speed once
/// due, and only the DAILY budget stops them.
///
/// <see cref="AppSettings.ScheduledScansEnabled"/> is the manual off-switch: when
/// false nothing fires on a schedule at all, leaving the whole quota for manual scans.
/// </summary>
public sealed class Scheduler : IDisposable
{
    private readonly Func<AppSettings> _settingsProvider;
    private readonly Action<ScanRequest> _triggerScan;
    /// <summary>Provides the estimated API-call cost of the next full scan (from the recent
    /// scan_runs history and, with no history, from the enabled model/series count).</summary>
    private readonly Func<int> _estimateScanCost;
    /// <summary>Builds a priority partial scan for the given leftover budget
    /// (v2.2); null = the budget is too small to be worth a scan.</summary>
    private readonly Func<int, ScanRequest?>? _planPartial;
    /// <summary>How many COMPLETE whole scans have finished (v2.3 learning gate:
    /// priority partials only engage after 10+). Null (tests without a database)
    /// means "assume the gate is passed" so the planner path stays testable.</summary>
    private readonly Func<int>? _wholeScanCount;
    private readonly ApiQuota? _quota;
    private Timer? _timer;
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private DateTime _nextQuotaScanUtc;       // next quota-paced due moment (UTC)
    private bool _quotaScanAnnounced;         // true once the "budget spent" state is logged
    private bool _partialAnnounced;           // true once "partial mode entered" is logged
    private bool _learningAnnounced;          // true once "learning - partials not active yet" is logged

    public event Action? NextRunChanged;

    /// <summary>Whole scans needed before priority partials engage (user spec v2.3).</summary>
    public const int WholeScansBeforePartials = 10;

    public Scheduler(Func<AppSettings> settingsProvider, Action<ScanRequest> triggerScan,
        ApiQuota? quota = null, Func<int>? estimateScanCost = null,
        Func<int, ScanRequest?>? planPartial = null, Func<int>? wholeScanCount = null)
    {
        _settingsProvider = settingsProvider;
        _triggerScan = triggerScan;
        _quota = quota;
        _estimateScanCost = estimateScanCost ?? DefaultEstimate;
        _planPartial = planPartial;
        _wholeScanCount = wholeScanCount;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20));
    }

    /// <summary>Fallback estimate when no scan has ever finished: the enabled
    /// series/model count with ~25% headroom for single-item verifications.</summary>
    private int DefaultEstimate()
    {
        var s = _settingsProvider();
        int targets = 0;
        if (s.ScanGpus) targets += GpuCatalog.LoadDefault().Models.Count(m => !s.DisabledModels.Contains(m.Id));
        // RAM sweeps by scan GROUP (26 searches), not by the ~420 fine series (v2.2).
        if (s.ScanRam) targets += PartsCatalog.RamGroups.Count;
        if (s.ScanDrives || s.ScanPsus || s.ScanMotherboards || s.ScanChargers)
            targets += PartsCatalog.All.Count(x => x.Kind switch
            {
                PartKind.Ram => false,
                PartKind.Drive => s.ScanDrives,
                PartKind.Psu => s.ScanPsus,
                PartKind.Motherboard => s.ScanMotherboards,
                PartKind.Charger => s.ScanChargers,
                _ => false,
            });
        if (s.ScanCpus) targets += CpuCatalog.LoadDefault().Models.Count(m => !s.DisabledModels.Contains(m.Id));
        if (targets == 0) targets = 50;
        return (int)Math.Ceiling(targets * 1.25);
    }

    /// <summary>One scheduling evaluation. Internal for tests (the production timer
    /// calls it every 20 s).</summary>
    internal void Tick()
    {
        try
        {
            var now = DateTime.Now;
            var nowUtc = DateTime.UtcNow;
            var settings = _settingsProvider();

            if (!settings.ScheduledScansEnabled)
            {
                _quotaScanAnnounced = false;   // re-announce once it is turned back on
            }
            else if (settings.ScheduleByQuota && _quota != null)
            {
                QuotaPacedTick(nowUtc, settings);
            }
            else
            {
                FixedTimesTick(now, nowUtc, settings);
            }
            _lastTickUtc = nowUtc;
            NextRunChanged?.Invoke();
        }
        catch (Exception ex) { Log.Error("Scheduler tick failed", ex); }
    }

    // ---------------- quota-paced mode ----------------

    private void QuotaPacedTick(DateTime nowUtc, AppSettings settings)
    {
        _quota!.DailyLimit = settings.ApiDailyLimit;
        var used = _quota.UsedToday;
        var budgetLeft = _quota.RemainingToTarget(settings.QuotaTargetFraction);
        var est = Math.Max(30, _estimateScanCost());
        var resetUtc = _quota.ResetUtc;

        // Reset the due-moment when the quota day rolled over.
        if (_nextQuotaScanUtc > resetUtc) { _nextQuotaScanUtc = nowUtc; _quotaScanAnnounced = false; _partialAnnounced = false; _learningAnnounced = false; }

        // v2.2: the leftover budget can't fit a full scan -> priority partials.
        // Each partial burns a slice of the leftover; the next tick re-plans with
        // whatever remains, until even a single worthwhile slice doesn't fit.
        // v2.3: partials only engage after enough WHOLE scans taught the planner
        // what each target yields - before that the leftover simply waits for reset.
        if (budgetLeft < est)
        {
            var wholeScans = _wholeScanCount?.Invoke() ?? int.MaxValue;
            if (wholeScans < WholeScansBeforePartials)
            {
                _nextQuotaScanUtc = resetUtc.AddMinutes(1);   // first scan of the new day
                if (!_learningAnnounced)
                {
                    _learningAnnounced = true;
                    _quotaScanAnnounced = false;   // let the spent-state log fire later if budget grows
                    Log.Info($"Quota pacing: daily budget spent ({used} of {(int)(settings.ApiDailyLimit * settings.QuotaTargetFraction):F0} target calls). Priority partials stay OFF until {WholeScansBeforePartials} whole scans are learned from ({wholeScans} so far) - waiting for reset.");
                }
                return;
            }
            var partial = _planPartial?.Invoke(Math.Max(0, budgetLeft));
            if (partial == null)
            {
                if (!_quotaScanAnnounced)
                {
                    _quotaScanAnnounced = true;
                    Log.Info($"Quota pacing: daily budget spent ({used} of {(int)(settings.ApiDailyLimit * settings.QuotaTargetFraction):F0} target calls). No more scheduled scans until reset.");
                }
                _nextQuotaScanUtc = resetUtc.AddMinutes(1);   // first scan of the new day
                return;
            }
            if (nowUtc < _nextQuotaScanUtc) return;
            if (!_partialAnnounced)
            {
                _partialAnnounced = true;
                Log.Info($"Quota pacing: only {budgetLeft} calls left - not enough for a full scan (~{est}). Switching to priority-ranked partial scans.");
            }
            _nextQuotaScanUtc = nowUtc + TimeSpan.FromMinutes(20);   // never hot-loop the API
            Log.Info($"Priority partial scan triggered ({partial.TargetCount} top-yield targets, {budgetLeft} calls left today).");
            _triggerScan(partial);
            return;
        }

        if (!_quotaScanAnnounced && _nextQuotaScanUtc == default)
        {
            // first tick of the day: schedule the first scan a short moment out
            _nextQuotaScanUtc = nowUtc.AddMinutes(2);
        }

        if (nowUtc < _nextQuotaScanUtc) return;

        // Fire the scan and re-derive the next due moment: remaining budget (minus the
        // scan we just launched) divided evenly over the remaining time to reset.
        var scansLeft = Math.Max(1, (int)Math.Floor((double)budgetLeft / est));
        var interval = (resetUtc - nowUtc) / scansLeft;
        var minInterval = TimeSpan.FromMinutes(20);       // never hot-loop the API
        _nextQuotaScanUtc = nowUtc + (interval < minInterval ? minInterval : interval);

        Log.Info($"Quota-paced scan triggered ({used}/{settings.ApiDailyLimit} calls used, ~{est} per scan, {scansLeft} scans left today).");
        _triggerScan(new ScanRequest { Trigger = $"quota-paced {nowUtc:HH:mm}" });
    }

    // ---------------- fixed-times mode (legacy) ----------------

    private void FixedTimesTick(DateTime now, DateTime nowUtc, AppSettings settings)
    {
        var times = settings.ScanTimes;
        foreach (var t in times)
        {
            if (TimeSpan.TryParse(t, out var ts))
            {
                var due = now.Date + ts;
                if (due > _lastTickUtc.ToLocalTime() && due <= now && (now - due).TotalMinutes <= 120)
                {
                    Log.Info($"Scheduled scan triggered ({t}).");
                    _triggerScan(new ScanRequest { Trigger = $"scheduled {t}" });
                }
                // handle times just after midnight crossing from the previous day
                var dueYesterday = due.AddDays(-1);
                if (dueYesterday > _lastTickUtc.ToLocalTime() && dueYesterday <= now && (now - dueYesterday).TotalMinutes <= 120)
                {
                    Log.Info($"Scheduled scan triggered ({t}, catch-up).");
                    _triggerScan(new ScanRequest { Trigger = $"scheduled {t}" });
                }
            }
        }
    }

    /// <summary>Test seam: pretends the next due moment has arrived so the next Tick
    /// fires immediately (production only reaches that state via real time).</summary>
    internal void ForceNextDueNow() => _nextQuotaScanUtc = DateTime.UtcNow.AddMinutes(-1);

    /// <summary>Next automatic scan (local time), or null when nothing is scheduled.</summary>
    public DateTime? NextRunLocal()
    {
        var settings = _settingsProvider();
        if (!settings.ScheduledScansEnabled) return null;

        if (settings.ScheduleByQuota && _quota != null)
        {
            _quota.DailyLimit = settings.ApiDailyLimit;
            var budgetLeft = _quota.RemainingToTarget(settings.QuotaTargetFraction);
            var est = Math.Max(30, _estimateScanCost());
            if (budgetLeft < est)
            {
                var wholeScans = _wholeScanCount?.Invoke() ?? int.MaxValue;
                if (wholeScans < WholeScansBeforePartials)
                    return _quota.ResetUtc.ToLocalTime().AddMinutes(1);   // partials not learned yet
                // Leftover budget runs as priority partials - the next partial window
                // is the next tick after the due moment (or right now).
                if (_planPartial != null && Math.Max(0, budgetLeft) >= ScanPlanner.MinPartialBudget)
                    return _nextQuotaScanUtc < DateTime.UtcNow ? DateTime.UtcNow.AddMinutes(2).ToLocalTime()
                        : _nextQuotaScanUtc.ToLocalTime();
                return _quota.ResetUtc.ToLocalTime().AddMinutes(1);   // first scan after reset
            }
            if (_nextQuotaScanUtc < DateTime.UtcNow) return DateTime.UtcNow.AddMinutes(2).ToLocalTime();
            return _nextQuotaScanUtc.ToLocalTime();
        }

        var now = DateTime.Now;
        var times = settings.ScanTimes
            .Select(t => TimeSpan.TryParse(t, out var ts) ? ts : (TimeSpan?)null)
            .Where(ts => ts != null)
            .Select(ts => now.Date + ts!.Value)
            .OrderBy(d => d)
            .ToList();
        if (times.Count == 0) return null;
        var next = times.FirstOrDefault(d => d > now);
        return next == default ? times[0].AddDays(1) : next;
    }

    /// <summary>Human-readable description of the current pacing state for the UI.</summary>
    public string PacingDescription()
    {
        var settings = _settingsProvider();
        if (!settings.ScheduledScansEnabled)
            return "Scheduled scans are paused - the whole API quota stays available for manual scans.";
        if (settings.ScheduleByQuota && _quota != null)
        {
            _quota.DailyLimit = settings.ApiDailyLimit;
            var budgetLeft = _quota.RemainingToTarget(settings.QuotaTargetFraction);
            var est = Math.Max(30, _estimateScanCost());
            var resetIn = _quota.ResetUtc - DateTime.UtcNow;
            var resetTxt = $"{resetIn.Hours}h {resetIn.Minutes:00}m";
            if (budgetLeft < est)
            {
                var wholeScans = _wholeScanCount?.Invoke() ?? int.MaxValue;
                if (wholeScans < WholeScansBeforePartials)
                    return $"Daily scan budget spent - waiting for the quota reset (midnight US Pacific). Priority partials activate after {WholeScansBeforePartials} whole scans ({wholeScans} so far).";
                if (_planPartial != null && Math.Max(0, budgetLeft) >= ScanPlanner.MinPartialBudget)
                    return $"Priority partials: {budgetLeft} calls left - too few for a full scan (~{est}), so scans run one at a time on the highest-yield targets until reset ({resetTxt}).";
                return "Daily scan budget spent - waiting for the quota reset (midnight US Pacific).";
            }
            var scansLeft = Math.Max(1, (int)Math.Floor((double)budgetLeft / est));
            return $"Quota-paced: {scansLeft} scan(s) left today, ~{est} calls each, spaced over {resetTxt} to reset.";
        }
        return "Fixed-time schedule: " + string.Join(", ", settings.ScanTimes);
    }

    public void Dispose() => _timer?.Dispose();
}
