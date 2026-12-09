using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core.Scraping;

/// <summary>One scrape target: a store, a search query or a category URL, and
/// the tracked category its listings are filed under.</summary>
public sealed record LocalScrapeTarget(string Source, string Query, string Url, string Category, int MaxPages = 1);

/// <summary>A status line from a running pass, for the Scan page and the
/// preview window ("Newegg - details - 40 of 96").</summary>
public sealed record LocalScrapeProgress(string Source, string Stage, int Done, int Total, string Detail);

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
    public Dictionary<string, int> RejectedByReason { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Errors { get; } = new();
    public List<string> Notes { get; } = new();
    public bool Blocked { get; set; }
    public TimeSpan Duration { get; set; }
}

/// <summary>
/// v7.5: the web-store scraper that sits next to the eBay scan. It reads
/// Newegg category pages and AliExpress search pages through one shared
/// <see cref="ScrapeBrowser"/>, files every listing onto a tracked series with
/// the category-driven <see cref="SeriesMapper"/>, and writes the survivors
/// into the same listing_snapshots / price_points tables the eBay scan uses.
/// The list pages, price history, deals and wizard then see the stores with no
/// further plumbing.
///
/// What changed from v7.4:
///  - Newegg runs cases, monitors, motherboards and CPU coolers; AliExpress
///    runs the small goods - fans, Wi-Fi, ARGB controllers, thermal paste, zip
///    ties, cable extensions, RAM heatsinks - plus coolers and motherboards.
///    Fans and Wi-Fi no longer come from Newegg, per the owner's ask.
///  - Every Newegg case gets its product specification (cached for a week),
///    which is what tells a glass case from a sheet-metal one.
///  - Shipping is quoted for the owner's ZIP code where the store offers it.
///    An unknown shipping cost is stored as -1, never as 0, so a listing with
///    unknown shipping cannot pose as the cheapest one.
///  - Listings are ranked cheapest-first (unflagged, shipping known, then
///    price) instead of in the order the store happened to print them.
/// </summary>
public sealed class LocalScrapeService : IDisposable
{
    public const string Trigger = "local-scrape";
    private static readonly TimeSpan SpecCacheAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan PointSpacing = TimeSpan.FromHours(6);
    private static readonly StringComparison O = StringComparison.OrdinalIgnoreCase;

    private readonly Db _db;
    private readonly Func<AppSettings> _settings;
    private readonly ScrapeBrowser? _browser;
    private readonly NeweggScraper? _newegg;
    private readonly AliExpressScraper? _ali;
    private readonly Func<LocalScrapeTarget, CancellationToken, Task<ScrapeResult>>? _fetchOverride;
    private readonly Func<ScrapedListing, CancellationToken, Task<ScrapedListing>>? _detailOverride;
    private readonly SemaphoreSlim _runGate = new(1, 1);

    public event Action<LocalScrapeProgress>? Progress;
    public bool IsRunning { get; private set; }
    /// <summary>The shared browser (its preview frames and activity line feed
    /// the Scan page); null when the service was built with a fetch override.</summary>
    public ScrapeBrowser? Browser => _browser;

    /// <summary>Newegg: the big parts. Fans and Wi-Fi were removed in v7.5 -
    /// AliExpress covers them now.</summary>
    public static readonly LocalScrapeTarget[] NeweggTargets =
    {
        // Three pages of cases: most store titles never say whether the side
        // panel is glass or steel, so the no-window series depends on volume
        // plus the product specification of each case.
        new(NeweggScraper.Source, "computer case", "https://www.newegg.com/Computer-Case/Category/ID-9", SeriesMapper.Case, 3),
        new(NeweggScraper.Source, "monitor", "https://www.newegg.com/Computer-Monitor/SubCategory/ID-20", SeriesMapper.Monitor),
        new(NeweggScraper.Source, "motherboard", "https://www.newegg.com/Motherboard/Category/ID-20", SeriesMapper.Motherboard, 2),
        new(NeweggScraper.Source, "cpu cooler", "https://www.newegg.com/Fans-PC-Cooling/Category/ID-11", SeriesMapper.Cooler, 2),
    };

    private static readonly Lazy<LocalScrapeTarget[]> _aliTargets = new(BuildAliExpressTargets);

    /// <summary>AliExpress: one search per series family, with ARGB and
    /// non-ARGB variants searched separately so each series gets its own
    /// offers instead of whatever a mixed search happened to return.</summary>
    public static LocalScrapeTarget[] AliExpressTargets => _aliTargets.Value;

    private static LocalScrapeTarget[] BuildAliExpressTargets()
    {
        var t = new List<LocalScrapeTarget>
        {
            new(AliExpressScraper.Source, "120mm PWM fan", "", SeriesMapper.Fan, 2),
            new(AliExpressScraper.Source, "120mm fan no rgb", "", SeriesMapper.Fan),
            new(AliExpressScraper.Source, "140mm PWM fan", "", SeriesMapper.Fan),
            new(AliExpressScraper.Source, "120mm ARGB fan", "", SeriesMapper.Fan, 2),
            new(AliExpressScraper.Source, "120mm argb fan 3 pack", "", SeriesMapper.Fan),
            new(AliExpressScraper.Source, "140mm ARGB fan", "", SeriesMapper.Fan),
            new(AliExpressScraper.Source, "USB wifi adapter", "", SeriesMapper.Wifi),
            new(AliExpressScraper.Source, "PCIe wifi card", "", SeriesMapper.Wifi),
            new(AliExpressScraper.Source, "wifi 6 pcie card", "", SeriesMapper.Wifi),
            new(AliExpressScraper.Source, "argb controller with remote", "", SeriesMapper.ArgbController),
            // Paste: one search per grams bucket so each size row is filled
            // directly, plus tier-direct searches for the ends of the range
            // (the owner's ~2 W/mK paste, and liquid metal).
            new(AliExpressScraper.Source, "thermal paste 1g", "", SeriesMapper.ThermalPaste),
            new(AliExpressScraper.Source, "thermal paste 2g", "", SeriesMapper.ThermalPaste),
            new(AliExpressScraper.Source, "thermal paste 4g", "", SeriesMapper.ThermalPaste, 2),
            new(AliExpressScraper.Source, "thermal paste 8g", "", SeriesMapper.ThermalPaste),
            new(AliExpressScraper.Source, "thermal paste 15g", "", SeriesMapper.ThermalPaste),
            new(AliExpressScraper.Source, "thermal paste 30g", "", SeriesMapper.ThermalPaste),
            new(AliExpressScraper.Source, "thermal grease", "", SeriesMapper.ThermalPaste),
            new(AliExpressScraper.Source, "low thermal conductivity paste", "", SeriesMapper.ThermalPaste),
            new(AliExpressScraper.Source, "liquid metal thermal compound", "", SeriesMapper.ThermalPaste),
            new(AliExpressScraper.Source, "zip ties", "", SeriesMapper.ZipTies),
            new(AliExpressScraper.Source, "nylon cable ties", "", SeriesMapper.ZipTies),
            new(AliExpressScraper.Source, "sleeved cable extension kit", "", SeriesMapper.CableExtension),
            new(AliExpressScraper.Source, "argb psu cable extension", "", SeriesMapper.CableExtension),
            new(AliExpressScraper.Source, "ddr5 ram heatsink", "", SeriesMapper.RamHeatsink),
            new(AliExpressScraper.Source, "argb ram heatsink", "", SeriesMapper.RamHeatsink),
            new(AliExpressScraper.Source, "cpu cooler", "", SeriesMapper.Cooler),
            new(AliExpressScraper.Source, "aio 240 liquid cooler", "", SeriesMapper.Cooler),
        };
        foreach (var series in PartsCatalog.MotherboardSeries)
            t.Add(new LocalScrapeTarget(AliExpressScraper.Source, MoboQuery(series), "", SeriesMapper.Motherboard));
        return t.ToArray();
    }

    /// <summary>A motherboard search per socket. A few sockets sell under a
    /// platform name ("X99", "Z390") rather than the socket number.</summary>
    public static string MoboQuery(PartSeries series) => series.CapacityLabel switch
    {
        "LGA 1151 v1" => "LGA 1151 motherboard",
        "LGA 1151 v2" => "Z390 motherboard",
        "LGA 2011" => "X79 motherboard",
        "LGA 2011-3" => "X99 motherboard",
        "sTR4" => "X399 motherboard",
        var label => label + " motherboard",
    };

    public LocalScrapeService(Db db, Func<AppSettings> settings, string? browserPath = null)
    {
        _db = db;
        _settings = settings;
        _browser = new ScrapeBrowser(browserPath);
        _newegg = new NeweggScraper(_browser);
        _ali = new AliExpressScraper(_browser);
    }

    /// <summary>Test seam: inject the search step (and optionally the product
    /// detail step) so the mapping / recording pipeline can be exercised
    /// without a browser.</summary>
    public LocalScrapeService(Db db, Func<AppSettings> settings,
        Func<LocalScrapeTarget, CancellationToken, Task<ScrapeResult>> fetchOverride,
        Func<ScrapedListing, CancellationToken, Task<ScrapedListing>>? detailOverride = null)
    {
        _db = db;
        _settings = settings;
        _fetchOverride = fetchOverride;
        _detailOverride = detailOverride;
    }

    public void Dispose()
    {
        try { _browser?.Dispose(); } catch { }
        _runGate.Dispose();
    }

    /// <summary>
    /// One pass over every enabled store. Each series' listings are written in
    /// their own run, so a store that is blocked leaves the other store's
    /// results intact.
    /// </summary>
    public async Task<LocalScrapeSummary> RunAsync(CancellationToken ct = default)
    {
        var summary = new LocalScrapeSummary();
        if (!await _runGate.WaitAsync(0, ct)) { summary.Notes.Add("a web-store pass is already running"); return summary; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        IsRunning = true;
        try
        {
            var s = _settings();
            var zip = (s.ZipCode ?? "").Trim();
            _browser?.BeginRun();
            if (s.ScrapeNewegg)
                summary.Blocked |= await RunStoreAsync(NeweggScraper.Source, NeweggTargets, zip, summary, ct);
            if (s.ScrapeAliexpress)
                summary.Blocked |= await RunStoreAsync(AliExpressScraper.Source, AliExpressTargets, zip, summary, ct);
            if (!s.ScrapeNewegg && !s.ScrapeAliexpress)
                summary.Notes.Add("both web stores are switched off in Settings");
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

    private async Task<bool> RunStoreAsync(string source, LocalScrapeTarget[] targets, string zip,
        LocalScrapeSummary summary, CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scraped = new List<(LocalScrapeTarget target, ScrapedListing l)>();
        var blocked = false;
        for (var i = 0; i < targets.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var target = targets[i];
            Report(source, "search", i, targets.Length, target.Query);
            ScrapeResult result;
            try
            {
                result = _fetchOverride != null
                    ? await _fetchOverride(target, ct)
                    : await FetchAsync(target, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                result = new ScrapeResult { Source = source, Errors = { $"{target.Query}: {ex.Message}" } };
            }

            blocked |= result.Blocked;
            summary.PagesFetched += result.PagesFetched;
            foreach (var e in result.Errors) summary.Errors.Add($"{source}/{target.Category}: {e}");
            var fresh = 0;
            foreach (var l in result.Listings)
                if (l.SourceItemId.Length > 0 && seen.Add(l.SourceItemId)) { scraped.Add((target, l)); fresh++; }
            summary.Notes.Add($"{source}/{target.Category} \"{target.Query}\": {fresh} listings");
            Report(source, "search", i + 1, targets.Length, $"{target.Query}: {fresh} listings");
            if (result.Blocked)
            {
                // The store showed a CAPTCHA / challenge page. Pressing on would
                // only deepen the block, so the rest of the store waits for the next pass.
                summary.Notes.Add($"{source} blocked the browser after \"{target.Query}\" - the rest of the store waits for the next pass");
                break;
            }
        }
        if (scraped.Count > 0)
        {
            await EnrichAsync(source, scraped, zip, summary, ct);
            await RecordAsync(source, scraped, zip, summary, ct);
        }
        Report(source, "done", targets.Length, targets.Length, $"{summary.Mapped} listings filed");
        return blocked;
    }

    private async Task<ScrapeResult> FetchAsync(LocalScrapeTarget target, CancellationToken ct)
    {
        if (target.Source.Equals(NeweggScraper.Source, O) && _newegg != null)
            return await _newegg.FetchCategoryAsync(target.Url, target.Query, target.MaxPages, ct);
        if (target.Source.Equals(AliExpressScraper.Source, O) && _ali != null)
            return await _ali.FetchSearchAsync(target.Query, target.MaxPages, ct);
        return new ScrapeResult { Source = target.Source, Errors = { $"no scraper for store \"{target.Source}\"" } };
    }

    // ------------------------------------------------------------ product details

    /// <summary>
    /// Opens the product pages worth opening before anything is filed. On
    /// Newegg that is every case (its specification decides glass or no
    /// window) and any listing whose shipping the listing page did not state.
    /// AliExpress product pages sit behind a CAPTCHA, so its search cards are
    /// used as they are.
    /// </summary>
    private async Task EnrichAsync(string source, List<(LocalScrapeTarget target, ScrapedListing l)> items,
        string zip, LocalScrapeSummary summary, CancellationToken ct)
    {
        var todo = items.Where(x => NeedsDetails(x.target, x.l)).ToList();
        if (todo.Count == 0 || (_detailOverride == null && !source.Equals(NeweggScraper.Source, O))) return;
        var gate = new SemaphoreSlim(3);                 // three tabs at a time
        var done = 0;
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
        await Task.WhenAll(todo.Select(async x =>
        {
            await gate.WaitAsync(ct);
            try
            {
                await EnrichOneAsync(x.target, x.l, zip, summary, ct);
                var n = Interlocked.Increment(ref done);
                if (n % 8 == 0 || n == todo.Count) Report(source, "details", n, todo.Count, x.l.Title);
            }
            finally { gate.Release(); }
        }));
    }

    private static bool NeedsDetails(LocalScrapeTarget target, ScrapedListing l) =>
        target.Category == SeriesMapper.Case || (!l.Shipping.HasValue && target.Source != AliExpressScraper.Source);

    private async Task EnrichOneAsync(LocalScrapeTarget target, ScrapedListing l, string zip,
        LocalScrapeSummary summary, CancellationToken ct)
    {
        if (_detailOverride != null)
        {
            var enriched = await _detailOverride(l, ct);
            if (!ReferenceEquals(enriched, l)) Copy(enriched, l);
            summary.DetailsFetched++;
            return;
        }
        if (_newegg == null || !target.Source.Equals(NeweggScraper.Source, O)) return;

        var cached = _db.GetScrapeSpecs(NeweggScraper.Source, l.SourceItemId, SpecCacheAge);
        if (cached != null)
        {
            foreach (var (k, v) in cached)
                if (!k.StartsWith("__", StringComparison.Ordinal)) l.Specs[k] = v;
            // A shipping quote belongs to the ZIP it was quoted for.
            if (cached.TryGetValue("__ship_zip", out var z) && z == zip &&
                decimal.TryParse(cached.GetValueOrDefault("__ship"), NumberStyles.Number, CultureInfo.InvariantCulture, out var ship))
            {
                l.Shipping = ship;
                l.ShipToZip = zip;
                l.ShipCountry = "US";
                summary.DetailsCached++;
                return;
            }
        }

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
        if (store.Count > 0) _db.PutScrapeSpecs(NeweggScraper.Source, l.SourceItemId, store);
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

    private static readonly string[] SpecReasons =
    {
        "socket not identified", "resolution not stated", "AIO radiator size not stated", "board size not stated",
    };

    /// <summary>Files the listings onto their series and writes them.</summary>
    private async Task RecordAsync(string source, List<(LocalScrapeTarget target, ScrapedListing l)> items,
        string zip, LocalScrapeSummary summary, CancellationToken ct)
    {
        var bySeries = new Dictionary<string, (PartSeries series, List<(ScrapedListing l, PartListing p)> rows)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (target, l) in items)
        {
            summary.Listings++;
            if (SeriesMapper.TryMap(l, target.Category, out var part, out var reason)) { Add(bySeries, l, part!); continue; }
            // A listing the first pass could not place for want of a specification
            // gets its product page and one more try.
            if (Array.IndexOf(SpecReasons, reason) >= 0 && !l.Specs.ContainsKey("__enriched"))
            {
                l.Specs["__enriched"] = "1";
                await EnrichOneAsync(target, l, zip, summary, ct);
                if (SeriesMapper.TryMap(l, target.Category, out part, out reason)) { Add(bySeries, l, part!); continue; }
            }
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
        summary.Rejected++;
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
