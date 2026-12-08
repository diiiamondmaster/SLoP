using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SLoP.Core.Scraping;

namespace SLoP.Core.Scraping;

/// <summary>One scrape target: a source, a query or category URL, and the
/// category the resulting listings should be mapped to.</summary>
public sealed record LocalScrapeTarget(string Source, string Query, string Url, string Category, int MaxPages = 1);

/// <summary>The result of one local scrape pass - what was fetched, mapped and
/// recorded, plus every source that was blocked or misconfigured.</summary>
public sealed class LocalScrapeSummary
{
    public int Listings { get; set; }
    public int Mapped { get; set; }
    public int Rejected { get; set; }
    public int SeriesTouched { get; set; }
    public List<string> Errors { get; } = new();
    public List<string> Notes { get; } = new();
    public bool Blocked { get; set; }
}

/// <summary>
/// v7.4: the local-store scraper that sits next to the eBay scan. It fetches
/// Newegg category pages (browser-assisted, because Cloudflare blocks plain
/// HTTP) and AliExpress affiliate results (the HTML site has a slider wall),
/// maps every listing onto the tracked series with the same parsers the eBay
/// pipeline uses, runs the same <see cref="PartListingFilter"/> junk gates, and
/// writes the survivors into the same listing_snapshots / price_points tables.
/// The list pages, price history, deals and wizard then see the new stores with
/// no further plumbing.
///
/// Local listings are NEW items, so the filter is created with
/// <see cref="PartFilterOptions.AllowNewCondition"/> = true. They are stored
/// with <c>source</c> = newegg/aliexpress so the UI can badge them and never
/// confuse them with a used eBay pull.
/// </summary>
public sealed class LocalScrapeService : IDisposable
{
    private readonly Db _db;
    private readonly NeweggScraper _newegg;
    private readonly AliExpressClient _ali;
    private readonly List<ISiteAdapter> _adapters = new();
    private readonly Func<AppSettings> _settings;
    private readonly Func<LocalScrapeTarget, CancellationToken, Task<ScrapeResult>>? _fetchOverride;

    public LocalScrapeService(Db db, Func<AppSettings> settings, NeweggScraper? newegg = null,
        AliExpressClient? ali = null)
    {
        _db = db;
        _settings = settings;
        _newegg = newegg ?? new NeweggScraper(settings().BrowserExecutablePath);
        _ali = ali ?? new AliExpressClient(settings().AliExpressAppKey, settings().AliExpressAppSecret,
            settings().AliExpressTrackingId);
        _adapters.Add(new NeweggSiteAdapter(_newegg));
        _adapters.Add(new AliExpressSiteAdapter(_ali));
    }

    /// <summary>Test seam: inject the fetch step so the mapping/recording pipeline
    /// can be exercised without a browser or an affiliate account.</summary>
    public LocalScrapeService(Db db, Func<AppSettings> settings,
        Func<LocalScrapeTarget, CancellationToken, Task<ScrapeResult>> fetchOverride)
    {
        _db = db;
        _settings = settings;
        _fetchOverride = fetchOverride;
        _newegg = new NeweggScraper(settings().BrowserExecutablePath);
        _ali = new AliExpressClient(settings().AliExpressAppKey, settings().AliExpressAppSecret,
            settings().AliExpressTrackingId);
        _adapters.Add(new NeweggSiteAdapter(_newegg));
        _adapters.Add(new AliExpressSiteAdapter(_ali));
    }

    public static readonly LocalScrapeTarget[] NeweggTargets =
    {
        new("newegg", "computer case", "https://www.newegg.com/Computer-Case/Category/ID-9", "case"),
        new("newegg", "monitor", "https://www.newegg.com/Computer-Monitor/SubCategory/ID-20", "monitor"),
        new("newegg", "motherboard", "https://www.newegg.com/Motherboard/Category/ID-20", "motherboard"),
        new("newegg", "cpu cooler", "https://www.newegg.com/Fans-PC-Cooling/Category/ID-11", "cooler"),
        new("newegg", "case fan", "https://www.newegg.com/Case-Fans/SubCategory/ID-573", "fan"),
        new("newegg", "wifi adapter", "https://www.newegg.com/Wireless-Adapters/SubCategory/ID-31", "wifi"),
    };

    public static readonly LocalScrapeTarget[] AliExpressTargets =
    {
        new("aliexpress", "cpu cooler", "", "cooler"),
        new("aliexpress", "computer fan 120mm", "", "fan"),
        new("aliexpress", "wifi adapter", "", "wifi"),
        new("aliexpress", "motherboard", "", "motherboard"),
    };

    public void Dispose()
    {
        try { _newegg.Dispose(); } catch { }
    }

    public async Task<LocalScrapeSummary> RunAsync(CancellationToken ct = default)
    {
        var summary = new LocalScrapeSummary();
        var s = _settings();
        var targets = new List<LocalScrapeTarget>();
        if (s.ScrapeNewegg) targets.AddRange(NeweggTargets);
        if (s.ScrapeAliexpress) targets.AddRange(AliExpressTargets);

        var scraped = new List<ScrapedListing>();
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            ScrapeResult result;
            if (_fetchOverride != null)
                result = await _fetchOverride(target, ct);
            else
            {
                var adapter = _adapters.FirstOrDefault(a => a.Source.Equals(target.Source, StringComparison.OrdinalIgnoreCase));
                if (adapter == null)
                {
                    summary.Errors.Add($"{target.Source}: no adapter registered.");
                    continue;
                }
                result = await adapter.SearchAsync(target, ct);
            }

            summary.Blocked |= result.Blocked;
            summary.Errors.AddRange(result.Errors.Select(e => $"{target.Source}: {e}"));
            scraped.AddRange(result.Listings);
            summary.Notes.Add($"{target.Source}/{target.Category}: {result.Listings.Count} listings");
        }

        summary.Listings = scraped.Count;
        var bySeries = new Dictionary<string, (PartSeries series, List<ScrapedListing> listings)>();
        foreach (var l in scraped)
        {
            var series = SeriesMapper.Map(l);
            if (series == null) { summary.Rejected++; continue; }
            if (!bySeries.TryGetValue(series.Id, out var bucket))
                bySeries[series.Id] = bucket = (series, new List<ScrapedListing>());
            bucket.listings.Add(l);
        }

        var filter = new PartListingFilter(new PartFilterOptions { AllowNewCondition = true });
        var runId = _db.BeginRun("local-scrape");
        var now = DateTime.UtcNow;
        foreach (var (series, listings) in bySeries.Values)
        {
            var rows = new List<ListingSnapshotRow>();
            var clean = new List<PartListing>();
            foreach (var l in listings)
            {
                var candidate = SeriesMapper.ToCandidate(l);
                var part = filter.Evaluate(series, candidate, null);
                if (part == null || part.RejectReason != null) { summary.Rejected++; continue; }
                clean.Add(part);
                rows.Add(new ListingSnapshotRow
                {
                    Rank = rows.Count + 1,
                    ItemId = l.ItemId,
                    Title = l.Title,
                    Price = (double)l.Price,
                    Ship = (double)(l.Shipping ?? 0),
                    Total = (double)l.Total,
                    Seller = l.Seller,
                    Url = l.Url,
                    Condition = l.Condition,
                    Flag = part.FlagReason ?? "",
                    Attrs = part.AttrsString,
                    ThumbUrl = l.ImageUrl,
                    Source = l.Source,
                });
                summary.Mapped++;
            }
            if (rows.Count == 0) continue;
            _db.InsertSnapshots(runId, series.Id, now, rows);
            summary.SeriesTouched++;

            var top = clean.Where(p => p.Candidate.Shipping != null).OrderBy(p => p.Total).Take(3).ToList();
            if (top.Count == 0) continue;
            var low1 = top[0];
            _db.InsertPricePoint(runId, new PricePoint
            {
                RunId = runId,
                ModelId = series.Id,
                Ts = now,
                AvgLow3 = top.Average(p => (double)p.Total),
                Low1Price = (double)low1.Candidate.Price,
                Low1Ship = (double)(low1.Candidate.Shipping ?? 0m),
                Low1Total = (double)low1.Candidate.Total,
                Low1ItemId = low1.Candidate.ItemId,
                Low1Title = low1.Candidate.Title,
                Low1Url = low1.Candidate.Url,
                Low1Seller = low1.Candidate.Seller,
                Low1Condition = low1.Candidate.Condition,
                ListingsFound = listings.Count,
                ListingsValid = clean.Count,
            });
        }
        _db.FinishRun(runId, summary.SeriesTouched, summary.Errors.Count, 0,
            $"local scrape: {summary.Mapped} mapped, {summary.Rejected} rejected", apiCalls: 0);
        return summary;
    }
}
