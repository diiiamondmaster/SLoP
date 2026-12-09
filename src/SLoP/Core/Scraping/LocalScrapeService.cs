using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core.Scraping;

/// <summary>A status line from a running pass, for the Scan page and the
/// preview window ("Newegg - search - 12 of 141 - 550W power supply").</summary>
public sealed record LocalScrapeProgress(string Source, string Stage, int Done, int Total, string Detail);

/// <summary>Where one store's rotation stands. Written after every pass and read
/// by the Scan page: how much of the plan is covered, which search comes next
/// and whether the store is resting after a check.</summary>
public sealed record ScrapeCoverage(string Source, int Covered, int Planned, string Next,
    DateTime? CooldownUntilUtc, string LastNote, int HeldUp = 0, bool Resting = false)
{
    /// <summary>The search the next pass starts with, or why the store waits.</summary>
    public string Status => Resting
        ? $"resting until {CooldownUntilUtc!.Value.ToLocalTime():h:mm tt} - {LastNote}"
        : HeldUp > 0
            ? $"next: {Next} - {HeldUp} search{(HeldUp == 1 ? "" : "es")} held up by a security check run first"
            : $"next: {Next}";
}

/// <summary>The result of one web-store pass - what was fetched, mapped and
/// recorded, plus every store that was blocked or misconfigured.</summary>
public sealed class LocalScrapeSummary
{
    public int Listings { get; set; }
    public int Mapped { get; set; }
    public int Rejected { get; set; }
    public int SeriesTouched { get; set; }
    public int PagesFetched { get; set; }
    /// <summary>Product pages opened for specifications and the shipping quote.</summary>
    public int DetailsFetched { get; set; }
    public int DetailsCached { get; set; }
    /// <summary>Searches of the plan this pass ran to the end - an empty answer
    /// counts, a page that did not load does not.</summary>
    public int SearchesDone { get; set; }
    /// <summary>How many searches the enabled stores plan in one rotation.</summary>
    public int SearchesPlanned { get; set; }
    /// <summary>Searches of the rotation that did not run yet. The next pass
    /// starts with them.</summary>
    public int SearchesRemaining { get; set; }
    /// <summary>Searches that loaded and came back without a single product.</summary>
    public int SearchesEmpty { get; set; }
    /// <summary>Checks that stopped a search because nobody cleared them.</summary>
    public int HumanChecks { get; set; }
    public Dictionary<string, int> RejectedByReason { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Errors { get; } = new();
    public List<string> Notes { get; } = new();
    public bool Blocked { get; set; }
    public TimeSpan Duration { get; set; }

    /// <summary>Adds another store's figures to this one. The stores run side by
    /// side, each with a summary of its own.</summary>
    internal void Absorb(LocalScrapeSummary other)
    {
        Listings += other.Listings;
        Mapped += other.Mapped;
        Rejected += other.Rejected;
        SeriesTouched += other.SeriesTouched;
        PagesFetched += other.PagesFetched;
        DetailsFetched += other.DetailsFetched;
        DetailsCached += other.DetailsCached;
        SearchesDone += other.SearchesDone;
        SearchesPlanned += other.SearchesPlanned;
        SearchesRemaining += other.SearchesRemaining;
        SearchesEmpty += other.SearchesEmpty;
        HumanChecks += other.HumanChecks;
        foreach (var (reason, count) in other.RejectedByReason)
            RejectedByReason[reason] = RejectedByReason.TryGetValue(reason, out var n) ? n + count : count;
        Errors.AddRange(other.Errors);
        Notes.AddRange(other.Notes);
        Blocked |= other.Blocked;
    }
}

/// <summary>
/// The web-store scraper that sits next to the eBay scan. It runs the search
/// plan of <see cref="ScrapePlan"/> through one shared <see cref="ScrapeBrowser"/>,
/// files every listing onto a tracked series with the category-driven
/// <see cref="SeriesMapper"/>, and writes the survivors into the same
/// listing_snapshots / price_points tables the eBay scan uses.
///
/// v7.6 changed how a pass is run:
///  - Searches come from the plan, not from a handful of broad categories: one
///    search per board size, screen size and resolution, socket, cooler type,
///    wattage, drive type and capacity, and RAM family. The search a listing was
///    found by is kept with it and fills in what its title leaves out.
///  - A pass has a time budget and a saved position. It picks up at the search
///    the last pass did not reach, so nothing is skipped when time runs out or
///    the app is closed.
///  - A security check waits for the owner and the search then continues. A
///    check nobody clears holds that search over - it runs again at the end of
///    the pass and first in the next one - while the other searches carry on.
///    A CAPTCHA, a refusal or four checks in a row rests the store for half an
///    hour instead of ending its pass; the next pass resumes at the same search.
///  - Both stores are searched at the same time, each with its own pacing.
///  - Newegg product pages are opened for the cheapest listings first, as many
///    as the budget allows; listings without one are still filed.
///  - Shipping is quoted for the owner's ZIP code. An unknown shipping cost is
///    stored as -1, never as 0, so it cannot pose as the cheapest offer.
/// </summary>
public sealed class LocalScrapeService : IDisposable
{
    public const string Trigger = "local-scrape";
    private static readonly TimeSpan SpecCacheAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan PointSpacing = TimeSpan.FromHours(6);
    private static readonly StringComparison O = StringComparison.OrdinalIgnoreCase;

    /// <summary>How long one web-store pass may take, from the first search to
    /// the last product page. Two stores searching at their own pace cover the
    /// parts a build needs in the first pass and the rest in the second.</summary>
    public const int DefaultBudgetMinutes = 24;
    public const int MinBudgetMinutes = 5;
    public const int MaxBudgetMinutes = 240;
    /// <summary>How long a security check waits for the owner to clear it.</summary>
    public const int DefaultHumanCheckMinutes = 5;
    public const int MinHumanCheckMinutes = 1;
    public const int MaxHumanCheckMinutes = 30;

    /// <summary>How long a store rests after a check nobody cleared: long enough
    /// for the block to lift, short enough that the next scheduled pass tries
    /// again while the owner may still be at the computer.</summary>
    public static readonly TimeSpan CheckCooldown = TimeSpan.FromMinutes(30);
    /// <summary>How long a store rests after refusing a request outright.</summary>
    public static readonly TimeSpan DenialCooldown = TimeSpan.FromHours(2);
    /// <summary>How many searches in a row a security check may hold up before the
    /// store rests. On Newegg the check is intermittent (measured: 8 of 112
    /// searches, never more than three in a row), so the pass carries on past a
    /// blocked search and only a run of them means the store wants a pause.</summary>
    public const int MaxHeldUpInARow = 4;

    /// <summary>The share of the budget the searches may use. The rest is kept
    /// for product pages, which only start once the searches are done.</summary>
    public const double SearchShare = 0.6;
    /// <summary>Product pages are read three tabs at a time behind the browser's
    /// product-page pause, so one page costs about this much of the budget.</summary>
    private static readonly TimeSpan PerProductPage = TimeSpan.FromMilliseconds(1600);
    private const int DetailTabs = 3;
    private const int MaxProductPagesPerPass = 400;

    /// <summary>Rejections a product page can settle: the listing card leaves the
    /// fact out and the specification table states it.</summary>
    private static readonly string[] SpecReasons =
    {
        "socket not identified", "resolution not stated", "AIO radiator size not stated",
        "wattage not stated", "the drive's interface is not stated",
    };

    private readonly Db _db;
    private readonly Func<AppSettings> _settings;
    private readonly ScrapeBrowser? _browser;
    private readonly NeweggScraper? _newegg;
    private readonly AliExpressScraper? _ali;
    private readonly Func<LocalScrapeTarget, CancellationToken, Task<ScrapeResult>>? _fetchOverride;
    private readonly Func<ScrapedListing, CancellationToken, Task<ScrapedListing>>? _detailOverride;
    private readonly string? _statePath;
    private readonly Func<DateTime> _utcNow;
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly object _stateLock = new();
    private ScrapeState? _lastState;
    /// <summary>Test seam: a fixed share of the budget for searches, to run a
    /// pass that runs out of time. Null = the <see cref="SearchShare"/> of the
    /// time budget.</summary>
    private readonly TimeSpan? _searchBudgetOverride;

    public event Action<LocalScrapeProgress>? Progress;
    public bool IsRunning { get; private set; }
    /// <summary>The shared browser (its preview frames and activity line feed
    /// the Scan page); null when the service was built with a fetch override.</summary>
    public ScrapeBrowser? Browser => _browser;

    public LocalScrapeService(Db db, Func<AppSettings> settings, string? browserPath = null,
        string? statePath = null, Func<DateTime>? utcNow = null)
    {
        _db = db;
        _settings = settings;
        _browser = new ScrapeBrowser(browserPath);
        _newegg = new NeweggScraper(_browser);
        _ali = new AliExpressScraper(_browser);
        _statePath = statePath ?? Path.Combine(AppSettings.SettingsDir, "web_scrape_state.json");
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>Test seam: inject the search step (and optionally the product
    /// detail step) so the mapping / recording pipeline can be exercised
    /// without a browser.</summary>
    public LocalScrapeService(Db db, Func<AppSettings> settings,
        Func<LocalScrapeTarget, CancellationToken, Task<ScrapeResult>> fetchOverride,
        Func<ScrapedListing, CancellationToken, Task<ScrapedListing>>? detailOverride = null,
        string? statePath = null, Func<DateTime>? utcNow = null, TimeSpan? searchBudget = null)
    {
        _db = db;
        _settings = settings;
        _fetchOverride = fetchOverride;
        _detailOverride = detailOverride;
        _statePath = statePath;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _searchBudgetOverride = searchBudget;
    }

    public static int ClampBudget(int minutes) => Math.Clamp(minutes, MinBudgetMinutes, MaxBudgetMinutes);
    public static int ClampHumanCheck(int minutes) => Math.Clamp(minutes, MinHumanCheckMinutes, MaxHumanCheckMinutes);

    public void Dispose()
    {
        try { _browser?.Dispose(); } catch { }
        _runGate.Dispose();
    }

    /// <summary>
    /// One pass over every enabled store. The pass runs on a background thread
    /// from beginning to end, so a busy or minimized window never holds it up.
    /// </summary>
    public Task<LocalScrapeSummary> RunAsync(CancellationToken ct = default) =>
        Task.Run(() => RunPassAsync(ct), ct);

    private async Task<LocalScrapeSummary> RunPassAsync(CancellationToken ct)
    {
        var summary = new LocalScrapeSummary();
        if (!await _runGate.WaitAsync(0, ct)) { summary.Notes.Add("a web-store pass is already running"); return summary; }
        var clock = Stopwatch.StartNew();
        IsRunning = true;
        try
        {
            var s = _settings();
            var zip = (s.ZipCode ?? "").Trim();
            var budget = TimeSpan.FromMinutes(ClampBudget(s.WebScrapeTimeBudgetMinutes));
            if (_browser != null)
            {
                _browser.BeginRun();
                _browser.HumanCheckTimeout = TimeSpan.FromMinutes(ClampHumanCheck(s.WebScrapeHumanCheckMinutes));
            }
            var state = ScrapeState.Load(_statePath);
            var now = _utcNow();
            var stores = EnabledPlans(s);
            if (stores.Count == 0) summary.Notes.Add("both web stores are switched off in Settings");

            // Each store runs alongside the other with the whole budget for
            // itself: they answer at their own pace, and neither has to wait
            // for the other's searches to finish.
            var cancelled = 0;
            var parts = await Task.WhenAll(stores.Select(store => Task.Run(async () =>
            {
                var part = new LocalScrapeSummary();
                var st = state.For(store.source);
                part.SearchesPlanned = store.plan.Length;
                try { part.Blocked |= await RunStoreAsync(store.source, store.plan, st, zip, budget, part, now, state, ct); }
                catch (OperationCanceledException) { Interlocked.Increment(ref cancelled); }
                catch (Exception ex) { part.Errors.Add($"{store.source}: the pass stopped early - {ex.Message}"); }
                return part;
            }, ct)));
            foreach (var part in parts) summary.Absorb(part);
            SaveState(state);
            if (Volatile.Read(ref cancelled) > 0) ct.ThrowIfCancellationRequested();
        }
        finally
        {
            try { _browser?.EndRun(); } catch { }
            IsRunning = false;
            summary.Duration = clock.Elapsed;
            _runGate.Release();
        }
        return summary;
    }

    /// <summary>Writes the checkpoint and keeps it for the Scan page. Called
    /// after each store's pass too, so a long pass in the other store does not
    /// delay it.</summary>
    private void SaveState(ScrapeState state)
    {
        lock (_stateLock)
        {
            state.Save(_statePath);
            _lastState = state;
        }
    }

    private List<(string source, LocalScrapeTarget[] plan)> EnabledPlans(AppSettings s)
    {
        var stores = new List<(string, LocalScrapeTarget[])>();
        if (s.ScrapeNewegg) stores.Add((NeweggScraper.Source, ScrapePlan.Newegg()));
        if (s.ScrapeAliexpress) stores.Add((AliExpressScraper.Source, ScrapePlan.AliExpress()));
        return stores;
    }

    /// <summary>Where every enabled store's rotation stands, for the Scan page.</summary>
    public List<ScrapeCoverage> Coverage()
    {
        var state = _lastState ?? ScrapeState.Load(_statePath);
        var list = new List<ScrapeCoverage>();
        foreach (var (source, plan) in EnabledPlans(_settings()))
        {
            if (plan.Length == 0) continue;
            var st = state.For(source);
            st.Deferred.RemoveAll(k => !plan.Any(t => string.Equals(t.Key, k, O)));
            var next = plan.FirstOrDefault(t => st.Deferred.Any(k => string.Equals(k, t.Key, O)))
                       ?? plan[((st.Cursor % plan.Length) + plan.Length) % plan.Length];
            list.Add(new ScrapeCoverage(source, CoveredOf(st, plan), plan.Length, next.Query,
                st.CooldownUntilUtc, st.LastNote, st.Deferred.Count,
                st.CooldownUntilUtc is { } until && until > _utcNow()));
        }
        return list;
    }

    /// <summary>
    /// One store's share of a pass: searches until the search share of the
    /// budget is used (or the rotation is complete), then product pages, then
    /// filing. A search stops the saved position only when it ran to its end,
    /// so a store that is stopped by a check resumes with that search next time.
    /// </summary>
    private async Task<bool> RunStoreAsync(string source, LocalScrapeTarget[] plan, ScrapeSourceState st, string zip,
        TimeSpan budget, LocalScrapeSummary summary, DateTime now, ScrapeState state, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var waitAtStart = _browser?.HumanWait ?? TimeSpan.Zero;
        // Time spent waiting for the owner to clear a check is not searching time.
        TimeSpan Used() => clock.Elapsed - ((_browser?.HumanWait ?? TimeSpan.Zero) - waitAtStart);

        if (st.CooldownUntilUtc is { } rest && rest > now)
        {
            summary.Notes.Add($"{source} rests until {rest.ToLocalTime():h:mm tt} - {st.LastNote}");
            summary.SearchesRemaining = plan.Length - CoveredOf(st, plan);
            return true;
        }
        st.CooldownUntilUtc = null;
        st.Planned = plan.Length;
        st.LastPassUtc = now;

        // Searches a check held up in an earlier pass go first, then the rest of
        // the rotation from the saved position - only the searches this rotation
        // has not reached yet, so a pass never repeats what an earlier pass of
        // the same rotation already read. Keys that are no longer in the plan
        // are dropped.
        st.Deferred.RemoveAll(k => !plan.Any(t => string.Equals(t.Key, k, O)));
        st.Loaded.RemoveAll(k => !plan.Any(t => string.Equals(t.Key, k, O)));
        if (st.RotationDone >= plan.Length)
        {
            // The rotation stepped over the whole plan: the next one starts here.
            st.RotationDone = 0;
            st.Loaded.Clear();
        }
        var held = plan.Where(t => st.Deferred.Any(k => string.Equals(k, t.Key, O))).ToArray();
        var rotation = ScrapePlan.From(plan, st.Cursor).Take(plan.Length - st.RotationDone).ToArray();
        var order = held.Concat(rotation).GroupBy(t => t.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scraped = new List<(LocalScrapeTarget target, ScrapedListing l)>();
        var byCategory = new Dictionary<string, (int searches, int listings)>(StringComparer.OrdinalIgnoreCase);
        var searchBudget = _searchBudgetOverride ?? TimeSpan.FromTicks((long)(budget.Ticks * SearchShare));
        var done = 0;
        var reached = 0;   // searches of the rotation this pass went through, finished or held over
        var heldUp = 0;    // searches in a row that a check or a dead page stopped
        var blocked = false;

        void HoldOver(LocalScrapeTarget target)
        {
            st.Deferred.RemoveAll(k => string.Equals(k, target.Key, O));
            st.Deferred.Add(target.Key);
        }

        // Runs one search. 0: it ran to its end. 1: a check or a dead page held
        // it up - it is deferred and the pass carries on. 3: it did not load and
        // is left for the next rotation. 2: the store must rest.
        async Task<int> RunOneAsync(LocalScrapeTarget target, int index, int total)
        {
            var result = await SearchAsync(source, target, index, total, summary, ct);
            summary.PagesFetched += result.PagesFetched;
            foreach (var e in result.Errors) summary.Errors.Add($"{source}/{target.Category}: {e}");

            var fresh = 0;
            foreach (var l in result.Listings)
            {
                if (l.SourceItemId.Length == 0 || !seen.Add(l.SourceItemId)) continue;
                ApplySearch(source, target, l);
                scraped.Add((target, l));
                fresh++;
            }
            Count(byCategory, target.Category, fresh);

            if (result.Blocked)
            {
                // Pressing on after a CAPTCHA or a refusal would only deepen the
                // block: the store rests and the saved position stays where it is.
                // A plain security check is often gone by the next search, so the
                // search is held over instead and the pass carries on.
                summary.HumanChecks++;
                if (result.BlockedKind == PageKind.Challenge && heldUp < MaxHeldUpInARow)
                {
                    heldUp++;
                    HoldOver(target);
                    if (heldUp == 1)
                        summary.Notes.Add($"{source}: a security check on the search \"{target.Query}\" was not cleared - " +
                                          "the search runs again at the end of this pass and first in the next one; the other searches carry on");
                    return 1;
                }
                var denial = result.BlockedKind == PageKind.Denied;
                st.CooldownUntilUtc = now.Add(denial ? DenialCooldown : CheckCooldown);
                st.LastNote = denial
                    ? $"it refused the search \"{target.Query}\""
                    : result.BlockedKind == PageKind.Captcha
                        ? $"a CAPTCHA on the search \"{target.Query}\" was not solved"
                        : $"a security check on the search \"{target.Query}\" was not cleared";
                summary.Notes.Add($"{source} {st.LastNote}; it rests until {st.CooldownUntilUtc.Value.ToLocalTime():h:mm tt}" +
                                  " and then continues with that search");
                return 2;
            }

            // A search that did not load at all - a timeout, a tab that crashed -
            // is held over the same way and tried again later in the pass, up to
            // four a pass. What is still not loading after that is left for the
            // next rotation and reported; it never stops the store.
            var loaded = result.PagesFetched > 0 || result.NoResults || result.Listings.Count > 0;
            if (!loaded && heldUp < MaxHeldUpInARow)
            {
                heldUp++;
                HoldOver(target);
                if (heldUp == 1)
                    summary.Notes.Add($"{source}: the search \"{target.Query}\" did not load - " +
                                      "it runs again at the end of this pass and first in the next one");
                return 1;
            }
            if (loaded) heldUp = 0;
            st.Deferred.RemoveAll(k => string.Equals(k, target.Key, O));
            if (loaded)
            {
                done++;
                summary.SearchesDone++;
                if (result.NoResults) summary.SearchesEmpty++;
                st.Loaded.RemoveAll(k => string.Equals(k, target.Key, O));
                st.Loaded.Add(target.Key);
            }
            Report(source, "search", index + 1, total, loaded ? $"{target.Query}: {fresh} new listings" : $"{target.Query}: the page did not load");
            return loaded ? 0 : 3;
        }

        for (var i = 0; i < order.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (Used() >= searchBudget)
            {
                if (done == 0) summary.Notes.Add($"{source}: the pass had no time left for a search");
                break;
            }
            var outcome = await RunOneAsync(order[i], i, order.Length);
            // A search that made the store rest is not stepped over: the saved
            // position stays on it.
            if (outcome == 2) { blocked = true; break; }
            if (i >= held.Length) reached = Math.Max(reached, Array.IndexOf(rotation, order[i]) + 1);
        }

        // What the check held up gets another try while the pass still has time
        // and the store is not resting; what is still held over runs first in the
        // next pass.
        if (!blocked && st.Deferred.Count > 0 && Used() < searchBudget)
        {
            var retry = plan.Where(t => st.Deferred.Any(k => string.Equals(k, t.Key, O))).ToArray();
            for (var i = 0; i < retry.Length && Used() < searchBudget; i++)
            {
                ct.ThrowIfCancellationRequested();
                var outcome = await RunOneAsync(retry[i], i, retry.Length);
                if (outcome == 2) { blocked = true; break; }
                // Still not loading at the end of the pass: it stays first in line for the next one.
                if (outcome == 3) HoldOver(retry[i]);
            }
        }

        st.Cursor = (st.Cursor + reached) % plan.Length;
        st.RotationDone = Math.Min(plan.Length, st.RotationDone + reached);
        // What the rotation still owes, the held-over searches included.
        var covered = CoveredOf(st, plan);
        summary.SearchesRemaining = plan.Length - covered;
        if (!blocked) st.LastNote = "";

        var kept = scraped.Count;
        st.LastListings = kept;
        if (kept > 0)
        {
            // What earlier passes already read from the product pages comes first,
            // then a filing attempt on what every listing says by itself.
            var hasSpec = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, l) in scraped) ApplyCached(source, l, zip, summary, hasSpec);
            var (filed, rescue) = MapFirst(scraped);

            // Product pages for what is still missing, cheapest first, as many as
            // the rest of the budget allows.
            await EnrichAsync(source, rescue, filed, hasSpec, zip, budget - Used(), summary, ct);

            RecordAsync(source, scraped, summary, ct);
            st.LastMapped = summary.Mapped;
        }
        else
        {
            st.LastMapped = 0;
        }

        summary.Notes.Add(Detail(source, plan.Length, done, kept, summary.Mapped, byCategory, blocked, summary.SearchesRemaining,
            st.Deferred.Count));
        SaveState(state);
        Report(source, "done", plan.Length, plan.Length, $"{summary.Mapped} listings filed");
        return blocked;
    }

    /// <summary>How many searches of the plan the current rotation covered: those
    /// that ran to their end. A search that is held over or did not load counts
    /// only once it runs.</summary>
    private static int CoveredOf(ScrapeSourceState st, LocalScrapeTarget[] plan) =>
        plan.Count(t => st.Loaded.Any(k => string.Equals(k, t.Key, O)));

    private static string Detail(string source, int planned, int done, int listings, int mapped,
        Dictionary<string, (int searches, int listings)> byCategory, bool blocked, int remaining, int heldUp)
    {
        var text = $"{source}: {done} of {planned} searches run this pass";
        if (listings > 0) text += $", {listings} listings found, {mapped} filed";
        if (byCategory.Count > 0)
            text += " (" + string.Join(", ", byCategory.Select(kv => $"{kv.Value.searches} {kv.Key} search{(kv.Value.searches == 1 ? "" : "es")}, {kv.Value.listings} listings")) + ")";
        if (heldUp > 0) text += $"; {heldUp} search{(heldUp == 1 ? "" : "es")} held up by a security check run first in the next pass";
        if (remaining > heldUp) text += blocked ? $"; {remaining} searches wait until the store is asked again" : $"; {remaining} searches continue in the next pass";
        else if (remaining == 0) text += "; every search of the plan is covered";
        return text;
    }

    private static void Count(Dictionary<string, (int searches, int listings)> byCategory, string category, int fresh)
    {
        var pair = byCategory.TryGetValue(category, out var old) ? old : (0, 0);
        byCategory[category] = (pair.Item1 + 1, pair.Item2 + fresh);
    }

    /// <summary>
    /// Runs one search. A search that loaded is finished, with or without
    /// products. One that did not load at all - a timeout, a dead tab - gets a
    /// second try in the same pass; if that fails too it is left for the next
    /// rotation and reported, so one bad page never stops the store.
    /// </summary>
    private async Task<ScrapeResult> SearchAsync(string source, LocalScrapeTarget target, int index, int total,
        LocalScrapeSummary summary, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            Report(source, "search", index, total, attempt == 0 ? target.Query : $"{target.Query} (retrying)");
            ScrapeResult result;
            try
            {
                result = _fetchOverride != null
                    ? await _fetchOverride(target, ct)
                    : await FetchAsync(target, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { result = new ScrapeResult { Source = source, Errors = { ex.Message } }; }

            if (result.Blocked || result.PagesFetched > 0 || result.NoResults || result.Listings.Count > 0) return result;
            if (attempt >= 1)
            {
                summary.Errors.Add($"{source}: the search \"{target.Query}\" did not load twice - it is tried again later");
                return result;
            }
        }
    }

    private async Task<ScrapeResult> FetchAsync(LocalScrapeTarget target, CancellationToken ct)
    {
        if (target.Source.Equals(NeweggScraper.Source, O) && _newegg != null)
            return await _newegg.FetchCategoryAsync(target.Url, target.Query, target.MaxPages, ct);
        if (target.Source.Equals(AliExpressScraper.Source, O) && _ali != null)
            return await _ali.FetchSearchAsync(target.Query, target.MaxPages, ct);
        return new ScrapeResult { Source = target.Source, Errors = { $"no scraper for store \"{target.Source}\"" } };
    }

    // ------------------------------------------------------------ the search that found a listing

    /// <summary>
    /// The search a listing was found by travels with it. The mapper uses the
    /// board size, screen size or resolution the search already fixes whenever
    /// the listing itself does not state them, and the search is stored with
    /// the listing so a row can say where it came from.
    /// </summary>
    private void ApplySearch(string source, LocalScrapeTarget target, ScrapedListing l)
    {
        l.Specs["search"] = target.Query;
        if (target.FormHint != null) l.Specs["search_form"] = target.FormHint;
        if (target.SizeHint != null) l.Specs["search_size"] = target.SizeHint;
        if (target.ResHint != null) l.Specs["search_res"] = target.ResHint;
        if (target.FormHint == null && target.SizeHint == null && target.ResHint == null) return;

        // A broader search may find the same listing first in a later pass. The
        // hint is kept with the listing for a week so it does not move between
        // series from one pass to the next.
        var cached = _db.GetScrapeSpecs(source, l.SourceItemId, SpecCacheAge)
                     ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var changed = false;
        Remember(cached, "__hint_form", target.FormHint, ref changed);
        Remember(cached, "__hint_size", target.SizeHint, ref changed);
        Remember(cached, "__hint_res", target.ResHint, ref changed);
        if (changed) _db.PutScrapeSpecs(source, l.SourceItemId, cached);
    }

    private static void Remember(Dictionary<string, string> cached, string key, string? value, ref bool changed)
    {
        if (value == null || (cached.TryGetValue(key, out var old) && old == value)) return;
        cached[key] = value;
        changed = true;
    }

    /// <summary>
    /// Applies what an earlier pass read from the listing's product page: its
    /// specification, a shipping quote made for the same ZIP code, and the
    /// search hints kept for it. Returns whether a specification is on file.
    /// </summary>
    private bool ApplyCached(string source, ScrapedListing l, string zip, LocalScrapeSummary summary, HashSet<string> hasSpec)
    {
        var cached = _db.GetScrapeSpecs(source, l.SourceItemId, SpecCacheAge);
        if (cached == null) return false;
        var spec = false;
        foreach (var (k, v) in cached)
        {
            if (k.StartsWith("__", StringComparison.Ordinal)) continue;
            l.Specs[k] = v;
            spec = true;
        }
        Restore(cached, "__hint_form", "search_form", l);
        Restore(cached, "__hint_size", "search_size", l);
        Restore(cached, "__hint_res", "search_res", l);
        if (!l.Shipping.HasValue && cached.TryGetValue("__ship_zip", out var forZip) && forZip == zip &&
            decimal.TryParse(cached.GetValueOrDefault("__ship"), NumberStyles.Number, CultureInfo.InvariantCulture, out var ship))
        {
            l.Shipping = ship;
            l.ShipToZip = zip;
            l.ShipCountry = "US";
            summary.DetailsCached++;
        }
        if (spec) hasSpec.Add(l.SourceItemId);
        return spec;
    }

    private static void Restore(Dictionary<string, string> cached, string key, string spec, ScrapedListing l)
    {
        if (cached.TryGetValue(key, out var value) && !l.Specs.ContainsKey(spec)) l.Specs[spec] = value;
    }

    // ------------------------------------------------------------ product details

    /// <summary>A listing and the series it was filed onto.</summary>
    private sealed record Filed(LocalScrapeTarget Target, ScrapedListing Listing, PartListing Part);

    /// <summary>A filing attempt on what the listing cards say by themselves.
    /// Returns the listings that could be filed and those that could not for
    /// want of one fact a product page states.</summary>
    private static (List<Filed> filed, List<(LocalScrapeTarget target, ScrapedListing l)> rescue) MapFirst(
        List<(LocalScrapeTarget target, ScrapedListing l)> items)
    {
        var filed = new List<Filed>();
        var rescue = new List<(LocalScrapeTarget, ScrapedListing)>();
        foreach (var (target, l) in items)
        {
            if (SeriesMapper.TryMap(l, target.Category, out var part, out var reason))
            {
                filed.Add(new Filed(target, l, part!));
                continue;
            }
            if (Array.IndexOf(SpecReasons, reason) >= 0) rescue.Add((target, l));
        }
        return (filed, rescue);
    }

    /// <summary>
    /// Opens the product pages worth opening, cheapest first and only as many as
    /// the time allows: listings that could not be filed for want of one fact,
    /// then cases without a specification on file (the product page decides
    /// glass or steel and which boards fit), then listings whose shipping the
    /// card did not state. AliExpress product pages sit behind a CAPTCHA, so its
    /// search cards are used as they are.
    /// </summary>
    private async Task EnrichAsync(string source,
        List<(LocalScrapeTarget target, ScrapedListing l)> rescue, List<Filed> filed, HashSet<string> hasSpec,
        string zip, TimeSpan timeLeft, LocalScrapeSummary summary, CancellationToken ct)
    {
        if (timeLeft <= TimeSpan.Zero || (_detailOverride == null && !source.Equals(NeweggScraper.Source, O))) return;
        var todo = new List<(LocalScrapeTarget target, ScrapedListing l)>();
        foreach (var x in rescue.OrderBy(x => x.l.Price)) todo.Add(x);
        foreach (var x in filed.Where(x => x.Target.Category == SeriesMapper.Case && !hasSpec.Contains(x.Listing.SourceItemId))
                     .OrderBy(x => x.Listing.Price))
            todo.Add((x.Target, x.Listing));
        foreach (var x in filed.Where(x => x.Target.Category != SeriesMapper.Case && !x.Listing.Shipping.HasValue)
                     .OrderBy(x => x.Listing.Price))
            todo.Add((x.Target, x.Listing));

        // Only as many pages as the remaining time pays for; the rest is filed
        // as it is and gets its page on a later pass.
        var fit = Math.Min(MaxProductPagesPerPass, (int)(timeLeft.Ticks / PerProductPage.Ticks));
        var wanted = todo.Count;
        todo = todo.Take(fit).ToList();
        if (todo.Count == 0) return;
        if (wanted > todo.Count)
            summary.Notes.Add($"{source}: {todo.Count} of {wanted} product pages read this pass - the rest is filed as the cards describe it and read next time");

        if (_newegg != null && source.Equals(NeweggScraper.Source, O))
        {
            try
            {
                var confirmed = await _newegg.EnsureShipToAsync(zip, ct);
                summary.Notes.Add($"Newegg ship-to ZIP: {confirmed ?? "not confirmed - shipping is shown as the store lists it"}");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { summary.Notes.Add($"Newegg ship-to ZIP not set: {ex.Message}"); }
        }

        var clock = Stopwatch.StartNew();
        var gate = new SemaphoreSlim(DetailTabs);
        var done = 0;
        await Task.WhenAll(todo.Select(async x =>
        {
            await gate.WaitAsync(ct);
            try
            {
                if (clock.Elapsed >= timeLeft) return;
                await EnrichOneAsync(source, x.l, zip, summary, ct);
                var n = Interlocked.Increment(ref done);
                if (n % 8 == 0 || n == todo.Count) Report(source, "details", n, todo.Count, x.l.Title);
            }
            finally { gate.Release(); }
        }));
    }

    /// <summary>Loads one product page and keeps what it said in the cache.</summary>
    private async Task EnrichOneAsync(string source, ScrapedListing l, string zip,
        LocalScrapeSummary summary, CancellationToken ct)
    {
        if (_detailOverride != null)
        {
            var enriched = await _detailOverride(l, ct);
            if (!ReferenceEquals(enriched, l)) Copy(enriched, l);
            summary.DetailsFetched++;
            return;
        }
        if (_newegg == null || !source.Equals(NeweggScraper.Source, O)) return;

        NeweggProductInfo? info;
        try { info = await _newegg.FetchProductAsync(l.Url, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            summary.Notes.Add($"product page failed for {l.SourceItemId}: {ex.Message}");
            return;
        }
        if (info == null) return;
        summary.DetailsFetched++;
        foreach (var (k, v) in info.Specs) l.Specs[k] = v;
        if (info.Shipping.HasValue) l.Shipping = info.Shipping;
        if (!string.IsNullOrEmpty(info.ShipToZip))
        {
            l.ShipToZip = info.ShipToZip;
            l.ShipCountry = "US";
        }

        var store = new Dictionary<string, string>(info.Specs, StringComparer.OrdinalIgnoreCase);
        if (info.Shipping.HasValue)
        {
            store["__ship"] = info.Shipping.Value.ToString(CultureInfo.InvariantCulture);
            store["__ship_zip"] = info.ShipToZip ?? zip;
        }
        else
        {
            // The page states no shipping cost: remember that, so the next pass
            // does not open the same page just to read the same nothing.
            store["__ship_zip"] = info.ShipToZip ?? zip;
        }
        var cached = _db.GetScrapeSpecs(source, l.SourceItemId, SpecCacheAge);
        if (cached != null)
            foreach (var (k, v) in cached)
                if (k.StartsWith("__hint_", StringComparison.Ordinal)) store.TryAdd(k, v);
        if (store.Count > 0) _db.PutScrapeSpecs(source, l.SourceItemId, store);
    }

    private static void Copy(ScrapedListing from, ScrapedListing to)
    {
        to.Price = from.Price;
        to.Shipping = from.Shipping;
        to.ShipToZip = from.ShipToZip;
        to.ShipCountry = from.ShipCountry;
        to.Units = from.Units;
        to.Condition = from.Condition;
        foreach (var (k, v) in from.Specs) to.Specs[k] = v;
    }

    // ------------------------------------------------------------------ recording

    /// <summary>Files the listings onto their series and writes them. Every
    /// listing is filed again here, so one whose product page was read a moment
    /// ago goes in with what that page said.</summary>
    private void RecordAsync(string source, List<(LocalScrapeTarget target, ScrapedListing l)> items,
        LocalScrapeSummary summary, CancellationToken ct)
    {
        summary.Listings = items.Count;
        var bySeries = new Dictionary<string, (PartSeries series, List<(ScrapedListing l, PartListing p)> rows)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (target, l) in items)
        {
            if (SeriesMapper.TryMap(l, target.Category, out var part, out var reason)) { Add(bySeries, l, part!); continue; }
            Reject(summary, reason);
        }

        foreach (var (series, rows) in bySeries.Values)
        {
            ct.ThrowIfCancellationRequested();
            rows.Sort((a, b) => RankKey(a.l, a.p).CompareTo(RankKey(b.l, b.p)));
            var snapshot = new List<ListingSnapshotRow>();
            foreach (var (l, p) in rows)
            {
                summary.Mapped++;
                snapshot.Add(new ListingSnapshotRow
                {
                    Rank = snapshot.Count + 1,
                    ItemId = l.ItemId,
                    Title = l.Title,
                    Price = (double)Math.Round(l.Price, 2),
                    // Unknown shipping is -1: it must never sort ahead of a
                    // listing with free shipping the way a 0 would.
                    Ship = l.Shipping.HasValue ? (double)Math.Round(l.Shipping.Value, 2) : -1,
                    Total = (double)Math.Round(l.Total, 2),
                    Seller = l.Seller,
                    Url = l.Url,
                    Condition = l.Condition,
                    Flag = p.FlagReason ?? "",
                    Attrs = p.AttrsString,
                    ThumbUrl = l.ImageUrl,
                    Source = source,
                    ShipZip = l.ShipToZip,
                    ShipCountry = l.ShipCountry,
                    Specs = ScrapeSpecsCodec.Encode(l.Specs.Where(kv => !kv.Key.StartsWith("__", StringComparison.Ordinal))
                        .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase)),
                    LotCount = Math.Max(1, l.Units),
                });
            }
            if (snapshot.Count == 0) continue;
            var runId = _db.BeginRun(Trigger);
            var now = DateTime.UtcNow;
            try
            {
                _db.InsertSnapshots(runId, series.Id, now, snapshot);
                _db.FinishRun(runId, 1, 0, 0, $"web store {source}: {snapshot.Count} listings", apiCalls: 0);
            }
            catch (Exception ex)
            {
                summary.Errors.Add($"{source}/{series.Id}: could not store listings - {ex.Message}");
                continue;
            }
            summary.SeriesTouched++;
            WritePoint(runId, series.Id, now, rows, snapshot.Count, source, summary);
        }
        summary.Rejected = items.Count - summary.Mapped;
    }

    private static void Add(Dictionary<string, (PartSeries series, List<(ScrapedListing l, PartListing p)> rows)> bySeries,
        ScrapedListing l, PartListing p)
    {
        if (!bySeries.TryGetValue(p.Series.Id, out var bucket))
            bySeries[p.Series.Id] = bucket = (p.Series, new List<(ScrapedListing, PartListing)>());
        bucket.rows.Add((l, p));
    }

    private static void Reject(LocalScrapeSummary summary, string reason)
    {
        summary.RejectedByReason[reason] = summary.RejectedByReason.TryGetValue(reason, out var n) ? n + 1 : 1;
    }

    /// <summary>
    /// Drawer order: clean listings first, then listings whose shipping is
    /// known, then the cheapest. Packs are compared per piece so a 3-pack is
    /// ranked against single fans rather than beating or losing on pack size.
    /// </summary>
    public static (int flagged, int unknownShip, decimal unitTotal, decimal total) RankKey(ScrapedListing l, PartListing p) =>
        (p.FlagReason.Length > 0 ? 1 : 0,
         l.Shipping.HasValue ? 0 : 1,
         l.Total / Math.Max(1, l.Units),
         l.Total);

    /// <summary>
    /// One local price point per series and store every six hours. It is taken
    /// from single-piece offers, so a 5-pack cannot drag a series' price chart
    /// around; a series that only sells in packs falls back to its listings as
    /// they are.
    /// </summary>
    private void WritePoint(long runId, string modelId, DateTime now, List<(ScrapedListing l, PartListing p)> rows,
        int stored, string source, LocalScrapeSummary summary)
    {
        if (_db.HasRecentPoint(modelId, source, PointSpacing)) return;
        var singles = rows.Where(r => r.l.Units <= 1).ToList();
        var pool = singles.Count > 0 ? singles : rows;
        var clean = pool.Where(r => r.p.FlagReason.Length == 0).ToList();
        if (clean.Count > 0) pool = clean;
        var top = pool.Take(3).ToList();
        var low = top[0].l;
        var price = new PricePoint
        {
            RunId = runId,
            ModelId = modelId,
            Ts = now,
            Source = source,
            AvgLow3 = top.Average(r => (double)r.l.Total),
            AvgLow3Total = top.Average(r => (double)r.l.Total),
            Low1Price = (double)Math.Round(low.Price, 2),
            Low1Ship = low.Shipping.HasValue ? (double)Math.Round(low.Shipping.Value, 2) : -1,
            Low1Total = (double)Math.Round(low.Total, 2),
            Low1ItemId = low.ItemId,
            Low1Title = low.Title,
            Low1Url = low.Url,
            Low1Seller = low.Seller,
            Low1Condition = low.Condition,
            Low1IsLot = low.Units > 1,
            ListingsFound = rows.Count,
            ListingsValid = stored,
        };
        try { _db.InsertPricePoint(runId, price); }
        catch (Exception ex) { summary.Errors.Add($"{source}/{modelId}: could not store the price point - {ex.Message}"); }
    }

    private void Report(string source, string stage, int done, int total, string detail) =>
        Progress?.Invoke(new LocalScrapeProgress(source, stage, done, total, detail));
}
