using System;
using GPUScout.Core;

namespace GPUScout.Views;

/// <summary>Shared implementation of the v2.3 kick-listing action (user spec:
/// "manually kick a listing, so that it is removed from both the calculations, and
/// the list, and put into a database that I can package and upload"). One call does
/// the whole job: record the listing in kicked.db (its own uploadable SQLite file),
/// delete every snapshot row and price point the listing anchors in the main
/// database, and log it. Future scans skip kicked items outright (ScanService).</summary>
public static class ListingKick
{
    public static void Kick(ListingSnapshotRow snapshot, string category, string modelId, string modelName)
    {
        if (snapshot == null || string.IsNullOrEmpty(snapshot.ItemId)) return;
        AppServices.Kicked.Kick(snapshot, category, modelId, modelName);
        var removed = AppServices.Database.DeleteListingEverywhere(snapshot.ItemId);
        var title = snapshot.Title.Length <= 70 ? snapshot.Title : snapshot.Title[..69] + "...";
        Core.Log.Info(
            $"Kicked listing {snapshot.ItemId} ({category}{(string.IsNullOrEmpty(modelName) ? "" : $" / {modelName}")}): " +
            $"\"{title}\" - removed from all lists, calculations and future scans ({removed} main-database rows deleted; recorded in kicked.db for analysis).");
    }
}
