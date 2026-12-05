using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

/// <summary>Runs a mock eBay Browse API server on localhost and tests the real client against it.</summary>
public sealed class MockEbayServer : IDisposable
{
    private readonly HttpListener _listener = new();
    public string BaseUrl { get; }
    public string? LastFilter { get; private set; }
    public string? LastSort { get; private set; }
    public string? LastEndUserCtx { get; private set; }
    public string? LastQuery { get; private set; }
    public int SearchCalls;
    public bool RejectFirstFilterWith400;

    /// <summary>Per-item deep-verification payload: itemId -> (categoryPath, aspects).
    /// Items not in the dictionary return default card-like details.</summary>
    public Dictionary<string, (string categoryPath, Dictionary<string, string> aspects)> ItemDetails { get; } = new();
    /// <summary>Per-item shipping cost returned by the single-item endpoint (itemId -> cost).
    /// Models the real API: the search endpoint omits shippingOptions for many listings
    /// while GET /item still returns a cost for a good share of them.</summary>
    public Dictionary<string, decimal> ItemShipping { get; } = new();
    /// <summary>Per-item multi-variation group (itemId -> primaryItemGroup.itemGroupId).
    /// v3.1: the item endpoint is the only place the group is exposed.</summary>
    public Dictionary<string, string> ItemVariationGroup { get; } = new();
    /// <summary>When set, every search responds 429 with eBay errorId 2001 ("the
    /// request limit has been reached") - reproduces the owner's live storm.</summary>
    public bool FailSearchesWith429;
    /// <summary>How many times each itemId was fetched via the single-item endpoint.</summary>
    public ConcurrentDictionary<string, int> ItemCalls { get; } = new();

    public MockEbayServer()
    {
        var port = 18000 + new Random().Next(0, 900);
        BaseUrl = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add($"{BaseUrl}/");
        _listener.Start();
        _ = Task.Run(() =>
        {
            try
            {
                while (_listener.IsListening)
                {
                    var ctx = _listener.GetContext();
                    _ = Handle(ctx);
                }
            }
            catch { }
        });
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url!.AbsolutePath;
        if (path.EndsWith("/oauth2/token"))
        {
            var auth = ctx.Request.Headers["Authorization"];
            if (string.IsNullOrEmpty(auth) || !auth.StartsWith("Basic "))
            {
                ctx.Response.StatusCode = 401;
                await WriteJson(ctx, @"{""error"":""invalid_client"",""error_description"":""no auth""}");
                return;
            }
            string decoded;
            try { decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(auth["Basic ".Length..])); }
            catch { decoded = ""; }
            if (decoded.StartsWith("badid:"))
            {
                ctx.Response.StatusCode = 401;
                await WriteJson(ctx, @"{""error"":""invalid_client"",""error_description"":""invalid client id or secret""}");
                return;
            }
            await WriteJson(ctx, @"{""access_token"":""mock-token-abc"",""expires_in"":7200,""token_type"":""User Access Token""}");
            return;
        }
        if (path.EndsWith("/item_summary/search"))
        {
            Interlocked.Increment(ref SearchCalls);
            LastQuery = ctx.Request.QueryString["q"];
            LastFilter = ctx.Request.QueryString["filter"];
            LastSort = ctx.Request.QueryString["sort"];
            LastEndUserCtx = ctx.Request.Headers["X-EBAY-C-ENDUSERCTX"];
            var auth = ctx.Request.Headers["Authorization"];
            if (auth != "Bearer mock-token-abc")
            {
                ctx.Response.StatusCode = 401;
                await WriteJson(ctx, @"{""errors"":[{""message"":""token expired""}]}");
                return;
            }
            if (RejectFirstFilterWith400 && SearchCalls == 1)
            {
                RejectFirstFilterWith400 = false;
                ctx.Response.StatusCode = 400;
                await WriteJson(ctx, @"{""errors"":[{""message"":""Invalid condition ID""}]}");
                return;
            }
            if (FailSearchesWith429)
            {
                // eBay's quota-exhaustion body (live-verified 2026-12-03): 429 with
                // errorId 2001 "the request limit has been reached for the resource".
                ctx.Response.StatusCode = 429;
                await WriteJson(ctx, @"{""errors"":[{""errorId"":2001,""domain"":""ACCESS"",""category"":""REQUEST"",""message"":""Too many requests. The request limit has been reached for the resource.""}]}");
                return;
            }
            await WriteJson(ctx, SampleResults());
            return;
        }
        // Single-item deep verification: GET /buy/browse/v1/item/{itemId}
        if (path.Contains("/buy/browse/v1/item/"))
        {
            var auth = ctx.Request.Headers["Authorization"];
            if (auth != "Bearer mock-token-abc")
            {
                ctx.Response.StatusCode = 401;
                await WriteJson(ctx, @"{""errors"":[{""message"":""token expired""}]}");
                return;
            }
            var idx = path.LastIndexOf("/item/");
            var id = Uri.UnescapeDataString(path[(idx + "/item/".Length)..]);
            ItemCalls.AddOrUpdate(id, 1, (_, n) => n + 1);
            // Real getItem categoryPath order: root first, leaf LAST.
            var (categoryPath, aspects) = ItemDetails.TryGetValue(id, out var d)
                ? d
                : ("Computers/Tablets & Networking|Computer Components & Parts|Graphics/Video Cards",
                   new Dictionary<string, string> { ["Chipset/GPU Model"] = "NVIDIA GeForce RTX 3080" });
            object? shippingOptions = ItemShipping.TryGetValue(id, out var shipCost)
                ? new[] { new { shippingCost = new { value = shipCost.ToString("0.00"), currency = "USD" } } }
                : null;
            object? primaryItemGroup = ItemVariationGroup.TryGetValue(id, out var gid)
                ? new { itemGroupId = gid, itemGroupType = "SELLER_DEFINED_VARIATIONS" }
                : null;
            var json = JsonSerializer.Serialize(new
            {
                itemId = id,
                title = "fetched item",
                categoryPath,
                brand = "NVIDIA",
                localizedAspects = aspects.Select(kv => new { name = kv.Key, value = kv.Value }),
                shippingOptions,
                primaryItemGroup,
            });
            await WriteJson(ctx, json);
            return;
        }
        ctx.Response.StatusCode = 404;
        await WriteJson(ctx, "{}");
    }

    private static string SampleResults()
    {
        var items = new[]
        {
            new { itemId = "111", title = "MSI RTX 3080 Ventus 3X 10G OC - tested working",
                  itemWebUrl = "https://www.ebay.com/itm/111",
                  price = new { value = "419.99", currency = "USD" },
                  shippingOptions = new object[] { new { shippingCost = new { value = "12.99", currency = "USD" } } },
                  condition = "Used", conditionId = "3000",
                  seller = new { username = "gpudeals99", feedbackPercentage = "99.4%", feedbackScore = 2871 },
                  categories = new object[] { new { categoryId = "27386", categoryName = "Graphics/Video Cards" } },
                  itemEndDate = "2026-12-20T00:00:00Z",
                  itemLocation = new { postalCode = "98109", country = "US" } },
            new { itemId = "222", title = "NVIDIA RTX 3080 Founders Edition - BROKEN FOR PARTS",
                  itemWebUrl = "https://www.ebay.com/itm/222",
                  price = new { value = "79.99", currency = "USD" },
                  shippingOptions = new object[] { new { shippingCost = new { value = "10.00", currency = "USD" } } },
                  condition = "Used", conditionId = "3000",
                  seller = new { username = "junkmail", feedbackPercentage = "100.0%", feedbackScore = 12 },
                  categories = new object[] { new { categoryId = "27386", categoryName = "Graphics/Video Cards" } },
                  itemEndDate = "2026-12-18T00:00:00Z",
                  itemLocation = new { postalCode = "10001", country = "US" } },
            new { itemId = "333", title = "RTX 3080 backplate only",
                  itemWebUrl = "https://www.ebay.com/itm/333",
                  price = new { value = "15.00", currency = "USD" },
                  shippingOptions = Array.Empty<object>(),
                  condition = "Used", conditionId = "3000",
                  seller = new { username = "parts4u", feedbackPercentage = "98.1%", feedbackScore = 433 },
                  categories = new object[] { new { categoryId = "1249", categoryName = "Video Games & Consoles" } },
                  itemEndDate = "2026-12-19T00:00:00Z",
                  itemLocation = new { postalCode = "90210", country = "US" } },
            new { itemId = "444", title = "Gigabyte RTX 3080 Gaming OC 10GB works perfectly",
                  itemWebUrl = "https://www.ebay.com/itm/444",
                  price = new { value = "425.00", currency = "USD" },
                  shippingOptions = new object[] { new { shippingCost = new { value = "0.00", currency = "USD" } } },
                  condition = "Used", conditionId = "3000",
                  seller = new { username = "trusty", feedbackPercentage = "99.9%", feedbackScore = 12871 },
                  categories = new object[] { new { categoryId = "27386", categoryName = "Graphics/Video Cards" } },
                  itemEndDate = "2026-12-21T00:00:00Z",
                  itemLocation = new { postalCode = "60601", country = "US" } },
            new { itemId = "555", title = "Zotac RTX 3080 Trinity 10GB - excellent condition",
                  itemWebUrl = "https://www.ebay.com/itm/555",
                  price = new { value = "430.00", currency = "USD" },
                  shippingOptions = new object[] { new { shippingCost = new { value = "8.00", currency = "USD" } } },
                  condition = "Used", conditionId = "3000",
                  seller = new { username = "gpu_barn", feedbackPercentage = "97.8%", feedbackScore = 654 },
                  categories = new object[] { new { categoryId = "27386", categoryName = "Graphics/Video Cards" } },
                  itemEndDate = "2026-12-22T00:00:00Z",
                  itemLocation = new { postalCode = "78701", country = "US" } },
            new { itemId = "666", title = "ASUS RTX 3080 TUF - UNTESTED as-is from storage",
                  itemWebUrl = "https://www.ebay.com/itm/666",
                  price = new { value = "250.00", currency = "USD" },
                  shippingOptions = new object[] { new { shippingCost = new { value = "0.00", currency = "USD" } } },
                  condition = "Used", conditionId = "3000",
                  seller = new { username = "newguy2026", feedbackPercentage = "0.0%", feedbackScore = 0 },
                  categories = new object[] { new { categoryId = "27386", categoryName = "Graphics/Video Cards" } },
                  itemEndDate = "2026-12-23T00:00:00Z",
                  itemLocation = new { postalCode = "80202", country = "US" } },
            // A real card whose shipping cost the SEARCH endpoint does not expose
            // (calculated shipping): must land in the review queue, not in the stats,
            // unless the single-item endpoint reveals the cost (see ItemShipping).
            new { itemId = "777", title = "EVGA RTX 3080 FTW3 Ultra Gaming 10GB - tested working",
                  itemWebUrl = "https://www.ebay.com/itm/777",
                  price = new { value = "450.00", currency = "USD" },
                  shippingOptions = Array.Empty<object>(),
                  condition = "Used", conditionId = "3000",
                  seller = new { username = "calcshipper", feedbackPercentage = "99.2%", feedbackScore = 812 },
                  categories = new object[] { new { categoryId = "27386", categoryName = "Graphics/Video Cards" } },
                  itemEndDate = "2026-12-24T00:00:00Z",
                  itemLocation = new { postalCode = "94103", country = "US" } },
        };
        return JsonSerializer.Serialize(new { itemSummaries = items, total = items.Length });
    }

    private static async Task WriteJson(HttpListenerContext ctx, string json)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();
    }

    public void Dispose()
    {
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
    }
}

public class EbayClientTests
{
    [Fact]
    public async Task Search_Sends_Correct_Filters_And_Parses_Results()
    {
        using var server = new MockEbayServer();
        using var client = new EbayClient("appid", "certid", server.BaseUrl);
        var results = await client.SearchAsync("RTX 3080", 40, "98109");

        Assert.Equal(7, results.Count);
        Assert.NotNull(server.LastFilter);
        Assert.Contains("conditionIds:{3000|4000|5000|6000}", server.LastFilter);
        Assert.Contains("buyingOptions:{FIXED_PRICE}", server.LastFilter);
        Assert.Contains("price:[40]", server.LastFilter);
        Assert.Contains("priceCurrency:USD", server.LastFilter);
        Assert.Equal("price", server.LastSort);
        Assert.Equal("contextualLocation=country=US,zip=98109", server.LastEndUserCtx);
        Assert.Equal("RTX 3080", server.LastQuery);

        var first = results.First(r => r.ItemId == "111");
        Assert.Equal(419.99m, first.Price);
        Assert.Equal(12.99m, first.Shipping);
        Assert.Equal(432.98m, first.Total);
        Assert.Equal("Used", first.Condition);
        Assert.Equal("gpudeals99", first.Seller);
        Assert.Equal(2871, first.SellerFeedbackScore);
        Assert.Equal(99.4, first.SellerFeedbackPct);
        Assert.Equal("Graphics/Video Cards", first.PrimaryCategory);
        var noShip = results.First(r => r.ItemId == "333");
        Assert.Null(noShip.Shipping);
        var calcShip = results.First(r => r.ItemId == "777");   // calculated shipping: eBay search exposes no cost
        Assert.Null(calcShip.Shipping);
        Assert.True(calcShip.ShippingUnknown);
    }

    [Fact]
    public async Task Falls_Back_To_Classic_Used_Condition_On_400()
    {
        using var server = new MockEbayServer { RejectFirstFilterWith400 = true };
        using var client = new EbayClient("appid", "certid", server.BaseUrl);
        var results = await client.SearchAsync("RTX 3080", 40, "10001");
        Assert.Equal(7, results.Count);
        Assert.Equal(2, server.SearchCalls);
        Assert.Contains("conditionIds:{3000}", server.LastFilter);
    }

    [Fact]
    public async Task Bad_Credentials_Produce_Friendly_Error()
    {
        using var server = new MockEbayServer();
        using var client = new EbayClient("badid", "badsecret", server.BaseUrl);
        var ex = await Assert.ThrowsAsync<EbayApiException>(() => client.TestConnectionAsync());
        Assert.Contains("rejected", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Invalid_Key_Gives_Clear_Message()
    {
        // token endpoint on a port with nothing listening
        using var client = new EbayClient("x", "y", "http://127.0.0.1:1");
        await Assert.ThrowsAnyAsync<Exception>(() => client.TestConnectionAsync(CancellationToken.None));
    }
}

/// <summary>
/// Regression tests against the verbatim shape of real eBay Browse API search responses.
/// v1.0.0 crashed on every model ("The JSON value could not be converted to ConditionDto")
/// because it modelled "condition" as an object; the search endpoint returns a plain string.
/// </summary>
public class EbayResponseShapeTests
{
    // Mirrors a genuine item_summary/search payload (2026-11): condition is a string,
    // conditionId is a sibling field, plus every shape variation seen in the wild.
    private const string RealSearchResponse = """
        {
          "href": "https://api.ebay.com/buy/browse/v1/item_summary/search?q=RTX+3080&limit=10&offset=0&sort=price",
          "total": 1734,
          "next": "https://api.ebay.com/buy/browse/v1/item_summary/search?q=RTX+3080&limit=10&offset=10&sort=price",
          "itemSummaries": [
            {
              "itemId": "v1|290123456789|0",
              "legacyItemId": "290123456789",
              "title": "NVIDIA GeForce RTX 3080 Founders Edition 10GB GDDR6X - tested",
              "itemGroupType": "SINGLE_ITEM",
              "itemWebUrl": "https://www.ebay.com/itm/290123456789",
              "imageUrl": "https://i.ebayimg.com/thumbs/images/g/abc/s-l225.jpg",
              "price": { "value": "419.99", "currency": "USD" },
              "buyingOptions": [ "FIXED_PRICE" ],
              "condition": "Used",
              "conditionId": "3000",
              "seller": { "username": "gpudeals99", "feedbackPercentage": "99.4", "feedbackScore": 2871 },
              "categories": [ { "categoryId": "27386", "categoryName": "Graphics/Video Cards" } ],
              "shippingOptions": [ { "type": "FIXED", "shippingCost": { "value": "12.99", "currency": "USD" } } ],
              "itemLocation": { "postalCode": "98109", "country": "US" },
              "itemEndDate": "2026-12-20T18:22:34.000Z",
              "listingMarketplaceId": "EBAY_US"
            },
            {
              "itemId": "v1|290222222222|0",
              "title": "MSI RTX 3080 Ventus 3X 10G OC - works great",
              "price": { "value": 399.99, "currency": "USD" },
              "condition": { "conditionId": "3000", "condition": "Used" },
              "shippingOptions": [
                { "type": "PICKUP", "shippingCostType": "NOT_APPLICABLE" },
                { "type": "FIXED", "shippingCost": { "value": "5.00", "currency": "USD" } }
              ],
              "seller": { "username": "trusty" },
              "itemEndDate": "2026-12-22T00:00:00.000Z"
            },
            {
              "itemId": "333",
              "title": "RTX 3080 backplate only",
              "price": { "value": "15.00", "currency": "USD" },
              "condition": null,
              "conditionId": 3000
            },
            { "itemId": 12345, "title": "itemId is a number -> skipped" },
            "not an object at all"
          ]
        }
        """;

    [Fact]
    public void Real_World_Search_Response_Parses_Without_Errors()
    {
        var results = EbayClient.ParseSummaries(RealSearchResponse);
        Assert.Equal(3, results.Count); // two malformed entries skipped

        var used = results.Single(r => r.ItemId == "v1|290123456789|0");
        Assert.Equal("Used", used.Condition);           // plain-string condition (the v1.0.0 crash)
        Assert.Equal("3000", used.ConditionId);        // sibling top-level field
        Assert.Equal(419.99m, used.Price);              // string amount
        Assert.Equal(12.99m, used.Shipping);
        Assert.Equal("USD", used.Currency);
        Assert.Equal("gpudeals99", used.Seller);
        Assert.Equal(2871, used.SellerFeedbackScore);
        Assert.Equal(99.4, used.SellerFeedbackPct);
        Assert.Equal("Graphics/Video Cards", used.PrimaryCategory);
        Assert.Equal("98109", used.PostalCode);
        Assert.Equal("US", used.Country);
        Assert.Equal("https://www.ebay.com/itm/290123456789", used.Url);
        Assert.Equal("2026-12-20T18:22:34.000Z", used.ItemEndDate);

        var nested = results.Single(r => r.ItemId == "v1|290222222222|0");
        Assert.Equal("Used", nested.Condition);        // getItem-style nested object also accepted
        Assert.Equal("3000", nested.ConditionId);
        Assert.Equal(399.99m, nested.Price);            // JSON-number amount also accepted
        Assert.Equal(5.00m, nested.Shipping);           // first option had no cost; second one used
        Assert.Equal("https://www.ebay.com/itm/290222222222", nested.Url); // built from v1| itemId

        var bare = results.Single(r => r.ItemId == "333");
        Assert.Equal("", bare.Condition);              // null condition -> empty, not a crash
        Assert.Equal("3000", bare.ConditionId);        // numeric conditionId -> string
        Assert.Null(bare.Shipping);
        Assert.Equal("", bare.Seller);
        Assert.Equal("", bare.PostalCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"total\": 0}")]
    [InlineData("{\"itemSummaries\": null}")]
    [InlineData("{\"itemSummaries\": []}")]
    [InlineData("{\"errors\":[{\"message\":\"no results\"}]}")]
    public void Empty_Or_Resultless_Responses_Produce_No_Listings(string json)
    {
        Assert.Empty(EbayClient.ParseSummaries(json));
    }
}

public class UpdaterTests
{
    [Theory]
    [InlineData("v1.0.0", "1.0.0")]
    [InlineData("v2.3.7", "2.3.7")]
    [InlineData("1.1.0", "1.1.0")]
    [InlineData("v10.20.30", "10.20.30")]
    public void ParseTag_Works(string tag, string expected)
    {
        Assert.Equal(expected, UpdaterService.ParseTag(tag)!.ToString());
    }

    [Fact]
    public void ParseTag_Rejects_Garbage()
    {
        Assert.Null(UpdaterService.ParseTag("banana"));
        Assert.Null(UpdaterService.ParseTag(""));
    }
}

public class DbTests : IDisposable
{
    private readonly Db _db = new(Path.Combine(Path.GetTempPath(), $"gdh-test-{Guid.NewGuid():N}.db"));

    [Fact]
    public void Price_Points_Round_Trip()
    {
        var now = DateTime.UtcNow;
        var run = _db.BeginRun("test");
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "rtx-3080-10gb", Ts = now, AvgLow3 = 430.5,
            Low1Price = 419.99, Low1Ship = 12.99, Low1Total = 432.98,
            Low1ItemId = "111", Low1Title = "t", Low1Url = "u", Low1Seller = "s",
            Low1Condition = "Used", Low1End = "", ListingsFound = 10, ListingsValid = 4,
        });
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "rx-6800-xt", Ts = now.AddMinutes(-1), AvgLow3 = 380,
            Low1Price = 370, Low1Ship = 10, Low1Total = 380, ListingsFound = 5, ListingsValid = 3,
        });
        _db.FinishRun(run, 2, 0, 0, null);

        var latest = _db.LatestPoints();
        Assert.Equal(2, latest.Count);
        Assert.Equal(430.5, latest.First(p => p.ModelId == "rtx-3080-10gb").AvgLow3, 2);

        var hist = _db.History(new[] { "rtx-3080-10gb" }, now.AddDays(-1));
        Assert.Single(hist);

        var before = _db.PointsAtOrBefore(new[] { "rtx-3080-10gb" }, now.AddMinutes(-1));
        Assert.False(before.ContainsKey("rtx-3080-10gb")); // our point is newer than the cutoff
        var stats = _db.Stats();
        Assert.Equal(2, stats.points);
        Assert.Equal(1, stats.runs);
    }

    [Fact]
    public void Snapshots_Round_Trip_With_Flags()
    {
        _db.InsertSnapshots(1, "rx-580-8gb", DateTime.UtcNow, new[]
        {
            new ListingSnapshotRow { Rank = 1, ItemId = "1", Title = "a", Price = 60, Ship = 0, Total = 60, Url = "u", Flag = "" },
            new ListingSnapshotRow { Rank = 101, ItemId = "2", Title = "b", Price = 65, Ship = 5, Total = 70, Url = "u", Flag = "untested; new seller (3 fb)" },
        });
        var snaps = _db.LatestSnapshots("rx-580-8gb", 5);
        Assert.Equal(2, snaps.Count);
        Assert.Equal(1, snaps[0].Rank);
        Assert.False(snaps[0].IsFlagged);
        Assert.Equal(101, snaps[1].Rank);
        Assert.True(snaps[1].IsFlagged);
        Assert.Equal("untested; new seller (3 fb)", snaps[1].Flag);
    }

    [Fact]
    public void RecentAverages_And_ClearHistory_Work()
    {
        // One point per run - a run records at most one point per model (v5.0 unique
        // (run_id, model_id)); the five runs give the 30-day window its history.
        for (int i = 0; i < 5; i++)
        {
            var run = _db.BeginRun("t");
            _db.InsertPricePoint(run, new PricePoint
            {
                RunId = run, ModelId = "rtx-3080-10gb",
                Ts = DateTime.UtcNow.AddHours(-i),
                AvgLow3 = 400 + i, Low1Price = 390, Low1Ship = 10, Low1Total = 400,
            });
        }
        var recent = _db.RecentAverages("rtx-3080-10gb", 30, 8);
        Assert.Equal(5, recent.Count);
        Assert.Equal(400, recent[0]); // newest first

        _db.ClearPriceHistory();
        Assert.Empty(_db.RecentAverages("rtx-3080-10gb", 30, 8));
        var (points, runs, _) = _db.Stats();
        Assert.Equal(0, points);
        Assert.Equal(0, runs);
    }

    [Fact]
    public void Old_Database_Without_Flag_Column_Is_Migrated()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gdh-mig-{Guid.NewGuid():N}.db");
        try
        {
            // Create a v1.0.x-era database (no flag column).
            using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
            {
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = @"CREATE TABLE listing_snapshots(
                  id INTEGER PRIMARY KEY AUTOINCREMENT, run_id INTEGER NOT NULL, model_id TEXT NOT NULL,
                  ts TEXT NOT NULL, rank INTEGER NOT NULL, item_id TEXT, title TEXT, price REAL, ship REAL,
                  total REAL, seller TEXT, url TEXT, condition TEXT, end_time TEXT, lot_count INTEGER NOT NULL DEFAULT 1);
                  INSERT INTO listing_snapshots(run_id, model_id, ts, rank, item_id, title, price, ship, total, seller, url, condition, end_time, lot_count)
                  VALUES(1, 'm', '2026-11-01T00:00:00Z', 1, 'x', 'old row', 100, 0, 100, 's', 'u', 'Used', '', 1);";
                cmd.ExecuteNonQuery();
            }

            // Opening with the new Db class migrates the schema in place.
            using var db = new Db(path);
            var snaps = db.LatestSnapshots("m", 5);
            Assert.Single(snaps);
            Assert.Equal("old row", snaps[0].Title);
            Assert.Equal("", snaps[0].Flag); // default for pre-existing rows

            // New flagged rows round-trip through the migrated table.
            db.InsertSnapshots(2, "m", DateTime.UtcNow, new[]
            {
                new ListingSnapshotRow { Rank = 1, ItemId = "y", Title = "new", Price = 1, Ship = 0, Total = 1, Flag = "untested" },
            });
            var after = db.LatestSnapshots("m", 5);
            Assert.Single(after);
            Assert.Equal("new", after[0].Title);
            Assert.Equal("untested", after[0].Flag);
        }
        finally { File.Delete(path); }
    }

    public void Dispose() => _db.Dispose();
}

public class ScanPipelineTests
{
    [Fact]
    public void Full_Filter_Pipeline_On_Mock_Results_Produces_Correct_Low3()
    {
        // Simulates the core of ScanService.FetchAndFilterAsync without HTTP.
        var catalog = GpuCatalog.LoadDefault();
        var filter = new ListingFilter(catalog, new FilterOptions());
        var model = catalog.Find("rtx-3080-10gb")!;

        var mock = new[]
        {
            new ListingCandidate { ItemId = "1", Title = "MSI RTX 3080 Ventus 3X 10G OC tested", Price = 419.99m, Shipping = 12.99m, Currency = "USD", Condition = "Used" },
            new ListingCandidate { ItemId = "2", Title = "NVIDIA RTX 3080 FE BROKEN FOR PARTS", Price = 79.99m, Shipping = 10m, Currency = "USD", Condition = "Used" },
            new ListingCandidate { ItemId = "3", Title = "RTX 3080 backplate only", Price = 15m, Shipping = 5m, Currency = "USD", Condition = "Used" },
            new ListingCandidate { ItemId = "4", Title = "Gigabyte RTX 3080 Gaming OC 10GB works perfectly", Price = 425m, Shipping = 0m, Currency = "USD", Condition = "Used" },
            new ListingCandidate { ItemId = "5", Title = "Zotac RTX 3080 Trinity 10GB excellent", Price = 430m, Shipping = 8m, Currency = "USD", Condition = "Used" },
            new ListingCandidate { ItemId = "6", Title = "RTX 3080 Ti FE", Price = 550m, Shipping = 0m, Currency = "USD", Condition = "Used" },
            new ListingCandidate { ItemId = "7", Title = "ASUS RTX 3080 TUF - UNTESTED as-is", Price = 250m, Shipping = 0m, Currency = "USD", Condition = "Used" },
            new ListingCandidate { ItemId = "8", Title = "NVIDIA RTX 3080 Founders - super sale price error, ships today", Price = 45m, Shipping = 0m, Currency = "USD", Condition = "Used" },
        };
        foreach (var l in mock) l.CardCount = ListingFilter.DetectCardCount(l.Title);

        var clean = new List<ListingCandidate>();
        var flagged = new List<ListingCandidate>();
        foreach (var l in mock)
        {
            l.RejectReason = filter.Evaluate(model, l);
            if (l.RejectReason != null) continue;
            if (l.FlagReason.Length == 0) clean.Add(l); else flagged.Add(l);
        }

        var valid = clean.OrderBy(l => l.PerCardTotal).ToList();
        Assert.Equal(3, valid.Count);                          // 1, 4, 5 clean
        Assert.Equal(2, flagged.Count);                        // 7 (untested/as-is), 8 (below floor)
        var top3 = valid.Take(3).ToList();
        var avg = top3.Average(l => (double)l.PerCardTotal);
        Assert.Equal("4", valid[0].ItemId);                              // 425.00 + free shipping beats 419.99 + 12.99
        Assert.Equal(425.0, (double)top3[0].PerCardTotal, 2);
        Assert.InRange(avg, 425, 440);
        Assert.All(valid, v => Assert.DoesNotContain("PARTS", v.Title, StringComparison.OrdinalIgnoreCase));
        Assert.All(flagged, f => Assert.True(f.FlagReason.Length > 0));
        Assert.Contains(flagged, f => f.ItemId == "7" && f.FlagReason.Contains("untested"));
        Assert.Contains(flagged, f => f.ItemId == "8" && f.FlagReason.Contains("scam floor"));
    }

    [Fact]
    public void Unknown_Shipping_Listing_Is_Visible_Not_Counted()
    {
        // v3.0 (the local-pickup report): a $199 card whose shipping cost eBay's
        // search API does not expose is NOT flagged anymore - it stays a clean,
        // visible listing. The stats gate in ScanService (Record) requires a known
        // shipping cost for the price point, so it never enters the stats as a
        // $199 total either.
        var catalog = GpuCatalog.LoadDefault();
        var filter = new ListingFilter(catalog, new FilterOptions());
        var model = catalog.Find("rtx-3080-10gb")!;

        var l = new ListingCandidate
        {
            ItemId = "9", Title = "MSI RTX 3080 Ventus 3X 10G OC tested working", Price = 199m,
            Shipping = null, Currency = "USD", Condition = "Used",
        };
        l.CardCount = 1;

        var reject = filter.Evaluate(model, l);
        Assert.Null(reject);                                        // never hidden - real card
        Assert.Equal("", l.FlagReason);                             // clean and visible...
        Assert.Equal(199m, l.Total);                                // ...total still shows item price...
        Assert.True(l.ShippingUnknown);                             // ...but the stats gate knows better
    }

    [Fact]
    public void Known_Free_Shipping_Is_Clean_And_Counted()
    {
        var catalog = GpuCatalog.LoadDefault();
        var filter = new ListingFilter(catalog, new FilterOptions());
        var model = catalog.Find("rtx-3080-10gb")!;

        var l = new ListingCandidate
        {
            ItemId = "10", Title = "MSI RTX 3080 Ventus 3X 10G OC tested working", Price = 199m,
            Shipping = 0m, Currency = "USD", Condition = "Used",
        };
        var reject = filter.Evaluate(model, l);
        Assert.Null(reject);
        Assert.Equal("", l.FlagReason);                             // explicitly free shipping is clean
    }
}

public class DemoSeederTests : IDisposable
{
    private readonly Db _db = new(Path.Combine(Path.GetTempPath(), $"gdh-demo-{Guid.NewGuid():N}.db"));

    [Fact]
    public void Seeding_And_Simulated_Scan_Produce_Queryable_Data()
    {
        var catalog = GpuCatalog.LoadDefault();
        DemoDataSeeder.SeedHistoryIfNeeded(_db, catalog);
        var (points, runs, _) = _db.Stats();
        Assert.True(points > 500, $"expected lots of demo points, got {points}");

        var models = catalog.Models.Take(5).ToList();
        var (ok, empty, err) = DemoDataSeeder.SimulateScan(_db, catalog, models);
        Assert.Equal(5, ok + empty);
        foreach (var m in models)
        {
            var snaps = _db.LatestSnapshots(m.Id, 5);
            if (snaps.Count > 0)
            {
                Assert.Equal(1, snaps[0].Rank);
                Assert.True(snaps[0].Total > 0);
            }
        }
        var latest = _db.LatestPoints();
        Assert.True(latest.Count >= 5);
    }

    public void Dispose() => _db.Dispose();
}

/// <summary>Single-item endpoint client tests: category path, item specifics, caching behavior.</summary>
public class GetItemTests
{
    [Fact]
    public async Task GetItem_Parses_Category_Path_And_Aspects()
    {
        using var server = new MockEbayServer();
        server.ItemDetails["v1|444|0"] = ("Computers/Tablets & Networking|Computer Components & Parts|Fans & Heatsinks",
            new Dictionary<string, string>
            {
                ["Cooling Component Included"] = "Fan with Heatsink",
                ["Compatible GPU Brand"] = "NVIDIA",
            });
        using var client = new EbayClient("appid", "certid", server.BaseUrl);

        var details = await client.GetItemAsync("v1|444|0");

        Assert.NotNull(details);
        Assert.Contains("Fans & Heatsinks", details!.CategoryPath);
        Assert.Equal("Fan with Heatsink", details.Aspects["Cooling Component Included"]);
        Assert.Equal(1, server.ItemCalls["v1|444|0"]);
    }

    [Fact]
    public async Task GetItem_Returns_Null_On_Http_Failure()
    {
        // Port 1 refuses every connection - the client must swallow it, not throw.
        using var client = new EbayClient("appid", "certid", "http://127.0.0.1:1");
        Assert.Null(await client.GetItemAsync("v1|123|0"));
    }

    [Fact]
    public void VerifyItemDetails_Rejects_Junk_Categories_Laptop_Parts_And_Part_Types()
    {
        // Junk category even with card-like specifics.
        Assert.NotNull(ListingFilter.VerifyItemDetails(
            "Computers/Tablets & Networking|Computer Components & Parts|Fans & Heatsinks",
            new Dictionary<string, string> { ["Chipset/GPU Model"] = "NVIDIA GeForce RTX 3080" }));

        // Laptop part by compatibility.
        Assert.NotNull(ListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Graphics/Video Cards",
            new Dictionary<string, string> { ["Compatible Product"] = "Laptop" }));

        // "Type" aspect admitting a part (not a card).
        Assert.NotNull(ListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Graphics/Video Cards",
            new Dictionary<string, string> { ["Type"] = "GPU Cooling Fan" }));
        Assert.NotNull(ListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Graphics/Video Cards",
            new Dictionary<string, string> { ["Type"] = "Water Block" }));

        // Live-data regression: REAL cards carry "Cooling Component Included: Fan with
        // Heatsink" - this must NEVER reject (v1.1.0-beta false positive).
        Assert.Null(ListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Graphics/Video Cards",
            new Dictionary<string, string> { ["Cooling Component Included"] = "Fan with Heatsink" }));
        Assert.Null(ListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Graphics/Video Cards",
            new Dictionary<string, string> { ["Cooling Component Type"] = "None/Video Card only" }));
        // "Type: Graphics Card" is a card, not a part.
        Assert.Null(ListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Graphics/Video Cards",
            new Dictionary<string, string> { ["Type"] = "Graphics Card" }));

        // A genuine card passes.
        Assert.Null(ListingFilter.VerifyItemDetails("Computers/Tablets & Networking|Computer Components & Parts|Graphics/Video Cards",
            new Dictionary<string, string>
            {
                ["Chipset/GPU Model"] = "NVIDIA GeForce RTX 3080",
                ["Brand"] = "MSI",
                ["Memory Size"] = "10 GB",
                ["Cooling Component Included"] = "Fan with Heatsink",
            }));

        // Missing details never reject (verification hiccup must not hide a deal).
        Assert.Null(ListingFilter.VerifyItemDetails("", new Dictionary<string, string>()));
    }
}

/// <summary>End-to-end scan against the mock server including the deep-verification layer.</summary>
public class DeepVerificationPipelineTests : IDisposable
{
    private readonly Db _db = new(Path.Combine(Path.GetTempPath(), $"gdh-verify-{Guid.NewGuid():N}.db"));

    private static AppSettings SettingsFor(MockEbayServer server) => new()
    {
        EbayAppId = "appid",
        EbayCertId = "certid",
        ZipCode = "98109",
        ApiBaseUrl = server.BaseUrl,
        // GPU-pipeline tests only - the mock serves GPU searches; sweeping the
        // other ~240 targets (RAM/drives/PSUs/boards/CPU) would only burn minutes.
        ScanRam = false, ScanDrives = false, ScanPsus = false, ScanCpus = false, ScanMotherboards = false,
    };

    [Fact]
    public async Task Verified_Junk_Is_Dropped_From_Stats_And_Cached_Across_Scans()
    {
        using var server = new MockEbayServer();
        // Item 444 is the cheapest clean listing (425.00 free shipping) - a card-like
        // title that passes the title filter, but its own category path reveals it is a
        // cooling part listed in the wrong (or right, for the seller) place.
        server.ItemDetails["444"] = ("Computers/Tablets & Networking|Computer Components & Parts|Fans & Heatsinks",
            new Dictionary<string, string> { ["Chipset/GPU Model"] = "NVIDIA GeForce RTX 3080" });

        var catalog = GpuCatalog.LoadDefault();
        var model = catalog.Find("rtx-3080-10gb")!;
        var scanner = new ScanService(catalog, _db, () => SettingsFor(server));

        await scanner.RunScanAsync("test", new[] { model }, new CancellationTokenSource());

        var point = _db.LatestPoints().Single(p => p.ModelId == "rtx-3080-10gb");
        Assert.Equal("111", point.Low1ItemId);                      // 444 dropped, 111 (432.98) is the new low
        // v3.1: 777 (unknown shipping, unresolvable from the item endpoint) is
        // demoted to the review queue - it no longer counts as a clean listing.
        Assert.Equal(2, point.ListingsValid);
        Assert.Equal(432.98, point.Low1Total, 2);
        Assert.DoesNotContain(_db.LatestSnapshots("rtx-3080-10gb", 10), s => s.ItemId == "444");

        // The rejection is cached: a second scan never fetches 444 again.
        var callsAfterFirst = server.ItemCalls["444"];
        Assert.Equal(1, callsAfterFirst);
        await scanner.RunScanAsync("test2", new[] { model }, new CancellationTokenSource());
        Assert.Equal(callsAfterFirst, server.ItemCalls["444"]);
        var cached = _db.GetVerification("444");
        Assert.NotNull(cached);
        Assert.False(cached!.Value.ok);
        Assert.Equal("verified category: Fans & Heatsinks", cached.Value.reason);
        Assert.Equal(-1.0, cached.Value.shipCost);   // -1 = fetched, eBay exposes no shipping
        Assert.Equal("", cached.Value.variationGroup); // "" = not a variation (v3.1)
    }

    [Fact]
    public async Task Items_With_Card_Like_Details_Pass_Verification()
    {
        using var server = new MockEbayServer();
        // Items missing from ItemDetails get the default card-like payload: verification
        // passes, the item is kept and the positive result is cached for later scans.
        var catalog = GpuCatalog.LoadDefault();
        var model = catalog.Find("rtx-3080-10gb")!;
        var scanner = new ScanService(catalog, _db, () => SettingsFor(server));

        await scanner.RunScanAsync("test", new[] { model }, new CancellationTokenSource());

        var point = _db.LatestPoints().Single(p => p.ModelId == "rtx-3080-10gb");
        Assert.Equal("444", point.Low1ItemId);                      // cheapest clean item survives
        Assert.True(point.ListingsValid >= 2);
        Assert.True(_db.GetVerification("444") is { ok: true });

        // Item 777 (search response exposes no shipping cost, and the item endpoint
        // exposes none either) is DEMOTED to the review queue with a stated reason
        // (v3.1 owner spec: unknown-shipping listings were clogging every category -
        // visible, but never clean). Its price is never recorded as if shipping were
        // free, and its snapshot keeps the -1 unknown marker.
        var snap777 = _db.LatestSnapshots("rtx-3080-10gb", 10).Single(s => s.ItemId == "777");
        Assert.True(snap777.IsFlagged);                             // review queue now (was clean in v3.0)
        Assert.Contains("shipping cost unknown", snap777.Flag);
        Assert.True(snap777.Ship < 0);                              // -1 = unknown, not free
        Assert.DoesNotContain(point.Low1ItemId, "777");            // never the stats' low1
        Assert.True(point.Low1Total < snap777.Total);
    }

    [Fact]
    public async Task Pre_V31_Cache_Rows_Are_Refetched_Once_For_The_Variation_Flag()
    {
        // The owner's leaked listing shape: an item verified BEFORE v3.1 (row has no
        // variation flag) that later turns out to be a multi-variation root. The
        // deep-verify pass must refetch such rows once and then reject the listing.
        using var server = new MockEbayServer();
        var catalog = GpuCatalog.LoadDefault();
        var model = catalog.Find("rtx-3080-10gb")!;
        var scanner = new ScanService(catalog, _db, () => SettingsFor(server));

        // Scan 1: normal - 444 verified clean, variation flag stored as "".
        await scanner.RunScanAsync("test", new[] { model }, new CancellationTokenSource());
        var firstCalls = server.ItemCalls["444"];
        Assert.Equal(1, firstCalls);

        // Simulate a pre-v3.1 row: the variation flag is NULL (unknown).
        using (var c = _db.OpenPublic())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "UPDATE item_verifications SET variation_group = NULL WHERE item_id = '444'";
            cmd.ExecuteNonQuery();
        }
        // The item endpoint now reveals 444 IS a variation root.
        server.ItemVariationGroup["444"] = "g9";

        await scanner.RunScanAsync("test2", new[] { model }, new CancellationTokenSource());

        // The old row was refetched exactly once more...
        Assert.Equal(firstCalls + 1, server.ItemCalls["444"]);
        // ...and the now-known variation root is rejected from every clean row.
        Assert.DoesNotContain(_db.LatestSnapshots("rtx-3080-10gb", 10), s => s.ItemId == "444" && s.Flag.Length == 0);
        var point = _db.LatestPoints().Single(p => p.ModelId == "rtx-3080-10gb");
        Assert.DoesNotContain(point.Low1ItemId, "444");
        // The rejection is cached - a third scan never refetches it again.
        await scanner.RunScanAsync("test3", new[] { model }, new CancellationTokenSource());
        Assert.Equal(firstCalls + 1, server.ItemCalls["444"]);
    }

    [Fact]
    public async Task Gpu_Variation_Listing_Is_Rejected_Outright()
    {
        // v3.1 owner spec: "I dont mind you just kicking out these big multi listings,
        // they are never worth it" - a GPU listing the item endpoint exposes as a
        // multi-variation group is rejected; its search price is only the cheapest
        // variant and can never be attributed honestly (the leaked 176133336765 shape).
        using var server = new MockEbayServer();
        server.ItemVariationGroup["444"] = "g9";   // 444 is the cheapest clean listing
        var catalog = GpuCatalog.LoadDefault();
        var model = catalog.Find("rtx-3080-10gb")!;
        var scanner = new ScanService(catalog, _db, () => SettingsFor(server));

        await scanner.RunScanAsync("test", new[] { model }, new CancellationTokenSource());

        // 444 never enters the stats or any clean row; 111 (432.98) is the low.
        var point = _db.LatestPoints().Single(p => p.ModelId == "rtx-3080-10gb");
        Assert.Equal("111", point.Low1ItemId);
        Assert.DoesNotContain(_db.LatestSnapshots("rtx-3080-10gb", 10), s => s.ItemId == "444");
        Assert.True(_db.GetVerification("444") is { ok: true });   // verified non-junk, still rejected as a pick-list
    }

    [Fact]
    public async Task Scan_Aborts_After_Consecutive_429s_Instead_Of_Burning_Quota()
    {
        // v3.1: three consecutive targets rate-limited by eBay (errorId 2001) stop
        // the scan - every further retry only burns quota that is already gone.
        using var server = new MockEbayServer();
        server.FailSearchesWith429 = true;
        var catalog = GpuCatalog.LoadDefault();
        var models = catalog.Models.Take(4).ToList();
        var scanner = new ScanService(catalog, _db, () => SettingsFor(server));

        var summary = await scanner.RunScanAsync("test", models, new CancellationTokenSource(TimeSpan.FromSeconds(60)));

        // The third consecutive 429 aborts the sweep: exactly 3 targets errored,
        // the fourth was never attempted (and its quota never spent).
        Assert.Equal(3, summary.ModelsErr);
        Assert.Equal(0, summary.ModelsOk);
        Assert.All(summary.Errors, e => Assert.Contains("429", e));
    }

    [Fact]
    public async Task Unknown_Shipping_Is_Patched_From_GetItem_And_Promoted_To_Clean()
    {
        using var server = new MockEbayServer();
        // The single-item endpoint DOES expose item 777's shipping: the deep-verification
        // pass must patch the cost, re-evaluate the listing and promote it to clean with
        // the real total ($450 + $12.50), and cache the cost for later scans.
        server.ItemShipping["777"] = 12.50m;
        var catalog = GpuCatalog.LoadDefault();
        var model = catalog.Find("rtx-3080-10gb")!;
        var scanner = new ScanService(catalog, _db, () => SettingsFor(server));

        await scanner.RunScanAsync("test", new[] { model }, new CancellationTokenSource());

        var snap = _db.LatestSnapshots("rtx-3080-10gb", 10).Single(s => s.ItemId == "777");
        Assert.False(snap.IsFlagged);                                // promoted: shipping now known
        Assert.Equal(12.50, snap.Ship, 2);
        Assert.Equal(462.50, snap.Total, 2);
        Assert.NotEqual(101, snap.Rank);                             // ranked among clean listings

        // Cached: a second scan applies the cost without refetching the item.
        var calls = server.ItemCalls["777"];
        Assert.Equal(1, calls);
        await scanner.RunScanAsync("test2", new[] { model }, new CancellationTokenSource());
        Assert.Equal(calls, server.ItemCalls["777"]);
        var snap2 = _db.LatestSnapshots("rtx-3080-10gb", 10).Single(s => s.ItemId == "777");
        Assert.False(snap2.IsFlagged);
        Assert.Equal(12.50, snap2.Ship, 2);
        Assert.True(_db.GetVerification("777") is { ok: true, shipCost: 12.50 });
    }

    public void Dispose() => _db.Dispose();
}

/// <summary>The v1.1 startup scrub: junk recorded by v1.0.x is deleted, clean history kept.</summary>
public class HistoryScrubTests : IDisposable
{
    private readonly Db _db = new(Path.Combine(Path.GetTempPath(), $"gdh-scrub-{Guid.NewGuid():N}.db"));

    [Fact]
    public void ScrubHistory_Removes_V10x_Junk_And_Keeps_Clean_Rows()
    {
        var catalog = GpuCatalog.LoadDefault();
        var filter = new ListingFilter(catalog, new FilterOptions());
        var now = DateTime.UtcNow;
        var run = _db.BeginRun("v1.0.x scan");

        // Real rows from the user's v1.0.x database (all junk), under the models they
        // actually polluted (heatsink for a 2080 Ti, a GTX 1080 Ti heatsink/fan, a
        // Yamaha stereo receiver and PC2-6400 RAM that collided with model names).
        var junk = new[]
        {
            new ListingSnapshotRow { Rank = 1, ItemId = "j1", Title = "heatsink for Palit RTX 2080 Ti", Price = 78, Ship = 3, Total = 81, Url = "u", Condition = "Used" },
            new ListingSnapshotRow { Rank = 2, ItemId = "j2", Title = "For ASUS ROG STRIX GTX1080Ti Heatsink Cooling Fan", Price = 82, Ship = 0, Total = 82, Url = "u", Condition = "Used" },
            new ListingSnapshotRow { Rank = 3, ItemId = "j3", Title = "Genuine OEM Original Parts for Yamaha RX-570 Stereo Receiver", Price = 15, Ship = 6, Total = 21, Url = "u", Condition = "Used" },
            new ListingSnapshotRow { Rank = 4, ItemId = "j4", Title = "KINGSTON 1 GB 1Rx8 PC2 6400 S 666 12 82. Memory stick.", Price = 20, Ship = 0, Total = 20, Url = "u", Condition = "Used" },
        };
        _db.InsertSnapshots(run, "rtx-2080-ti", now, new[] { junk[0] });
        _db.InsertSnapshots(run, "gtx-1080-ti", now, new[] { junk[1] });
        _db.InsertSnapshots(run, "rx-570-4gb", now, new[] { junk[2] });
        _db.InsertSnapshots(run, "rx-6400", now, new[] { junk[3] });
        // Clean rows that must survive.
        _db.InsertSnapshots(run, "rtx-3080-10gb", now, new[]
        {
            new ListingSnapshotRow { Rank = 1, ItemId = "c1", Title = "MSI GeForce RTX 3080 Ventus 3X 10G OC tested working", Price = 420, Ship = 0, Total = 420, Url = "u", Condition = "Used" },
        });
        // Price points: one backed by a junk lowest listing, one clean.
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "rtx-2080-ti", Ts = now, AvgLow3 = 85, Low1Price = 78, Low1Ship = 3,
            Low1Total = 81, Low1ItemId = "j1", Low1Title = "heatsink for Palit RTX 2080 Ti", ListingsFound = 50, ListingsValid = 5,
        });
        _db.InsertPricePoint(run, new PricePoint
        {
            RunId = run, ModelId = "rtx-3080-10gb", Ts = now, AvgLow3 = 430, Low1Price = 420, Low1Ship = 0,
            Low1Total = 420, Low1ItemId = "c1", Low1Title = "MSI GeForce RTX 3080 Ventus 3X 10G OC tested working", ListingsFound = 40, ListingsValid = 6,
        });

        var (pointsDeleted, snapsDeleted) = _db.ScrubHistory(catalog, filter);

        Assert.Equal(1, pointsDeleted);                                  // the junk-backed rtx-2080-ti point
        Assert.Equal(4, snapsDeleted);                                   // all four junk snapshots
        var remainingPoints = _db.LatestPoints();
        Assert.Single(remainingPoints);
        Assert.Equal("rtx-3080-10gb", remainingPoints[0].ModelId);
        var remainingSnaps = _db.LatestSnapshots("rtx-3080-10gb", 10);
        Assert.Single(remainingSnaps);
        Assert.Equal("c1", remainingSnaps[0].ItemId);

        // Idempotent: a second scrub finds nothing more to delete.
        var (p2, s2) = _db.ScrubHistory(catalog, filter);
        Assert.Equal(0, p2);
        Assert.Equal(0, s2);
    }

    public void Dispose() => _db.Dispose();
}
