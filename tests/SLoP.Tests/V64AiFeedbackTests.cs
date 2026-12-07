using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SLoP.Core;
using SLoP.Views;
using Xunit;
using Xunit.Abstractions;

namespace SLoP.Tests;

/// <summary>v6.4: the owner's feedback round - local-AI tie-breaker, seller-trust
/// rework, kick reasons with undo, and the deal watcher. The AI tests run against a
/// mock OpenAI-compatible endpoint (the same protocol Ollama/LM Studio/llama.cpp
/// speak), so nothing here needs a real model or a Windows machine.</summary>
public class V64AiFeedbackTests
{
    private readonly ITestOutputHelper _out;
    public V64AiFeedbackTests(ITestOutputHelper output) => _out = output;

    // ---------------- mock OpenAI-compatible endpoint ----------------

    private sealed class MockAiServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        public string BaseUrl { get; }
        public int Hits { get; private set; }
        public string ResponseBody { get; set; } =
            """{"choices":[{"message":{"content":"{\"is_the_part\": true, \"confidence\": 0.9, \"placeholder_image\": false, \"reason\": \"a working card\"}"}}]}""";
        /// <summary>v7.2: queued responses for two-pass tests; empty = ResponseBody.</summary>
        public Queue<string> Responses { get; } = new();
        public string? LastRequestJson { get; private set; }

        public MockAiServer()
        {
            var port = 23000 + new Random().Next(0, 900);
            BaseUrl = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add($"{BaseUrl}/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (_listener.IsListening)
                    {
                        var ctx = await _listener.GetContextAsync();
                        Hits++;
                        using var reader = new StreamReader(ctx.Request.InputStream);
                        LastRequestJson = await reader.ReadToEndAsync();
                        var body = Encoding.UTF8.GetBytes(Responses.Count > 0 ? Responses.Dequeue() : ResponseBody);
                        ctx.Response.ContentType = "application/json";
                        ctx.Response.ContentLength64 = body.Length;
                        await ctx.Response.OutputStream.WriteAsync(body);
                        ctx.Response.Close();
                    }
                }
                catch { /* listener stopped */ }
            });
        }

        public void Dispose()
        {
            try { _listener.Stop(); } catch { }
            try { _listener.Close(); } catch { }
        }
    }

    private static AppSettings SettingsFor(MockAiServer server, bool enabled = true) => new()
    {
        AiReviewEnabled = enabled,
        AiUseBundled = false,
        AiEndpoint = server.BaseUrl,
        AiModel = "test-model",
        AiBudgetPerScan = 40,
    };

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), "slop-v64-" + Guid.NewGuid().ToString("N") + ".db");

    // ---------------- AI reviewer ----------------

    [Fact]
    public async Task Ai_Disabled_Makes_No_Calls()
    {
        using var server = new MockAiServer();
        var settings = SettingsFor(server, enabled: false);
        using var db = new Db(TempDbPath());
        using var ai = new AiReviewer(() => settings, db);
        Assert.False(ai.IsEnabled);
        var v = await ai.ReviewAsync("v64|1|0", "NVIDIA RTX 3080 10GB tested working", "RTX 3080", "", null);
        Assert.Null(v);
        Assert.Equal(0, server.Hits);
    }

    [Fact]
    public async Task Ai_Parses_Verdict_And_Caches_By_Item()
    {
        using var server = new MockAiServer();
        var settings = SettingsFor(server);
        using var db = new Db(TempDbPath());
        using var ai = new AiReviewer(() => settings, db);

        var v = await ai.ReviewAsync("v64|2|0", "NVIDIA RTX 3080 10GB tested working", "RTX 3080", "", null);
        Assert.NotNull(v);
        Assert.True(v!.IsThePart);
        Assert.True(v.Confidence >= 0.9);
        Assert.Equal("a working card", v.Reason);
        Assert.Equal(1, server.Hits);

        // The same item+title is served from the SQLite cache - no second call.
        var cached = await ai.ReviewAsync("v64|2|0", "NVIDIA RTX 3080 10GB tested working", "RTX 3080", "", null);
        Assert.NotNull(cached);
        Assert.True(cached!.IsThePart);
        Assert.Equal(1, server.Hits);

        // A changed title invalidates the cache entry (fresh call).
        var fresh = await ai.ReviewAsync("v64|2|0", "NVIDIA RTX 3080 10GB BROKEN for parts", "RTX 3080", "", null);
        Assert.NotNull(fresh);
        Assert.Equal(2, server.Hits);
    }

    [Fact]
    public async Task Ai_Tolerates_Markdown_Fences_And_Garbage()
    {
        using var server = new MockAiServer();
        var settings = SettingsFor(server);
        using var db = new Db(TempDbPath());
        using var ai = new AiReviewer(() => settings, db);

        server.ResponseBody = """{"choices":[{"message":{"content":"```json\n{\"is_the_part\": false, \"confidence\": 0.85, \"placeholder_image\": true, \"reason\": \"it is a fan\"}\n```"}}]}""";
        var v = await ai.ReviewAsync("v64|3|0", "NVIDIA RTX 3080 fan", "RTX 3080", "", null);
        Assert.NotNull(v);
        Assert.False(v!.IsThePart);
        Assert.True(v.PlaceholderImage);

        server.ResponseBody = "that is not json at all";
        var none = await ai.ReviewAsync("v64|4|0", "RTX 3080", "RTX 3080", "", null);
        Assert.Null(none);           // garbage degrades to the rule engine, never an error

        server.ResponseBody = "{ \"choices\": [] }";
        var none2 = await ai.ReviewAsync("v64|5|0", "RTX 3080", "RTX 3080", "", null);
        Assert.Null(none2);
    }

    [Fact]
    public async Task Ai_Vision_Request_Carries_The_Image()
    {
        using var server = new MockAiServer();
        var settings = SettingsFor(server);
        settings.AiImageCheckEnabled = true;
        settings.AiVisionModel = "moondream";
        using var db = new Db(TempDbPath());
        using var ai = new AiReviewer(() => settings, db);

        var tinyJpeg = new byte[220];
        for (var i = 0; i < tinyJpeg.Length; i++) tinyJpeg[i] = (byte)(i % 251);
        var v = await ai.ReviewAsync("v64|6|0", "RTX 3080 with photo", "RTX 3080", "http://img/1.jpg", tinyJpeg);
        Assert.NotNull(v);
        Assert.NotNull(server.LastRequestJson);
        using var doc = JsonDocument.Parse(server.LastRequestJson!);
        var model = doc.RootElement.GetProperty("model").GetString();
        Assert.Equal("moondream", model);      // the vision model is used when configured
        var content = doc.RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.Equal(2, content.GetArrayLength());   // text + image_url parts
        Assert.Equal("image_url", content[1].GetProperty("type").GetString());
    }

    // ---------------- seller trust (owner spec) ----------------

    [Fact]
    public void Unrated_Sellers_Are_Clean_Bad_Reviews_Flag()
    {
        // Parts (RAM example): a zero-feedback gamer selling old gear stays clean;
        // a 60%-positive seller gets flagged into the review queue.
        var filter = new PartListingFilter(new PartFilterOptions { MinSellerFeedbackPct = 90 });
        var series = PartsCatalog.Find("ram-ddr4-16gb")!;
        var cleanCandidate = Candidate("Samsung 16GB DDR4 3200 stick", sellerPct: null, score: 0);
        var clean = filter.Evaluate(series, cleanCandidate, null);
        Assert.NotNull(clean);
        Assert.Equal("", clean!.FlagReason);

        var bad = filter.Evaluate(series, Candidate("Samsung 16GB DDR4 3200 stick", sellerPct: 60, score: 100), null);
        Assert.NotNull(bad);
        Assert.Contains("seller feedback 60% positive", bad!.FlagReason);

        // GPU side: unrated clean, bad reviews flagged (v6.4 default 90%). Evaluate
        // returns the REJECT reason (null = accepted) and flags the candidate itself.
        var gpu = new ListingFilter(GpuCatalog.LoadDefault(), new FilterOptions());
        var model = GpuCatalog.LoadDefault().Find("rtx-3080-10gb")!;
        var unratedCandidate = Gpu("NVIDIA GeForce RTX 3080 10GB tested working", sellerPct: null, score: 0);
        Assert.Null(gpu.Evaluate(model, unratedCandidate, null));
        Assert.Equal("", unratedCandidate.FlagReason);
        var badCandidate = Gpu("NVIDIA GeForce RTX 3080 10GB tested working", sellerPct: 55, score: 500);
        Assert.Null(gpu.Evaluate(model, badCandidate, null));
        Assert.Contains("seller feedback 55% positive", badCandidate.FlagReason);
    }

    private static ListingCandidate Candidate(string title, double? sellerPct, int score) => new()
    {
        ItemId = "v64|" + Math.Abs(title.GetHashCode()) + "|0",
        Title = title, Price = 30m, Shipping = 0m, Currency = "USD",
        Condition = "Used", ConditionId = "3000", PrimaryCategory = "Computer Memory (RAM)",
        Seller = "anyone", SellerFeedbackScore = score, SellerFeedbackPct = sellerPct,
    };

    private static ListingCandidate Gpu(string title, double? sellerPct, int score) => new()
    {
        ItemId = "v64|" + Math.Abs(title.GetHashCode()) + "|0",
        Title = title, Price = 400m, Shipping = 0m, Currency = "USD",
        Condition = "Used", ConditionId = "3000", PrimaryCategory = "Graphics/Video Cards",
        Seller = "anyone", SellerFeedbackScore = score, SellerFeedbackPct = sellerPct,
    };

    // ---------------- kick: reason, undo, digest ----------------

    [Fact]
    public void Kick_Reasons_Available_For_The_Dialog()
    {
        Assert.Contains(ListingKick.QuickReasons, r => r.StartsWith("mis-click"));
        Assert.Contains(ListingKick.QuickReasons, r => r.StartsWith("accessory"));
    }

    [Fact]
    public void Kick_Unkick_Restore_Roundtrip()
    {
        var dbPath = TempDbPath();
        var kickedPath = dbPath + ".kicked";
        using var db = new Db(dbPath);
        using var kicked = new KickedListings(kickedPath);

        var runId = db.BeginRun("test", false);
        var row = new ListingSnapshotRow
        {
            ModelId = "ram-ddr4-16gb", Ts = DateTime.UtcNow, Rank = 1, ItemId = "v64|kick|0",
            Title = "Samsung 16GB DDR4 stick", Price = 25, Ship = 2, Total = 27,
            Seller = "s", Url = "https://ebay.com/itm/1", Condition = "Used", EndTime = "",
        };
        db.ReplaceSnapshots(runId, "ram-ddr4-16gb", DateTime.UtcNow, new[] { row });
        Assert.Single(db.LatestSnapshots("ram-ddr4-16gb", 5));

        // Kick: capture -> record with reason -> delete.
        var restore = db.CaptureListingRows(row.ItemId);
        Assert.NotEqual("", restore);
        kicked.Kick(row, "RAM", "ram-ddr4-16gb", "DDR4 16GB", "accessory - bracket only", restore);
        Assert.True(kicked.IsKicked(row.ItemId));
        db.DeleteListingEverywhere(row.ItemId);
        Assert.Empty(db.LatestSnapshots("ram-ddr4-16gb", 5));

        // Unkick: the exact rows come back and the skip list forgets the item.
        var payload = kicked.Unkick(row.ItemId);
        Assert.NotNull(payload);
        var restored = db.RestoreListingRows(payload!);
        Assert.True(restored >= 1);
        Assert.False(kicked.IsKicked(row.ItemId));
        var back = db.LatestSnapshots("ram-ddr4-16gb", 5);
        Assert.Single(back);
        Assert.Equal(row.ItemId, back[0].ItemId);
        Assert.Equal(27.0, back[0].Total);

        // A double restore is a no-op (duplicate-safe).
        Assert.Equal(0, db.RestoreListingRows(payload!));
    }

    [Fact]
    public void Kicked_Digest_Groups_By_Reason()
    {
        var kickedPath = TempDbPath() + ".kicked";
        using var kicked = new KickedListings(kickedPath);
        kicked.Kick(Snap("v64|d1|0", "ASUS RTX 3080 backplate"), "GPU", "g", "RTX 3080", "accessory - it is a backplate");
        kicked.Kick(Snap("v64|d2|0", "GTX 1060 3GB for parts"), "GPU", "g", "GTX 1060", "for parts - dead card");
        var path = Path.Combine(Path.GetTempPath(), "slop-digest-" + Guid.NewGuid().ToString("N") + ".md");
        kicked.ExportDigest(path);
        var text = File.ReadAllText(path);
        Assert.Contains("# Kicked-listing digest", text);
        Assert.Contains("## accessory (1)", text);
        Assert.Contains("## for parts (1)", text);
        File.Delete(path);
    }

    private static ListingSnapshotRow Snap(string itemId, string title) => new()
    {
        ItemId = itemId, Title = title, Price = 10, Ship = 0, Total = 10, EndTime = "",
    };

    // ---------------- deal watcher ----------------

    [Fact]
    public void Deal_Watcher_Alerts_On_New_20pct_Drop_Only()
    {
        var dbPath = TempDbPath();
        using var db = new Db(dbPath);
        var now = DateTime.UtcNow;
        void Scan(string runName, string itemId, string title, double total)
        {
            var run = db.BeginRun(runName, false);
            db.ReplaceSnapshots(run, "psu-650w", DateTime.UtcNow, new[] { SnapRow(itemId, title, total) });
            db.InsertPricePoint(run, new PricePoint
            {
                RunId = run, ModelId = "psu-650w", Ts = DateTime.UtcNow,
                AvgLow3 = total, Low1Total = total, Low1ItemId = itemId, Low1Title = title,
            });
        }
        Scan("w1", "v64|w1|0", "Corsair RM650x", 60);
        var first = DealWatcher.Evaluate(db);
        Assert.Equal(0, first);            // first sighting only sets the baseline
        Assert.Empty(db.RecentDealAlerts(10));

        // Same item, slightly cheaper: not a deal (same item id).
        Scan("w2", "v64|w1|0", "Corsair RM650x", 55);
        Assert.Equal(0, DealWatcher.Evaluate(db));

        // A NEW item at 25% below the running best: that is a deal.
        Scan("w3", "v64|w3|0", "EVGA 650 GQ like new", 41);
        var alerts = DealWatcher.Evaluate(db);
        Assert.Equal(1, alerts);
        var recorded = db.RecentDealAlerts(10);
        Assert.Single(recorded);
        Assert.Equal("v64|w3|0", recorded[0].itemId);
        Assert.Equal("psu-650w", recorded[0].modelId);
        Assert.True(recorded[0].total < recorded[0].baseline * 0.8);

        // The baseline followed the market down: no repeat alert next scan.
        Assert.Equal(0, DealWatcher.Evaluate(db));
    }

    private static ListingSnapshotRow SnapRow(string itemId, string title, double total) => new()
    {
        ItemId = itemId, Title = title, Price = total, Ship = 0, Total = total,
        EndTime = DateTime.UtcNow.AddHours(3).ToString("o"), Condition = "Used", Url = "https://ebay.com/itm/" + itemId,
    };

    // ---------------- BIN-only stays pinned ----------------

    [Fact]
    public void Buying_Options_Stay_Buy_It_Now_Only()
    {
        // The owner's rule: no auctions, ever - only Buy-It-Now prices.
        Assert.Contains("buyingOptions:{FIXED_PRICE}", Src("EbayClient.cs"));
        Assert.DoesNotContain("AUCTION", Src("EbayClient.cs").Split("buyingOptions")[1].Split('}')[0]);
    }

    private static string Src(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 9 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SLoP", "Core", file);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        return "";
    }

    // ---------------- v7.2: two-pass review ----------------

    [Fact]
    public async Task Two_Pass_Review_Merges_Agreeing_Verdicts()
    {
        using var server = new MockAiServer();
        server.Responses.Enqueue("""{"choices":[{"message":{"content":"{\"is_the_part\": false, \"confidence\": 0.92, \"placeholder_image\": false, \"reason\": \"empty box\"}"}}]}""");
        server.Responses.Enqueue("""{"choices":[{"message":{"content":"{\"is_the_part\": false, \"confidence\": 0.88, \"placeholder_image\": false, \"reason\": \"box only\"}"}}]}""");
        var settings = SettingsFor(server);
        using var db = new Db(TempDbPath());
        using var ai = new AiReviewer(() => settings, db);
        var v = await ai.ReviewTwiceAsync("v72|1|0", "AMD Ryzen 5 3600 empty box", "Ryzen 5 3600", "", null);
        Assert.NotNull(v);
        Assert.False(v!.IsThePart);
        Assert.Equal(0.88, v.Confidence, 2);
        Assert.Contains("empty box", v.Reason);
        Assert.Equal(2, server.Hits);
    }

    [Fact]
    public async Task Two_Pass_Review_Returns_A_Split_Verdict_Below_Thresholds()
    {
        using var server = new MockAiServer();
        server.Responses.Enqueue("""{"choices":[{"message":{"content":"{\"is_the_part\": false, \"confidence\": 0.95, \"placeholder_image\": false, \"reason\": \"junk\"}"}}]}""");
        server.Responses.Enqueue("""{"choices":[{"message":{"content":"{\"is_the_part\": true, \"confidence\": 0.9, \"placeholder_image\": false, \"reason\": \"looks fine\"}"}}]}""");
        var settings = SettingsFor(server);
        using var db = new Db(TempDbPath());
        using var ai = new AiReviewer(() => settings, db);
        var v = await ai.ReviewTwiceAsync("v72|2|0", "AMD Ryzen 5 3600", "Ryzen 5 3600", "", null);
        Assert.NotNull(v);
        Assert.Equal(0.49, v!.Confidence, 2);
        Assert.Contains("split", v.Reason);
    }
}
