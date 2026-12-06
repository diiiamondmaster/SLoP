using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace SLoP.Core;

/// <summary>
/// The user-kicked listings database (v2.3, user spec: "add a feature to manually kick
/// a listing, so that it is removed from both the calculations and the list, and put
/// into a database that I can package and upload so [the maintainer] can analyze them
/// later to fix" the filter rules that let the listing through).
///
/// Lives in its OWN SQLite file (kicked.db, next to the main database) so it can be
/// packaged and uploaded alone - no price history or settings travel with it. Every
/// kick records the full listing snapshot plus where it appeared (category + series),
/// so offline analysis can replay exactly what the filter saw.
///
/// Enforcement:
///  - scans skip kicked items outright (never re-recorded, never counted),
///  - kicking deletes the item's snapshots and price points from the main database,
///  - the kick set is cached in memory for the whole app run.
/// </summary>
public sealed class KickedListings : IDisposable
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);

    public string Path => _path;
    public int Count => _ids.Count;

    public KickedListings(string dbPath)
    {
        _path = dbPath;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dbPath)!);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS kicked_listings(
              item_id TEXT PRIMARY KEY,
              model_id TEXT,
              model_name TEXT,
              category TEXT,           -- "GPU" | "RAM" | "Drive" | "PSU" | "CPU" | "Board"
              title TEXT,
              url TEXT,
              price REAL, ship REAL, total REAL,
              seller TEXT, condition TEXT, end_time TEXT,
              lot_count INTEGER,
              flag TEXT,               -- review-flag reason the item carried when kicked
              capacity_gb REAL, sticks INTEGER, speed_mt INTEGER, per_gb REAL,
              form_factor TEXT,
              kick_reason TEXT,        -- v6.4: quick reason + optional free-text note
              kicked_at_utc TEXT NOT NULL,
              app_version TEXT,
              restore_json TEXT);     -- v6.4: the rows the kick deleted, for undo
            CREATE INDEX IF NOT EXISTS ix_kicked_ts ON kicked_listings(kicked_at_utc);
            """;
        cmd.ExecuteNonQuery();
        // v6.4 migration: older kicked.db files get the undo payload column.
        try
        {
            using var m = c.CreateCommand();
            m.CommandText = "ALTER TABLE kicked_listings ADD COLUMN restore_json TEXT";
            m.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }
        using var q = c.CreateCommand();
        q.CommandText = "SELECT item_id FROM kicked_listings";
        using var r = q.ExecuteReader();
        while (r.Read()) _ids.Add(r.GetString(0));
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection($"Data Source={_path}");
        c.Open();
        return c;
    }

    public bool IsKicked(string itemId) => itemId.Length > 0 && _ids.Contains(itemId);

    /// <summary>Every kicked item id (for tests and tooling).</summary>
    public IReadOnlyCollection<string> AllIds => _ids;

    /// <summary>Records one kick. The main-database cleanup (snapshots + price points)
    /// is the caller's job - this class only owns the kicked.db side.
    /// <paramref name="restoreJson"/> is the captured pre-delete rows so the kick can
    /// be undone (v6.4 misclick protection).</summary>
    public void Kick(ListingSnapshotRow row, string category, string modelId, string modelName,
        string reason = "manual", string? restoreJson = null)
    {
        if (string.IsNullOrEmpty(row.ItemId)) return;
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO kicked_listings(item_id, model_id, model_name, category, title, url,
                  price, ship, total, seller, condition, end_time, lot_count, flag,
                  capacity_gb, sticks, speed_mt, per_gb, form_factor,
                  kick_reason, kicked_at_utc, app_version, restore_json)
                VALUES($id, $mid, $mname, $cat, $title, $url,
                  $price, $ship, $total, $seller, $cond, $end, $lot, $flag,
                  $cap, $sticks, $spd, $pgb, $ff,
                  $reason, $ts, $ver, $restore)
                ON CONFLICT(item_id) DO UPDATE SET
                  model_id=$mid, model_name=$mname, category=$cat, title=$title, url=$url,
                  price=$price, ship=$ship, total=$total, seller=$seller, condition=$cond, end_time=$end,
                  lot_count=$lot, flag=$flag, capacity_gb=$cap, sticks=$sticks, speed_mt=$spd, per_gb=$pgb,
                  form_factor=$ff, kick_reason=$reason, kicked_at_utc=$ts, app_version=$ver,
                  restore_json=COALESCE($restore, restore_json)
                """;
            cmd.Parameters.AddWithValue("$id", row.ItemId);
            cmd.Parameters.AddWithValue("$mid", modelId ?? "");
            cmd.Parameters.AddWithValue("$mname", modelName ?? "");
            cmd.Parameters.AddWithValue("$cat", category ?? "");
            cmd.Parameters.AddWithValue("$title", row.Title ?? "");
            cmd.Parameters.AddWithValue("$url", row.Url ?? "");
            cmd.Parameters.AddWithValue("$price", row.Price);
            cmd.Parameters.AddWithValue("$ship", row.Ship);
            cmd.Parameters.AddWithValue("$total", row.Total);
            cmd.Parameters.AddWithValue("$seller", row.Seller ?? "");
            cmd.Parameters.AddWithValue("$cond", row.Condition ?? "");
            cmd.Parameters.AddWithValue("$end", row.EndTime ?? "");
            cmd.Parameters.AddWithValue("$lot", row.LotCount);
            cmd.Parameters.AddWithValue("$flag", row.Flag ?? "");
            cmd.Parameters.AddWithValue("$cap", (object?)row.CapacityGb ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sticks", (object?)row.Sticks ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$spd", (object?)row.SpeedMt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$pgb", (object?)row.PerGb ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ff", (object?)row.FormFactor ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$reason", reason ?? "manual");
            cmd.Parameters.AddWithValue("$ts", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("$ver", UpdaterService.CurrentVersion.ToString());
            cmd.Parameters.AddWithValue("$restore", (object?)restoreJson ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        _ids.Add(row.ItemId);
    }

    /// <summary>v6.4: undoes one kick - removes it from kicked.db (future scans see
    /// the item again) and returns the captured pre-delete rows so the caller can
    /// restore them to the main database. Null when the item was never kicked.</summary>
    public string? Unkick(string itemId)
    {
        if (string.IsNullOrEmpty(itemId)) return null;
        string? restore = null;
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT restore_json FROM kicked_listings WHERE item_id = $id";
            cmd.Parameters.AddWithValue("$id", itemId);
            var o = cmd.ExecuteScalar();
            if (o is DBNull || o is null) { _ids.Remove(itemId); return null; }
            restore = (string)o;
            cmd.Parameters.Clear();
            cmd.CommandText = "DELETE FROM kicked_listings WHERE item_id = $id";
            cmd.Parameters.AddWithValue("$id", itemId);
            cmd.ExecuteNonQuery();
        }
        _ids.Remove(itemId);
        return restore;
    }

    /// <summary>Every kick row (for the digest export and tooling).</summary>
    public List<(string ItemId, string Category, string ModelName, string Title, string Url,
        double Total, string Flag, string Reason, DateTime KickedAtUtc)> Rows()
    {
        var list = new List<(string, string, string, string, string, double, string, string, DateTime)>();
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT item_id, COALESCE(category,''), COALESCE(model_name,''), " +
                              "COALESCE(title,''), COALESCE(url,''), COALESCE(total,0), COALESCE(flag,''), " +
                              "COALESCE(kick_reason,'manual'), kicked_at_utc FROM kicked_listings ORDER BY kicked_at_utc DESC";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                DateTime.TryParse(r.GetString(8), null, System.Globalization.DateTimeStyles.RoundtripKind, out var ts);
                list.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                    r.GetDouble(5), r.GetString(6), r.GetString(7), ts));
            }
        }
        return list;
    }

    /// <summary>v6.4: writes the kicked-listing digest - one markdown file grouping
    /// every kick by reason with titles and flags, sized to be dropped straight into
    /// a maintainer prompt ("here is what I rejected and why - fix the filters").</summary>
    public string ExportDigest(string path)
    {
        var rows = Rows();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# Kicked-listing digest");
        sb.AppendLine();
        sb.AppendLine($"{rows.Count} kicked listings, exported {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC.");
        sb.AppendLine("Each entry: item id, category / series, price, the review flag it carried when kicked, and the kick reason.");
        sb.AppendLine();
        foreach (var g in rows.GroupBy(r => SplitReason(r.Reason)))
        {
            sb.AppendLine($"## {g.Key} ({g.Count()})");
            sb.AppendLine();
            foreach (var r in g.Take(60))
            {
                var flag = r.Flag.Length > 0 ? $" [flag: {Trunc(r.Flag, 90)}]" : "";
                sb.AppendLine($"- {r.ItemId} | {r.Category}{(r.ModelName.Length > 0 ? $" / {r.ModelName}" : "")} | ${r.Total:F2}{flag} | {Trunc(r.Title, 110)}");
            }
            if (g.Count() > 60) sb.AppendLine($"- ...and {g.Count() - 60} more");
            sb.AppendLine();
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, sb.ToString());
        return path;
    }

    private static string SplitReason(string reason)
    {
        // Reason strings look like "accessory - it's a mounting bracket" or "manual".
        var dash = reason.IndexOf(" - ", StringComparison.Ordinal);
        return dash > 0 ? reason[..dash] : reason;
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "...";

    /// <summary>Empties the kicked database (the Settings "clear" button) - future scans
    /// will see those items again.</summary>
    public void Clear()
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM kicked_listings";
            cmd.ExecuteNonQuery();
        }
        _ids.Clear();
    }

    public void Dispose() { }
}
