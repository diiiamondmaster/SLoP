using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;

namespace SLoP.Core.Scraping;

/// <summary>
/// v7.5: the AliExpress adapter. It replaces the affiliate API of v7.4 (which
/// needed an app key and a secret and returned only sponsored, pre-formatted
/// offers) with the store's own search pages, read through the shared
/// <see cref="ScrapeBrowser"/>.
///
/// Only search pages are read. A product page on AliExpress sits behind a
/// CAPTCHA slider for automated visits, while the search result pages carry
/// everything a listing needs: title, the variant chips ("Black · 4 PIN · RGB ·
/// 12 V · 120 MM"), the sold count, the price with its "saved" reference price,
/// the service lines ("Free shipping", "Fastest delivery in 7 days") and the
/// image. Prices and delivery are quoted for the region set in the browser's
/// AliExpress cookie (United States, USD).
///
/// Result cards use build-hashed class names, so every selector matches the
/// stable part of the class ("new--price-sale", "cpvText") rather than the full
/// name - the same convention the Newegg parser uses.
/// </summary>
public sealed class AliExpressScraper
{
    public const string Source = "aliexpress";

    /// <summary>Sorted by orders (best-selling first): the most reliable ordering
    /// AliExpress offers, and it needs no login.</summary>
    public const string SearchUrlFormat =
        "https://www.aliexpress.com/wholesale?SearchText={0}&SortType=price_asc&page={1}";

    private static readonly StringComparison O = StringComparison.OrdinalIgnoreCase;

    private readonly ScrapeBrowser _browser;

    public AliExpressScraper(ScrapeBrowser browser) => _browser = browser;

    public static string SearchUrl(string query, int pageNo) =>
        string.Format(CultureInfo.InvariantCulture, SearchUrlFormat, Uri.EscapeDataString(query), pageNo);

    /// <summary>The result grid is rendered, or the search came back empty.</summary>
    public static bool IsSearchPage(string html)
    {
        if (string.IsNullOrEmpty(html) || ScrapeBrowser.IsCaptchaWall(html)) return false;
        if (html.Contains("search-card-item", O)) return true;
        return html.Contains("search-item-card-wrapper-gallery", O) ||
               html.Contains("No results", O) ||
               html.Contains("no results", O);
    }

    /// <summary>
    /// Runs one search and reads up to <paramref name="maxPages"/> result pages.
    /// A check that nobody cleared, or a refusal, ends the search and marks the
    /// result blocked - the service then pauses the store and carries on with
    /// the next search on a later pass.
    /// </summary>
    public async Task<ScrapeResult> FetchSearchAsync(string query, int maxPages, CancellationToken ct)
    {
        var result = new ScrapeResult { Source = Source };
        await _browser.SetAliExpressRegionAsync();
        for (var pageNo = 1; pageNo <= Math.Max(1, maxPages); pageNo++)
        {
            ct.ThrowIfCancellationRequested();
            _browser.SetActivity($"AliExpress - {query} - page {pageNo}");
            // A later page that meets a check is not worth a long wait: the
            // first page already delivered the search's cheapest results. One try.
            var fetch = await _browser.FetchAsync(SearchUrl(query, pageNo), IsSearchPage, ct,
                attempts: pageNo == 1 ? 3 : 1, scrollOnce: true);
            if (!fetch.Ok)
            {
                result.Blocked = result.PagesFetched == 0 && fetch.Blocked;
                result.BlockedKind = fetch.Kind;
                result.Errors.Add($"AliExpress search \"{query}\" page {pageNo}: {fetch.Error}");
                break;
            }
            var listings = ParseSearch(fetch.Html!);
            if (listings.Count == 0)
            {
                // Either the query has no results or the card markup changed; both
                // mean there is nothing to gain from the next page.
                if (result.PagesFetched == 0) result.NoResults = true;
                break;
            }
            result.Listings.AddRange(listings);
            result.PagesFetched++;
        }
        return result;
    }

    /// <summary>Parses the product cards of a search result page.</summary>
    public static List<ScrapedListing> ParseSearch(string html)
    {
        var list = new List<ScrapedListing>();
        if (string.IsNullOrWhiteSpace(html)) return list;
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var cards = doc.DocumentNode
            .SelectNodes("//div[contains(@class,'search-item-card-wrapper-gallery')]")?.ToList() ?? new List<HtmlNode>();
        if (cards.Count == 0)
        {
            // Layout without the gallery wrapper: climb from each product link to
            // the nearest ancestor that holds exactly one link.
            var links = doc.DocumentNode.SelectNodes("//a[contains(@class,'search-card-item')]");
            if (links != null)
            {
                foreach (var link in links)
                {
                    var w = link;
                    while (w.ParentNode != null &&
                           w.ParentNode.SelectNodes(".//a[contains(@class,'search-card-item')]")?.Count == 1)
                        w = w.ParentNode;
                    if (!cards.Contains(w)) cards.Add(w);
                }
            }
        }

        foreach (var card in cards)
        {
            var l = ParseCard(card);
            if (l != null) list.Add(l);
        }
        return list
            .Where(l => l.Price > 0 && l.Title.Length > 3)
            .GroupBy(l => l.SourceItemId)
            .Select(g => g.First())
            .ToList();
    }

    private static ScrapedListing? ParseCard(HtmlNode card)
    {
        var link = card.SelectSingleNode(".//a[contains(@class,'search-card-item')]");
        if (link == null && card.Name == "a" && card.GetAttributeValue("class", "").Contains("search-card-item"))
            link = card;
        var href = link?.GetAttributeValue("href", "") ?? "";
        // "Welcome gift" promo cards quote a first-order gift price that is not
        // the product's price; they carry no price block and link to a landing page.
        if (href.Contains("welcomegift", O)) return null;
        var id = Regex.Match(href, @"/item/(\d+)\.html").Groups[1].Value;
        if (id.Length == 0) id = Regex.Match(href, @"[?&](?:itemId|productIds)=(\d+)").Groups[1].Value;
        if (id.Length == 0) return null;

        var titleNode = card.SelectSingleNode(".//div[contains(@class,'new--title')]");
        var title = Clean(titleNode?.GetAttributeValue("title", ""));
        if (title.Length == 0) title = Clean(titleNode?.InnerText);
        if (title.Length == 0) title = Clean(card.SelectSingleNode(".//h3[contains(@class,'titleText')]")?.InnerText);
        if (title.Length == 0) return null;

        var specs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var chips = card.SelectNodes(".//span[contains(@class,'cpvText')]")
            ?.Select(n => Clean(n.InnerText)).Where(c => c.Length > 0).ToList() ?? new List<string>();
        if (chips.Count > 0) specs["chips"] = string.Join(" | ", chips);

        var shown = ParsePrice(Clean(card.SelectSingleNode(".//div[contains(@class,'price-sale')]")?.InnerText));
        if (shown <= 0) return null;

        // The price printed on a card is often a first-order "New shoppers"
        // price ($1.09 on a third of the paste cards). What every other
        // shopper pays is that figure plus the saving named on the
        // "New shoppers - $7" tag, so THAT price is recorded; the promotional
        // figure and the crossed-out list price are kept for display.
        var tags = card.SelectNodes(".//*[contains(@class,'priceBottomItem')]")
            ?.Select(n => Clean(n.GetAttributeValue("title", "")) is var t && t.Length > 0 ? t : Clean(n.InnerText))
               .Where(t => t.Length > 0).Distinct().ToList() ?? new List<string>();
        var newShopper = tags
            .Select(t => Regex.Match(t, @"new\s*shoppers?\s*-?\s*\$\s*([\d,]+(?:\.\d{1,2})?)", RegexOptions.IgnoreCase))
            .FirstOrDefault(m => m.Success) ?? Match.Empty;
        var firstOrderOnly = newShopper.Success ? ParsePrice(newShopper.Value) : 0m;
        var price = firstOrderOnly > 0 ? shown + firstOrderOnly : shown;
        if (firstOrderOnly > 0)
            specs["new_shopper_price"] = "$" + shown.ToString("0.00", CultureInfo.InvariantCulture);
        if (tags.Count > 0) specs["price_tags"] = string.Join(" | ", tags);
        var saved = Regex.Match(string.Join(" | ", tags) + " " + Clean(card.SelectSingleNode(".//span[contains(@class,'priceSuffixItem')]")?.InnerText),
            @"\$\s*([\d,]+(?:\.\d{1,2})?)\s*saved", RegexOptions.IgnoreCase);
        if (saved.Success)
        {
            var s = ParsePrice(saved.Value);
            if (s > 0) specs["was_price"] = "$" + (shown + s).ToString("0.00", CultureInfo.InvariantCulture);
        }

        var trade = Clean(card.SelectSingleNode(".//span[contains(@class,'new--trade')]")?.InnerText);
        var sold = ParseSold(trade);
        if (sold >= 0) specs["sold"] = sold.ToString(CultureInfo.InvariantCulture);
        var rating = Clean(card.SelectSingleNode(".//span[contains(@class,'starRating')]")?.InnerText);
        if (rating.Length is > 0 and <= 8) specs["rating"] = rating;

        var services = card.SelectNodes(".//div[contains(@class,'new--services')]//*[contains(@class,'serviceItem')]")
                           ?.Select(n => Clean(n.InnerText)).Where(s => s.Length > 0).Distinct().ToList()
                   ?? new List<string>();
        decimal? shipping = null;
        var delivery = "";
        foreach (var s in services)
        {
            if (s.StartsWith("free shipping", O)) shipping = 0;
            else if (shipping == null && s.Contains('$'))
            {
                if (decimal.TryParse(Regex.Match(s, @"\$\s*([\d,]+(?:\.\d{1,2})?)").Groups[1].Value.Replace(",", ""),
                        NumberStyles.Number, CultureInfo.InvariantCulture, out var c))
                    shipping = c;
            }
            var d = Regex.Match(s, @"delivery in (\d+)", RegexOptions.IgnoreCase);
            if (d.Success && int.TryParse(d.Groups[1].Value, out var days))
                delivery = delivery.Length == 0 || days < ParseDeliveryDays(delivery) ? days + " days" : delivery;
        }
        if (services.Count > 0) specs["services"] = string.Join(" | ", services);
        if (delivery.Length > 0) specs["delivery"] = delivery;

        var image = card.SelectSingleNode(".//img[contains(@class,'images--item')]")?.GetAttributeValue("src", "");
        if (string.IsNullOrWhiteSpace(image))
            image = card.SelectSingleNode(".//img[contains(@src,'aliexpress-media')]")?.GetAttributeValue("src", "") ?? "";
        if (string.IsNullOrWhiteSpace(image))
            image = card.SelectSingleNode(".//img[contains(@data-src,'aliexpress-media')]")?.GetAttributeValue("data-src", "") ?? "";
        if (image.StartsWith("//")) image = "https:" + image;

        var url = href.StartsWith("//") ? "https:" + href : href;
        // The link carries a long tracking tail after ".html"; the item URL alone opens the page.
        var cut = url.IndexOf(".html", O);
        if (cut > 0) url = url[..(cut + 5)];
        if (url.Length == 0) url = $"https://www.aliexpress.us/item/{id}.html";

        return new ScrapedListing
        {
            Source = Source,
            SourceItemId = id,
            ItemId = Source + ":" + id,
            Title = title,
            Url = url,
            ImageUrl = image,
            Price = price,
            Shipping = shipping,
            Currency = "USD",
            Condition = "New",
            Seller = "AliExpress",
            Brand = "",
            Category = Source,
            Specs = specs,
        };
    }

    private static int ParseDeliveryDays(string delivery)
    {
        var m = Regex.Match(delivery, @"(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var d) ? d : int.MaxValue;
    }

    /// <summary>"37 sold" - 37, "1K+ sold" - 1000, "10K+ sold" - 10000; -1 when absent.</summary>
    public static int ParseSold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return -1;
        var m = Regex.Match(text, @"(\d+(?:\.\d+)?)\s*K?\+?\s*sold", RegexOptions.IgnoreCase);
        if (!m.Success) return -1;
        if (!decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n)) return -1;
        var thousands = Regex.IsMatch(text, @"\d\s*K\+?\s*sold", RegexOptions.IgnoreCase);
        return (int)Math.Round(n * (thousands ? 1000 : 1));
    }

    public static decimal ParsePrice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var m = Regex.Match(text, @"\$\s*([\d,]+(?:\.\d{1,2})?)");
        if (!m.Success) return 0;
        return decimal.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Number,
            CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    private static string Clean(string? text) =>
        Regex.Replace(System.Net.WebUtility.HtmlDecode(text ?? ""), @"\s+", " ").Trim();
}
