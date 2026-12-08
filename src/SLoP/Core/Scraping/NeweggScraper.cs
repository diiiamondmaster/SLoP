using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;
using Microsoft.Playwright;

namespace SLoP.Core.Scraping;

/// <summary>
/// v7.4.1: the self-contained Newegg adapter. It does NOT depend on Edge being
/// installed: it launches the Chromium build bundled with the app (or an explicit
/// executable path), keeps one persistent browser profile under the app data
/// folder, and runs headful but off-screen. A persistent profile is what makes
/// Cloudflare workable: the first page may show the challenge, the browser solves
/// it, and the resulting clearance cookie is reused for every later category and
/// every later run. Headless Chromium is detectable and was the reason the v7.4
/// scraper kept hitting the challenge.
///
/// On Linux with no X display the adapter starts a private Xvfb on :99 (if Xvfb
/// is installed) so the same headful path works. On Windows the window is placed
/// at -32000,-32000 so it never appears on the desktop.
///
/// What it extracts per card: title, product URL, Newegg item number, current
/// price, shipping label (Free Shipping -> 0, "$ 5.99" -> 5.99, anything else ->
/// unknown), brand, the item-info key/value block (CPU socket, chipset, M.2,
/// form factor...), and the thumbnail.
/// </summary>
public sealed class NeweggScraper : IDisposable
{
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly string? _browserPath;
    private IPlaywright? _playwright;
    private IBrowserContext? _context;
    private Process? _xvfb;

    public NeweggScraper(string? browserPath = null) => _browserPath = browserPath;

    /// <summary>The Chromium executable the app should use: an explicit override,
    /// then the bundled build, then Playwright's default (null).</summary>
    public static string? ResolveBrowserPath(string? overridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            return overridePath;
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "chromium", "chrome-win", "chrome.exe"),
            Path.Combine(baseDir, "chromium", "chrome-win64", "chrome.exe"),
            Path.Combine(baseDir, "chromium", "chrome-linux", "chrome"),
            Path.Combine(baseDir, "chromium", "chrome-linux64", "chrome"),
        };
        var bundled = candidates.FirstOrDefault(File.Exists);
        if (bundled != null) return bundled;
        var env = Environment.GetEnvironmentVariable("SLOP_BROWSER_PATH");
        return !string.IsNullOrWhiteSpace(env) && File.Exists(env) ? env : null;
    }

    public async Task<ScrapeResult> FetchCategoryAsync(string url, int maxPages = 1, CancellationToken ct = default)
    {
        var result = new ScrapeResult { Source = "newegg" };
        try
        {
            await EnsureBrowserAsync(ct);
        }
        catch (Exception first)
        {
            // A profile left locked by a crashed earlier run makes Chromium
            // refuse to start. Clear it once and retry before giving up.
            ResetProfile();
            try
            {
                await EnsureBrowserAsync(ct);
            }
            catch (Exception ex)
            {
                result.Blocked = true;
                result.Errors.Add("Could not start the bundled browser: " + ex.Message +
                                  (first.Message.Length > 0 ? " (first attempt: " + first.Message + ")" : ""));
                return result;
            }
        }

        try
        {
            for (var pageNo = 1; pageNo <= Math.Max(1, maxPages); pageNo++)
            {
                ct.ThrowIfCancellationRequested();
                var pageUrl = pageNo == 1 ? url : AppendPage(url, pageNo);
                var html = await FetchHtmlWithRetryAsync(pageUrl, ct);
                if (html == null)
                {
                    // A corrupted or stale persistent profile can keep failing.
                    // Reset it once and retry with a clean profile before reporting
                    // a block.
                    ResetProfile();
                    await EnsureBrowserAsync(ct);
                    html = await FetchHtmlWithRetryAsync(pageUrl, ct);
                }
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
            // Keep the profile and the context for the next category in this run;
            // Dispose() closes them when the scrape service is done.
        }
        return result;
    }

    private async Task EnsureBrowserAsync(CancellationToken ct)
    {
        if (_context != null) return;
        EnsureDisplay();
        _playwright ??= await Playwright.CreateAsync();
        var profile = Path.Combine(AppSettings.SettingsDir, "browser", "newegg");
        Directory.CreateDirectory(profile);
        var options = new BrowserTypeLaunchPersistentContextOptions
        {
            Headless = false,
            UserAgent = UserAgent,
            Locale = "en-US",
            ViewportSize = new ViewportSize { Width = 1400, Height = 900 },
            TimezoneId = "America/New_York",
            Args = new[]
            {
                "--disable-blink-features=AutomationControlled",
                "--no-sandbox",
                "--no-first-run",
                "--no-default-browser-check",
                "--disable-dev-shm-usage",
                "--window-position=-32000,-32000",
                "--window-size=1400,900",
            },
        };
        var path = ResolveBrowserPath(_browserPath);
        if (path != null) options.ExecutablePath = path;
        _context = await _playwright.Chromium.LaunchPersistentContextAsync(profile, options);
        var page = _context.Pages.FirstOrDefault() ?? await _context.NewPageAsync();
        await page.AddInitScriptAsync("""
            Object.defineProperty(navigator, 'webdriver', { get: () => undefined });
            Object.defineProperty(navigator, 'languages', { get: () => ['en-US', 'en'] });
            Object.defineProperty(navigator, 'plugins', { get: () => [1, 2, 3, 4, 5] });
            window.chrome = window.chrome || { runtime: {} };
            """);
    }

    /// <summary>Linux without a display: start a private Xvfb so the headful
    /// browser can run. Windows needs nothing.</summary>
    private void EnsureDisplay()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))) return;
        var xvfb = new[] { "/usr/bin/Xvfb", "/usr/local/bin/Xvfb" }.FirstOrDefault(File.Exists);
        if (xvfb == null) return;
        try
        {
            _xvfb = Process.Start(new ProcessStartInfo
            {
                FileName = xvfb,
                Arguments = ":99 -screen 0 1400x900x24",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            Thread.Sleep(1200);
            Environment.SetEnvironmentVariable("DISPLAY", ":99");
        }
        catch { _xvfb = null; }
    }

    private async Task<string?> FetchHtmlWithRetryAsync(string url, CancellationToken ct)
    {
        if (_context == null) return null;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var page = _context.Pages.FirstOrDefault() ?? await _context.NewPageAsync();
            try
            {
                await page.GotoAsync(url, new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = 60000,
                });
                await page.WaitForTimeoutAsync(7000 + attempt * 1500);
                var html = await page.ContentAsync();
                if (!IsChallenge(html) &&
                    (html.Contains("item-title", StringComparison.OrdinalIgnoreCase) ||
                     html.Contains("item-cell", StringComparison.OrdinalIgnoreCase)))
                    return html;
                if (IsChallenge(html))
                {
                    // The persistent profile solves the managed challenge on the
                    // next load; a reload after a short wait is usually enough.
                    await page.WaitForTimeoutAsync(4000);
                    await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
                    await page.WaitForTimeoutAsync(7000);
                    html = await page.ContentAsync();
                    if (!IsChallenge(html) &&
                        (html.Contains("item-title", StringComparison.OrdinalIgnoreCase) ||
                         html.Contains("item-cell", StringComparison.OrdinalIgnoreCase)))
                        return html;
                }
            }
            catch
            {
                // retry
            }
            await Task.Delay(1500 + attempt * 1000, ct);
        }
        return null;
    }

    private void ResetProfile()
    {
        try { Task.Run(() => _context?.CloseAsync()).Wait(3000); } catch { }
        _context = null;
        try
        {
            var profile = Path.Combine(AppSettings.SettingsDir, "browser", "newegg");
            if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
        }
        catch { }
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
        var cellText = Clean(cell.InnerText);
        if (cellText.Contains("out of stock", StringComparison.OrdinalIgnoreCase) ||
            cellText.Contains("sold out", StringComparison.OrdinalIgnoreCase))
            return null;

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
        var specs = ParseInfo(infoRaw);
        var brand = specs.TryGetValue("brand", out var b) ? b : "";

        var image = cell.SelectSingleNode(".//img")?.GetAttributeValue("src", "") ?? "";
        var lowerTitle = title.ToLowerInvariant();
        var condition = lowerTitle.Contains("open box") ? "Open Box"
            : lowerTitle.Contains("refurbished") || lowerTitle.Contains("recertified") ? "Refurbished"
            : "New";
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
            Condition = condition,
            Seller = "Newegg",
            Brand = brand,
            Category = "newegg",
            Specs = specs,
            Raw = infoRaw,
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

    public void Dispose()
    {
        try { Task.Run(() => _context?.CloseAsync()).Wait(3000); } catch { }
        try { _playwright?.Dispose(); } catch { }
        _context = null;
        _playwright = null;
        try { if (_xvfb is { HasExited: false }) _xvfb.Kill(entireProcessTree: true); } catch { }
        try { _xvfb?.Dispose(); } catch { }
        _xvfb = null;
    }
}
