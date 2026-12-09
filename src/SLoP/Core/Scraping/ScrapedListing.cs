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
    /// <summary>v7.5: pieces in the offer - 3 for a 3-pack of fans, 100 for a
    /// bag of zip ties, 1 for a single item. Rankings and price points use the
    /// price per piece, so a 3-pack never looks cheaper than one fan.</summary>
    public int Units { get; set; } = 1;
    /// <summary>v7.5: the ZIP / country the store quoted shipping for (null when
    /// the store names none). Written with the snapshot so a later region-based
    /// shipping list knows what a stored shipping figure refers to.</summary>
    public string? ShipToZip { get; set; }
    public string? ShipCountry { get; set; }
    public DateTime FetchedUtc { get; set; } = DateTime.UtcNow;
    public string Raw { get; set; } = "";

    /// <summary>Price plus shipping. An unknown shipping cost is NOT treated as
    /// free: see <see cref="TotalIfKnown"/>, which is what the rankings use.</summary>
    public decimal Total => Price + (Shipping ?? 0m);

    /// <summary>Total when the shipping cost is known, otherwise null.</summary>
    public decimal? TotalIfKnown => Shipping == null ? null : Price + Shipping.Value;

    /// <summary>Price per piece.</summary>
    public decimal UnitPrice => Units > 1 ? decimal.Round(Price / Units, 4) : Price;

    /// <summary>The text a title rule reads: the title plus the card's variant
    /// chips ("Black · 4 PIN · RGB · 12 V · 120 MM").</summary>
    public string TitleAndChips =>
        Specs.TryGetValue("chips", out var chips) && chips.Length > 0 ? Title + " · " + chips : Title;
}

/// <summary>Compact, reversible coding of a specification dictionary:
/// "key=value;key=value" with "%" escaped. The same string is stored in the
/// snapshot's <c>specs</c> column and in the <c>scrape_specs</c> cache.</summary>
public static class ScrapeSpecsCodec
{
    public static string Encode(IReadOnlyDictionary<string, string> specs)
    {
        var parts = new List<string>(specs.Count);
        foreach (var (k, v) in specs)
        {
            if (string.IsNullOrEmpty(k) || string.IsNullOrEmpty(v)) continue;
            parts.Add(Esc(k) + "=" + Esc(Truncate(v, 300)));
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Join(";", parts);
    }

    public static Dictionary<string, string> Decode(string? encoded)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(encoded)) return result;
        foreach (var pair in encoded.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = pair.IndexOf('=');
            if (i <= 0) continue;
            result[Unesc(pair[..i])] = Unesc(pair[(i + 1)..]);
        }
        return result;
    }

    private static string Esc(string s) => s.Replace("%", "%25").Replace(";", "%3B").Replace("=", "%3D");
    private static string Unesc(string s) => s.Replace("%3B", ";").Replace("%3D", "=").Replace("%25", "%");

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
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
    /// <summary>v7.6: what kind of check stopped the search when <see cref="Blocked"/>
    /// is set - a check nobody cleared, or a store that refused outright (the
    /// store then gets a longer pause).</summary>
    public PageKind BlockedKind { get; set; } = PageKind.Content;
    /// <summary>v7.6: the search loaded and the store had nothing for it. An
    /// empty answer is a finished search, unlike a page that failed to load.</summary>
    public bool NoResults { get; set; }
    public int PagesFetched { get; set; }
}
