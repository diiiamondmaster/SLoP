using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GPUScout.Core;

/// <summary>
/// Tracks eBay Browse API call usage against the published limits and paces the day.
///
/// Verified limits (eBay "API Call Limits" documentation, developer.ebay.com):
///   - Browse API: 5,000 calls per day PER APPLICATION (not per user) on the default
///     keyset. Higher limits (25k/50k) come from eBay's free "Application Growth Check".
///   - Up to 10% of the daily limit may be consumed within any hour (500 calls in a
///     rolling 60-minute window on the default keyset). This burst cap is why a
///     cold-cache scan can get throttled even with day budget to spare - and why a
///     day of pure dev/testing can exhaust the whole quota in a few bursts.
///
/// Every eBay HTTP request the app makes (search, single-item, item-group, token) is
/// funnelled through <see cref="CountCall"/>. Counts persist to one small log table
/// (batched, flushed every ~20 s and at scan end), so a restart never loses track.
/// The quota day boundary is eBay's - midnight US Pacific. The same object paces
/// in-flight scans: <see cref="PaceAsync"/> pauses the scan loop when the rolling
/// hour approaches the burst cap instead of collecting 429 retries.
/// </summary>
public sealed class ApiQuota
{
    private readonly Db _db;
    private readonly object _sync = new();

    /// <summary>Call timestamps (UTC) inside the rolling hour window, oldest first.</summary>
    private readonly Queue<DateTime> _hourWindow = new();

    private int _usedToday;             // calls in the current eBay quota day
    private int _unflushed;             // calls not yet written to the log table
    private DateTime _dayStartUtc;      // UTC instant the current quota day started
    private DateTime _lastFlushUtc;

    /// <summary>Safety margin kept under the 10%-per-hour burst cap (500 - 30).</summary>
    private const int HourBurstMargin = 30;

    /// <summary>Flush buffered counts to disk at most this often (per scan, ~25 rows/day).</summary>
    private static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(20);

    public ApiQuota(Db db)
    {
        _db = db;
        LoadFromDb();
    }

    // ---------------- configuration ----------------

    /// <summary>Daily call limit of the eBay keyset (default 5000; raise it after
    /// eBay approves an Application Growth Check). The burst cap is 10% of this.</summary>
    public int DailyLimit { get; set; } = 5000;

    // ---------------- state ----------------

    /// <summary>Calls consumed in the current eBay quota day (Pacific midnight boundary).</summary>
    public int UsedToday
    {
        get { lock (_sync) { RollDayIfNeeded(DateTime.UtcNow); return _usedToday; } }
    }

    /// <summary>Calls inside the last rolling 60 minutes (burst-cap pressure).</summary>
    public int UsedLastHour
    {
        get { lock (_sync) { TrimHourWindow(DateTime.UtcNow); return _hourWindow.Count; } }
    }

    /// <summary>The UTC instant at which the quota resets (next midnight US Pacific).</summary>
    public DateTime ResetUtc
    {
        get { lock (_sync) { RollDayIfNeeded(DateTime.UtcNow); return NextPacificMidnightUtc(DateTime.UtcNow); } }
    }

    // ---------------- recording ----------------

    /// <summary>Records one API call. Invoked by the eBay client after every request,
    /// including retries (a retried request burns quota on eBay's side too).</summary>
    public void CountCall()
    {
        lock (_sync)
        {
            var now = DateTime.UtcNow;
            RollDayIfNeeded(now);
            _usedToday++;
            _unflushed++;
            _hourWindow.Enqueue(now);
            TrimHourWindow(now);
            if (now - _lastFlushUtc >= FlushEvery)
                FlushLocked(now);
        }
    }

    /// <summary>Writes any buffered counts to the log table. Call after a scan ends.</summary>
    public void Flush()
    {
        lock (_sync) FlushLocked(DateTime.UtcNow);
    }

    private void FlushLocked(DateTime nowUtc)
    {
        _lastFlushUtc = nowUtc;
        if (_unflushed <= 0) return;
        try { _db.LogApiCalls(nowUtc, _unflushed); _unflushed = 0; }
        catch { /* quota bookkeeping must never crash a scan */ }
    }

    // ---------------- budget questions ----------------

    /// <summary>Calls remaining before <paramref name="targetFraction"/> of the daily
    /// limit is reached (negative once past target).</summary>
    public int RemainingToTarget(double targetFraction)
    {
        lock (_sync) { RollDayIfNeeded(DateTime.UtcNow); return (int)(DailyLimit * Math.Min(1.0, targetFraction)) - _usedToday; }
    }

    /// <summary>The rolling-hour burst cap: 10% of the daily limit, minus a safety margin.</summary>
    public int HourBurstCap => Math.Max(20, DailyLimit / 10 - HourBurstMargin);

    // ---------------- pacing ----------------

    /// <summary>
    /// In-scan pacing hook: call it between model/series fetches. When the rolling
    /// hour presses the burst cap, waits (in bounded chunks, cancellation-aware)
    /// until the oldest calls age out of the window, then returns. A cold-cache scan
    /// thereby spreads itself across the hour instead of collecting 429 retries.
    /// </summary>
    public async Task PaceAsync(CancellationToken ct, TimeSpan? maxWait = null)
    {
        var deadline = DateTime.UtcNow + (maxWait ?? TimeSpan.FromMinutes(15));
        while (DateTime.UtcNow < deadline)
        {
            lock (_sync) { TrimHourWindow(DateTime.UtcNow); if (_hourWindow.Count < HourBurstCap) return; }
            await Task.Delay(TimeSpan.FromSeconds(20), ct);
        }
    }

    // ---------------- persistence ----------------

    private void LoadFromDb()
    {
        try
        {
            var nowUtc = DateTime.UtcNow;
            _dayStartUtc = DayStartUtc(nowUtc);
            _usedToday = _db.SumApiCallsSince(_dayStartUtc);
            var sinceHour = nowUtc.AddHours(-1);
            foreach (var (ts, calls) in _db.SumApiCallsSinceBuckets(sinceHour))
                for (int i = 0; i < calls; i++)
                    _hourWindow.Enqueue(ts);
            TrimHourWindow(nowUtc);
        }
        catch { /* fresh database: everything starts at zero */ }
        _lastFlushUtc = DateTime.UtcNow;
    }

    private void RollDayIfNeeded(DateTime nowUtc)
    {
        if (nowUtc < _dayStartUtc.AddDays(1)) return;
        // A new eBay quota day (Pacific midnight) has started while the app ran.
        FlushLocked(nowUtc);
        _dayStartUtc = DayStartUtc(nowUtc);
        try { _usedToday = _db.SumApiCallsSince(_dayStartUtc); } catch { _usedToday = 0; }
    }

    private void TrimHourWindow(DateTime nowUtc)
    {
        var cutoff = nowUtc.AddHours(-1);
        while (_hourWindow.Count > 0 && _hourWindow.Peek() < cutoff)
            _hourWindow.Dequeue();
    }

    // ---------------- eBay quota-day boundary ----------------

    private static TimeZoneInfo? _pacific;
    private static TimeZoneInfo PacificZone()
    {
        if (_pacific != null) return _pacific;
        foreach (var id in new[] { "America/Los_Angeles", "Pacific Standard Time" })
        {
            try { _pacific = TimeZoneInfo.FindSystemTimeZoneById(id); return _pacific; }
            catch { }
        }
        _pacific = TimeZoneInfo.Utc; // last resort: treat the quota day as the UTC day
        return _pacific;
    }

    /// <summary>The UTC instant at which the eBay quota day containing <paramref name="nowUtc"/> started.</summary>
    private static DateTime DayStartUtc(DateTime nowUtc)
    {
        var pacific = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, PacificZone());
        return TimeZoneInfo.ConvertTimeToUtc(pacific.Date, PacificZone());
    }

    /// <summary>The UTC instant of the next US-Pacific midnight after <paramref name="nowUtc"/>.</summary>
    public static DateTime NextPacificMidnightUtc(DateTime nowUtc)
    {
        var pacific = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, PacificZone());
        return TimeZoneInfo.ConvertTimeToUtc(pacific.Date.AddDays(1), PacificZone());
    }
}
