using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core;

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
    /// <summary>eBay's own message from the last 400 the search endpoint returned
    /// (kept so the fallback ladder's final failure can say WHY - e.g. error
    /// 12023 "response too large" - instead of a generic "rejected").</summary>
    private string? _lastSearch400Error;

    /// <summary>Total API calls made by this client (for the quota indicator).</summary>
    public long ApiCallCount;

    // v3.1 per-kind counters (today's call anatomy - where the day's quota goes).
    public long SearchCalls, ItemCalls, GroupCalls, TokenCalls, RetriedCalls;

    /// <summary>Optional quota observer: invoked after every eBay HTTP request
    /// (search page, single-item fetch, item-group fetch, token request - retries
    /// included, since eBay counts retried requests against the daily limit too).
    /// The string argument is the call kind ("search"/"item"/"group"/"token").
    /// Set by ScanService/AppServices so usage persists even mid-scan.</summary>
    public Action<string>? ApiCallObserver;

    /// <summary>True once any request came back 429 with eBay errorId 2001 ("the
    /// request limit has been reached for the resource") - the signal that eBay
    /// itself considers the app's daily quota exhausted (the app's own count can
    /// lag behind: every retried/rung request is real quota to eBay).</summary>
    public bool HitDailyLimit429;

    /// <summary>Counts one request toward the quota (and the client's own counter).</summary>
    private void CountApiCall(string kind)
    {
        Interlocked.Increment(ref ApiCallCount);
        switch (kind)
        {
            case "search": SearchCalls++; break;
            case "item": ItemCalls++; break;
            case "group": GroupCalls++; break;
            default: TokenCalls++; break;
        }
        ApiCallObserver?.Invoke(kind);
    }

    // ---------------- request pacing (v3.1) ----------------

    /// <summary>Minimum spacing between any two eBay HTTP requests. Live evidence
    /// (2026-12-03): eBay returns 429 errorId 2001 well below the 5,000/day counter
    /// when calls arrive in bursts, and each 429 that is retried burns real quota.
    /// 600 ms caps the client at ~1.7 calls/sec - slow enough to keep the burst
    /// limiter quiet, fast enough that a compressed scan finishes in minutes.</summary>
    public static TimeSpan MinRequestSpacing { get; set; } = TimeSpan.FromMilliseconds(600);
    private readonly object _paceLock = new();
    private DateTime _nextRequestAllowedUtc;

    /// <summary>Reserves the next request slot and returns the instant the caller
    /// may send. Await the gap (if any) BEFORE issuing the request.</summary>
    private DateTime ReserveRequestSlot()
    {
        lock (_paceLock)
        {
            var now = DateTime.UtcNow;
            var slot = _nextRequestAllowedUtc > now ? _nextRequestAllowedUtc : now;
            _nextRequestAllowedUtc = slot + MinRequestSpacing;
            return slot;
        }
    }

    private async Task PaceAsync(CancellationToken ct)
    {
        var slot = ReserveRequestSlot();
        var now = DateTime.UtcNow;
        if (slot > now)
        {
            try { await Task.Delay(slot - now, ct); }
            catch (OperationCanceledException) { throw; }
        }
    }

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
        await PaceAsync(ct);
        CountApiCall("token");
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
    /// v3.0: one search's complete eBay-side definition - the query (with eBay
    /// keyword operators: OR groups "(a,b,c)", exclusions "-word"/"-(a,b)"),
    /// the category restriction (category_ids=27386 keeps a GPU search inside
    /// Graphics/Video Cards - receivers, LEGO sets and PC2-6400 RAM never come
    /// back at all), optional category exclusions, a condition-id set override
    /// (x79/x99 boards add NEW) and the price floor. Built per target by the
    /// catalogs; see docs/SEARCH_METHODOLOGY.md for the design tables.
    /// </summary>
    public sealed class SearchSpec
    {
        /// <summary>Keywords with eBay operator syntax ("8GB DDR4 RAM", or
        /// "(3000,3200,3600) 8GB DDR4 RAM", or "RTX 3080 -broken -bricked ...").
        /// Exclusions must be STACKED single tokens - comma negation groups
        /// "-(a,b)" are ignored or rejected by eBay (see EbayCategory.Query).</summary>
        public string Query { get; init; } = "";
        /// <summary>eBay US category ids to restrict the search to (leaf ids:
        /// 27386 GPUs, 170083 RAM, 175669 SSDs, 56083 HDDs, 42017 PSUs,
        /// 1244 motherboards, 164 CPUs). Null = no restriction.</summary>
        public int[]? CategoryIds { get; init; }
        /// <summary>Categories to exclude server-side (excludeCategoryIds filter).</summary>
        public int[]? ExcludeCategoryIds { get; init; }
        /// <summary>Condition ids for the filter; null = the default used set.
        /// Excludes 7000 (for parts) in every case.</summary>
        public string? ConditionIds { get; init; }
        /// <summary>Item-price floor (the junk band). Null = no price filter.</summary>
        public decimal? PriceMinUsd { get; init; }
        /// <summary>v5.1: server-side item-aspect filter, e.g.
        /// "categoryId:170083,Form Factor:{SO-DIMM}". The category id must match
        /// <see cref="CategoryIds"/> (eBay requires both). This is the authoritative
        /// form-factor gate for RAM: a title-only gate cannot catch a laptop pull
        /// with no laptop word, but the item aspect can.</summary>
        public string? AspectFilter { get; init; }
    }

    /// <summary>Default search for legacy callers (tests/probes): plain query,
    /// no category restriction, default used conditions.</summary>
    public Task<List<ListingCandidate>> SearchAsync(string query, decimal? minPriceUsd, string zipCode,
        string? itemLocationCountry = null, int limit = 100, int offset = 0, CancellationToken ct = default)
        => SearchAsync(new SearchSpec { Query = query, PriceMinUsd = minPriceUsd }, zipCode,
            itemLocationCountry, limit, offset, ct);

    /// <summary>
    /// Searches used Buy-It-Now listings for a spec, sorted by price+shipping ascending,
    /// limited to the buyer's country/zip for shipping-cost accuracy.
    /// </summary>
    public async Task<List<ListingCandidate>> SearchAsync(SearchSpec spec, string zipCode,
        string? itemLocationCountry = null, int limit = 100, int offset = 0, CancellationToken ct = default)
    {
        var token = await GetTokenAsync(ct);
        var conditions = string.IsNullOrEmpty(spec.ConditionIds) ? UsedConditionIds : spec.ConditionIds!;
        var filters = new List<string>
        {
            $"conditionIds:{conditions}",
            "buyingOptions:{FIXED_PRICE}",
        };
        if (spec.PriceMinUsd is > 0)
        {
            filters.Add($"price:[{Math.Floor(spec.PriceMinUsd.Value)}]");
            filters.Add("priceCurrency:USD");
        }
        if (!string.IsNullOrEmpty(itemLocationCountry))
            filters.Add($"itemLocationCountry:{itemLocationCountry}");
        if (spec.ExcludeCategoryIds is { Length: > 0 })
            filters.Add($"excludeCategoryIds:{{{string.Join("|", spec.ExcludeCategoryIds)}}}");

        var filter = string.Join(",", filters);
        _lastSearch400Error = null;
        // Fallback ladder, verified against live 400s: (1) the extended used-condition
        // set, then the classic Used id; (2) if a defensive filter piece is rejected
        // (excludeCategoryIds etc.), strip it. Never drop the whole scan on a 400.
        var aspect = spec.AspectFilter;
        var results = await SearchWithFilterAsync(spec.Query, filter, spec.CategoryIds, token, zipCode, limit, offset, ct, aspect);
        if (results is null) // 400: try the classic Used condition id
        {
            filters[0] = $"conditionIds:{UsedConditionIdsFallback}";
            filter = string.Join(",", filters);
            results = await SearchWithFilterAsync(spec.Query, filter, spec.CategoryIds, token, zipCode, limit, offset, ct, aspect);
        }
        if (results is null && aspect != null) // 400: drop the aspect filter (older category trees)
        {
            aspect = null;
            results = await SearchWithFilterAsync(spec.Query, filter, spec.CategoryIds, token, zipCode, limit, offset, ct, null);
        }
        if (results is null && spec.ExcludeCategoryIds is { Length: > 0 }) // 400: drop the exclude filter
        {
            filters.RemoveAll(f => f.StartsWith("excludeCategoryIds", StringComparison.Ordinal));
            filter = string.Join(",", filters);
            results = await SearchWithFilterAsync(spec.Query, filter, spec.CategoryIds, token, zipCode, limit, offset, ct, aspect);
        }
        if (results is null && spec.CategoryIds is { Length: > 0 }) // 400: drop the category restriction
        {
            results = await SearchWithFilterAsync(spec.Query, filter, null, token, zipCode, limit, offset, ct, aspect);
        }
        if (results is null)
            throw new EbayApiException(400,
                $"eBay rejected the search (HTTP 400): {_lastSearch400Error ?? "no error detail returned"}.");
        return results;
    }

    private async Task<List<ListingCandidate>?> SearchWithFilterAsync(string query, string filter, int[]? categoryIds,
        string token, string zip, int limit, int offset, CancellationToken ct, string? aspectFilter = null)
    {
        var url = new StringBuilder($"{_baseUrl}/buy/browse/v1/item_summary/search?");
        url.Append("q=").Append(Uri.EscapeDataString(query));
        url.Append("&filter=").Append(Uri.EscapeDataString(filter));
        if (categoryIds is { Length: > 0 })
            url.Append("&category_ids=").Append(string.Join(",", categoryIds));
        if (!string.IsNullOrEmpty(aspectFilter))
            url.Append("&aspect_filter=").Append(Uri.EscapeDataString(aspectFilter));
        url.Append("&sort=price");
        url.Append("&limit=").Append(Math.Clamp(limit, 1, 200));
        url.Append("&offset=").Append(Math.Max(0, offset));

        Exception? lastError = null;
        // v3.1: two attempts (was three) with longer waits - a 429 that fails twice
        // is eBay's limit talking, and a third immediate retry only burns more of it.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(attempt * 8), ct);
                await PaceAsync(ct);
                using var req = new HttpRequestMessage(HttpMethod.Get, url.ToString());
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Add("X-EBAY-C-MARKETPLACE-ID", "EBAY_US");
                // Buyer location: makes sort=price rank by price+shipping to the user's zip.
                req.Headers.Add("X-EBAY-C-ENDUSERCTX", $"contextualLocation=country=US,zip={SanitizeZip(zip)}");
                CountApiCall("search");
                using var resp = await _http.SendAsync(req, ct);
                var json = await resp.Content.ReadAsStringAsync(ct);
                if (resp.IsSuccessStatusCode)
                {
                    return ParseSummaries(json);
                }
                if ((int)resp.StatusCode == 400)
                {
                    // Bad query/filter combination - signal fallback. Keep eBay's own
                    // error so the final failure (if every rung fails) says exactly why.
                    _lastSearch400Error = TryReadError(json, out var e4)
                        ? $"error {e4.code ?? "?"}: {e4.message}".Trim()
                        : Truncate(json, 200);
                    return null;
                }
                if ((int)resp.StatusCode == 401)
                {
                    lock (_tokenLock) { _token = null; } // force re-auth next call
                    throw new EbayApiException(401, "eBay session token expired or invalid (401).");
                }
                if ((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500)
                {
                    if ((int)resp.StatusCode == 429 && TryReadErrorId(json, out var eid) && eid == 2001)
                        HitDailyLimit429 = true;   // eBay itself says the daily resource limit is reached
                    lastError = new EbayApiException((int)resp.StatusCode, $"eBay rate limit / server error ({(int)resp.StatusCode}); retrying.");
                    RetriedCalls++;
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

    // ---------------- Single item (deep verification) ----------------

    /// <summary>Everything the deep-verification pass needs from a single item.</summary>
    public sealed class ItemDetails
    {
        public string CategoryPath { get; init; } = "";
        /// <summary>Item specifics as name/value pairs ("Cooling Component Type" -> "Fan").</summary>
        public Dictionary<string, string> Aspects { get; init; } = new();
        public string Brand { get; init; } = "";
        /// <summary>Cheapest shipping cost from the single-item response, or null when eBay
        /// exposes none (calculated/pickup listings). The search endpoint omits shipping for
        /// far more listings than this endpoint, so this is the authoritative value.</summary>
        public decimal? ShippingCost { get; init; }
        /// <summary>Group id when this item is a multi-variation ("drop-down") listing,
        /// null otherwise. Found via primaryItemGroup - the SEARCH response never exposes
        /// this, only the single-item endpoint does (verified against the live API).</summary>
        public string? VariationGroupId { get; init; }
        /// <summary>Raw group type string ("SELLER_DEFINED_VARIATIONS", ...), null when not a variation listing.</summary>
        public string? VariationGroupType { get; init; }
        /// <summary>v3.2 (live-verified 2026-12-04): true when every delivery option the
        /// single-item response exposes is <c>SELLER_ARRANGED_LOCAL_PICKUP</c> - there is
        /// no shipping service at all (the owner-reported listing v1|206744296463|0 had
        /// exactly this shape and NO shippingOptions array). A SHIP_TO_HOME option means
        /// the listing ships (with or without an additional pickup option - both stay).</summary>
        public bool LocalPickupOnly { get; init; }
    }

    /// <summary>
    /// Fetches one item's category path and item specifics via GET /item/{itemId}.
    /// Used to deep-verify the cheapest listings before they enter price statistics:
    /// junk that survives the title filter (a fan listed under Graphics/Video Cards with a
    /// card-like title) still shows "Cooling Component Type: Fan" in its own specifics.
    /// Also the only way to detect a multi-variation ("drop-down") listing - the search
    /// response exposes no group info at all. Returns null when the call fails (ended
    /// item, rate limit) - never blocks a deal on a verification hiccup.
    /// </summary>
    public async Task<ItemDetails?> GetItemAsync(string itemId, string zip = "10001", CancellationToken ct = default)
    {
        try
        {
            var token = await GetTokenAsync(ct);
            var url = $"{_baseUrl}/buy/browse/v1/item/{Uri.EscapeDataString(itemId)}";
            await PaceAsync(ct);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Add("X-EBAY-C-MARKETPLACE-ID", "EBAY_US");
            // Same buyer-location context as search: lets calculated shipping resolve
            // to the user's zip on this endpoint too (verified: some listings only
            // expose a cost here, and a few only WITH the header). v3.1: the caller's
            // zip is passed through - a hard-coded 10001 resolved calculated shipping
            // to the wrong destination and left real costs "unknown".
            req.Headers.Add("X-EBAY-C-ENDUSERCTX", $"contextualLocation=country=US,zip={SanitizeZip(zip)}");
            CountApiCall("item");
            using var resp = await _http.SendAsync(req, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var path = GetStr(root, "categoryPath") ?? "";
            var brand = GetStr(root, "brand") ?? "";

            // Multi-variation detection: primaryItemGroup only ever appears here.
            string? groupId = null, groupType = null;
            if (root.TryGetProperty("primaryItemGroup", out var pig) && pig.ValueKind == JsonValueKind.Object)
            {
                groupId = GetStr(pig, "itemGroupId");
                groupType = GetStr(pig, "itemGroupType");
                if (string.IsNullOrEmpty(groupId)) groupId = null;
            }

            // Authoritative shipping: the search response omits shippingOptions for many
            // listings (calculated shipping, some pickup/handling setups); the single-item
            // endpoint still returns a cost for a good share of them. v3.2: options that
            // are themselves local-pickup services (a $0 "Local Pickup" row in the
            // options array) never count as the shipping cost - only real services do.
            decimal? shipping = null;
            if (root.TryGetProperty("shippingOptions", out var shipOpts) && shipOpts.ValueKind == JsonValueKind.Array)
            {
                foreach (var o in shipOpts.EnumerateArray())
                {
                    if (o.ValueKind != JsonValueKind.Object) continue;
                    var service = GetStr(o, "type") ?? GetStr(o, "shippingServiceCode") ?? "";
                    if (service.Contains("pickup", StringComparison.OrdinalIgnoreCase) ||
                        service.Contains("collection", StringComparison.OrdinalIgnoreCase))
                        continue;   // a pickup "service" is not a shipping cost
                    if (!o.TryGetProperty("shippingCost", out var sc) || sc.ValueKind != JsonValueKind.Object) continue;
                    if (GetAmount(sc, "value") is { } cost)
                    {
                        shipping = shipping is null ? cost : Math.Min(shipping.Value, cost);
                    }
                }
            }

            // v3.2 (live-verified 2026-12-04): the single-item response's
            // estimatedAvailabilities[].deliveryOptions carries the authoritative
            // delivery method: ["SELLER_ARRANGED_LOCAL_PICKUP"] only = local pickup ONLY
            // (the item cannot be shipped at all - the owner-reported case), while a
            // SHIP_TO_HOME entry means a real shipping service exists. "Both" listings
            // (pickup + shipping) expose both entries and stay.
            bool localPickupOnly = false;
            if (root.TryGetProperty("estimatedAvailabilities", out var estAvail) && estAvail.ValueKind == JsonValueKind.Array)
            {
                var delivery = new List<string>();
                foreach (var a in estAvail.EnumerateArray())
                {
                    if (a.ValueKind != JsonValueKind.Object) continue;
                    if (!a.TryGetProperty("deliveryOptions", out var dOpts) || dOpts.ValueKind != JsonValueKind.Array) continue;
                    foreach (var d in dOpts.EnumerateArray())
                        if (d.ValueKind == JsonValueKind.String) delivery.Add(d.GetString() ?? "");
                }
                localPickupOnly = delivery.Count > 0 &&
                    delivery.All(o => string.Equals(o, "SELLER_ARRANGED_LOCAL_PICKUP", StringComparison.Ordinal));
            }

            var aspects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("localizedAspects", out var la) && la.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in la.EnumerateArray())
                {
                    if (a.ValueKind != JsonValueKind.Object) continue;
                    var name = GetStr(a, "name");
                    var value = GetStr(a, "value");
                    if (name != null && value != null && !aspects.ContainsKey(name))
                        aspects[name] = value;
                }
            }
            return new ItemDetails
            {
                CategoryPath = path, Aspects = aspects, Brand = brand, ShippingCost = shipping,
                VariationGroupId = groupId, VariationGroupType = groupType,
                LocalPickupOnly = localPickupOnly,
            };
        }
        catch
        {
            return null;   // network hiccup / ended item - treat as "unverified", keep the listing
        }
    }

    // ---------------- Item group (multi-variation expansion) ----------------

    /// <summary>One selection of a multi-variation ("drop-down") listing.
    /// Price and URL are per selection; Url carries the ?var= suffix that links
    /// straight to this exact variant on the eBay page.</summary>
    public sealed class GroupVariant
    {
        public required string ItemId { get; init; }
        public required string Title { get; init; }
        public required decimal Price { get; init; }
        public string Currency { get; init; } = "USD";
        /// <summary>Per-variant shipping cost, null when eBay exposes none.</summary>
        public decimal? Shipping { get; init; }
        public required string Url { get; init; }
        public string Condition { get; init; } = "";
        /// <summary>The variant's own distinguishing label, from its aspects -
        /// "SIZE"/"Capacity" for parts ("256GB"), "model" for CPU pick-lists
        /// ("i7-2600K"). Empty when the variant has no labeled aspect.</summary>
        public string VariantLabel { get; init; } = "";
        /// <summary>All item aspects of the variant (name -> value).</summary>
        public Dictionary<string, string> Aspects { get; init; } = new();
    }

    /// <summary>
    /// Expands a multi-variation listing into its selections via
    /// GET /item/get_items_by_item_group. Every selection comes back with its OWN price,
    /// its own shipping and its own ?var= URL, which is exactly what the price tracker
    /// needs: each selection is counted as its own item that links to the same listing.
    /// NOTE (live-API verified): the parameter is the SINGULAR "item_group_id" -
    /// the plural form documented in some API versions returns 404.
    /// v3.1: the scan no longer calls this - multi-variation listings are rejected
    /// outright now (owner: kick out the big multi listings, they are never worth it);
    /// kept for the test suite and any future re-enable.
    /// Returns an empty list when the call fails; callers keep the parent listing out
    /// of the stats either way, since the parent's search price is only the cheapest
    /// variant and can never be attributed to one bucket.
    /// </summary>
    public async Task<List<GroupVariant>> GetItemGroupAsync(string groupId, string zip = "10001", CancellationToken ct = default)
    {
        try
        {
            var token = await GetTokenAsync(ct);
            var url = $"{_baseUrl}/buy/browse/v1/item/get_items_by_item_group?item_group_id={Uri.EscapeDataString(groupId)}";
            await PaceAsync(ct);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Add("X-EBAY-C-MARKETPLACE-ID", "EBAY_US");
            req.Headers.Add("X-EBAY-C-ENDUSERCTX", $"contextualLocation=country=US,zip={SanitizeZip(zip)}");
            CountApiCall("group");
            using var resp = await _http.SendAsync(req, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) return new List<GroupVariant>();
            return ParseGroup(json);
        }
        catch
        {
            return new List<GroupVariant>();
        }
    }

    /// <summary>Parses a get_items_by_item_group response. Public for the test suite.</summary>
    public static List<GroupVariant> ParseGroup(string json)
    {
        var result = new List<GroupVariant>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var v in items.EnumerateArray())
        {
            try
            {
                if (v.ValueKind != JsonValueKind.Object) continue;
                var itemId = GetStr(v, "itemId");
                var title = GetStr(v, "title");
                decimal? price = null;
                var currency = "USD";
                if (v.TryGetProperty("price", out var p) && p.ValueKind == JsonValueKind.Object)
                {
                    price = GetAmount(p, "value");
                    currency = GetStr(p, "currency") ?? "USD";
                }
                if (itemId is null || title is null || price is null) continue;

                decimal? ship = null;
                if (v.TryGetProperty("shippingOptions", out var opts) && opts.ValueKind == JsonValueKind.Array)
                    foreach (var o in opts.EnumerateArray())
                    {
                        if (o.ValueKind != JsonValueKind.Object) continue;
                        if (!o.TryGetProperty("shippingCost", out var sc) || sc.ValueKind != JsonValueKind.Object) continue;
                        if (GetAmount(sc, "value") is { } cost) { ship = cost; break; }
                    }

                var condition = "";
                if (v.TryGetProperty("condition", out var c))
                {
                    if (c.ValueKind == JsonValueKind.String) condition = c.GetString() ?? "";
                    else if (c.ValueKind == JsonValueKind.Object)
                        condition = GetStr(c, "condition") ?? GetStr(c, "conditionDisplayName") ?? "";
                }

                var url = GetStr(v, "itemWebUrl") ?? $"https://www.ebay.com/itm/{(itemId.Contains('|') ? itemId.Split('|')[1] : itemId)}";
                if (!url.Contains("var=", StringComparison.Ordinal) && itemId.Contains('|'))
                {
                    var varId = itemId.Split('|')[^1];
                    url += (url.Contains('?') ? "&" : "?") + "var=" + Uri.EscapeDataString(varId);
                }

                var aspects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string label = "";
                if (v.TryGetProperty("localizedAspects", out var la) && la.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in la.EnumerateArray())
                    {
                        if (a.ValueKind != JsonValueKind.Object) continue;
                        var name = GetStr(a, "name");
                        var value = GetStr(a, "value");
                        if (name == null || value == null || aspects.ContainsKey(name)) continue;
                        aspects[name] = value;
                    }
                    // The variant's own selection label: SIZE / Capacity / Storage Capacity
                    // for parts, model / MODEL / Model Number for CPU pick-lists. Whatever
                    // exists first wins; the aspect that identifies the selection.
                    foreach (var key in new[] { "SIZE", "size", "Capacity", "Storage Capacity", "model", "Model", "MODEL", "Model Number", "Processor Model" })
                        if (aspects.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val))
                        {
                            label = val;
                            break;
                        }
                }

                result.Add(new GroupVariant
                {
                    ItemId = itemId, Title = title, Price = price.Value, Currency = currency,
                    Shipping = ship, Url = url, Condition = condition, VariantLabel = label,
                    Aspects = aspects,
                });
            }
            catch { /* skip malformed variant, keep the rest */ }
        }
        return result;
    }

    // ---------------- Response parsing ----------------

    /// <summary>
    /// Parses a Browse API item_summary/search response into listing candidates.
    /// Deliberately schema-tolerant (manual JsonDocument reads, per-item try/catch):
    /// eBay field shapes vary between endpoints and over time. On search results
    /// "condition" is a plain string ("Used") with a sibling top-level "conditionId",
    /// while the single-item endpoint nests { conditionId, condition } — both are
    /// accepted, amounts may arrive as strings or JSON numbers, and any field may be
    /// null or missing. One oddly-shaped item never aborts a whole model's scan.
    /// Public so the test suite can feed it raw real-world payloads.
    /// </summary>
    public static List<ListingCandidate> ParseSummaries(string json)
    {
        var list = new List<ListingCandidate>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("itemSummaries", out var summaries) ||
            summaries.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var s in summaries.EnumerateArray())
        {
            try
            {
                if (s.ValueKind != JsonValueKind.Object) continue;
                var itemId = GetStr(s, "itemId");
                var title = GetStr(s, "title");
                if (itemId is null || title is null) continue;

                decimal? price = null;
                var currency = "USD";
                if (s.TryGetProperty("price", out var p) && p.ValueKind == JsonValueKind.Object)
                {
                    price = GetAmount(p, "value");
                    currency = GetStr(p, "currency") ?? "USD";
                }
                if (price is null) continue; // no parsable price -> useless for price tracking

                decimal? ship = null;
                if (s.TryGetProperty("shippingOptions", out var options) && options.ValueKind == JsonValueKind.Array)
                {
                    foreach (var o in options.EnumerateArray())
                    {
                        if (o.ValueKind != JsonValueKind.Object) continue;
                        if (!o.TryGetProperty("shippingCost", out var sc) || sc.ValueKind != JsonValueKind.Object) continue;
                        if (GetAmount(sc, "value") is { } cost) { ship = cost; break; }
                    }
                }

                // v3.2 (live-verified 2026-12-04 against the owner-reported pickup-only
                // listing v1|206744296463|0): eBay fills "pickupOptions" in the SEARCH
                // summary exactly for listings offering seller-arranged local pickup
                // (the shippable listings in the same probe carried none). pickupOptions
                // with NO parsable shipping cost = local-pickup-only (the filter rejects
                // those outright); pickupOptions WITH a cost = ships-and-pickup (kept).
                bool localPickup = s.TryGetProperty("pickupOptions", out var po) &&
                                   po.ValueKind == JsonValueKind.Array && po.GetArrayLength() > 0;

                var condition = "";
                var conditionId = GetStrOrNumber(s, "conditionId") ?? "";
                if (s.TryGetProperty("condition", out var c))
                {
                    if (c.ValueKind == JsonValueKind.String)
                        condition = c.GetString() ?? "";
                    else if (c.ValueKind == JsonValueKind.Object) // getItem-style nested form
                    {
                        condition = GetStr(c, "condition") ?? GetStr(c, "conditionDisplayName") ?? "";
                        conditionId = GetStr(c, "conditionId") ?? conditionId;
                    }
                    // null / missing -> leave empty
                }

                var url = GetStr(s, "itemWebUrl");
                if (url is null)
                {
                    // itemIds look like "v1|290123456789|0"; the web URL wants the numeric legacy id.
                    var legacy = GetStr(s, "legacyItemId")
                                 ?? (itemId.Contains('|') ? itemId.Split('|').Skip(1).FirstOrDefault() : null);
                    url = $"https://www.ebay.com/itm/{legacy ?? itemId}";
                }

                string? seller = null, end = null, postal = null, country = null, category = null;
                int? feedbackScore = null;
                double? feedbackPct = null;
                if (s.TryGetProperty("seller", out var se) && se.ValueKind == JsonValueKind.Object)
                {
                    seller = GetStr(se, "username");
                    if (se.TryGetProperty("feedbackScore", out var fs))
                        feedbackScore = fs.ValueKind switch
                        {
                            JsonValueKind.Number => fs.TryGetInt32(out var n) ? n : null,
                            JsonValueKind.String when int.TryParse(fs.GetString(), out var n) => n,
                            _ => null,
                        };
                    var fp = GetStr(se, "feedbackPercentage");
                    if (fp != null && fp.EndsWith('%')) fp = fp[..^1];
                    if (fp != null && double.TryParse(fp, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                        feedbackPct = pct;
                }
                if (s.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                {
                    // Full category path (leaf first): "Graphics/Video Cards | Computers/Tablets
                    // & Networking | ..." - the filter engine checks every level.
                    var names = new List<string>();
                    foreach (var cat in cats.EnumerateArray())
                    {
                        if (cat.ValueKind != JsonValueKind.Object) continue;
                        var name = GetStr(cat, "categoryName");
                        if (name != null) names.Add(name);
                    }
                    category = names.Count > 0 ? string.Join(" | ", names) : null;
                }
                end = GetStr(s, "itemEndDate");
                if (s.TryGetProperty("itemLocation", out var loc) && loc.ValueKind == JsonValueKind.Object)
                {
                    postal = GetStr(loc, "postalCode");
                    country = GetStr(loc, "country");
                }
                // v6.4: eBay's own thumbnail (the search response's "image.imageUrl").
                // Deliberately display-only - a missing or placeholder image (big
                // sellers leave stock art up for days) is never a filter signal.
                var image = "";
                if (s.TryGetProperty("image", out var img) && img.ValueKind == JsonValueKind.Object)
                    image = GetStr(img, "imageUrl") ?? "";

                list.Add(new ListingCandidate
                {
                    ItemId = itemId,
                    Title = title,
                    Url = url,
                    Price = price.Value,
                    Shipping = ship,
                    LocalPickup = localPickup,
                    Currency = currency,
                    Condition = condition,
                    ConditionId = conditionId,
                    Seller = seller ?? "",
                    SellerFeedbackScore = feedbackScore,
                    SellerFeedbackPct = feedbackPct,
                    PrimaryCategory = category ?? "",
                    ItemEndDate = end ?? "",
                    PostalCode = postal ?? "",
                    Country = country ?? "",
                    ImageUrl = image,
                });
            }
            catch { /* skip a malformed item, keep the rest of the batch */ }
        }
        return list;
    }

    private static string? GetStr(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    /// <summary>Reads a scalar eBay may send as either a string or a number (e.g. conditionId).</summary>
    private static string? GetStrOrNumber(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
    }

    /// <summary>Reads a decimal that eBay may send as a JSON number or a string ("184.95").</summary>
    private static decimal? GetAmount(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetDecimal(out var d) ? d : null;
        if (v.ValueKind == JsonValueKind.String &&
            decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    /// <summary>eBay's numeric errorId from an error payload (e.g. 2001 = the
    /// request limit has been reached for the resource, 12023 = response too
    /// large), or null when absent.</summary>
    private static bool TryReadErrorId(string json, out int errorId)
    {
        errorId = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
            {
                var raw = errors[0].TryGetProperty("errorId", out var c) ? c.GetRawText() : null;
                if (raw != null && int.TryParse(raw, out errorId)) return true;
            }
        }
        catch { }
        return false;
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

}
