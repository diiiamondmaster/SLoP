using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace GPUScout.Core;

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
              kick_reason TEXT,        -- "manual" for now; free-form later
              kicked_at_utc TEXT NOT NULL,
              app_version TEXT);
            CREATE INDEX IF NOT EXISTS ix_kicked_ts ON kicked_listings(kicked_at_utc);
            """;
        cmd.ExecuteNonQuery();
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
    /// is the caller's job - this class only owns the kicked.db side.</summary>
    public void Kick(ListingSnapshotRow row, string category, string modelId, string modelName, string reason = "manual")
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
                  kick_reason, kicked_at_utc, app_version)
                VALUES($id, $mid, $mname, $cat, $title, $url,
                  $price, $ship, $total, $seller, $cond, $end, $lot, $flag,
                  $cap, $sticks, $spd, $pgb, $ff,
                  $reason, $ts, $ver)
                ON CONFLICT(item_id) DO UPDATE SET
                  model_id=$mid, model_name=$mname, category=$cat, title=$title, url=$url,
                  price=$price, ship=$ship, total=$total, seller=$seller, condition=$cond, end_time=$end,
                  lot_count=$lot, flag=$flag, capacity_gb=$cap, sticks=$sticks, speed_mt=$spd, per_gb=$pgb,
                  form_factor=$ff, kick_reason=$reason, kicked_at_utc=$ts, app_version=$ver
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
            cmd.ExecuteNonQuery();
        }
        _ids.Add(row.ItemId);
    }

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
