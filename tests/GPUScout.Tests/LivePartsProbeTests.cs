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
/// Live parts probe - runs ONLY with real credentials (EBAY_APP_ID / EBAY_CERT_ID).
/// Runs the exact production parts pipeline (search -> parse -> RAM/drive filter)
/// against api.ebay.com for a spread of RAM and drive series and prints every
/// verdict for human review. Bar: zero junk among clean listings, zero real
/// parts lost, junk listings must name a reason.
/// </summary>
public class LivePartsProbeTests
{
    private readonly ITestOutputHelper _out;
    public LivePartsProbeTests(ITestOutputHelper output) => _out = output;

    private static string? AppId => Environment.GetEnvironmentVariable("EBAY_APP_ID");
    private static string? CertId => Environment.GetEnvironmentVariable("EBAY_CERT_ID");

    public static IEnumerable<object[]> SeriesIds()
    {
        yield return new object[] { "ram-ddr3-1333" };
        yield return new object[] { "ram-ddr3-1600" };
        yield return new object[] { "ram-ddr3-ecc-1600" };
        yield return new object[] { "ram-ddr4-2400" };
        yield return new object[] { "ram-ddr4-3200" };
        yield return new object[] { "ram-ddr4-3600" };
        yield return new object[] { "ram-ddr4-4000" };
        yield return new object[] { "ram-ddr4-ecc-3200" };
        yield return new object[] { "ram-ddr5-4800" };
        yield return new object[] { "ram-ddr5-6000" };
        yield return new object[] { "drv-hdd-500gb" };
        yield return new object[] { "drv-hdd-2tb" };
        yield return new object[] { "drv-hdd-4tb" };
        yield return new object[] { "drv-sata-ssd-512gb" };
        yield return new object[] { "drv-sata-ssd-1tb" };
        yield return new object[] { "drv-m2-sata-512gb" };
        yield return new object[] { "drv-nvme3-1tb" };
        yield return new object[] { "drv-nvme4-1tb" };
        yield return new object[] { "drv-nvme4-2tb" };
        yield return new object[] { "drv-nvme5-1tb" };
    }

    [Theory]
    [MemberData(nameof(SeriesIds))]
    public async Task Live_Parts_Series_Filter_Review(string seriesId)
    {
        if (string.IsNullOrEmpty(AppId) || string.IsNullOrEmpty(CertId))
        {
            _out.WriteLine("EBAY_APP_ID / EBAY_CERT_ID not set - skipping live parts probe.");
            return;
        }
        var series = PartsCatalog.Find(seriesId)!;
        var filter = new PartListingFilter(new PartFilterOptions());
        using var client = new EbayClient(AppId!, CertId!, EbayClient.DefaultBaseUrl);

        var results = await client.SearchAsync(series.SearchQuery, series.SearchFloorUsd, "10001", "US",
            limit: 60, offset: 0, ct: CancellationToken.None);
        _out.WriteLine($"\n=== {series.Name} ({series.SearchQuery}): {results.Count} raw ===");

        int clean = 0, flagged = 0, rejected = 0, otherSeries = 0;
        var reasons = new Dictionary<string, int>();
        foreach (var l in results)
        {
            var part = filter.Evaluate(series, l, null);
            if (part == null) { otherSeries++; continue; }
            if (part.RejectReason != null)
            {
                rejected++;
                var key = part.RejectReason.Contains('$') ? part.RejectReason.Split('(')[0] : part.RejectReason;
                reasons.TryGetValue(key, out var n); reasons[key] = n + 1;
                _out.WriteLine($"  REJECT ${l.Total,8:F2}  {Trunc(l.Title, 78)}  [{part.RejectReason}]");
            }
            else if (part.FlagReason.Length > 0)
            {
                flagged++;
                _out.WriteLine($"  FLAG   ${l.Total,8:F2}  {Trunc(l.Title, 78)}  ({part.FlagReason})");
            }
            else
            {
                clean++;
                _out.WriteLine(clean <= 8
                    ? $"  CLEAN  ${l.Total,8:F2} {ValueText(series, part),12}  {Trunc(l.Title, 70)}"
                    : $"  CLEAN  ${l.Total,8:F2} {ValueText(series, part),12}  {Trunc(l.Title, 70)} (more...)");
            }
        }
        _out.WriteLine($"  => {clean} clean, {flagged} flagged, {rejected} rejected, {otherSeries} other-series");
        foreach (var (k, v) in reasons.OrderByDescending(x => x.Value))
            _out.WriteLine($"     reject reason x{v}: {k}");
    }

    private static string ValueText(PartSeries s, PartListing p) =>
        s.Kind == PartKind.Ram ? $"${p.PerGb:F2}/GB" : $"${p.PerGb:F3}/GB";

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "...";
}
