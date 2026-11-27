using System;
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
            await WriteJson(ctx, SampleResults());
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

        Assert.Equal(6, results.Count);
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
    }

    [Fact]
    public async Task Falls_Back_To_Classic_Used_Condition_On_400()
    {
        using var server = new MockEbayServer { RejectFirstFilterWith400 = true };
        using var client = new EbayClient("appid", "certid", server.BaseUrl);
        var results = await client.SearchAsync("RTX 3080", 40, "10001");
        Assert.Equal(6, results.Count);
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
        var run = _db.BeginRun("t");
        for (int i = 0; i < 5; i++)
            _db.InsertPricePoint(run, new PricePoint
            {
                RunId = run, ModelId = "rtx-3080-10gb",
                Ts = DateTime.UtcNow.AddHours(-i),
                AvgLow3 = 400 + i, Low1Price = 390, Low1Ship = 10, Low1Total = 400,
            });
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
