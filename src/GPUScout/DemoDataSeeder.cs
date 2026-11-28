using System;
using System.Collections.Generic;
using System.Linq;
using GPUScout.Core;

namespace GPUScout;

/// <summary>Seeds realistic synthetic market data for demo mode (--demo), including simulated scans.</summary>
public static class DemoDataSeeder
{
    private static readonly Random Rnd = new(1234);

    public static void SeedHistoryIfNeeded(Core.Db db, Core.GpuCatalog catalog)
    {
        if (db.Stats().points > 0) return;
        var days = 21;
        foreach (var m in catalog.Models)
        {
            var basePrice = BasePrice(m);
            var trend = (Rnd.NextDouble() - 0.45) * 0.0025;
            for (int d = days; d >= 0; d--)
            {
                var day = DateTime.UtcNow.Date.AddDays(-d);
                foreach (var hour in new[] { 4, 12, 20 })
                {
                    var ts = day.AddHours(hour).ToUniversalTime();
                    var noise = 1 + (Rnd.NextDouble() - 0.5) * 0.05;
                    var price = basePrice * Math.Exp(trend * (days - d)) * noise;
                    db.InsertPricePoint(0, new Core.PricePoint
                    {
                        RunId = 0,
                        ModelId = m.Id,
                        Ts = ts,
                        AvgLow3 = Math.Round(price, 2),
                        Low1Price = Math.Round(price * 0.97, 2),
                        Low1Ship = Math.Round(Rnd.NextDouble() < 0.5 ? 0 : 9.99 + Rnd.NextDouble() * 10, 2),
                        Low1Total = Math.Round(price, 2),
                        Low1ItemId = $"demo{Rnd.Next(100000, 999999)}",
                        Low1Title = DemoTitle(m),
                        Low1Url = "https://www.ebay.com/",
                        Low1Seller = DemoSeller(),
                        Low1Condition = "Used",
                        Low1End = "",
                        ListingsFound = 8 + Rnd.Next(20),
                        ListingsValid = 4 + Rnd.Next(6),
                    });
                }
            }
        }
        // Snapshot a few listings per model so the details pane has content.
        foreach (var m in catalog.Models)
        {
            var basePrice = BasePrice(m);
            var listings = Enumerable.Range(0, 3)
                .Select(i => new Core.ListingCandidate
                {
                    ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                    Title = DemoTitle(m),
                    Price = (decimal)Math.Round(basePrice * (1 + i * 0.03), 2),
                    Shipping = (decimal)(Rnd.NextDouble() < 0.4 ? 0 : Math.Round(8 + Rnd.NextDouble() * 12, 2)),
                    Currency = "USD",
                    Condition = "Used",
                    Seller = DemoSeller(),
                    Url = "https://www.ebay.com/",
                })
                .OrderBy(l => l.Total)
                .ToList();
            var rows = listings.Select((l, i) => new Core.ListingSnapshotRow
            {
                ModelId = m.Id, Ts = DateTime.UtcNow, Rank = i + 1, ItemId = l.ItemId, Title = l.Title,
                Price = (double)l.Price, Ship = (double)l.Shipping, Total = (double)l.Total,
                Seller = l.Seller, Url = l.Url, Condition = l.Condition,
            }).ToList();
            rows.Add(new Core.ListingSnapshotRow
            {
                ModelId = m.Id, Ts = DateTime.UtcNow, Rank = 101, ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                Title = $"[demo] {m.Brand} {m.Name} - UNTESTED pull, sold as-is",
                Price = Math.Round(basePrice * 0.28, 2), Ship = 0,
                Total = Math.Round(basePrice * 0.28, 2),
                Seller = "new_seller_2026", Url = "https://www.ebay.com/", Condition = "Used",
                Flag = "untested; sold as-is; seller has 0 feedback; price well below market median",
            });
            // A listing whose shipping cost eBay's API does not expose (calculated/pickup):
            // cheap item price, but the total is untrustworthy - stays in the review queue.
            rows.Add(new Core.ListingSnapshotRow
            {
                ModelId = m.Id, Ts = DateTime.UtcNow, Rank = 102, ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                Title = $"[demo] {m.Brand} {m.Name} - working pull, calculated shipping",
                Price = Math.Round(basePrice * 0.62, 2), Ship = -1,
                Total = Math.Round(basePrice * 0.62, 2),
                Seller = DemoSeller(), Url = "https://www.ebay.com/", Condition = "Used",
                Flag = "shipping cost not exposed by eBay API - excluded from stats (click to check)",
            });
            db.InsertSnapshots(0, m.Id, DateTime.UtcNow, rows);
        }
        Core.Log.Info($"Demo mode: seeded {catalog.Models.Count} models x {days + 1} days of price history.");
    }

    private static double BasePrice(Core.GpuModel m) =>
        Math.Max(25.0, m.MsrpUsd * (m.ReleaseYear >= 2022 ? 0.75 : 0.52) * (1 - 0.10 * Rnd.NextDouble()));

    private static string DemoTitle(GpuModel m) =>
        $"[demo] {m.Brand} {m.Name} - tested working" + (Rnd.NextDouble() < 0.3 ? ", pulled from gaming rig" : "");

    private static string DemoSeller() =>
        new[] { "gpudeals99", "tech_recycle_nh", "silicon_salvage", "pc_parts_pro", "upgradecycle" }[Rnd.Next(5)];

    /// <summary>Simulates a full scan without network access (demo mode only).</summary>
    public static (int ok, int empty, int err) SimulateScan(Core.Db db, Core.GpuCatalog catalog,
        IReadOnlyList<GpuModel> models)
    {
        int ok = 0, empty = 0;
        var runId = db.BeginRun("demo scan");
        var now = DateTime.UtcNow;
        foreach (var m in models)
        {
            var count = Rnd.Next(1, 7);
            if (count < 2 && Rnd.NextDouble() < 0.5) { count = 0; }
            if (count == 0) { empty++; continue; }
            var basePrice = BasePrice(m);
            var listings = Enumerable.Range(0, count)
                .Select(i => new Core.ListingCandidate
                {
                    ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                    Title = DemoTitle(m),
                    Price = (decimal)Math.Round(basePrice * (1 + i * 0.012 + Rnd.NextDouble() * 0.02), 2),
                    Shipping = (decimal)(Rnd.NextDouble() < 0.4 ? 0 : Math.Round(8 + Rnd.NextDouble() * 12, 2)),
                    Currency = "USD",
                    Condition = "Used",
                    Seller = DemoSeller(),
                    Url = "https://www.ebay.com/",
                })
                .OrderBy(l => l.Total)
                .ToList();
            var top = listings.Take(3).ToList();
            var low1 = top[0];
            db.InsertPricePoint(runId, new Core.PricePoint
            {
                RunId = runId,
                ModelId = m.Id,
                Ts = now,
                AvgLow3 = Math.Round(top.Average(l => (double)l.Total), 2),
                Low1Price = (double)low1.Price,
                Low1Ship = (double)low1.Shipping,
                Low1Total = (double)low1.Total,
                Low1ItemId = low1.ItemId,
                Low1Title = low1.Title,
                Low1Url = low1.Url,
                Low1Seller = low1.Seller,
                Low1Condition = low1.Condition,
                ListingsFound = listings.Count,
                ListingsValid = listings.Count,
            });
            var rows = listings.Take(5).Select((l, i) => new Core.ListingSnapshotRow
            {
                ModelId = m.Id, Ts = now, Rank = i + 1, ItemId = l.ItemId, Title = l.Title,
                Price = (double)l.Price, Ship = (double)l.Shipping, Total = (double)l.Total,
                Seller = l.Seller, Url = l.Url, Condition = l.Condition,
            }).ToList();
            // One suspicious "too good to be true" listing per model to demo the review queue.
            rows.Add(new Core.ListingSnapshotRow
            {
                ModelId = m.Id, Ts = now, Rank = 101, ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                Title = DemoTitle(m) + " - UNTESTED pull",
                Price = Math.Round(basePrice * 0.28, 2), Ship = 0,
                Total = Math.Round(basePrice * 0.28, 2),
                Seller = "new_seller_2026", Url = "https://www.ebay.com/", Condition = "Used",
                Flag = "untested; sold as-is; seller has 0 feedback; price well below market median",
            });
            if (Rnd.NextDouble() < 0.45)
            {
                rows.Add(new Core.ListingSnapshotRow
                {
                    ModelId = m.Id, Ts = now, Rank = 102, ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                    Title = DemoTitle(m) + " - calculated shipping",
                    Price = Math.Round(basePrice * 0.55, 2), Ship = -1,
                    Total = Math.Round(basePrice * 0.55, 2),
                    Seller = DemoSeller(), Url = "https://www.ebay.com/", Condition = "Used",
                    Flag = "shipping cost not exposed by eBay API - excluded from stats (click to check)",
                });
            }
            db.InsertSnapshots(runId, m.Id, now, rows);
            ok++;
        }
        db.FinishRun(runId, ok, 0, empty, "demo");
        Core.Log.Info($"Demo scan finished: {ok} models updated, {empty} empty.");
        return (ok, empty, 0);
    }
}
