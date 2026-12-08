using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core.Scraping;

/// <summary>Newegg adapter: category page -> parsed cards. The browser is owned
/// by the adapter so its persistent profile survives across targets in one run.</summary>
public sealed class NeweggSiteAdapter : ISiteAdapter
{
    private readonly NeweggScraper _scraper;
    public string Source => "newegg";

    public NeweggSiteAdapter(NeweggScraper scraper) => _scraper = scraper;

    public Task<ScrapeResult> SearchAsync(LocalScrapeTarget target, CancellationToken ct) =>
        _scraper.FetchCategoryAsync(target.Url, target.MaxPages, ct);

    public void Dispose() => _scraper.Dispose();
}

/// <summary>AliExpress adapter: official affiliate API. The HTML site has a
/// slider CAPTCHA; this is the free structured route.</summary>
public sealed class AliExpressSiteAdapter : ISiteAdapter
{
    private readonly AliExpressClient _client;
    public string Source => "aliexpress";

    public AliExpressSiteAdapter(AliExpressClient client) => _client = client;

    public Task<ScrapeResult> SearchAsync(LocalScrapeTarget target, CancellationToken ct) =>
        _client.SearchAsync(target.Query, 1, 50, ct);
}
