using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using SLoP.Core;

// Offline replay of the owner's real database through the v7.2 filters.
// Usage: dotnet run -- <path-to-slop.db> [series-prefix]
var dbPath = args.Length > 0 ? args[0] : "/home/z/my-project/upload/slop.db";
var prefix = args.Length > 1 ? args[1] : "";
var cs = new SqliteConnectionStringBuilder { Mode = SqliteOpenMode.ReadOnly, DataSource = dbPath }.ToString();
using var conn = new SqliteConnection(cs);
conn.Open();

var rows = new List<(string Model, string Title, double Price, double Ship, string Cond, string Flag)>();
using (var cmd = conn.CreateCommand())
{
    cmd.CommandText = """
        SELECT s.model_id, s.title, s.price, s.ship, s.condition, s.flag
        FROM listing_snapshots s
        JOIN (SELECT item_id, MAX(ts) mts FROM listing_snapshots WHERE item_id IS NOT NULL GROUP BY item_id) t
          ON s.item_id=t.item_id AND s.ts=t.mts
        WHERE s.item_id IS NOT NULL AND s.title IS NOT NULL
        """;
    using var r = cmd.ExecuteReader();
    while (r.Read())
    {
        var mid = r.GetString(0);
        if (prefix.Length > 0 && !mid.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
        rows.Add((mid, r.GetString(1), r.GetDouble(2), r.IsDBNull(3) ? 0 : r.GetDouble(3),
            r.IsDBNull(4) ? "" : r.GetString(4), r.IsDBNull(5) ? "" : r.GetString(5)));
    }
}

var partFilter = new PartListingFilter(new PartFilterOptions());
var cpuFilter = new CpuListingFilter(CpuCatalog.LoadDefault(), new CpuFilterOptions());
var stats = new Dictionary<string, (int clean, int flagged, int rejected)>();
var samples = new Dictionary<string, List<string>>();

foreach (var row in rows.DistinctBy(x => (x.Model, x.Title)))
{
    var l = new ListingCandidate
    {
        ItemId = "replay", Title = row.Title, Price = (decimal)row.Price, Shipping = (decimal)row.Ship,
        Condition = row.Cond,
        ConditionId = row.Cond.Equals("New", StringComparison.OrdinalIgnoreCase) ? "1000"
            : row.Cond.Equals("Open box", StringComparison.OrdinalIgnoreCase) ? "1500" : "3000",
        Currency = "USD", SellerFeedbackPct = 100,
    };
    string key;
    string verdict;
    if (row.Model.StartsWith("cpu-", StringComparison.Ordinal))
    {
        var model = CpuCatalog.LoadDefault().Find(row.Model);
        if (model == null) continue;
        var reason = cpuFilter.Evaluate(model, l);
        verdict = reason == null ? (l.FlagReason.Length == 0 ? "clean" : "flagged") : "rejected";
        key = row.Model;
    }
    else
    {
        var series = PartsCatalog.Find(row.Model);
        if (series == null) continue;
        var part = partFilter.Evaluate(series, l, null);
        verdict = part == null ? "rejected" : part.RejectReason != null ? "rejected"
            : part.FlagReason.Length == 0 ? "clean" : "flagged";
        key = series.Id;
        if (verdict != "rejected" && (series.Id.StartsWith("case") || series.Id.StartsWith("cooler") || series.Id.StartsWith("mobo")))
            Console.WriteLine($"  {verdict,-7} {series.Id,-18} {(part?.RejectReason ?? part?.FlagReason),-70} | {row.Title}");
    }
    var st = stats.TryGetValue(key, out var s0) ? s0 : (clean: 0, flagged: 0, rejected: 0);
    if (verdict == "clean") st.clean++;
    else if (verdict == "flagged") st.flagged++;
    else st.rejected++;
    stats[key] = st;
    if (verdict != "rejected" && (key.StartsWith("case") || key.StartsWith("cooler") || key.StartsWith("mobo") || key.Contains("nvme")))
    {
        if (!samples.TryGetValue(key, out var list)) samples[key] = list = new List<string>();
        if (list.Count < 8) list.Add($"{verdict} | ${row.Price,7:F2} | {row.Title}");
    }
}

Console.WriteLine($"rows={rows.Count}");
foreach (var kv in stats.OrderByDescending(k => k.Value.clean + k.Value.flagged).Take(80))
    Console.WriteLine($"{kv.Key,-28} clean={kv.Value.clean,4} flagged={kv.Value.flagged,4} rejected={kv.Value.rejected,5}");
Console.WriteLine("\n--- samples ---");
foreach (var kv in samples)
{
    Console.WriteLine($"== {kv.Key}");
    foreach (var s in kv.Value) Console.WriteLine("  " + s);
}
