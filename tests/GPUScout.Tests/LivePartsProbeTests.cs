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
        // v2.2: RAM probes go through the SCAN GROUPS (the search unit); the probe's
        // verdicts show which exact (sticks x speed) series each listing attributed to.
        yield return new object[] { "ramgrp-ddr4-8gb" };
        yield return new object[] { "ramgrp-ddr4-16gb" };
        yield return new object[] { "ramgrp-ddr4-reg-16gb" };
        yield return new object[] { "ramgrp-ddr5-16gb" };
        yield return new object[] { "ramgrp-ddr5-sodimm-16gb" };
        // v3.2: drives probe through the SCAN GROUPS (the search unit); the
        // group verdicts show which exact generation series each listing took.
        yield return new object[] { "drvgrp-hdd-500gb" };
        yield return new object[] { "drvgrp-hdd-2tb" };
        yield return new object[] { "drvgrp-hdd-4tb" };
        yield return new object[] { "drvgrp-sata-ssd-512gb" };
        yield return new object[] { "drvgrp-sata-ssd-1tb" };
        yield return new object[] { "drvgrp-m2-sata-512gb" };
        yield return new object[] { "drvgrp-nvme-256gb" };
        yield return new object[] { "drvgrp-nvme-1tb" };
        yield return new object[] { "drvgrp-nvme-2tb" };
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
        var filter = new PartListingFilter(new PartFilterOptions());
        using var client = new EbayClient(AppId!, CertId!, EbayClient.DefaultBaseUrl);

        RamScanGroup? ramGroup = PartsCatalog.RamGroups.FirstOrDefault(g => g.Id == seriesId);
        DriveScanGroup? driveGroup = PartsCatalog.DriveGroups.FirstOrDefault(g => g.Id == seriesId);
        PartSeries? series = ramGroup == null && driveGroup == null ? PartsCatalog.Find(seriesId) : null;
        if (ramGroup == null && driveGroup == null && series == null) { _out.WriteLine($"no series or group {seriesId}"); return; }

        var query = ramGroup?.SearchQuery ?? driveGroup?.SearchQuery ?? series!.SearchQuery;
        var floor = ramGroup?.SearchFloorUsd ?? driveGroup?.SearchFloorUsd ?? series!.SearchFloorUsd;
        var results = await client.SearchAsync(query, floor, "10001", "US",
            limit: 60, offset: 0, ct: CancellationToken.None);
        _out.WriteLine($"\n=== {ramGroup?.Name ?? driveGroup?.Name ?? series!.Name} ({query}): {results.Count} raw ===");

        int clean = 0, flagged = 0, rejected = 0, otherSeries = 0;
        var reasons = new Dictionary<string, int>();
        foreach (var l in results)
        {
            var part = ramGroup != null ? filter.Evaluate(ramGroup, l, _ => null)
                : driveGroup != null ? filter.Evaluate(driveGroup, l, _ => null)
                : filter.Evaluate(series!, l, null);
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
                    ? $"  CLEAN  ${l.Total,8:F2} {ValueText(part.Series, part),12}  [{part.Series.Name}]  {Trunc(l.Title, 60)}"
                    : $"  CLEAN  ${l.Total,8:F2} {ValueText(part.Series, part),12}  [{part.Series.Name}]  {Trunc(l.Title, 60)} (more...)");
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
