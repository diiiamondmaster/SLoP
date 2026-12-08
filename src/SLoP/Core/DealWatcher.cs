using System;
using System.Linq;

namespace SLoP.Core;

/// <summary>
/// v6.4: the deal watcher - the owner's "alert me when a real deal shows up" ask.
/// After every scan it compares each series' best live clean total against the
/// previous scan's best; a NEW listing at 20%+ below that baseline records a deal
/// alert (series, title, price, % below, link) that the Scan page surfaces.
///
/// Deliberately conservative: a cheaper ENDING item does not alert (liveness is
/// checked), a series whose best simply got cheaper by re-listing the same item
/// does not alert (the item id must change), and the baseline always follows the
/// market DOWN so a slow decline does not spam alerts.
/// </summary>
public static class DealWatcher
{
    /// <summary>A new listing counts as a deal when it is at most this fraction of
    /// the previous best (0.80 = 20%+ below).</summary>
    public const double DropFraction = 0.80;

    /// <summary>Evaluates every watched series against the previous scan's best.
    /// Returns the number of NEW deal alerts recorded.</summary>
    public static int Evaluate(Db db)
    {
        var alerts = 0;
        var ids = db.SeriesIdsWithPricePoints();
        if (ids.Count == 0) return 0;
        var snapshots = db.LatestSnapshotsBatch(ids, 5, "ebay");
        foreach (var (modelId, rows) in snapshots)
        {
            var best = rows
                .Where(r => !r.IsFlagged && r.IsLive && r.Total > 0)
                .OrderBy(r => r.Total)
                .FirstOrDefault();
            if (best == null)
                continue;                     // nothing live+clean this scan - keep the old baseline
            var prev = db.GetWatchState(modelId);
            if (prev is { } p && p.best > 0 && best.Total <= p.best * DropFraction &&
                !string.Equals(p.itemId, best.ItemId, StringComparison.Ordinal))
            {
                var pctBelow = 100.0 * (1.0 - best.Total / p.best);
                db.RecordDealAlert(modelId, DisplayName(modelId), best.Title, best.Url, best.ThumbUrl,
                    best.ItemId, best.Total, p.best, pctBelow);
                alerts++;
                Log.Info($"Deal alert: {DisplayName(modelId)} - ${best.Total:F2} vs ${p.best:F2} baseline ({pctBelow:0}% below): {Trunc(best.Title, 70)}");
            }
            db.SetWatchState(modelId, best.Total, best.ItemId);
        }
        return alerts;
    }

    /// <summary>The human name for any tracked id - parts series, laptop model, CPU,
    /// or GPU model.</summary>
    public static string DisplayName(string id) =>
        PartsCatalog.Find(id)?.Name
        ?? LaptopCatalog.Find(id)?.Name
        ?? CpuCatalog.LoadDefault().Find(id)?.Name
        ?? GpuCatalog.LoadDefault().Find(id)?.Name
        ?? id;

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "...";
}
