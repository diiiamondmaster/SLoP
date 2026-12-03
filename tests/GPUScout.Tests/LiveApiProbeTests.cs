using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GPUScout.Core;
using Xunit;
using Xunit.Abstractions;

namespace GPUScout.Tests;

/// <summary>
/// Live API probe - runs ONLY when real credentials are provided via environment
/// variables (EBAY_APP_ID / EBAY_CERT_ID), so CI and normal test runs skip it.
/// Exercises the exact production pipeline (search -> parse -> title filter ->
/// deep verification) against api.ebay.com and prints every verdict for human
/// review: the bar is zero junk among clean listings, zero real cards rejected.
/// </summary>
public class LiveApiProbeTests
{
    private readonly ITestOutputHelper _out;
    public LiveApiProbeTests(ITestOutputHelper output) => _out = output;

    private static string? AppId => Environment.GetEnvironmentVariable("EBAY_APP_ID");
    private static string? CertId => Environment.GetEnvironmentVariable("EBAY_CERT_ID");

    [Fact]
    public async Task Live_Pipeline_Produces_Reviewable_Clean_Listings()
    {
        if (string.IsNullOrEmpty(AppId) || string.IsNullOrEmpty(CertId))
        {
            _out.WriteLine("EBAY_APP_ID / EBAY_CERT_ID not set - skipping live probe.");
            return;
        }

        var catalog = GpuCatalog.LoadDefault();
        var filter = new ListingFilter(catalog, new FilterOptions());

        // The models whose v1.0.x results were >90% junk (heatsinks, laptop parts,
        // model-number collisions), including every reworked collision-prone query.
        var modelIds = new[]
        {
            "gtx-1050-ti", "gtx-1060-6gb", "rtx-3080-10gb", "rtx-4060-ti-8gb",
            "rx-570-4gb", "rx-6400", "rx-5600-xt", "titan-xp", "gt-1030", "rx-580-8gb",
        };

        using var client = new EbayClient(AppId!, CertId!, EbayClient.DefaultBaseUrl);
        foreach (var id in modelIds)
        {
            var model = catalog.Find(id);
            if (model is null) { _out.WriteLine($"!! model {id} not in catalog"); continue; }

            var results = await client.SearchAsync(model.SearchQuery, model.ApiPriceFloor, "10001",
                "US", limit: 60, offset: 0, ct: CancellationToken.None);
            _out.WriteLine($"\n=== {model.Name} ({id}): {results.Count} raw results ===");

            var clean = new List<ListingCandidate>();
            var flagged = new List<ListingCandidate>();
            int rejected = 0;
            foreach (var l in results)
            {
                l.CardCount = ListingFilter.DetectCardCount(l.Title);
                l.RejectReason = filter.Evaluate(model, l);
                if (l.RejectReason != null) { rejected++; continue; }
                if (l.FlagReason.Length == 0) clean.Add(l); else flagged.Add(l);
            }
            clean.Sort((a, b) => a.PerCardTotal.CompareTo(b.PerCardTotal));
            flagged.Sort((a, b) => a.PerCardTotal.CompareTo(b.PerCardTotal));
            _out.WriteLine($"  rejected: {rejected}, flagged: {flagged.Count}, clean: {clean.Count}");

            // Deep verification on the cheapest 5 clean + cheapest 2 flagged.
            foreach (var l in clean.Take(5).Concat(flagged.Take(2)).ToList())
            {
                var d = await client.GetItemAsync(l.ItemId, "10001", CancellationToken.None);
                if (d is null) { _out.WriteLine($"  [unverified] {l.PerCardTotal,8:F2}  {Trunc(l.Title)}"); continue; }
                var reason = ListingFilter.VerifyItemDetails(d.CategoryPath, d.Aspects);
                if (reason != null)
                {
                    _out.WriteLine($"  [VERIFY-REJECT: {reason}] {Trunc(l.Title)}");
                    if (clean.Contains(l)) clean.Remove(l); else flagged.Remove(l);
                }
            }

            _out.WriteLine("  --- CLEAN (enter statistics) ---");
            foreach (var l in clean.Take(5))
                _out.WriteLine($"   ${l.Price,8:F2} + ${(l.Shipping ?? 0m),6:F2} = {l.PerCardTotal,8:F2}  shipKnown={l.Shipping.HasValue}  {Trunc(l.Title)}   [{l.PrimaryCategory}]");
            _out.WriteLine("  --- FLAGGED (review queue) ---");
            foreach (var l in flagged.Take(3))
                _out.WriteLine($"   ${l.Price,8:F2} + ${(l.Shipping ?? 0m),6:F2} = {l.PerCardTotal,8:F2}  {Trunc(l.Title)}   ({Trunc(l.FlagReason)})");

            // Machine assertion: every clean listing is the right model, USD, positive.
            Assert.All(clean, l => Assert.True(catalog.TitleMatches(model, l.Title), $"wrong model: {l.Title}"));
            Assert.All(clean, l => Assert.Equal("USD", l.Currency, ignoreCase: true));
            Assert.All(clean, l => Assert.True(l.PerCardTotal > 0));
        }
        _out.WriteLine($"\nAPI calls used: {client.ApiCallCount}");
    }

    private static string Trunc(string s) => s.Length <= 100 ? s : s[..100] + "...";
}
