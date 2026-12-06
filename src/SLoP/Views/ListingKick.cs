using System;
using System.Collections.Generic;
using System.IO;
using SLoP.Core;

namespace SLoP.Views;

/// <summary>v6.4: the kick action with the owner's feedback loop built in.
/// - the kick REASON is captured (quick reasons + free text) so the rejection data
///   can be mined later ("data-mine my rejections... so you can implement changes");
/// - the deleted rows are captured before deletion, so a misclick (the owner knows
///   there are false positives in the current dataset) can be undone exactly;
/// - the kicked.db rows double as an exportable digest for the maintainer prompt.</summary>
public static class ListingKick
{
    /// <summary>The quick reasons the dialog offers (short machine-friendly key
    /// first, human explanation after the dash).</summary>
    public static readonly string[] QuickReasons =
    {
        "wrong model - not the part this series tracks",
        "accessory - bracket / cable / box / part",
        "for parts - broken or untested",
        "bundle - more than one item",
        "bad seller - scam vibes",
        "price wrong - typo or bait",
        "mis-click - undo me",
    };

    /// <summary>Kicks a listing: records it in kicked.db WITH the reason and the
    /// captured pre-delete rows, then removes it from the main database.</summary>
    public static void Kick(ListingSnapshotRow snapshot, string category, string modelId, string modelName,
        string reason = "manual")
    {
        if (snapshot == null || string.IsNullOrEmpty(snapshot.ItemId)) return;
        // v6.4: capture first - once deleted, the rows are gone forever.
        var restoreJson = AppServices.Database.CaptureListingRows(snapshot.ItemId);
        AppServices.Kicked.Kick(snapshot, category, modelId, modelName, reason, restoreJson);
        var removed = AppServices.Database.DeleteListingEverywhere(snapshot.ItemId);
        PushUndo(snapshot.ItemId, snapshot.Title);
        var title = snapshot.Title.Length <= 70 ? snapshot.Title : snapshot.Title[..69] + "...";
        Core.Log.Info(
            $"Kicked listing {snapshot.ItemId} ({category}{(string.IsNullOrEmpty(modelName) ? "" : $" / {modelName}")}) " +
            $"[reason: {reason}]: \"{title}\" - removed from all lists, calculations and future scans " +
            $"({removed} main-database rows deleted; undo available).");
    }

    // ---------------- undo (the misclick safety net) ----------------

    private sealed record UndoEntry(string ItemId, string Title);
    private static readonly Stack<UndoEntry> _undo = new();
    public static bool CanUndo => _undo.Count > 0;
    public static string UndoPreview => _undo.Count == 0 ? "" : Trunc(_undo.Peek().Title, 60);

    private static void PushUndo(string itemId, string title) =>
        _undo.Push(new UndoEntry(itemId, title));

    /// <summary>Undoes the most recent kick: un-kicks it (future scans see it
    /// again) and restores the exact snapshot/price-point rows the kick deleted.
    /// Returns the restored row count, or -1 when there is nothing to undo.</summary>
    public static int UndoLast()
    {
        if (_undo.Count == 0) return -1;
        var entry = _undo.Pop();
        var restore = AppServices.Kicked.Unkick(entry.ItemId);
        var restored = restore is { Length: > 0 } ? AppServices.Database.RestoreListingRows(restore) : 0;
        Core.Log.Info($"Undo kick {entry.ItemId} (\"{Trunc(entry.Title, 60)}\") - restored {restored} rows; future scans will consider it again.");
        return restored;
    }

    /// <summary>Writes the kicked-listing digest (markdown, grouped by reason) next
    /// to kicked.db and returns its path - the file the owner can drop straight into
    /// a maintainer prompt.</summary>
    public static string ExportDigest()
    {
        var path = Path.Combine(System.IO.Path.GetDirectoryName(AppServices.KickedDbPath)!, "kick-digest.md");
        AppServices.Kicked.ExportDigest(path);
        Core.Log.Info($"Kicked-listing digest exported: {path}");
        return path;
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "...";
}
