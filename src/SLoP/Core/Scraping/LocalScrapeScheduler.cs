using System;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core.Scraping;

/// <summary>
/// v7.5: the schedule of the web-store scraper. It is deliberately its own
/// clock, independent of the eBay <see cref="Scheduler"/>: the eBay scan is
/// paced by the daily API quota, while the web stores have no quota at all,
/// so they simply run on a fixed interval (every 30 minutes by default, never
/// more often than every 15).
///
/// The schedule is time-based: the next pass is due one interval after the
/// previous one started, whether or not that pass found anything. The first
/// pass of a session waits three minutes so it does not compete with the
/// start-up eBay scan.
/// </summary>
public sealed class LocalScrapeScheduler : IDisposable
{
    /// <summary>Floor for the interval. Store pages are heavy; a shorter cycle
    /// would spend more time loading pages than reading them.</summary>
    public const int MinIntervalMinutes = 15;
    public const int MaxIntervalMinutes = 1440;
    public const int DefaultIntervalMinutes = 30;
    /// <summary>Minutes after start-up before the first automatic pass.</summary>
    public static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(3);
    public static readonly int[] Intervals = { 15, 30, 60, 120, 240, 720 };

    private readonly Func<AppSettings> _settings;
    private readonly Func<bool> _isRunning;
    private readonly Func<Task> _run;
    private readonly Func<DateTime>? _utcNow;
    private readonly DateTime _startedUtc;
    private Timer? _timer;
    private int _firing;

    /// <summary>Raised when the next due time changes (a pass started, the
    /// interval changed, the stores were switched on or off).</summary>
    public event Action? NextRunChanged;

    public LocalScrapeScheduler(Func<AppSettings> settings, Func<bool> isRunning, Func<Task> run,
        Func<DateTime>? utcNow = null, TimeSpan? tick = null)
    {
        _settings = settings;
        _isRunning = isRunning;
        _run = run;
        _utcNow = utcNow;
        _startedUtc = Now;
        _timer = new Timer(_ => Tick(), null, tick ?? TimeSpan.FromSeconds(20), tick ?? TimeSpan.FromSeconds(20));
    }

    private DateTime Now => _utcNow?.Invoke() ?? DateTime.UtcNow;

    public static int Clamp(int minutes) =>
        minutes < MinIntervalMinutes ? MinIntervalMinutes : minutes > MaxIntervalMinutes ? MaxIntervalMinutes : minutes;

    /// <summary>Whether a pass is scheduled at all.</summary>
    public bool Enabled
    {
        get
        {
            var s = _settings();
            return s.WebScrapeScheduleEnabled && (s.ScrapeNewegg || s.ScrapeAliexpress);
        }
    }

    /// <summary>When the next automatic pass is due (local time), or null when
    /// scheduling is off or neither store is enabled.</summary>
    public DateTime? NextRunUtc()
    {
        if (!Enabled) return null;
        return DueTime(Now);
    }

    public DateTime? NextRunLocal() => NextRunUtc()?.ToLocalTime();

    private DateTime DueTime(DateTime now)
    {
        var last = _settings().WebScrapeLastRunUtc;
        if (last == DateTime.MinValue || last > now) return _startedUtc + FirstRunDelay > now ? _startedUtc + FirstRunDelay : now;
        return last.AddMinutes(Clamp(_settings().WebScrapeIntervalMinutes));
    }

    /// <summary>True when a pass is due right now.</summary>
    public bool IsDue()
    {
        if (!Enabled || _isRunning()) return false;
        var now = Now;
        return now >= DueTime(now);
    }

    private void Tick()
    {
        try
        {
            if (!IsDue() || Interlocked.CompareExchange(ref _firing, 1, 0) != 0) return;
            _ = RunNowAsync();
        }
        catch (Exception ex)
        {
            Core.Log.Error("Scheduled web-store pass could not start", ex);
        }
        finally { Interlocked.Exchange(ref _firing, 0); }
    }

    /// <summary>
    /// Starts a pass immediately and moves the next automatic pass one interval
    /// out. Also used by the "Run now" button. Does nothing while a pass is
    /// running, so a click cannot stack a second pass on top of it.
    /// </summary>
    public Task RunNowAsync()
    {
        if (_isRunning()) return Task.CompletedTask;
        var s = _settings();
        s.WebScrapeLastRunUtc = Now;
        try { s.Save(); } catch { }
        NextRunChanged?.Invoke();
        return _run();
    }

    /// <summary>Re-announces the next due time after a settings change.</summary>
    public void Refresh() => NextRunChanged?.Invoke();

    public void Dispose()
    {
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }
}
