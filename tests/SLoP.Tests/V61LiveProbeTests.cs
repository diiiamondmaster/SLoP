using System.Collections.Generic;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SLoP.Core;
using Xunit;
using Xunit.Abstractions;

namespace SLoP.Tests;

/// <summary>v6.1 live probe for the new sourcing categories. Runs ONLY with real
/// credentials (EBAY_APP_ID / EBAY_CERT_ID). One production search per series
/// (category + exclusions + floor, exactly what the scan sends), then the local
/// filter, then prints the verdicts for human review. This is the check that the
/// v6.0 "no valid listings" failure is really gone.</summary>
public class V61LiveProbeTests
{
    private readonly ITestOutputHelper _out;
    public V61LiveProbeTests(ITestOutputHelper output) => _out = output;

    private static string? AppId => Environment.GetEnvironmentVariable("EBAY_APP_ID");
    private static string? CertId => Environment.GetEnvironmentVariable("EBAY_CERT_ID");

    [Fact]
    public async Task Live_New_Categories_Filter_Review()
    {
        if (string.IsNullOrEmpty(AppId) || string.IsNullOrEmpty(CertId))
        {
            _out.WriteLine("EBAY_APP_ID / EBAY_CERT_ID not set - skipping live v6.1 probe.");
            return;
        }

        var filter = new PartListingFilter(new PartFilterOptions());
        using var client = new EbayClient(AppId!, CertId!, EbayClient.DefaultBaseUrl);

        var partSeries = new[]
        {
            "cooler-air", "cooler-aio-240", "cooler-aio-360",
            "case-atx", "case-matx",
            "mon-24-1080p", "mon-27-1440p", "mon-27-1440p-oled", "mon-32-4k",
        };
        foreach (var id in partSeries)
        {
            var series = PartsCatalog.Find(id);
            if (series == null) { _out.WriteLine($"no series {id}"); continue; }
            var spec = PartsCatalog.SpecFor(series);
            var results = await client.SearchAsync(spec, "10001", "US", limit: 60, offset: 0, ct: CancellationToken.None);
            int clean = 0, flagged = 0, rejected = 0, other = 0;
            _out.WriteLine($"\n=== {series.Name} ({spec.Query}) -> {results.Count} raw ===");
            foreach (var l in results)
            {
                var part = filter.Evaluate(series, l, null);
                if (part == null) { other++; continue; }
                if (part.RejectReason != null)
                {
                    rejected++;
                    if (rejected <= 5) _out.WriteLine($"  REJECT ${l.Total,8:F2} {Trunc(l.Title, 72)} [{part.RejectReason}]");
                }
                else if (part.FlagReason.Length > 0)
                {
                    flagged++;
                    if (flagged <= 5) _out.WriteLine($"  FLAG   ${l.Total,8:F2} {Trunc(l.Title, 72)} ({Trunc(part.FlagReason, 60)})");
                }
                else
                {
                    clean++;
                    if (clean <= 8) _out.WriteLine($"  CLEAN  ${l.Total,8:F2} {Trunc(l.Title, 72)}  {part.AttrsString}");
                }
            }
            _out.WriteLine($"  => {clean} clean, {flagged} flagged, {rejected} rejected, {other} other-series");
        }

        foreach (var gpu in new[] { "RTX 3060", "RTX 4050", "RTX 5070" })
        {
            var group = PartsCatalog.LaptopGroups.FirstOrDefault(g => g.Gpu == gpu);
            if (group == null) { _out.WriteLine($"no laptop group {gpu}"); continue; }
            var spec = PartsCatalog.SpecFor(group);
            var results = await client.SearchAsync(spec, "10001", "US", limit: 60, offset: 0, ct: CancellationToken.None);
            int clean = 0, flagged = 0, rejected = 0, other = 0;
            _out.WriteLine($"\n=== {group.Name} ({spec.Query}) -> {results.Count} raw ===");
            foreach (var l in results)
            {
                var part = filter.Evaluate(group, l, _ => null);
                if (part == null) { other++; continue; }
                if (part.RejectReason != null) rejected++;
                else if (part.FlagReason.Length > 0) flagged++;
                else clean++;
                if (clean + flagged <= 10)
                    _out.WriteLine($"  {(part.RejectReason != null ? "REJECT" : part.FlagReason.Length > 0 ? "FLAG  " : "CLEAN ")} ${l.Total,8:F2} {Trunc(l.Title, 70)}  {part.Series.Name} {part.AttrsString}");
            }
            _out.WriteLine($"  => {clean} clean, {flagged} flagged, {rejected} rejected, {other} other-series");
        }
        _out.WriteLine($"\nAPI calls: {client.ApiCallCount}");
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "...";
}

public class V61LiveScanProbeTests
{
    private readonly ITestOutputHelper _out;
    public V61LiveScanProbeTests(ITestOutputHelper output) => _out = output;

    private static string? AppId => Environment.GetEnvironmentVariable("EBAY_APP_ID");
    private static string? CertId => Environment.GetEnvironmentVariable("EBAY_CERT_ID");

    /// <summary>End-to-end production scan of the four new categories through the
    /// real ScanService (search -> filter -> deep verify -> price points). Proves a
    /// scan actually completes and writes rows, which the v6.0 build never did.</summary>
    [Fact]
    public async Task Live_Production_Scan_Writes_New_Category_Rows()
    {
        if (string.IsNullOrEmpty(AppId) || string.IsNullOrEmpty(CertId))
        {
            _out.WriteLine("EBAY_APP_ID / EBAY_CERT_ID not set - skipping live scan probe.");
            return;
        }
        var dbPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "slop-v61-" + Guid.NewGuid().ToString("N") + ".db");
        var db = new Db(dbPath);
        var settings = new AppSettings { EbayAppId = AppId!, EbayCertId = CertId! };
        var svc = new ScanService(GpuCatalog.LoadDefault(), db, () => settings);
        var request = new ScanRequest
        {
            Trigger = "live v6.1 probe",
            GpuModels = new List<GpuModel>(),
            RamGroups = new List<RamScanGroup>(),
            DriveGroups = new List<DriveScanGroup>(),
            CpuModels = new List<CpuModel>(),
            PartSeries = new[]
            {
                PartsCatalog.Find("cooler-air")!,
                PartsCatalog.Find("cooler-aio-240")!,
                PartsCatalog.Find("case-atx")!,
                PartsCatalog.Find("case-matx")!,
                PartsCatalog.Find("mon-24-1080p")!,
                PartsCatalog.Find("mon-27-1440p")!,
                PartsCatalog.Find("mon-27-1440p-oled")!,
                PartsCatalog.Find("mon-32-4k")!,
                PartsCatalog.Find("mon-24-1080p-defect")!,
                PartsCatalog.Find("charger-180w")!,
            }.ToList(),
            LaptopGroups = new[]
            {
                PartsCatalog.LaptopGroups.First(g => g.Gpu == "RTX 3060"),
                PartsCatalog.LaptopGroups.First(g => g.Gpu == "RTX 4050"),
            }.ToList(),
        };
        var summary = await svc.RunScanAsync(request, new CancellationTokenSource());
        _out.WriteLine($"scan: ok={summary.ModelsOk} empty={summary.ModelsEmpty} errors={summary.ModelsErr}");
        var ids = new[] { "cooler-air", "case-atx", "mon-27-1440p", "mon-27-1440p-oled", "mon-32-4k",
                          "mon-24-1080p-defect", "charger-180w",
                          "laptop-generic-rtx-3060", "laptop-generic-rtx-4050" };
        foreach (var id in ids)
        {
            var points = db.RecentAverages(id, 1, 5);
            _out.WriteLine($"  {id}: {points.Count} price points");
        }
        Assert.True(summary.ModelsErr == 0, $"scan errors: {summary.ModelsErr}");
        Assert.True(db.RecentAverages("cooler-air", 1, 5).Count > 0, "cooler-air wrote no price point");
        Assert.True(db.RecentAverages("case-atx", 1, 5).Count > 0, "case-atx wrote no price point");
        Assert.True(db.RecentAverages("mon-27-1440p", 1, 5).Count > 0, "monitor wrote no price point");
        Assert.True(db.RecentAverages("laptop-generic-rtx-3060", 1, 5).Count > 0 ||
                    db.RecentAverages("laptop-lenovo-legion-5-15-rtx3060", 1, 5).Count > 0,
                    "laptop scan wrote no price point");
        try { System.IO.File.Delete(dbPath); } catch { }
    }
}
