using System;
using System.Collections.Generic;

namespace SLoP.Core.Scraping;

/// <summary>One normalized listing from a local scraper (Newegg, AliExpress, ...).
/// The eBay pipeline's <see cref="ListingCandidate"/> is the in-memory shape the
/// filters already understand; this is the source-agnostic record a site adapter
/// produces before it is mapped onto a tracked <see cref="PartSeries"/>.</summary>
public sealed class ScrapedListing
{
    /// <summary>"newegg" | "aliexpress" | "amazon" | ...</summary>
    public string Source { get; set; } = "";
    /// <summary>Source-stable id, prefixed with the source so it can never collide
    /// with an eBay item id ("newegg:N82E16813145586").</summary>
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string ImageUrl { get; set; } = "";
    public decimal Price { get; set; }
    /// <summary>null = unknown / calculated shipping - never folded into the price.</summary>
    public decimal? Shipping { get; set; }
    public string Currency { get; set; } = "USD";
    public string Condition { get; set; } = "New";
    public string Seller { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Model { get; set; } = "";
    public string Mpn { get; set; } = "";
    /// <summary>Raw item specifics from the page/API, lower-cased keys
    /// ("cpu socket type" -> "AM4"). Kept for the attrs column and debugging.</summary>
    public Dictionary<string, string> Specs { get; set; } = new();
    /// <summary>The source page's own category / item number when available.</summary>
    public string Category { get; set; } = "";
    public string SourceItemId { get; set; } = "";
    public DateTime FetchedUtc { get; set; } = DateTime.UtcNow;
    public string Raw { get; set; } = "";

    public decimal Total => Price + (Shipping ?? 0m);
}

/// <summary>The result of one adapter run: the listings plus a human-readable
/// status. A blocked/CAPTCHA page is a status, not an exception - the scan must
/// keep going and tell the user which source failed.</summary>
public sealed class ScrapeResult
{
    public string Source { get; set; } = "";
    public List<ScrapedListing> Listings { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public bool Blocked { get; set; }
    public int PagesFetched { get; set; }
}
