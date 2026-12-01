using System;
using System.Linq;
using System.Threading;

namespace GPUScout.Core;

/// <summary>
/// Fires scans either at fixed local times (legacy mode) or - by default - paced by
/// eBay API quota usage: the remaining call budget is divided as evenly as possible
/// over the remaining quota-day, so scans spread out and the target fraction of the
/// daily limit is spent exactly by reset time (verified limits: 5,000 calls/day per
/// application, up to 10% of that within any rolling hour).
///
/// Quota pacing math, re-evaluated every tick (self-correcting after manual scans):
///   budget     = dailyLimit x targetFraction - usedToday      (call budget left)
///   scansLeft  = budget / estimatedScanCost                    (>= 1, or "none today")
///   nextScan   = now + (resetUtc - now) / scansLeft           (even spacing)
/// A scan also never fires while the rolling hour is pressing the burst cap - the
/// in-scan pacing in <see cref="ApiQuota"/> keeps the rest of a scan under it.
///
/// <see cref="AppSettings.ScheduledScansEnabled"/> is the manual off-switch: when
/// false nothing fires on a schedule at all, leaving the whole quota for manual scans.
/// </summary>
public sealed class Scheduler : IDisposable
{
    private readonly Func<AppSettings> _settingsProvider;
    private readonly Action<string> _triggerScan;
    /// <summary>Provides the estimated API-call cost of the next scan (from the recent
    /// scan_runs history and, with no history, from the enabled model/series count).</summary>
    private readonly Func<int> _estimateScanCost;
    private readonly ApiQuota? _quota;
    private Timer? _timer;
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private DateTime _nextQuotaScanUtc;       // next quota-paced due moment (UTC)
    private bool _quotaScanAnnounced;         // true once the "budget spent" state is logged

    public event Action? NextRunChanged;

    public Scheduler(Func<AppSettings> settingsProvider, Action<string> triggerScan,
        ApiQuota? quota = null, Func<int>? estimateScanCost = null)
    {
        _settingsProvider = settingsProvider;
        _triggerScan = triggerScan;
        _quota = quota;
        _estimateScanCost = estimateScanCost ?? DefaultEstimate;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20));
    }

    /// <summary>Fallback estimate when no scan has ever finished: the enabled
    /// series/model count with ~25% headroom for single-item verifications.</summary>
    private int DefaultEstimate()
    {
        var s = _settingsProvider();
        int targets = 0;
        if (s.ScanGpus) targets += GpuCatalog.LoadDefault().Models.Count(m => !s.DisabledModels.Contains(m.Id));
        if (s.ScanRam || s.ScanDrives || s.ScanPsus || s.ScanMotherboards)
            targets += PartsCatalog.All.Count(x => x.Kind switch
            {
                PartKind.Ram => s.ScanRam,
                PartKind.Drive => s.ScanDrives,
                PartKind.Psu => s.ScanPsus,
                PartKind.Motherboard => s.ScanMotherboards,
                _ => false,
            });
        if (s.ScanCpus) targets += CpuCatalog.LoadDefault().Models.Count(m => !s.DisabledModels.Contains(m.Id));
        if (targets == 0) targets = 50;
        return (int)Math.Ceiling(targets * 1.25);
    }

    private void Tick()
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
        if (_nextQuotaScanUtc > resetUtc) { _nextQuotaScanUtc = nowUtc; _quotaScanAnnounced = false; }

        // Budget spent (or negative): no more scheduled scans today. The moment the
        // quota resets we start fresh (handled by the reset check above + the due check).
        if (budgetLeft < est)
        {
            if (!_quotaScanAnnounced)
            {
                _quotaScanAnnounced = true;
                Log.Info($"Quota pacing: daily budget spent ({used} of {(int)(settings.ApiDailyLimit * settings.QuotaTargetFraction):F0} target calls). No more scheduled scans until reset.");
            }
            _nextQuotaScanUtc = resetUtc.AddMinutes(1);   // first scan of the new day
            return;
        }

        if (!_quotaScanAnnounced && _nextQuotaScanUtc == default)
        {
            // first tick of the day: schedule the first scan a short moment out
            _nextQuotaScanUtc = nowUtc.AddMinutes(2);
        }

        if (nowUtc < _nextQuotaScanUtc) return;

        // Never fire while the rolling hour presses the burst cap (10% of the daily
        // limit): the next retry tick will catch the moment it clears.
        if (_quota.UsedLastHour >= _quota.HourBurstCap - Math.Max(1, est / 10))
        {
            _nextQuotaScanUtc = nowUtc.AddMinutes(5);     // re-check in 5 minutes
            return;
        }

        // Fire the scan and re-derive the next due moment: remaining budget (minus the
        // scan we just launched) divided evenly over the remaining time to reset.
        var scansLeft = Math.Max(1, (int)Math.Floor((double)budgetLeft / est));
        var interval = (resetUtc - nowUtc) / scansLeft;
        var minInterval = TimeSpan.FromMinutes(20);       // never hot-loop the API
        _nextQuotaScanUtc = nowUtc + (interval < minInterval ? minInterval : interval);

        Log.Info($"Quota-paced scan triggered ({used}/{settings.ApiDailyLimit} calls used, ~{est} per scan, {scansLeft} scans left today).");
        _triggerScan($"quota-paced {nowUtc:HH:mm}");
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
                    _triggerScan($"scheduled {t}");
                }
                // handle times just after midnight crossing from the previous day
                var dueYesterday = due.AddDays(-1);
                if (dueYesterday > _lastTickUtc.ToLocalTime() && dueYesterday <= now && (now - dueYesterday).TotalMinutes <= 120)
                {
                    Log.Info($"Scheduled scan triggered ({t}, catch-up).");
                    _triggerScan($"scheduled {t}");
                }
            }
        }
    }

    /// <summary>Next automatic scan (local time), or null when nothing is scheduled.</summary>
    public DateTime? NextRunLocal()
    {
        var settings = _settingsProvider();
        if (!settings.ScheduledScansEnabled) return null;

        if (settings.ScheduleByQuota && _quota != null)
        {
            _quota.DailyLimit = settings.ApiDailyLimit;
            if (_quota.RemainingToTarget(settings.QuotaTargetFraction) < Math.Max(30, _estimateScanCost()))
                return _quota.ResetUtc.ToLocalTime().AddMinutes(1);   // first scan after reset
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
            if (budgetLeft < est)
                return "Daily scan budget spent - waiting for the quota reset (midnight US Pacific).";
            var scansLeft = Math.Max(1, (int)Math.Floor((double)budgetLeft / est));
            var resetIn = _quota.ResetUtc - DateTime.UtcNow;
            return $"Quota-paced: {scansLeft} scan(s) left today, ~{est} calls each, spaced over {resetIn.Hours}h {resetIn.Minutes:00}m to reset.";
        }
        return "Fixed-time schedule: " + string.Join(", ", settings.ScanTimes);
    }

    public void Dispose() => _timer?.Dispose();
}
