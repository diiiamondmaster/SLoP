using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;

namespace SLoP.Core.Scraping;

/// <summary>One Newegg product page: the specification table, the shipping
/// options quoted for the ship-to location, and the ZIP Newegg used for them.</summary>
public sealed class NeweggProductInfo
{
    public Dictionary<string, string> Specs { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Cheapest shipping option shown, 0 for free, null when the page
    /// shows no price (sold out, third-party seller with calculated shipping).</summary>
    public decimal? Shipping { get; init; }
    /// <summary>The ZIP Newegg shows in its header on this page, when it shows one.</summary>
    public string? ShipToZip { get; init; }
}

/// <summary>
/// v7.5: the Newegg adapter, rebuilt on the shared <see cref="ScrapeBrowser"/>.
/// The browser handling (persistent profile, off-screen headful window, preview
/// frames, no taskbar button) lives in <see cref="ScrapeBrowser"/>; this class is
/// the Newegg-specific part:
///
/// - category pages (<see cref="FetchCategoryAsync"/>) - the listing grid;
/// - product pages (<see cref="FetchProductAsync"/>) - the full specification
///   table (side panel, fans included, motherboard compatibility, radiator and
///   cooler clearance...), which the listing cards do not carry;
/// - the ship-to picker (<see cref="EnsureShipToAsync"/>) - Newegg quotes
///   shipping for the location in its header, so the ZIP from the settings is
///   entered there once per run and the ZIP the site actually shows is recorded
///   with every page read.
///
/// The ship-to control has no stable markup hook (its class names are hashed and
/// change between releases), so the picker is driven by text: find the visible
/// "Ship To" control, click it, type the ZIP into the field that appears, press
/// Apply (or Enter). Every step is reported through the app log, and the ZIP read
/// back from the header is what decides whether it worked.
/// </summary>
public sealed class NeweggScraper
{
    public const string Source = "newegg";

    private static readonly StringComparison O = StringComparison.OrdinalIgnoreCase;

    private readonly ScrapeBrowser _browser;

    public NeweggScraper(ScrapeBrowser browser) => _browser = browser;

    // ---------------------------------------------------------------- pages

    /// <summary>The listing grid is rendered (and no challenge page is in front
    /// of it). Newegg serves its search and category pages as "goods-container"
    /// cards; "item-title" is the hook of the older card layout.</summary>
    public static bool IsListingPage(string html) =>
        !ScrapeBrowser.IsCaptchaWall(html) &&
        (html.Contains("goods-container", O) || html.Contains("item-title", O));

    /// <summary>A product page with its specification block.</summary>
    public static bool IsProductPage(string html) =>
        !ScrapeBrowser.IsCaptchaWall(html) &&
        (html.Contains("product-specs", O) ||
         html.Contains("Specifications", O) ||
         html.Contains("specification", O));

    public async Task<ScrapeResult> FetchCategoryAsync(string url, string label, int maxPages, CancellationToken ct)
    {
        var result = new ScrapeResult { Source = Source };
        for (var pageNo = 1; pageNo <= Math.Max(1, maxPages); pageNo++)
        {
            ct.ThrowIfCancellationRequested();
            var pageUrl = pageNo == 1 ? url : AppendPage(url, pageNo);
            _browser.SetActivity($"{label} - page {pageNo}");
            // A later page that meets a check is not worth four attempts: the
            // first page already delivered the search's cheapest results, and a
            // long wait on page 2 is the stall the owner reported. One try.
            var fetch = await _browser.FetchAsync(pageUrl, IsListingPage, ct, attempts: pageNo == 1 ? 4 : 1);
            if (!fetch.Ok)
            {
                // A check nobody cleared, or a refusal: the rest of this search
                // would meet the same page, so the search ends here and the
                // service pauses the store. A later page that fails after an
                // earlier page delivered is a partial search, not a store block.
                result.Blocked = result.PagesFetched == 0 && (fetch.Blocked || IsChallengeError(fetch.Error));
                result.BlockedKind = fetch.Kind;
                result.Errors.Add($"Newegg {label} page {pageNo}: {fetch.Error}");
                break;
            }
            var listings = ParseCategory(fetch.Html!);
            if (listings.Count == 0)
            {
                // The results page is there and holds no product cards: the store
                // has nothing for this search. That is an answer, not a fault.
                if (result.PagesFetched == 0) result.NoResults = true;
                break;
            }
            result.Listings.AddRange(listings);
            result.PagesFetched++;
        }
        return result;
    }

    private static bool IsChallengeError(string? error) =>
        !string.IsNullOrEmpty(error) && error.Contains("security challenge", O);

    /// <summary>Loads one product page and reads its specification table and
    /// shipping options. Null when the page could not be read.</summary>
    public async Task<NeweggProductInfo?> FetchProductAsync(string productUrl, CancellationToken ct)
    {
        var fetch = await _browser.FetchAsync(productUrl, IsProductPage, ct, attempts: 2, settleMs: 1200,
            pauseMs: ScrapeBrowser.ProductPauseMs);
        if (!fetch.Ok) return null;
        var text = fetch.Text ?? "";
        return new NeweggProductInfo
        {
            Specs = ParseProductSpecs(fetch.Html!, text),
            Shipping = ParseProductShipping(text),
            ShipToZip = ParseShipToZip(text),
        };
    }

    // ---------------------------------------------------------------- ship-to

    private const string BodyTextJs = "() => document.body ? document.body.innerText : ''";

    /// <summary>
    /// Makes Newegg quote shipping for <paramref name="zip"/>. The current page
    /// (any Newegg page) is used: its header shows the ship-to location; when the
    /// ZIP differs, the picker is opened and the ZIP entered. Returns the ZIP the
    /// header shows afterwards - null when Newegg shows no ZIP at all.
    /// </summary>
    public async Task<string?> EnsureShipToAsync(string? zip, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(zip)) return null;
        zip = zip.Trim();
        return await _browser.UsePageAsync<string?>(async page =>
        {
            var shown = ParseShipToZip(await ReadTextAsync(page));
            if (SameZip(shown, zip)) return shown;
            Log.Info($"[newegg] ship-to: header shows {(shown ?? "no ZIP")}, setting {zip}.");
            // Two tries: the "Ship To" control, then any "Deliver to / Shipping to"
            // wording (Newegg renames the control between site releases).
            for (var strategy = 0; strategy <= 1 && !SameZip(shown, zip); strategy++)
            {
                try
                {
                    var steps = await page.EvaluateAsync<string[]>(ShipToJs,
                        new Dictionary<string, object> { ["zip"] = zip, ["strategy"] = strategy });
                    foreach (var step in steps) Log.Info("[newegg] ship-to: " + step);
                }
                catch (Exception ex)
                {
                    Log.Warn("[newegg] ship-to: the picker could not be driven: " + ex.Message);
                }
                await page.WaitForTimeoutAsync(3000);
                shown = ParseShipToZip(await ReadTextAsync(page));
            }
            if (SameZip(shown, zip)) Log.Info($"[newegg] ship-to: set to {zip}.");
            else Log.Warn($"[newegg] ship-to: could not set {zip}; Newegg still shows " +
                          $"{shown ?? "no ZIP"} - shipping is quoted for that location.");
            return shown;
        }, ct);
    }

    private static Task<string> ReadTextAsync(Microsoft.Playwright.IPage page)
    {
        try { return page.EvaluateAsync<string>(BodyTextJs); }
        catch (Exception) { return Task.FromResult(""); }
    }

    private static bool SameZip(string? shown, string wanted) =>
        !string.IsNullOrEmpty(shown) && shown.StartsWith(wanted, O);

    private const string ShipToJs = @"
async ({ zip, strategy }) => {
  const log = [];
  const norm = s => (s || '').replace(/\s+/g, ' ').trim();
  const visible = el => {
    if (!el || !el.getBoundingClientRect) return false;
    const r = el.getBoundingClientRect();
    const cs = getComputedStyle(el);
    return r.width > 2 && r.height > 2 && cs.visibility !== 'hidden' && cs.display !== 'none';
  };
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const click = el => {
    el.scrollIntoView({ block: 'center' });
    for (const type of ['mousemove', 'mousedown', 'mouseup'])
      el.dispatchEvent(new MouseEvent(type, { bubbles: true, cancelable: true, view: window }));
    el.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, view: window }));
  };
  const pattern = strategy === 0
    ? /^\s*(?:ship\s*to|select\s+address|choose\s+your\s+location)\b/i
    : /^\s*(deliver(?:y)?\s*to|shipping\s*to|location)\b/i;
  const candidates = [...document.querySelectorAll('a, button, div, span, li, p, label')]
    .filter(el => visible(el) && pattern.test(norm(el.textContent)) && norm(el.textContent).length < 90)
    .sort((a, b) => norm(a.textContent).length - norm(b.textContent).length);
  const trigger = candidates[0];
  if (!trigger) { log.push('no ""Ship To"" control found on the page'); return log; }
  log.push('opened: ' + norm(trigger.textContent).slice(0, 50));
  click(trigger);
  await sleep(1500);
  const fields = [...document.querySelectorAll('input')]
    .filter(visible)
    .filter(i => !/hidden|checkbox|radio|password|search|submit|button/.test(i.type));
  let input = fields.find(i => /zip/i.test([i.id, i.name, i.placeholder, i.getAttribute('aria-label'), i.className].join(' ')));
  if (!input) input = fields.find(i => i.maxLength === 5 || i.maxLength === 10 || /number|tel/.test(i.type));
  if (!input) input = fields[fields.length - 1];
  if (!input) { log.push('no ZIP field appeared'); return log; }
  input.focus();
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value');
  if (setter && setter.set) setter.set.call(input, zip); else input.value = zip;
  input.dispatchEvent(new Event('input', { bubbles: true }));
  input.dispatchEvent(new Event('change', { bubbles: true }));
  log.push('typed the ZIP into ' + (input.id || input.name || input.placeholder || 'the ZIP field'));
  for (const type of ['keydown', 'keypress', 'keyup'])
    input.dispatchEvent(new KeyboardEvent(type, { key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true }));
  await sleep(1200);
  const buttons = [...document.querySelectorAll('button, a, input[type=button], input[type=submit], [role=button]')]
    .filter(visible)
    .filter(b => /^\s*(apply|submit|confirm|ok|go|save|update|set)\b/i.test(norm(b.textContent) || b.value || ''));
  if (buttons.length) {
    click(buttons[buttons.length - 1]);
    log.push('pressed ' + norm(buttons[buttons.length - 1].textContent || buttons[buttons.length - 1].value));
  }
  await sleep(1500);
  return log;
}";

    /// <summary>The ZIP in Newegg's "Ship To: New York 10001" header line.</summary>
    public static string? ParseShipToZip(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Regex.Match(text, @"(?:ship\s*to|deliver\s*to|shipping\s*to)\s*[:\-]?\s*([^\n]{0,60})",
            RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var z = Regex.Match(m.Groups[1].Value, @"\b(\d{5})(?:-\d{4})?\b");
        return z.Success ? z.Groups[1].Value : null;
    }

    // ---------------------------------------------------------------- category cards

    private static string AppendPage(string url, int pageNo)
    {
        var sep = url.Contains('?') ? "&" : "?";
        return $"{url}{sep}Page={pageNo}";
    }

    /// <summary>Parses Newegg listing cards. The search and category pages
    /// render each product as a "goods-container" card (v7.6; read by
    /// <see cref="ParseGoods"/>): a title link, a feature list, a price block
    /// and a delivery line. The older "item-cell" card layout is still read as
    /// a fallback.</summary>
    public static List<ScrapedListing> ParseCategory(string html)
    {
        var list = new List<ScrapedListing>();
        if (string.IsNullOrWhiteSpace(html)) return list;
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var goods = doc.DocumentNode.SelectNodes("//div[contains(@class,'goods-container')]");
        if (goods != null)
            foreach (var card in goods)
            {
                var g = ParseGoods(card);
                if (g != null) list.Add(g);
            }
        if (list.Count == 0)
        {
            var cells = doc.DocumentNode.SelectNodes("//div[contains(@class,'item-cell')]");
            if (cells != null && cells.Count > 0)
            {
                foreach (var cell in cells)
                {
                    var l = ParseCell(cell);
                    if (l != null) list.Add(l);
                }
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

    /// <summary>
    /// One "goods-container" card. The showcase tiles above the grid carry a
    /// title but no price; a card without a price is skipped. The feature list
    /// under the title ("850 W", "Full Modular", "Model #: ...") is kept as the
    /// card's features: a fact the title leaves out ("Maximum Power: 850 W" on
    /// a card whose title names no wattage) is read from there.
    /// </summary>
    private static ScrapedListing? ParseGoods(HtmlNode card)
    {
        var titleNode = card.SelectSingleNode(".//a[contains(@class,'goods-title')]");
        var title = Clean(titleNode?.GetAttributeValue("title", ""));
        if (title.Length == 0) title = Clean(titleNode?.InnerText);
        if (title.Length < 4) return null;
        var href = titleNode?.GetAttributeValue("href", "") ?? "";
        if (href.Length == 0)
            href = card.SelectSingleNode(".//a[contains(@class,'goods-img')]")?.GetAttributeValue("href", "") ?? "";

        var price = ParsePrice(card.SelectSingleNode(".//*[contains(@class,'goods-price-current')]")?.InnerText);
        if (price <= 0) return null;

        var text = Clean(card.InnerText);
        if (text.Contains("sold out", O) || text.Contains("out of stock", O)) return null;

        var specs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var features = new List<string>();
        foreach (var li in card.SelectNodes(".//ul[contains(@class,'goods-features')]/li") ?? Enumerable.Empty<HtmlNode>())
        {
            var t = Clean(li.InnerText);
            if (t.Length == 0) continue;
            var model = Regex.Match(t, @"^Model\s*#\s*:\s*(.+)$", RegexOptions.IgnoreCase);
            if (model.Success)
            {
                specs["model"] = model.Groups[1].Value.Trim();
                continue;
            }
            if (t.Length <= 120) features.Add(t);
        }
        if (features.Count > 0) specs["features"] = string.Join(" | ", features);

        var brand = Clean(card.SelectSingleNode(".//a[contains(@class,'goods-brand')]/img")?.GetAttributeValue("title", ""));
        if (brand.Length > 0) specs["brand"] = brand;

        var was = ParsePrice(card.SelectSingleNode(".//*[contains(@class,'goods-price-was')]")?.InnerText);
        if (was > 0) specs["was_price"] = was.ToString("0.##", CultureInfo.InvariantCulture);

        var delivery = Clean(card.SelectSingleNode(".//*[contains(@class,'product-delivery-title')]")?.InnerText);
        var from = Regex.Match(delivery, @"\bfrom\s+([A-Za-z][A-Za-z .]{1,40})$", RegexOptions.IgnoreCase);
        if (from.Success) specs["ships_from"] = from.Groups[1].Value.Trim();
        var shipping = delivery.Length > 0 ? ParseShipping(delivery) : null;

        var seller = Clean(card.SelectSingleNode(".//*[contains(@class,'goods-sold-by')]//strong")?.InnerText);
        var ratings = Regex.Match(Clean(card.SelectSingleNode(".//*[contains(@class,'goods-rating-num')]")?.InnerText), @"\d+").Value;
        if (ratings.Length > 0) specs["ratings"] = ratings;
        var options = Clean(card.SelectSingleNode(".//*[contains(@class,'goods-more-options')]")?.InnerText);
        if (options.Length is > 0 and <= 120) specs["options"] = options;
        var promo = Regex.Match(text,
            @"\+\s*\$\s*[\d.]+\s*off\s*w/\s*promo code\s*[A-Za-z0-9]+(?:[,.]?\s*(?:limited time offer|limited offer|ends\s*[\d/]+))*",
            RegexOptions.IgnoreCase);
        if (promo.Success) specs["promo"] = promo.Value.Trim();
        if (text.Contains("sponsored", O)) specs["sponsored"] = "yes";

        var image = card.SelectSingleNode(".//a[contains(@class,'goods-img')]//img")?.GetAttributeValue("src", "")
                    ?? card.SelectSingleNode(".//img")?.GetAttributeValue("src", "") ?? "";
        var lowerTitle = title.ToLowerInvariant();
        var condition = lowerTitle.Contains("open box") || Clean(titleNode?.InnerText).Contains("open box", O) ? "Open Box"
            : lowerTitle.Contains("refurbished") || lowerTitle.Contains("recertified") ? "Refurbished"
            : "New";
        var itemId = Regex.Match(href, @"N82E\d+").Value;
        if (itemId.Length == 0) itemId = Regex.Match(href, @"/p/([^/?]+)").Groups[1].Value;
        if (itemId.Length == 0) itemId = card.GetAttributeValue("data-itemnumber", "");
        var url = href.Length > 0 ? href.Split('?')[0] : "";
        if (itemId.Length > 0 && url.Length == 0) url = "https://www.newegg.com/p/" + itemId;

        return new ScrapedListing
        {
            Source = Source,
            SourceItemId = itemId,
            ItemId = Source + ":" + itemId,
            Title = title,
            Url = url,
            ImageUrl = image,
            Price = price,
            Shipping = shipping,
            Currency = "USD",
            Condition = condition,
            Seller = seller.Length > 0 ? seller : "Newegg",
            Brand = brand,
            Category = Source,
            Specs = specs,
        };
    }

    private static ScrapedListing? ParseCell(HtmlNode cell)
    {
        if (cell == null) return null;
        var titleNode = cell.SelectSingleNode(".//a[contains(@class,'item-title')]");
        var title = Clean(titleNode?.InnerText);
        var url = titleNode?.GetAttributeValue("href", "") ?? "";
        if (title.Length == 0) return null;
        var cellText = Clean(cell.InnerText);
        if (cellText.Contains("out of stock", O) || cellText.Contains("sold out", O))
            return null;

        var priceNode = cell.SelectSingleNode(".//li[contains(@class,'price-current')]");
        var price = ParsePrice(priceNode?.InnerText);
        if (price <= 0) return null;

        var shipNode = cell.SelectSingleNode(".//li[contains(@class,'price-ship')]");
        var shipText = Clean(shipNode?.InnerText);
        var shipping = ParseShipping(shipText);

        var specs = ParseCellFeatures(cell);
        var brand = specs.GetValueOrDefault("brand", "");

        var image = cell.SelectSingleNode(".//a[contains(@class,'item-img')]//img")?.GetAttributeValue("src", "")
                    ?? cell.SelectSingleNode(".//img")?.GetAttributeValue("src", "") ?? "";
        var lowerTitle = title.ToLowerInvariant();
        var condition = lowerTitle.Contains("open box") ? "Open Box"
            : lowerTitle.Contains("refurbished") || lowerTitle.Contains("recertified") ? "Refurbished"
            : "New";
        var itemId = Regex.Match(url, @"N82E\d+").Value;
        if (itemId.Length == 0) itemId = Regex.Match(url, @"/p/([^/?]+)").Groups[1].Value;
        if (itemId.Length == 0) itemId = specs.GetValueOrDefault("item #", "");

        var seller = specs.GetValueOrDefault("seller", "");
        return new ScrapedListing
        {
            Source = Source,
            SourceItemId = itemId,
            ItemId = Source + ":" + itemId,
            Title = title,
            Url = url,
            ImageUrl = image,
            Price = price,
            Shipping = shipping,
            Currency = "USD",
            Condition = condition,
            Seller = seller.Length > 0 ? seller : "Newegg",
            Brand = brand,
            Category = Source,
            Specs = specs,
        };
    }

    /// <summary>
    /// The card's `item-features` list ("Brand:", "CPU Socket Type:", "Model #:",
    /// "Item #:"...), plus the other card facts worth keeping: the rating count,
    /// the previous price, the promo text, marketplace sellers and the "more
    /// options from" price range. Pairs are read from their own list items so a
    /// value can never bleed into the next label.
    /// </summary>
    private static Dictionary<string, string> ParseCellFeatures(HtmlNode cell)
    {
        var specs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var li in cell.SelectNodes(".//ul[contains(@class,'item-features')]/li") ?? Enumerable.Empty<HtmlNode>())
        {
            var labelNode = li.SelectSingleNode("./strong");
            var label = Clean(labelNode?.InnerText).TrimEnd(':').ToLowerInvariant();
            if (label.Length == 0) continue;
            // The value is everything after the label node.
            var value = Clean(li.InnerText);
            if (value.StartsWith(label, StringComparison.OrdinalIgnoreCase))
                value = value[label.Length..];
            value = value.TrimStart(':', ' ');
            if (value.Length is > 0 and <= 300) specs[label] = value;
        }
        // Fallback for a card layout without the list: the text nodes of the
        // info block, joined with newlines so labels stay on their own line.
        if (specs.Count == 0)
        {
            var infoNodes = cell.SelectNodes(".//div[contains(@class,'item-info')]//text()");
            var infoRaw = infoNodes == null ? "" : string.Join("\n", infoNodes.Select(n => n.InnerText));
            specs = ParseInfo(infoRaw);
        }

        var ratings = cell.SelectSingleNode(".//span[contains(@class,'item-rating-num')]");
        if (ratings != null)
        {
            var n = Regex.Match(ratings.InnerText, @"\d+").Value;
            if (n.Length > 0) specs["ratings"] = n;
        }
        var was = cell.SelectSingleNode(".//span[contains(@class,'price-was-data')]");
        var wasPrice = was == null ? 0 : ParsePrice(was.InnerText);
        if (wasPrice > 0) specs["was_price"] = wasPrice.ToString("0.##", CultureInfo.InvariantCulture);
        var promoText = Clean(cell.SelectSingleNode(".//p[contains(@class,'item-promo')]")?.InnerText);
        if (promoText.Length is > 0 and <= 200) specs["promo"] = promoText;
        var optionsText = Clean(cell.SelectSingleNode(".//li[contains(@class,'item-msg')]")?.InnerText);
        if (optionsText.Length is > 0 and <= 120) specs["options"] = optionsText;

        // Marketplace cards say who sells and ships the item.
        var m = Regex.Match(Clean(cell.InnerText), @"Sold\s*(?:and|&)?\s*Shipped\s*by\s*:?\s*([^\n]{2,60})", RegexOptions.IgnoreCase);
        if (m.Success) specs["seller"] = m.Groups[1].Value.Trim();

        specs.TryGetValue("brand", out var brand);
        if (string.IsNullOrEmpty(brand))
        {
            var brandAlt = cell.SelectSingleNode(".//a[contains(@class,'item-brand')]/img")?.GetAttributeValue("title", "");
            if (!string.IsNullOrWhiteSpace(brandAlt)) specs["brand"] = brandAlt.Trim();
        }
        return specs;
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

    // ---------------------------------------------------------------- product page

    /// <summary>Specification labels whose value answers a question the listing
    /// needs (is it a window case, how many fans, which boards fit). The product
    /// table is read by structure first; these labels are the text fallback for a
    /// page whose table markup changed.</summary>
    private static readonly string[] SpecLabels =
    {
        "Brand", "Model", "Type", "Color", "Usage", "Case Usage", "With Power Supply",
        "Motherboard Compatibility", "Side Panel Window", "Side Panel", "Tempered Glass Panel",
        "Number of Front Fans", "Number of Rear Fans", "Number of Top Fans", "Number of Bottom Fans",
        "Fan Sizes", "Fans Included", "Number of Fans", "Front Fans", "Rear Fans",
        "Radiator Options", "Radiator Support", "Maximum GPU Length", "CPU Cooler Height",
        "Form Factor", "Dimensions", "Internal Drive Bays", "Expansion Slots", "Dust Filters",
        "Water-Cooling Ready", "CPU Socket Type", "Chipset", "Memory Slots", "Max Memory Supported",
        "Wireless Networking", "Interface", "Speed", "Connector", "Type of Synchronization",
        "Fan Size", "Air Flow", "Noise Level", "PWM", "LED", "Color of LED", "Fan Controller",
        "Thermal Material", "Thermal Conductivity", "Content", "Net Weight", "Volume",
    };

    /// <summary>
    /// The specification table of a product page: Newegg groups rows under a
    /// caption ("Model", "Details"...), each row a label cell and a value cell.
    /// Keys are the labels, lower-cased; the group is kept only as a prefix when
    /// the same label appears in two groups with different values.
    /// </summary>
    public static Dictionary<string, string> ParseProductSpecs(string html, string? pageText = null)
    {
        var specs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var doc = new HtmlDocument();
        doc.LoadHtml(html ?? "");

        // v7.6: only the specification tables of the product itself. The page
        // also carries a comparison table (and an order-cutoff table); reading
        // every table mixed five competitors' brands and models into one product.
        var tables = doc.DocumentNode.SelectNodes("//div[contains(@class,'tab-pane')]//table[contains(@class,'table-horizontal')]")
                     ?? doc.DocumentNode.SelectNodes("//table[not(ancestor::div[contains(@class,'table-comparison')])]");
        foreach (var table in tables ?? Enumerable.Empty<HtmlNode>())
        {
            var caption = Clean(table.SelectSingleNode("./caption")?.InnerText);
            foreach (var row in table.SelectNodes(".//tr") ?? Enumerable.Empty<HtmlNode>())
            {
                var cells = row.SelectNodes("./th|./td")?.ToList();
                if (cells == null || cells.Count < 2) continue;
                var key = Clean(cells[0].InnerText).TrimEnd(':');
                var value = Clean(string.Join(" ", cells.Skip(1).Select(c => Clean(c.InnerText)))).Trim();
                if (key.Length is 0 or > 60 || value.Length is 0 or > 300) continue;
                var full = caption.Length > 0 && caption.Length <= 40 && !key.StartsWith(caption, O)
                    ? caption + " " + key
                    : key;
                if (!specs.TryAdd(full.ToLowerInvariant(), value) && specs.TryGetValue(full.ToLowerInvariant(), out var seen) && seen != value)
                    specs[full.ToLowerInvariant()] = seen + " | " + value;
            }
        }

        // Text fallback: the same labels scanned from the rendered page text,
        // line by line ("Side Panel Window: Tempered Glass"). Only the part of
        // the page above the review/comparison section is read - the comparison
        // table repeats every competitor's values under the same labels.
        if (pageText != null && specs.Count == 0)
        {
            var cut = pageText;
            foreach (var stop in new[] { "Customer Reviews", "Sold By", "Products Currently viewing" })
            {
                var idx = cut.IndexOf(stop, StringComparison.OrdinalIgnoreCase);
                if (idx > 0) cut = cut[..idx];
            }
            foreach (var line in cut.Split('\n'))
            {
                var l = line.Trim();
                if (l.Length is 0 or > 200) continue;
                foreach (var label in SpecLabels)
                {
                    if (!l.StartsWith(label, O)) continue;
                    var rest = l[label.Length..];
                    if (!rest.StartsWith(":")) continue;
                    var value = rest.TrimStart(':', ' ');
                    if (value.Length is > 0 and <= 300) specs.TryAdd(label.ToLowerInvariant(), value);
                    break;
                }
            }
        }
        return specs;
    }

    /// <summary>
    /// The shipping Newegg quotes on a product page: the cheapest line that
    /// names a price ("Standard Shipping $5.99", "Free Shipping"). A page that
    /// shows none (sold out, or shipping calculated at checkout) yields null.
    /// </summary>
    public static decimal? ParseProductShipping(string? pageText)
    {
        if (string.IsNullOrWhiteSpace(pageText)) return null;
        decimal? best = null;
        foreach (var raw in pageText.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length is 0 or > 160) continue;
            if (!Regex.IsMatch(line, @"^\s*(?:standard\s+|expedited\s+|free\s+|next[-\s]day\s+|rush\s+|economy\s+|super\s+eagle\s+)?shipping\b", RegexOptions.IgnoreCase) &&
                !Regex.IsMatch(line, @"^\s*(?:delivery|ship)\s*:", RegexOptions.IgnoreCase))
                continue;
            var cost = ParseShipping(line);
            if (cost is null) continue;
            if (best is null || cost < best) best = cost;
        }
        return best;
    }

    // ---------------------------------------------------------------- primitives

    public static decimal ParsePrice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var m = Regex.Match(text, @"\$\s*([\d,]+(?:\s*\.\s*\d{1,2})?)");
        if (!m.Success) return 0;
        var digits = Regex.Replace(m.Groups[1].Value, @"[,\s]", "");
        return decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    /// <summary>"Free Shipping" - 0; "$ 5.99 Shipping" - 5.99; no price - null.</summary>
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

    /// <summary>Whitespace collapsed and HTML entities decoded (a "title"
    /// attribute is read by HtmlAgilityPack as written, "&amp;" included).</summary>
    private static string Clean(string? text) =>
        Regex.Replace(System.Net.WebUtility.HtmlDecode(text ?? ""), @"\s+", " ").Trim();
}
