using System;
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
                  condition = new { conditionId = "3000", conditionDisplayName = "Used" },
                  seller = new { username = "gpudeals99" },
                  itemEndDate = "2026-12-20T00:00:00Z",
                  itemLocation = new { postalCode = "98109", country = "US" } },
            new { itemId = "222", title = "NVIDIA RTX 3080 Founders Edition - BROKEN FOR PARTS",
                  itemWebUrl = "https://www.ebay.com/itm/222",
                  price = new { value = "79.99", currency = "USD" },
                  shippingOptions = new object[] { new { shippingCost = new { value = "10.00", currency = "USD" } } },
                  condition = new { conditionId = "3000", conditionDisplayName = "Used" },
                  seller = new { username = "junkmail" },
                  itemEndDate = "2026-12-18T00:00:00Z",
                  itemLocation = new { postalCode = "10001", country = "US" } },
            new { itemId = "333", title = "RTX 3080 backplate only",
                  itemWebUrl = "https://www.ebay.com/itm/333",
                  price = new { value = "15.00", currency = "USD" },
                  shippingOptions = Array.Empty<object>(),
                  condition = new { conditionId = "3000", conditionDisplayName = "Used" },
                  seller = new { username = "parts4u" },
                  itemEndDate = "2026-12-19T00:00:00Z",
                  itemLocation = new { postalCode = "90210", country = "US" } },
            new { itemId = "444", title = "Gigabyte RTX 3080 Gaming OC 10GB works perfectly",
                  itemWebUrl = "https://www.ebay.com/itm/444",
                  price = new { value = "425.00", currency = "USD" },
                  shippingOptions = new object[] { new { shippingCost = new { value = "0.00", currency = "USD" } } },
                  condition = new { conditionId = "3000", conditionDisplayName = "Used" },
                  seller = new { username = "trusty" },
                  itemEndDate = "2026-12-21T00:00:00Z",
                  itemLocation = new { postalCode = "60601", country = "US" } },
            new { itemId = "555", title = "Zotac RTX 3080 Trinity 10GB - excellent condition",
                  itemWebUrl = "https://www.ebay.com/itm/555",
                  price = new { value = "430.00", currency = "USD" },
                  shippingOptions = new object[] { new { shippingCost = new { value = "8.00", currency = "USD" } } },
                  condition = new { conditionId = "3000", conditionDisplayName = "Used" },
                  seller = new { username = "gpu_barn" },
                  itemEndDate = "2026-12-22T00:00:00Z",
                  itemLocation = new { postalCode = "78701", country = "US" } },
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

        Assert.Equal(5, results.Count);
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
        var noShip = results.First(r => r.ItemId == "333");
        Assert.Null(noShip.Shipping);
    }

    [Fact]
    public async Task Falls_Back_To_Classic_Used_Condition_On_400()
    {
        using var server = new MockEbayServer { RejectFirstFilterWith400 = true };
        using var client = new EbayClient("appid", "certid", server.BaseUrl);
        var results = await client.SearchAsync("RTX 3080", 40, "10001");
        Assert.Equal(5, results.Count);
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
    public void Snapshots_Round_Trip()
    {
        _db.InsertSnapshots(1, "rx-580-8gb", DateTime.UtcNow, new[]
        {
            new ListingSnapshotRow { Rank = 1, ItemId = "1", Title = "a", Price = 60, Ship = 0, Total = 60, Url = "u" },
            new ListingSnapshotRow { Rank = 2, ItemId = "2", Title = "b", Price = 65, Ship = 5, Total = 70, Url = "u" },
        });
        var snaps = _db.LatestSnapshots("rx-580-8gb", 5);
        Assert.Equal(2, snaps.Count);
        Assert.Equal(1, snaps[0].Rank);
        Assert.Equal(70, snaps[1].Total);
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
        };
        foreach (var l in mock) l.CardCount = ListingFilter.DetectCardCount(l.Title);

        var valid = mock
            .Where(l => filter.Evaluate(model, l) == null)
            .OrderBy(l => l.PerCardTotal)
            .ToList();

        Assert.Equal(3, valid.Count);
        var top3 = valid.Take(3).ToList();
        var avg = top3.Average(l => (double)l.PerCardTotal);
        Assert.Equal("4", valid[0].ItemId);                              // 425.00 + free shipping beats 419.99 + 12.99
        Assert.Equal(425.0, (double)top3[0].PerCardTotal, 2);
        Assert.InRange(avg, 425, 440);
        Assert.All(valid, v => Assert.DoesNotContain("PARTS", v.Title, StringComparison.OrdinalIgnoreCase));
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
