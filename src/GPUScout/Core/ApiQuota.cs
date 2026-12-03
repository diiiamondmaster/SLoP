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
///   - Live-verified 2026-12-03: eBay ALSO returns 429 errorId 2001 ("the request
///     limit has been reached for the resource") well below the 5,000 counter when
///     calls arrive in bursts - so the client paces requests and aborts scans on a
///     429 streak. The app's own counter can read LOWER than eBay's real ledger
///     (every retried/rung request is quota to eBay even when the response is an
///     error), so treat a 2001-429 as the authoritative "day is over" signal.
///
/// Every eBay HTTP request the app makes (search, single-item, item-group, token) is
/// funnelled through <see cref="CountCall"/> WITH its kind, so the day's usage breaks
/// down into searches / item lookups / group calls / token calls (v3.1 - the owner
/// asked for the tracker to be verifiable, not just a single number). Counts persist
/// to one small log table (batched, flushed every ~20 s and at scan end), so a
/// restart never loses track. The quota day boundary is eBay's - midnight US Pacific.
/// </summary>
public sealed class ApiQuota
{
    private readonly Db _db;
    private readonly object _sync = new();

    /// <summary>Call timestamps (UTC) inside the rolling hour window, oldest first.</summary>
    private readonly Queue<DateTime> _hourWindow = new();

    private int _usedToday;             // calls in the current eBay quota day
    private int _unflushed;             // calls not yet written to the log table
    /// <summary>Buffered counts per call kind ("search"/"item"/"group"/"token") -
    /// flushed with the same cadence as the totals (v3.1).</summary>
    private readonly Dictionary<string, int> _unflushedByKind = new();
    private DateTime _dayStartUtc;      // UTC instant the current quota day started
    private DateTime _lastFlushUtc;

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

    /// <summary>Calls inside the last rolling 60 minutes (informational readout only
    /// since v2.1.1 - nothing is throttled on it anymore).</summary>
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
    /// including retries (a retried request burns quota on eBay's side too).
    /// The kind is used for the per-kind day breakdown ("search"/"item"/"group"/"token").</summary>
    public void CountCall(string kind = "search")
    {
        lock (_sync)
        {
            var now = DateTime.UtcNow;
            RollDayIfNeeded(now);
            _usedToday++;
            _unflushed++;
            _unflushedByKind[kind] = _unflushedByKind.GetValueOrDefault(kind) + 1;
            _hourWindow.Enqueue(now);
            TrimHourWindow(now);
            if (now - _lastFlushUtc >= FlushEvery)
                FlushLocked(now);
        }
    }

    /// <summary>Per-kind usage in the current quota day (searches / item lookups /
    /// group calls / token calls) - the "where did today's quota go" readout (v3.1).</summary>
    public Dictionary<string, int> KindTotalsToday()
    {
        lock (_sync)
        {
            RollDayIfNeeded(DateTime.UtcNow);
            var totals = _db.SumApiCallsByKindSince(_dayStartUtc);
            foreach (var (kind, n) in _unflushedByKind)
                totals[kind] = totals.GetValueOrDefault(kind) + n;
            return totals;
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
        try
        {
            _db.LogApiCalls(nowUtc, _unflushed, _unflushedByKind);
            _unflushed = 0;
            _unflushedByKind.Clear();
        }
        catch { /* quota bookkeeping must never crash a scan */ }
    }

    // ---------------- budget questions ----------------

    /// <summary>Calls remaining before <paramref name="targetFraction"/> of the daily
    /// limit is reached (negative once past target).</summary>
    public int RemainingToTarget(double targetFraction)
    {
        lock (_sync) { RollDayIfNeeded(DateTime.UtcNow); return (int)(DailyLimit * Math.Min(1.0, targetFraction)) - _usedToday; }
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
