using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;
using Microsoft.Playwright;

namespace SLoP.Core.Scraping;

/// <summary>
/// v7.4: the Newegg adapter. Newegg's search/category pages sit behind Cloudflare
/// and its product pages are inconsistent from datacenter IPs, so this adapter
/// uses a real Chromium instance (the user's Edge on Windows, or an explicit
/// executable path) and retries each page with a fresh context. A page that still
/// shows the challenge is reported as <see cref="ScrapeResult.Blocked"/>, never
/// parsed as if it were a result page.
///
/// What it extracts per card: title, product URL, Newegg item number, current
/// price, shipping label (Free Shipping -> 0, "$ 5.99" -> 5.99, anything else ->
/// unknown), brand, the item-info key/value block (CPU socket, chipset, M.2,
/// form factor...), and the thumbnail. Product pages are not required for the
/// first pass - the category cards already carry the exact model and price, and
/// fetching 100 product pages per category is what gets a scraper blocked.
/// </summary>
public sealed class NeweggScraper
{
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly string? _browserPath;

    public NeweggScraper(string? browserPath = null) => _browserPath = browserPath;

    public async Task<ScrapeResult> FetchCategoryAsync(string url, int maxPages = 1, CancellationToken ct = default)
    {
        var result = new ScrapeResult { Source = "newegg" };
        using var playwright = await Playwright.CreateAsync();
        var browser = await LaunchAsync(playwright);
        try
        {
            for (var pageNo = 1; pageNo <= Math.Max(1, maxPages); pageNo++)
            {
                ct.ThrowIfCancellationRequested();
                var pageUrl = pageNo == 1 ? url : AppendPage(url, pageNo);
                var html = await FetchHtmlWithRetryAsync(browser, pageUrl, ct);
                if (html == null)
                {
                    result.Blocked = true;
                    result.Errors.Add($"Newegg blocked page {pageNo} after retries (Cloudflare challenge).");
                    break;
                }
                var listings = ParseCategory(html);
                if (listings.Count == 0)
                {
                    result.Blocked = true;
                    result.Errors.Add($"Newegg page {pageNo} loaded but contained no product cards.");
                    break;
                }
                result.Listings.AddRange(listings);
                result.PagesFetched++;
            }
        }
        finally
        {
            try { await browser.CloseAsync(); } catch { }
        }
        return result;
    }

    private async Task<IBrowser> LaunchAsync(IPlaywright playwright)
    {
        var options = new BrowserTypeLaunchOptions
        {
            Headless = true,
            Args = new[] { "--disable-blink-features=AutomationControlled", "--no-sandbox" },
        };
        if (!string.IsNullOrWhiteSpace(_browserPath))
        {
            options.ExecutablePath = _browserPath;
            return await playwright.Chromium.LaunchAsync(options);
        }
        try
        {
            // Windows: use the installed Edge - a real, non-headless-detected
            // browser and no 150 MB Chromium download.
            options.Channel = "msedge";
            return await playwright.Chromium.LaunchAsync(options);
        }
        catch
        {
            options.Channel = null;
            return await playwright.Chromium.LaunchAsync(options);
        }
    }

    private static async Task<string?> FetchHtmlWithRetryAsync(IBrowser browser, string url, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            IBrowserContext? context = null;
            try
            {
                context = await browser.NewContextAsync(new BrowserNewContextOptions
                {
                    UserAgent = UserAgent,
                    Locale = "en-US",
                    ViewportSize = new ViewportSize { Width = 1400, Height = 900 },
                });
                var page = await context.NewPageAsync();
                await page.GotoAsync(url, new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = 60000,
                });
                await page.WaitForTimeoutAsync(6000 + attempt * 1500);
                var html = await page.ContentAsync();
                if (IsChallenge(html)) { await context.CloseAsync(); continue; }
                if (html.Contains("item-title", StringComparison.OrdinalIgnoreCase) ||
                    html.Contains("item-cell", StringComparison.OrdinalIgnoreCase))
                    return html;
            }
            catch
            {
                // retry with a fresh context
            }
            finally
            {
                try { if (context != null) await context.CloseAsync(); } catch { }
            }
            await Task.Delay(1500 + attempt * 1000, ct);
        }
        return null;
    }

    private static bool IsChallenge(string html)
    {
        var lower = html.ToLowerInvariant();
        return lower.Contains("just a moment") ||
               lower.Contains("performing security verification") ||
               lower.Contains("cf-chl") ||
               lower.Contains("attention required");
    }

    private static string AppendPage(string url, int pageNo)
    {
        var sep = url.Contains('?') ? "&" : "?";
        return $"{url}{sep}Page={pageNo}";
    }

    /// <summary>Parses Newegg category cards. The page uses hashed class names for
    /// the grid but stable `item-cell` / `item-title` / `price-current` /
    /// `price-ship` hooks, so the parser keys on those and falls back to the
    /// title's ancestor when the cell class is absent.</summary>
    public static List<ScrapedListing> ParseCategory(string html)
    {
        var list = new List<ScrapedListing>();
        if (string.IsNullOrWhiteSpace(html)) return list;
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var cells = doc.DocumentNode.SelectNodes("//div[contains(@class,'item-cell')]");
        if (cells != null && cells.Count > 0)
        {
            foreach (var cell in cells)
            {
                var l = ParseCell(cell);
                if (l != null) list.Add(l);
            }
        }
        if (list.Count == 0)
        {
            var titles = doc.DocumentNode.SelectNodes("//a[contains(@class,'item-title')]");
            if (titles != null)
                foreach (var t in titles)
                {
                    var cell = t.Ancestors("div").FirstOrDefault(a =>
                        a.GetAttributeValue("class", "").Contains("item-container") ||
                        a.GetAttributeValue("class", "").Contains("item-cell"));
                    var l = ParseCell(cell ?? t.ParentNode);
                    if (l != null) list.Add(l);
                }
        }
        return list
            .Where(l => l.Price > 0 && l.Title.Length > 3)
            .GroupBy(l => l.SourceItemId)
            .Select(g => g.First())
            .ToList();
    }

    private static ScrapedListing? ParseCell(HtmlNode cell)
    {
        if (cell == null) return null;
        var titleNode = cell.SelectSingleNode(".//a[contains(@class,'item-title')]");
        var title = Clean(titleNode?.InnerText);
        var url = titleNode?.GetAttributeValue("href", "") ?? "";
        if (title.Length == 0) return null;

        var priceNode = cell.SelectSingleNode(".//li[contains(@class,'price-current')]");
        var price = ParsePrice(priceNode?.InnerText);
        if (price <= 0) return null;

        var shipNode = cell.SelectSingleNode(".//li[contains(@class,'price-ship')]");
        var shipText = Clean(shipNode?.InnerText);
        var shipping = ParseShipping(shipText);

        // HtmlAgilityPack's InnerText concatenates sibling text nodes without a
        // separator ("Brand: GIGABYTECPU Socket Type: AM4"), so join the text
        // nodes with newlines to preserve the label/value line structure.
        var infoNodes = cell.SelectNodes(".//div[contains(@class,'item-info')]//text()");
        var infoRaw = infoNodes == null
            ? ""
            : string.Join("\n", infoNodes.Select(n => n.InnerText));
        var infoText = Clean(infoRaw);
        var specs = ParseInfo(infoRaw);
        var brand = specs.TryGetValue("brand", out var b) ? b : "";

        var image = cell.SelectSingleNode(".//img")?.GetAttributeValue("src", "") ?? "";
        var itemId = Regex.Match(url, @"N82E\d+").Value;
        if (itemId.Length == 0) itemId = Regex.Match(url, @"/p/([^/?]+)").Groups[1].Value;

        return new ScrapedListing
        {
            Source = "newegg",
            SourceItemId = itemId,
            ItemId = "newegg:" + itemId,
            Title = title,
            Url = url,
            ImageUrl = image,
            Price = price,
            Shipping = shipping,
            Currency = "USD",
            Condition = "New",
            Seller = "Newegg",
            Brand = brand,
            Category = "newegg",
            Specs = specs,
            Raw = infoText,
        };
    }

    public static decimal ParsePrice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var m = Regex.Match(text, @"\$\s*([\d,]+(?:\s*\.\s*\d{1,2})?)");
        if (!m.Success) return 0;
        var digits = Regex.Replace(m.Groups[1].Value, @"[,\s]", "");
        return decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    public static decimal? ParseShipping(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lower = text.ToLowerInvariant();
        if (lower.Contains("free shipping") || lower.Contains("free delivery")) return 0m;
        var m = Regex.Match(text, @"\$\s*([\d,]+(?:\.\d{1,2})?)");
        if (m.Success && decimal.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Number,
                CultureInfo.InvariantCulture, out var v))
            return v;
        return null;
    }

    private static Dictionary<string, string> ParseInfo(string info)
    {
        var specs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(info)) return specs;
        var lines = info.Split('\n').Select(Clean).Where(l => l.Length > 0).ToList();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var idx = line.IndexOf(':');
            if (idx < 0) continue;
            var key = line[..idx].Trim().ToLowerInvariant();
            string value;
            if (idx == line.Length - 1)
            {
                // Newegg renders the label and the value on separate lines:
                // "Brand:" then "GIGABYTE", "CPU Socket Type:" then "AM4".
                if (i + 1 >= lines.Count) continue;
                value = lines[++i];
            }
            else
            {
                value = line[(idx + 1)..].Trim();
            }
            if (key.Length > 0 && key.Length <= 40 && value.Length <= 200)
                specs[key] = value;
        }
        return specs;
    }

    private static string Clean(string? text) =>
        Regex.Replace(text ?? "", @"\s+", " ").Trim();
}
