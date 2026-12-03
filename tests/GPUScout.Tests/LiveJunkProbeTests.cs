using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GPUScout.Core;
using Xunit;
using Xunit.Abstractions;

namespace GPUScout.Tests;

/// <summary>Junk-focused probe: what do real cooling parts / laptop modules look like
/// in the single-item API (category + aspects), compared to real cards?</summary>
public class LiveJunkProbeTests
{
    private readonly ITestOutputHelper _out;
    public LiveJunkProbeTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task Dump_Junk_And_Real_Item_Details()
    {
        var appId = Environment.GetEnvironmentVariable("EBAY_APP_ID");
        var certId = Environment.GetEnvironmentVariable("EBAY_CERT_ID");
        if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(certId)) { _out.WriteLine("skip"); return; }

        // RX 6400 reject-reason dump (v1.1 probe found 60/60 rejected - why?).
        var catalog = GpuCatalog.LoadDefault();
        var filter = new ListingFilter(catalog, new FilterOptions());
        var m6400 = catalog.Find("rx-6400")!;
        using var probe = new EbayClient(appId, certId, EbayClient.DefaultBaseUrl);
        var r6400 = await probe.SearchAsync(m6400.SearchQuery, m6400.ApiPriceFloor, "10001", "US",
            limit: 60, offset: 0, ct: CancellationToken.None);
        _out.WriteLine($"#### RX 6400: {r6400.Count} results, reject reasons:");
        foreach (var g in r6400.GroupBy(r =>
                     {
                         r.CardCount = ListingFilter.DetectCardCount(r.Title);
                         var reason = filter.Evaluate(m6400, r);
                         return reason ?? $"KEEP {(r.FlagReason.Length == 0 ? "clean" : "flag: " + r.FlagReason)}";
                     })
                     .OrderByDescending(g => g.Count()))
            _out.WriteLine($"  [{g.Count(),2}x] {g.Key}\n        e.g. {Trunc(g.First().Title)}");

        using var client = new EbayClient(appId, certId, EbayClient.DefaultBaseUrl);

        // Queries that surface parts/accessories (the junk that motivated deep verification).
        var junkQueries = new[] { "GTX 1050 Ti replacement fan", "RTX 3080 heatsink", "GTX 1060 cooling fan" };
        foreach (var q in junkQueries)
        {
            var results = await client.SearchAsync(q, 5, "10001", "US", limit: 8, offset: 0, ct: CancellationToken.None);
            _out.WriteLine($"\n#### QUERY: {q} -> {results.Count} results");
            foreach (var item in results.Take(6))
            {
                var d = await client.GetItemAsync(item.ItemId, "10001", CancellationToken.None);
                if (d is null) { _out.WriteLine($"  {Trunc(item.Title)}\n    [unverified]"); continue; }
                _out.WriteLine($"  {Trunc(item.Title)}");
                _out.WriteLine($"    cat: {d.CategoryPath}");
                _out.WriteLine($"    aspects: {string.Join(" | ", d.Aspects.Select(kv => $"{kv.Key}={kv.Value}"))}");
            }
        }

        // Real cards for comparison (their "Cooling Component Type" values).
        _out.WriteLine("\n#### REAL CARDS:");
        var realQuery = "GTX 1060 6GB graphics card";
        var reals = await client.SearchAsync(realQuery, 30, "10001", "US", limit: 10, offset: 0, ct: CancellationToken.None);
        foreach (var item in reals.Where(r => r.Title.ToLowerInvariant().Contains("1060")).Take(6))
        {
            var d = await client.GetItemAsync(item.ItemId, "10001", CancellationToken.None);
            if (d is null) continue;
            _out.WriteLine($"  {Trunc(item.Title)}");
            _out.WriteLine($"    cat: {d.CategoryPath}");
            _out.WriteLine($"    aspects: {string.Join(" | ", d.Aspects.Select(kv => $"{kv.Key}={kv.Value}"))}");
        }
    }

    private static string Trunc(string s) => s.Length <= 90 ? s : s[..90] + "...";
}
