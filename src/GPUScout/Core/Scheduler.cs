using System;
using System.Linq;
using System.Threading;

namespace GPUScout.Core;

/// <summary>Fires scans at configured local times; catches up after sleep if missed by under 2 hours.</summary>
public sealed class Scheduler : IDisposable
{
    private readonly Func<AppSettings> _settingsProvider;
    private readonly Action<string> _triggerScan;
    private Timer? _timer;
    private DateTime _lastTickUtc = DateTime.UtcNow;

    public event Action? NextRunChanged;

    public Scheduler(Func<AppSettings> settingsProvider, Action<string> triggerScan)
    {
        _settingsProvider = settingsProvider;
        _triggerScan = triggerScan;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20));
    }

    private void Tick()
    {
        try
        {
            var now = DateTime.Now;
            var nowUtc = DateTime.UtcNow;
            var times = _settingsProvider().ScanTimes;
            foreach (var t in times)
            {
                if (TimeSpan.TryParse(t, out var ts))
                {
                    var due = now.Date + ts;
                    // fire if the scheduled moment passed since the last tick (and not too long ago)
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
            _lastTickUtc = nowUtc;
            NextRunChanged?.Invoke();
        }
        catch (Exception ex) { Log.Error("Scheduler tick failed", ex); }
    }

    public DateTime? NextRunLocal()
    {
        var now = DateTime.Now;
        var times = _settingsProvider().ScanTimes
            .Select(t => TimeSpan.TryParse(t, out var ts) ? ts : (TimeSpan?)null)
            .Where(ts => ts != null)
            .Select(ts => now.Date + ts!.Value)
            .OrderBy(d => d)
            .ToList();
        if (times.Count == 0) return null;
        var next = times.FirstOrDefault(d => d > now);
        return next == default ? times[0].AddDays(1) : next;
    }

    public void Dispose() => _timer?.Dispose();
}
