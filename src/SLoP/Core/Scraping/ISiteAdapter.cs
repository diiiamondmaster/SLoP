using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core.Scraping;

/// <summary>
/// v7.4.1: the seam for every local store. A site adapter turns one
/// <see cref="LocalScrapeTarget"/> into normalized <see cref="ScrapedListing"/>s;
/// the scrape service handles scheduling, mapping, filtering and recording. To
/// add Amazon or another store later, implement this interface and register the
/// adapter - no changes to the database, list pages or wizard.
/// </summary>
public interface ISiteAdapter
{
    string Source { get; }
    Task<ScrapeResult> SearchAsync(LocalScrapeTarget target, CancellationToken ct);
}
