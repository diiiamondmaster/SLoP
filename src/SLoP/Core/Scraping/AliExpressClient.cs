using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core.Scraping;

/// <summary>
/// v7.4: the AliExpress affiliate client. AliExpress's HTML site greets every
/// datacenter request with a slider CAPTCHA, so the only free, stable, structured
/// route is the official Affiliate API: <c>aliexpress.affiliate.product.query</c>
/// returns titles, sale prices, product URLs, images, shop names and product ids.
/// It needs a free AliExpress affiliate account (app key, app secret, tracking id)
/// - one-time setup, no per-scan user action.
///
/// The request signature is the documented HMAC-MD5 over the sorted key/value
/// pairs, wrapped with the app secret on both sides, upper-case hex.
/// </summary>
public sealed class AliExpressClient
{
    private const string Endpoint = "https://api-sg.aliexpress.com/sync";
    private readonly HttpClient _http;
    private readonly string _appKey;
    private readonly string _appSecret;
    private readonly string _trackingId;

    public AliExpressClient(string appKey, string appSecret, string trackingId, HttpClient? http = null)
    {
        _appKey = (appKey ?? "").Trim();
        _appSecret = (appSecret ?? "").Trim();
        _trackingId = (trackingId ?? "").Trim();
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
    }

    public bool IsConfigured =>
        _appKey.Length > 0 && _appSecret.Length > 0 && _trackingId.Length > 0;

    public async Task<ScrapeResult> SearchAsync(string keywords, int page = 1, int pageSize = 50,
        CancellationToken ct = default)
    {
        var result = new ScrapeResult { Source = "aliexpress" };
        if (!IsConfigured)
        {
            result.Errors.Add("AliExpress affiliate credentials are not set (app key, app secret, tracking id).");
            return result;
        }

        var parameters = new Dictionary<string, string>
        {
            ["app_key"] = _appKey,
            ["method"] = "aliexpress.affiliate.product.query",
            ["timestamp"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["sign_method"] = "md5",
            ["keywords"] = keywords,
            ["page_no"] = page.ToString(CultureInfo.InvariantCulture),
            ["page_size"] = pageSize.ToString(CultureInfo.InvariantCulture),
            ["target_currency"] = "USD",
            ["target_language"] = "EN",
            ["tracking_id"] = _trackingId,
            ["format"] = "json",
        };
        parameters["sign"] = Sign(parameters, _appSecret);

        using var content = new FormUrlEncodedContent(parameters);
        using var response = await _http.PostAsync(Endpoint, content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            result.Errors.Add($"AliExpress affiliate API returned HTTP {(int)response.StatusCode}.");
            return result;
        }

        ParseResponse(body, result);
        return result;
    }

    /// <summary>The documented signature: sort by key, concatenate key+value,
    /// wrap with the app secret on both sides, HMAC-MD5, upper-case hex.</summary>
    public static string Sign(IReadOnlyDictionary<string, string> parameters, string appSecret)
    {
        var ordered = parameters.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Where(p => p.Key != "sign")
            .Select(p => p.Key + p.Value);
        var text = appSecret + string.Concat(ordered) + appSecret;
        using var hmac = new HMACMD5(Encoding.UTF8.GetBytes(appSecret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash);
    }

    private static void ParseResponse(string body, ScrapeResult result)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("aliexpress_affiliate_product_query_response", out var root))
            {
                result.Errors.Add("AliExpress response did not contain a product query result.");
                return;
            }
            if (root.TryGetProperty("result", out var r))
            {
                if (r.TryGetProperty("products", out var products))
                {
                    var array = products.TryGetProperty("product", out var p) ? p : default;
                    if (array.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in array.EnumerateArray())
                        {
                            var l = new ScrapedListing
                            {
                                Source = "aliexpress",
                                SourceItemId = Str(item, "product_id"),
                                ItemId = "aliexpress:" + Str(item, "product_id"),
                                Title = Str(item, "product_title"),
                                Url = Str(item, "product_detail_url"),
                                ImageUrl = Str(item, "image_url"),
                                Seller = Str(item, "shop_name"),
                                Condition = "New",
                                Category = "aliexpress",
                                Currency = "USD",
                            };
                            l.Price = Num(item, "target_sale_price");
                            if (l.Price <= 0) l.Price = Num(item, "sale_price");
                            if (l.Price > 0 && l.Title.Length > 0)
                                result.Listings.Add(l);
                        }
                    }
                }
            }
            if (result.Listings.Count == 0)
                result.Errors.Add("AliExpress returned no products for this query.");
        }
        catch (Exception ex)
        {
            result.Errors.Add("Could not parse the AliExpress response: " + ex.Message);
        }
    }

    private static string Str(JsonElement item, string name) =>
        item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static decimal Num(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return d;
        return decimal.TryParse(v.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var s) ? s : 0;
    }
}
