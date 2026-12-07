using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core;

/// <summary>
/// v7.2: the background AI re-check the owner asked for - "have the AI check
/// through previously scanned listings in the background, of course make it a
/// toggle". A timer walks the stored listings (cheapest clean rows first, because
/// those anchor the price stats), skips anything the AI has already judged, and
/// asks for a TWO-PASS verdict (normal classifier + adversarial auditor). Only a
/// confident agreement moves a listing:
///  - both say "not the part" with confidence &gt;= 0.80 -> the row is moved into
///    the review queue with an "AI recheck" note (never deleted, reversible);
///  - both say "is the part" with confidence &gt;= 0.85 and the existing flag is a
///    judgment call (not a fact like unknown shipping) -> the flag is cleared.
/// Every action is written to ai_recheck_log with the reason, so a wrong call can
/// be found and undone. The service is inert unless BOTH the AI master switch and
/// the background toggle are on, and it never starts while the engine is not
/// ready (a missing model is a Settings action, not a background surprise).
/// </summary>
public sealed class AiBackgroundReviewer : IDisposable
{
    private readonly Func<AppSettings> _settings;
    private readonly Db _db;
    private readonly AiReviewer _ai;
    private readonly Func<string, string> _seriesName;
    private readonly Action<string>? _log;
    private readonly AiEngineAdapter? _engine;
    private Timer? _timer;
    private int _running;

    public DateTime? LastRunUtc { get; private set; }
    public int LastReviewed { get; private set; }
    public int LastDemoted { get; private set; }
    public int LastPromoted { get; private set; }
    public string LastError { get; private set; } = "";
    public bool IsRunning => Volatile.Read(ref _running) == 1;

    /// <summary>Small adapter so this file does not need the concrete engine type
    /// (kept internal to avoid a UI reference).</summary>
    public sealed class AiEngineAdapter
    {
        private readonly Func<bool> _ready;
        private readonly Func<CancellationToken, Task> _start;
        public AiEngineAdapter(Func<bool> ready, Func<CancellationToken, Task> start)
        { _ready = ready; _start = start; }
        public bool IsReady => _ready();
        public Task StartAsync(CancellationToken ct) => _start(ct);
    }

    public AiBackgroundReviewer(Func<AppSettings> settings, Db db, AiReviewer ai,
        Func<string, string> seriesName, Action<string>? log = null, AiEngineAdapter? engine = null)
    {
        _settings = settings;
        _db = db;
        _ai = ai;
        _seriesName = seriesName;
        _log = log;
        _engine = engine;
    }

    public void Start()
    {
        Stop();
        var s = _settings();
        if (!s.AiReviewEnabled || !s.AiBackgroundRecheckEnabled) return;
        var interval = TimeSpan.FromMinutes(Math.Max(5, s.AiBackgroundRecheckMinutes));
        _timer = new Timer(_ => _ = RunSafeAsync(), null, TimeSpan.Zero, interval);
        _log?.Invoke("Background AI re-check armed (every " + (int)interval.TotalMinutes + " min, " +
                     Math.Max(1, s.AiBackgroundRecheckBudget) + " listings per pass).");
    }

    public void Stop()
    {
        var t = _timer;
        _timer = null;
        t?.Dispose();
    }

    private async Task RunSafeAsync()
    {
        try { await RunOnceAsync(CancellationToken.None); }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _log?.Invoke("Background AI re-check failed: " + ex.Message);
        }
    }

    /// <summary>One pass. Public so the Settings page can run it on demand and
    /// the tests can drive it without a timer.</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            var s = _settings();
            if (!s.AiReviewEnabled || !s.AiBackgroundRecheckEnabled) return;
            if (s.AiUseBundled)
            {
                if (_engine == null) return;
                if (!_engine.IsReady)
                {
                    try { await _engine.StartAsync(ct); }
                    catch (Exception ex) { LastError = ex.Message; return; }
                }
            }

            var budget = Math.Max(1, s.AiBackgroundRecheckBudget);
            // Ask for 4x the budget: cached rows are skipped without costing a call.
            var rows = _db.RecentListingsForAiRecheck(budget * 4, days: 30);
            LastReviewed = LastDemoted = LastPromoted = 0;

            foreach (var row in rows)
            {
                if (ct.IsCancellationRequested || LastReviewed >= budget) break;
                var hash = AiReviewer.TitleHash(row.Title);
                if (_db.GetAiVerdict(row.ItemId, hash) is not null) continue;   // already judged
                if (string.IsNullOrWhiteSpace(row.Title)) continue;

                var series = _seriesName(row.ModelId);
                var v = await _ai.ReviewTwiceAsync(row.ItemId, row.Title, series, "", null, ct);
                LastReviewed++;
                if (v == null) continue;

                if (!v.IsThePart && v.Confidence >= 0.80)
                {
                    var flag = string.IsNullOrWhiteSpace(row.Flag)
                        ? $"AI recheck: {v.Reason}"
                        : $"{row.Flag}; AI recheck: {v.Reason}";
                    _db.ApplyAiRecheck(row.ItemId, hash, flag, "demote", v.Reason);
                    LastDemoted++;
                    _log?.Invoke($"AI recheck demoted {row.Title} ({v.Reason})");
                }
                else if (v.IsThePart && v.Confidence >= 0.85 && IsJudgmentOnly(row.Flag))
                {
                    _db.ApplyAiRecheck(row.ItemId, hash, "", "promote", v.Reason);
                    LastPromoted++;
                    _log?.Invoke($"AI recheck promoted {row.Title} ({v.Reason})");
                }
            }
            LastRunUtc = DateTime.UtcNow;
        }
        finally { Volatile.Write(ref _running, 0); }
    }

    /// <summary>True when every part of a review flag is a judgment the AI may
    /// revisit. Factual flags ("shipping cost unknown", "local pickup", "no stand
    /// included") stay put - the AI cannot discover a shipping cost or a stand.</summary>
    public static bool IsJudgmentOnly(string? flag)
    {
        if (string.IsNullOrWhiteSpace(flag)) return false;
        var parts = flag.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length > 0 && parts.All(p => !IsFactual(p));
    }

    private static readonly string[] FactualMarkers =
    {
        "shipping cost unknown", "local pickup", "state:", "form factor not stated",
        "side panel not stated", "no stand included", "stock image",
    };

    private static bool IsFactual(string part)
    {
        foreach (var m in FactualMarkers)
            if (part.Contains(m, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public void Dispose() => Stop();
}
