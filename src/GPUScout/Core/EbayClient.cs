using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace GPUScout.Core;

public sealed class EbayApiException : Exception
{
    public int HttpStatus { get; }
    public string? ErrorCode { get; }
    public EbayApiException(int status, string message, string? code = null)
        : base(message) { HttpStatus = status; ErrorCode = code; }
}

/// <summary>
/// Thin client for the eBay Browse API (item_summary/search) using the OAuth 2.0
/// client-credentials grant. App ID = OAuth client id, Cert ID = client secret.
/// </summary>
public sealed class EbayClient : IDisposable
{
    public const string DefaultBaseUrl = "https://api.ebay.com";
    private const string Scope = "https://api.ebay.com/oauth/api_scope";
    /// <summary>Used + Used-grade conditions. 7000 (for parts) is intentionally excluded.</summary>
    private const string UsedConditionIds = "{3000|4000|5000|6000}";
    private const string UsedConditionIdsFallback = "{3000}";

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly object _tokenLock = new();
    private string? _token;
    private DateTime _tokenExpiryUtc;

    /// <summary>Total API calls made by this client (for the quota indicator).</summary>
    public long ApiCallCount;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public EbayClient(string appId, string certId, string baseUrl = DefaultBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(certId))
            throw new ArgumentException("eBay App ID and Cert ID are required.");
        _baseUrl = (baseUrl ?? DefaultBaseUrl).TrimEnd('/');
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        // Basic auth for the token endpoint
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(appId)}:{Uri.EscapeDataString(certId)}"));
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", basic);
    }

    public void Dispose() => _http.Dispose();

    // ---------------- OAuth ----------------

    private async Task<string> GetTokenAsync(CancellationToken ct)
    {
        lock (_tokenLock)
        {
            if (_token != null && DateTime.UtcNow < _tokenExpiryUtc) return _token;
        }
        var body = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["scope"] = Scope,
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/identity/v1/oauth2/token")
        {
            Content = new FormUrlEncodedContent(body),
        };
        Interlocked.Increment(ref ApiCallCount);
        using var resp = await _http.SendAsync(req, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var msg = TryReadError(json, out var code) ? code.message : json;
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                throw new EbayApiException(401, "eBay rejected the App ID / Cert ID (401 Unauthorized). Double-check the keys in Settings.", msg);
            throw new EbayApiException((int)resp.StatusCode, $"eBay token request failed: {(int)resp.StatusCode} {msg}");
        }
        var tok = JsonSerializer.Deserialize<TokenResponse>(json, JsonOpts)
            ?? throw new EbayApiException(0, "Could not parse eBay token response.");
        if (string.IsNullOrEmpty(tok.AccessToken))
            throw new EbayApiException(0, "eBay token response contained no access token.");
        lock (_tokenLock)
        {
            _token = tok.AccessToken;
            _tokenExpiryUtc = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(60, tok.ExpiresIn - 300));
        }
        return tok.AccessToken;
    }

    /// <summary>Validates the credentials by fetching a token. Throws EbayApiException with a friendly message.</summary>
    public async Task TestConnectionAsync(CancellationToken ct = default)
    {
        await GetTokenAsync(ct);
    }

    // ---------------- Search ----------------

    /// <summary>
    /// Searches used Buy-It-Now listings for a query, sorted by price+shipping ascending,
    /// limited to the buyer's country/zip for shipping-cost accuracy.
    /// </summary>
    public async Task<List<ListingCandidate>> SearchAsync(string query, decimal? minPriceUsd, string zipCode,
        string? itemLocationCountry = null, int limit = 100, int offset = 0, CancellationToken ct = default)
    {
        var token = await GetTokenAsync(ct);

        var filters = new List<string>
        {
            $"conditionIds:{UsedConditionIds}",
            "buyingOptions:{FIXED_PRICE}",
        };
        if (minPriceUsd is > 0)
        {
            filters.Add($"price:[{Math.Floor(minPriceUsd.Value)}]");
            filters.Add("priceCurrency:USD");
        }
        if (!string.IsNullOrEmpty(itemLocationCountry))
            filters.Add($"itemLocationCountry:{itemLocationCountry}");

        var results = await SearchWithFilterAsync(query, string.Join(",", filters), token, zipCode, limit, offset, ct);
        if (results is null) // 400 with the extended used-condition ids: retry with the classic Used id
        {
            filters[0] = $"conditionIds:{UsedConditionIdsFallback}";
            results = await SearchWithFilterAsync(query, string.Join(",", filters), token, zipCode, limit, offset, ct)
                      ?? throw new EbayApiException(400, "eBay rejected the search filter (HTTP 400).");
        }
        return results;
    }

    private async Task<List<ListingCandidate>?> SearchWithFilterAsync(string query, string filter, string token,
        string zip, int limit, int offset, CancellationToken ct)
    {
        var url = new StringBuilder($"{_baseUrl}/buy/browse/v1/item_summary/search?");
        url.Append("q=").Append(Uri.EscapeDataString(query));
        url.Append("&filter=").Append(Uri.EscapeDataString(filter));
        url.Append("&sort=price");
        url.Append("&limit=").Append(Math.Clamp(limit, 1, 200));
        url.Append("&offset=").Append(Math.Max(0, offset));

        Exception? lastError = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(attempt * 2.5), ct);
                using var req = new HttpRequestMessage(HttpMethod.Get, url.ToString());
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Add("X-EBAY-C-MARKETPLACE-ID", "EBAY_US");
                // Buyer location: makes sort=price rank by price+shipping to the user's zip.
                req.Headers.Add("X-EBAY-C-ENDUSERCTX", $"contextualLocation=country=US,zip={SanitizeZip(zip)}");
                Interlocked.Increment(ref ApiCallCount);
                using var resp = await _http.SendAsync(req, ct);
                var json = await resp.Content.ReadAsStringAsync(ct);
                if (resp.IsSuccessStatusCode)
                {
                    return ParseSummaries(json);
                }
                if ((int)resp.StatusCode == 400)
                {
                    // Bad filter combination (e.g. condition ids unsupported) - signal fallback.
                    return null;
                }
                if ((int)resp.StatusCode == 401)
                {
                    lock (_tokenLock) { _token = null; } // force re-auth next call
                    throw new EbayApiException(401, "eBay session token expired or invalid (401).");
                }
                if ((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500)
                {
                    lastError = new EbayApiException((int)resp.StatusCode, $"eBay rate limit / server error ({(int)resp.StatusCode}); retrying.");
                    continue;
                }
                var msg = TryReadError(json, out var e) ? e.message : Truncate(json, 300);
                throw new EbayApiException((int)resp.StatusCode, $"eBay search failed ({(int)resp.StatusCode}): {msg}");
            }
            catch (EbayApiException) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lastError = ex; // network hiccup - retry
            }
        }
        throw lastError ?? new EbayApiException(0, "eBay search failed after retries.");
    }

    private static string SanitizeZip(string zip)
    {
        if (string.IsNullOrWhiteSpace(zip)) return "10001";
        var z = new string(zip.Trim().TakeWhile(char.IsLetterOrDigit).ToArray());
        return z.Length >= 3 ? z : "10001";
    }

    private static List<ListingCandidate> ParseSummaries(string json)
    {
        var doc = JsonSerializer.Deserialize<SearchResponse>(json, JsonOpts);
        var list = new List<ListingCandidate>();
        if (doc?.ItemSummaries == null) return list;
        foreach (var s in doc.ItemSummaries)
        {
            if (s?.ItemId is null || s.Title is null) continue;
            decimal? ship = null;
            var so = s.ShippingOptions?.FirstOrDefault(o => o?.ShippingCost?.Value != null);
            if (so?.ShippingCost is { } sc)
                ship = sc.Value;
            list.Add(new ListingCandidate
            {
                ItemId = s.ItemId,
                Title = s.Title,
                Url = s.ItemWebUrl ?? $"https://www.ebay.com/itm/{s.ItemId}",
                Price = s.Price?.Value ?? 0m,
                Shipping = ship,
                Currency = s.Price?.Currency ?? "USD",
                Condition = s.Condition?.ConditionDisplayName ?? "",
                ConditionId = s.Condition?.ConditionId ?? "",
                Seller = s.Seller?.Username ?? "",
                ItemEndDate = s.ItemEndDate ?? "",
                PostalCode = s.ItemLocation?.PostalCode ?? "",
                Country = s.ItemLocation?.Country ?? "",
            });
        }
        return list;
    }

    private static bool TryReadError(string json, out (string message, string? code) err)
    {
        err = (Truncate(json, 300), null);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            {
                var first = errors[0];
                var message = first.TryGetProperty("message", out var m) ? m.GetString() : null;
                var code = first.TryGetProperty("errorId", out var c) ? c.GetRawText() : null;
                err = (message ?? json, code);
                return true;
            }
        }
        catch { }
        return false;
    }

    private static string Truncate(string s, int len) => string.IsNullOrEmpty(s) ? "" : (s.Length <= len ? s : s[..len] + "...");

    // ---------------- DTOs ----------------

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")] public string AccessToken { get; set; } = "";
        [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; } = 7200;
        [JsonPropertyName("token_type")] public string TokenType { get; set; } = "";
    }

    private sealed class SearchResponse
    {
        [JsonPropertyName("itemSummaries")] public List<ItemSummaryDto>? ItemSummaries { get; set; }
        [JsonPropertyName("total")] public int? Total { get; set; }
        [JsonPropertyName("next")] public string? Next { get; set; }
    }

    private sealed class ItemSummaryDto
    {
        [JsonPropertyName("itemId")] public string? ItemId { get; set; }
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("itemWebUrl")] public string? ItemWebUrl { get; set; }
        [JsonPropertyName("price")] public AmountDto? Price { get; set; }
        [JsonPropertyName("shippingOptions")] public List<ShippingOptionDto>? ShippingOptions { get; set; }
        [JsonPropertyName("condition")] public ConditionDto? Condition { get; set; }
        [JsonPropertyName("seller")] public SellerDto? Seller { get; set; }
        [JsonPropertyName("itemEndDate")] public string? ItemEndDate { get; set; }
        [JsonPropertyName("itemLocation")] public ItemLocationDto? ItemLocation { get; set; }
    }

    private sealed class AmountDto
    {
        [JsonPropertyName("value")] public decimal Value { get; set; }
        [JsonPropertyName("currency")] public string Currency { get; set; } = "USD";
    }

    private sealed class ShippingOptionDto
    {
        [JsonPropertyName("shippingCost")] public AmountDto? ShippingCost { get; set; }
    }

    private sealed class ConditionDto
    {
        [JsonPropertyName("conditionId")] public string? ConditionId { get; set; }
        [JsonPropertyName("conditionDisplayName")] public string? ConditionDisplayName { get; set; }
    }

    private sealed class SellerDto
    {
        [JsonPropertyName("username")] public string? Username { get; set; }
    }

    private sealed class ItemLocationDto
    {
        [JsonPropertyName("postalCode")] public string? PostalCode { get; set; }
        [JsonPropertyName("country")] public string? Country { get; set; }
    }
}
