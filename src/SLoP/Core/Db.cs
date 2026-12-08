using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace SLoP.Core;

/// <summary>SQLite persistence for scan runs, price points and listing snapshots.</summary>
public sealed class Db : IDisposable
{
    private readonly string _path;
    private readonly object _lock = new();

    public string Path => _path;

    public Db(string dbPath)
    {
        _path = dbPath;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dbPath)!);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS scan_runs(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              started_at TEXT NOT NULL,
              finished_at TEXT,
              trigger_kind TEXT NOT NULL DEFAULT 'manual',
              models_ok INTEGER NOT NULL DEFAULT 0,
              models_err INTEGER NOT NULL DEFAULT 0,
              models_empty INTEGER NOT NULL DEFAULT 0,
              note TEXT);
            CREATE TABLE IF NOT EXISTS price_points(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              run_id INTEGER NOT NULL,
              model_id TEXT NOT NULL,
              ts TEXT NOT NULL,
              avg_low3 REAL NOT NULL,
              low1_price REAL, low1_ship REAL, low1_total REAL,
              low1_item_id TEXT, low1_title TEXT, low1_url TEXT, low1_seller TEXT,
              low1_condition TEXT, low1_end TEXT, low1_lot INTEGER NOT NULL DEFAULT 0,
              listings_found INTEGER NOT NULL DEFAULT 0,
              listings_valid INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS listing_snapshots(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              run_id INTEGER NOT NULL,
              model_id TEXT NOT NULL,
              ts TEXT NOT NULL,
              rank INTEGER NOT NULL,
              item_id TEXT, title TEXT, price REAL, ship REAL, total REAL,
              seller TEXT, url TEXT, condition TEXT, end_time TEXT,
              lot_count INTEGER NOT NULL DEFAULT 1,
              flag TEXT NOT NULL DEFAULT '',
              attrs TEXT);
            CREATE INDEX IF NOT EXISTS ix_pp_model_ts ON price_points(model_id, ts);
            CREATE INDEX IF NOT EXISTS ix_pp_ts ON price_points(ts);
            CREATE INDEX IF NOT EXISTS ix_ls_model ON listing_snapshots(model_id, ts);
            CREATE TABLE IF NOT EXISTS item_verifications(
              item_id TEXT PRIMARY KEY,
              ok INTEGER NOT NULL,
              reason TEXT NOT NULL DEFAULT '',
              verified_at TEXT NOT NULL,
              shipping_cost REAL);
            CREATE TABLE IF NOT EXISTS part_verifications(
              item_id TEXT PRIMARY KEY,
              ok INTEGER NOT NULL,
              reason TEXT NOT NULL DEFAULT '',
              verified_at TEXT NOT NULL,
              shipping_cost REAL,
              variation_group TEXT);
            CREATE TABLE IF NOT EXISTS cpu_verifications(
              item_id TEXT PRIMARY KEY,
              ok INTEGER NOT NULL,
              reason TEXT NOT NULL DEFAULT '',
              verified_at TEXT NOT NULL,
              shipping_cost REAL,
              variation_group TEXT);
            """;
        cmd.ExecuteNonQuery();

        // v5.0: one price point per (run, model). Cross-routing means a series can be
        // touched by more than one search in the same run; the old plain INSERT wrote
        // duplicate points (two pairs existed in the owner's real database). Existing
        // duplicates collapse onto the highest id first, then the unique index makes
        // the upsert in InsertPricePoint possible.
        try
        {
            using var dedupe = c.CreateCommand();
            dedupe.CommandText = "DELETE FROM price_points WHERE id NOT IN (SELECT MAX(id) FROM price_points GROUP BY run_id, model_id)";
            dedupe.ExecuteNonQuery();
            using var uniq = c.CreateCommand();
            uniq.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS ux_pp_run_model ON price_points(run_id, model_id)";
            uniq.ExecuteNonQuery();
        }
        catch (SqliteException) { /* index already exists */ }

        // Migration for databases created before v1.1.0: snapshots can now carry a review flag.
        try
        {
            using var m = c.CreateCommand();
            m.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN flag TEXT NOT NULL DEFAULT ''";
            m.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }

        // Migration for databases created before v1.2.0: the verification cache also
        // remembers the item's authoritative shipping cost (from the single-item endpoint).
        try
        {
            using var m = c.CreateCommand();
            m.CommandText = "ALTER TABLE item_verifications ADD COLUMN shipping_cost REAL";
            m.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }

        // Migration for databases created before v3.1.0: GPU verdicts also remember the
        // multi-variation group id (the pick-list reject gate). Old rows are NULL - the
        // deep-verify pass refetches such an item ONCE (only when it surfaces as a price
        // leader) and the column is filled forever after.
        try
        {
            using var m = c.CreateCommand();
            m.CommandText = "ALTER TABLE item_verifications ADD COLUMN variation_group TEXT";
            m.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }

        // Migration for databases created before v1.9.0: CPU verification cache.
        try
        {
            using var m0 = c.CreateCommand();
            m0.CommandText = """
                CREATE TABLE IF NOT EXISTS cpu_verifications(
                  item_id TEXT PRIMARY KEY,
                  ok INTEGER NOT NULL,
                  reason TEXT NOT NULL DEFAULT '',
                  verified_at TEXT NOT NULL,
                  shipping_cost REAL,
                  variation_group TEXT)
                """;
            m0.ExecuteNonQuery();
        }
        catch (SqliteException) { /* table exists */ }

        // Migration for databases created before v2.0.0: motherboard snapshots carry
        // the form factor (ATX / mATX; ITX/EATX later).
        try
        {
            using var m00 = c.CreateCommand();
            m00.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN form_factor TEXT";
            m00.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }

        // v3.0: listing attributes for the NVMe PCIe-generation and PSU modular
        // filters (all NVMe generations share one series now; modular type is a
        // filterable attribute), plus the best-effort HDD era badge.
        try
        {
            using var m01 = c.CreateCommand();
            m01.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN pcie_gen INTEGER";
            m01.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }
        try
        {
            using var m02 = c.CreateCommand();
            m02.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN modular_type TEXT";
            m02.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }
        try
        {
            using var m03 = c.CreateCommand();
            m03.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN drive_era TEXT";
            m03.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }

        // v6.4: snapshots also carry the listing's eBay thumbnail URL (display-only)
        // and the AI-review / deal-watcher infrastructure tables.
        try
        {
            using var m64a = c.CreateCommand();
            m64a.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN thumb_url TEXT";
            m64a.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }
        try
        {
            using var m74 = c.CreateCommand();
            m74.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN source TEXT NOT NULL DEFAULT 'ebay'";
            m74.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }
        // v7.5: web-store snapshots record where the store quoted shipping to (ZIP
        // and country) and the product specification the listing was sorted by;
        // price points carry the store that produced them so the eBay trend and
        // market-median checks never read a store listing by mistake.
        try
        {
            using var m75a = c.CreateCommand();
            m75a.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN ship_zip TEXT";
            m75a.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }
        try
        {
            using var m75b = c.CreateCommand();
            m75b.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN ship_country TEXT";
            m75b.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }
        try
        {
            using var m75c = c.CreateCommand();
            m75c.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN specs TEXT";
            m75c.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }
        try
        {
            using var m75d = c.CreateCommand();
            m75d.CommandText = "ALTER TABLE price_points ADD COLUMN source TEXT NOT NULL DEFAULT 'ebay'";
            m75d.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }
        try
        {
            using var m75e = c.CreateCommand();
            m75e.CommandText = """
                CREATE TABLE IF NOT EXISTS scrape_specs(
                  source TEXT NOT NULL,
                  item_id TEXT NOT NULL,
                  specs TEXT NOT NULL,
                  fetched_utc TEXT NOT NULL,
                  PRIMARY KEY(source, item_id));
                """;
            m75e.ExecuteNonQuery();
        }
        catch (SqliteException) { /* table exists */ }
        try
        {
            using var m64b = c.CreateCommand();
            m64b.CommandText = """
                CREATE TABLE IF NOT EXISTS ai_verdicts(
                  item_id TEXT PRIMARY KEY,
                  title_hash TEXT NOT NULL,
                  verdict TEXT NOT NULL,
                  model TEXT NOT NULL DEFAULT '',
                  created_at TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS ai_recheck_log(
                  id INTEGER PRIMARY KEY AUTOINCREMENT,
                  item_id TEXT NOT NULL,
                  title_hash TEXT NOT NULL,
                  action TEXT NOT NULL,
                  reason TEXT NOT NULL DEFAULT '',
                  ts_utc TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS ix_arl_item ON ai_recheck_log(item_id);
                """;
            m64b.ExecuteNonQuery();
        }
        catch (SqliteException) { /* table exists */ }
        try
        {
            using var m64c = c.CreateCommand();
            m64c.CommandText = """
                CREATE TABLE IF NOT EXISTS watch_state(
                  model_id TEXT PRIMARY KEY,
                  last_best REAL NOT NULL,
                  last_item TEXT NOT NULL DEFAULT '',
                  updated_at TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS deal_alerts(
                  id INTEGER PRIMARY KEY AUTOINCREMENT,
                  model_id TEXT NOT NULL,
                  series_name TEXT NOT NULL DEFAULT '',
                  title TEXT NOT NULL DEFAULT '',
                  url TEXT NOT NULL DEFAULT '',
                  thumb_url TEXT NOT NULL DEFAULT '',
                  item_id TEXT NOT NULL DEFAULT '',
                  total REAL NOT NULL DEFAULT 0,
                  baseline REAL NOT NULL DEFAULT 0,
                  pct_below REAL NOT NULL DEFAULT 0,
                  ts_utc TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS ix_da_ts ON deal_alerts(ts_utc);
                """;
            m64c.ExecuteNonQuery();
        }
        catch (SqliteException) { /* table exists */ }


        // Migration for databases created before v1.7.0: the parts verification cache
        // also remembers which items are multi-variation ("drop-down") roots, so a
        // later scan can skip the single-item call and go straight to the expansion.
        try
        {
            using var m = c.CreateCommand();
            m.CommandText = "ALTER TABLE part_verifications ADD COLUMN variation_group TEXT";
            m.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }

        // Migration for databases created before v1.4.0: part-series (RAM/drives)
        // snapshots carry parsed attributes, and price points carry the lowest
        // listing's $/GB. All nullable - GPU rows leave them NULL.
        foreach (var col in new[]
        {
            "ALTER TABLE listing_snapshots ADD COLUMN capacity_gb REAL",
            "ALTER TABLE listing_snapshots ADD COLUMN sticks INTEGER",
            "ALTER TABLE listing_snapshots ADD COLUMN speed_mt INTEGER",
            "ALTER TABLE listing_snapshots ADD COLUMN per_gb REAL",
            "ALTER TABLE listing_snapshots ADD COLUMN adj_per_gb REAL",
            "ALTER TABLE price_points ADD COLUMN low1_per_gb REAL",
            // v1.6: RAM series also record the average total price of the 3 best
            // clean listings in dollars (avg_low3 stays $/GB for compatibility).
            "ALTER TABLE price_points ADD COLUMN avg_low3_total REAL",
            // v2.1: every scan records how many eBay API calls it burned (the quota
            // scheduler predicts the cost of the next scan from these).
            "ALTER TABLE scan_runs ADD COLUMN api_calls INTEGER",
        })
        {
            try
            {
                using var m = c.CreateCommand();
                m.CommandText = col;
                m.ExecuteNonQuery();
            }
            catch (SqliteException) { /* column already exists */ }
        }

        // v2.1: API quota log - one row per burst of calls (about 25 rows/day at
        // default pacing). Days and rolling hours are reconstructed from timestamps,
        // so restarts never lose track of usage. Rows older than two days are pruned.
        try
        {
            using var q = c.CreateCommand();
            q.CommandText = """
                CREATE TABLE IF NOT EXISTS api_call_log(
                  ts_utc TEXT NOT NULL,
                  calls INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS ix_acl_ts ON api_call_log(ts_utc);
                DELETE FROM api_call_log WHERE ts_utc < @old;
                """;
            q.Parameters.AddWithValue("@old", DateTime.UtcNow.AddDays(-2).ToString("o"));
            q.ExecuteNonQuery();
        }
        catch (SqliteException) { /* table/index exists */ }

        // v3.1: per-kind call accounting - each logged burst also says WHICH requests
        // it was (search pages / single-item lookups / group calls / token requests),
        // so the usage tracker can show where the day's quota went instead of one
        // opaque number. Old rows default to 'search'.
        try
        {
            using var k = c.CreateCommand();
            k.CommandText = "ALTER TABLE api_call_log ADD COLUMN kind TEXT NOT NULL DEFAULT 'search'";
            k.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }

        // v2.2: per-target scan accounting - the data behind priority-ranked partial
        // scans. One row per scan target (GPU model, RAM group, drive/PSU/board series,
        // CPU): cumulative API calls spent, cumulative result changes recorded (new
        // listings + price moves) and the last-seen timestamps. "Changes per call" is
        // the yield that ranks targets for the end-of-day partial scans.
        try
        {
            using var t = c.CreateCommand();
            t.CommandText = """
                CREATE TABLE IF NOT EXISTS target_stats(
                  target_id TEXT PRIMARY KEY,
                  kind TEXT NOT NULL,
                  scans INTEGER NOT NULL DEFAULT 0,
                  calls INTEGER NOT NULL DEFAULT 0,
                  changes INTEGER NOT NULL DEFAULT 0,
                  last_scan_utc TEXT,
                  last_change_utc TEXT);
                """;
            t.ExecuteNonQuery();
        }
        catch (SqliteException) { /* table exists */ }

        // v3.0 catalog restructure migration (epoch 8): RAM series became
        // (per-stick x sticks x speed-BUCKET) ids and the three NVMe gen types merged
        // into one "nvme" type - old ids are rewritten to their new home so the price
        // history carries over. Runs once (a dedicated migration_log row is the marker).
        // price_points/listing_snapshots remap in SQL (no unique constraints); target_stats
        // rows MERGE in C# - collapsing three NVMe gen rows (or several per-speed RAM
        // rows) onto one id collides on its primary key, so calls/changes/scans are
        // summed into the surviving row instead.
        try
        {
            using var m04 = c.CreateCommand();
            m04.CommandText = "CREATE TABLE IF NOT EXISTS migration_log (name TEXT PRIMARY KEY, applied_at TEXT NOT NULL)";
            m04.ExecuteNonQuery();
            using var probe = c.CreateCommand();
            probe.CommandText = "SELECT COUNT(*) FROM migration_log WHERE name = 'v3_series_remap'";
            if (Convert.ToInt64(probe.ExecuteScalar()) == 0)
            {
                using var tx = c.BeginTransaction();

                // ---- RAM id remap (SQL, table rows): ram-<family>-<perStick>gbx<sticks>-<speed>
                // -> ...-std|fast at the family's boundary. Plain families run first with
                // guards (their LIKE also matches their own -reg/-sodimm variants).
                var boundaries = new (string family, int minFast)[]
                {
                    ("ddr3", 1866), ("ddr4", 3000), ("ddr5", 6000),
                    ("ddr3-reg", 1600), ("ddr4-reg", 3200), ("ddr5-reg", 6400),
                    ("ddr4-sodimm", 3000), ("ddr5-sodimm", 6000),
                };
                foreach (var (family, minFast) in boundaries)
                {
                    var guardsTpl = family.Contains('-')
                        ? ""
                        : " AND {col} NOT LIKE '%-reg-%' AND {col} NOT LIKE '%-sodimm-%'";
                    foreach (var (tbl, col) in new[] { ("price_points", "model_id"), ("listing_snapshots", "model_id") })
                    {
                        var guards = guardsTpl.Replace("{col}", col);
                        // The last 4 chars are the speed (a leading '-' for 3-digit
                        // speeds; CAST("-800") keeps text length 4), so stripping
                        // 1 + 4 = 5 characters removes "-<speed>".
                        const string strip = "{col} = SUBSTR({col}, 1, LENGTH({col}) - 1 - LENGTH(CAST(SUBSTR({col}, LENGTH({col})-3) AS INTEGER)))";
                        var stripExpr = strip.Replace("{col}", col);
                        remapCmd(c, tx, $"UPDATE {tbl} SET {stripExpr} || '-fast' WHERE {col} LIKE 'ram-{family}-%' AND {col} NOT LIKE '%-fast' AND {col} NOT LIKE '%-std' AND CAST(SUBSTR({col}, LENGTH({col})-3) AS INTEGER) >= {minFast}{guards}");
                        remapCmd(c, tx, $"UPDATE {tbl} SET {stripExpr} || '-std' WHERE {col} LIKE 'ram-{family}-%' AND {col} NOT LIKE '%-fast' AND {col} NOT LIKE '%-std'{guards}");
                    }
                }

                // ---- NVMe merge (SQL, table rows): the three gen types -> one "nvme" type.
                foreach (var old in new[] { "nvme3", "nvme4", "nvme5" })
                    foreach (var (tbl, col) in new[] { ("price_points", "model_id"), ("listing_snapshots", "model_id") })
                        remapCmd(c, tx, $"UPDATE {tbl} SET {col} = REPLACE({col}, 'drv-{old}-', 'drv-nvme-') WHERE {col} LIKE 'drv-{old}-%'");

                // ---- target_stats: read - remap - merge duplicates - write.
                var ramRx = new System.Text.RegularExpressions.Regex(
                    @"^ram-(ddr3|ddr4|ddr5|ddr3-reg|ddr4-reg|ddr5-reg|ddr4-sodimm|ddr5-sodimm)-(\d+)gbx(\d)-(\d{3,4})$");
                var nvmeRx = new System.Text.RegularExpressions.Regex(@"^drv-nvme[345]-(.+)$");
                var stats = new List<(string id, string kind, long scans, long calls, long changes, string? lastScan, string? lastChange)>();
                using (var sel = c.CreateCommand())
                {
                    sel.Transaction = tx;
                    sel.CommandText = "SELECT target_id, kind, scans, calls, changes, last_scan_utc, last_change_utc FROM target_stats";
                    using var r = sel.ExecuteReader();
                    while (r.Read())
                        stats.Add((r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4),
                            r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)));
                }
                string? NewId(string id)
                {
                    var m = ramRx.Match(id);
                    if (m.Success)
                    {
                        var fam = m.Groups[1].Value;
                        var speed = int.Parse(m.Groups[4].Value);
                        var minFast = boundaries.First(b => b.family == fam).minFast;
                        return $"ram-{fam}-{m.Groups[2].Value}gbx{m.Groups[3].Value}-{(speed >= minFast ? "fast" : "std")}";
                    }
                    var n = nvmeRx.Match(id);
                    if (n.Success) return "drv-nvme-" + n.Groups[1].Value;
                    return null;   // group ids (ramgrp-/ramgap-), GPUs, CPUs: unchanged
                }
                var merged = new Dictionary<string, (string kind, long scans, long calls, long changes, string? lastScan, string? lastChange)>();
                foreach (var (id, kind, scans, calls, changes, lastScan, lastChange) in stats)
                {
                    var newId = NewId(id) ?? id;
                    if (merged.TryGetValue(newId, out var acc))
                        merged[newId] = (acc.kind,
                            acc.scans + scans, acc.calls + calls, acc.changes + changes,
                            string.CompareOrdinal(lastScan ?? "", acc.lastScan ?? "") > 0 ? lastScan : acc.lastScan,
                            string.CompareOrdinal(lastChange ?? "", acc.lastChange ?? "") > 0 ? lastChange : acc.lastChange);
                    else
                        merged[newId] = (kind, scans, calls, changes, lastScan, lastChange);
                }
                remapCmd(c, tx, "DELETE FROM target_stats");
                using (var ins = c.CreateCommand())
                {
                    ins.Transaction = tx;
                    ins.CommandText = """
                        INSERT INTO target_stats(target_id, kind, scans, calls, changes, last_scan_utc, last_change_utc)
                        VALUES($id, $kind, $scans, $calls, $changes, $ls, $lc)
                        """;
                    var pId = ins.Parameters.Add("$id", SqliteType.Text);
                    var pKind = ins.Parameters.Add("$kind", SqliteType.Text);
                    var pScans = ins.Parameters.Add("$scans", SqliteType.Integer);
                    var pCalls = ins.Parameters.Add("$calls", SqliteType.Integer);
                    var pChanges = ins.Parameters.Add("$changes", SqliteType.Integer);
                    var pLs = ins.Parameters.Add("$ls", SqliteType.Text);
                    var pLc = ins.Parameters.Add("$lc", SqliteType.Text);
                    foreach (var (newId, acc) in merged)
                    {
                        pId.Value = newId;
                        pKind.Value = acc.kind;
                        pScans.Value = acc.scans;
                        pCalls.Value = acc.calls;
                        pChanges.Value = acc.changes;
                        pLs.Value = (object?)acc.lastScan ?? DBNull.Value;
                        pLc.Value = (object?)acc.lastChange ?? DBNull.Value;
                        ins.ExecuteNonQuery();
                    }
                }

                tx.Commit();
                using var mark = c.CreateCommand();
                mark.CommandText = "INSERT OR REPLACE INTO migration_log (name, applied_at) VALUES ('v3_series_remap', datetime('now'))";
                mark.ExecuteNonQuery();
            }
        }
        catch (SqliteException) { /* fresh database or already migrated */ }

        // v3.2 NVMe gen split migration (epoch 9, owner spec: separate entries per
        // generation AND per capacity): "drv-nvme-<cap>" rows split onto
        // "drv-nvme{3|4|5}-<cap>". listing_snapshots know each row's parsed
        // pcie_gen (3/4/5; NULL = the Gen3 default) so the split is exact.
        // price_points carry only the low-1 item id, so each point's generation is
        // looked up from that item's latest snapshot (fallback: Gen3, the dominant
        // cheap pool). target_stats rows for the four old capacity series remap onto
        // the four new scan-GROUP ids (drvgrp-nvme-<cap>) with scans/calls/changes
        // merged, because the group - not the series - is the v3.2 scan accounting
        // unit. Runs once (migration_log row 'v3_nvme_gen_split').
        try
        {
            using var m05 = c.CreateCommand();
            m05.CommandText = "CREATE TABLE IF NOT EXISTS migration_log (name TEXT PRIMARY KEY, applied_at TEXT NOT NULL)";
            m05.ExecuteNonQuery();
            using var probe2 = c.CreateCommand();
            probe2.CommandText = "SELECT COUNT(*) FROM migration_log WHERE name = 'v3_nvme_gen_split'";
            if (Convert.ToInt64(probe2.ExecuteScalar()) == 0)
            {
                using var tx = c.BeginTransaction();

                // 1) listing_snapshots: split by the row's own parsed generation.
                //    'drv-nvme' is 8 chars, so SUBSTR(model_id, 9) is '-<cap>'.
                remapCmd(c, tx, """
                    UPDATE listing_snapshots
                    SET model_id = 'drv-nvme' ||
                        (CASE WHEN pcie_gen IN (4, 5) THEN CAST(pcie_gen AS TEXT) ELSE '3' END) ||
                        SUBSTR(model_id, 9)
                    WHERE model_id LIKE 'drv-nvme-%'
                    """);

                // 2) price_points: the generation of the LOW-1 item's snapshot, else Gen3.
                var points = new List<(long id, string modelId)>();
                using (var sel = c.CreateCommand())
                {
                    sel.Transaction = tx;
                    sel.CommandText = "SELECT id, model_id FROM price_points WHERE model_id LIKE 'drv-nvme-%'";
                    using var r = sel.ExecuteReader();
                    while (r.Read()) points.Add((r.GetInt64(0), r.GetString(1)));
                }
                using (var upd = c.CreateCommand())
                {
                    upd.Transaction = tx;
                    upd.CommandText = """
                        UPDATE price_points SET model_id = $new WHERE id = $id
                        """;
                    var pNew = upd.Parameters.Add("$new", SqliteType.Text);
                    var pId = upd.Parameters.Add("$id", SqliteType.Integer);
                    foreach (var (id, modelId) in points)
                    {
                        var cap = modelId["drv-nvme-".Length..];   // "1tb" etc.
                        using var look = c.CreateCommand();
                        look.Transaction = tx;
                        look.CommandText = """
                            SELECT pcie_gen FROM listing_snapshots
                            WHERE item_id = (SELECT low1_item_id FROM price_points WHERE id = $pid)
                              AND model_id LIKE 'drv-nvme%'
                            ORDER BY ts DESC LIMIT 1
                            """;
                        look.Parameters.AddWithValue("$pid", id);
                        var raw = look.ExecuteScalar();
                        int gen = raw is null or DBNull ? 3 : (int)Convert.ToDouble(raw);
                        if (gen is not (4 or 5)) gen = 3;
                        pNew.Value = $"drv-nvme{gen}-{cap}";
                        pId.Value = id;
                        upd.ExecuteNonQuery();
                    }
                }

                // 3) target_stats: the four old capacity rows -> the four GROUP ids.
                var stats2 = new List<(string id, string kind, long scans, long calls, long changes, string? lastScan, string? lastChange)>();
                using (var sel = c.CreateCommand())
                {
                    sel.Transaction = tx;
                    sel.CommandText = "SELECT target_id, kind, scans, calls, changes, last_scan_utc, last_change_utc FROM target_stats";
                    using var r = sel.ExecuteReader();
                    while (r.Read())
                        stats2.Add((r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4),
                            r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)));
                }
                var merged2 = new Dictionary<string, (string kind, long scans, long calls, long changes, string? lastScan, string? lastChange)>();
                foreach (var (id, kind, scans, calls, changes, lastScan, lastChange) in stats2)
                {
                    // 'drv-nvme-1tb' (a v3.0-v3.1 capacity series) becomes the accounting
                    // row of its new scan group 'drvgrp-nvme-1tb'; 'drv-nvme4-1tb'
                    // (pre-epoch-8 ids or stale rows) collapses onto the same group.
                    string? tail = null;
                    if (id.StartsWith("drv-nvme-", StringComparison.Ordinal))
                        tail = id["drv-nvme-".Length..];
                    else if (id.Length > 9 && id.StartsWith("drv-nvme", StringComparison.Ordinal) &&
                             char.IsDigit(id[8]) && id[9] == '-')
                        tail = id[10..];
                    var newId = tail is null ? id : $"drvgrp-nvme-{tail}";
                    if (merged2.TryGetValue(newId, out var acc))
                        merged2[newId] = (acc.kind,
                            acc.scans + scans, acc.calls + calls, acc.changes + changes,
                            string.CompareOrdinal(lastScan ?? "", acc.lastScan ?? "") > 0 ? lastScan : acc.lastScan,
                            string.CompareOrdinal(lastChange ?? "", acc.lastChange ?? "") > 0 ? lastChange : acc.lastChange);
                    else
                        merged2[newId] = (kind, scans, calls, changes, lastScan, lastChange);
                }
                remapCmd(c, tx, "DELETE FROM target_stats");
                using (var ins = c.CreateCommand())
                {
                    ins.Transaction = tx;
                    ins.CommandText = """
                        INSERT INTO target_stats(target_id, kind, scans, calls, changes, last_scan_utc, last_change_utc)
                        VALUES($id, $kind, $scans, $calls, $changes, $ls, $lc)
                        """;
                    var pId2 = ins.Parameters.Add("$id", SqliteType.Text);
                    var pKind = ins.Parameters.Add("$kind", SqliteType.Text);
                    var pScans = ins.Parameters.Add("$scans", SqliteType.Integer);
                    var pCalls = ins.Parameters.Add("$calls", SqliteType.Integer);
                    var pChanges = ins.Parameters.Add("$changes", SqliteType.Integer);
                    var pLs = ins.Parameters.Add("$ls", SqliteType.Text);
                    var pLc = ins.Parameters.Add("$lc", SqliteType.Text);
                    foreach (var (newId, acc) in merged2)
                    {
                        pId2.Value = newId;
                        pKind.Value = acc.kind;
                        pScans.Value = acc.scans;
                        pCalls.Value = acc.calls;
                        pChanges.Value = acc.changes;
                        pLs.Value = (object?)acc.lastScan ?? DBNull.Value;
                        pLc.Value = (object?)acc.lastChange ?? DBNull.Value;
                        ins.ExecuteNonQuery();
                    }
                }

                tx.Commit();
                using var mark2 = c.CreateCommand();
                mark2.CommandText = "INSERT OR REPLACE INTO migration_log (name, applied_at) VALUES ('v3_nvme_gen_split', datetime('now'))";
                mark2.ExecuteNonQuery();
            }
        }
        catch (SqliteException) { /* fresh database or already migrated */ }
        catch (InvalidOperationException) { /* column already exists guard for remap races */ }
        // v5.0 RAM total-capacity remap (epoch 10): the series identity changed from
        // (per-stick x sticks x speed bucket) to the TOTAL capacity ("ram-ddr4-32gb").
        // Old price_points / listing_snapshots ids are rewritten so the price history
        // carries over, and the old per-stick group stats merge onto the family's
        // first capacity-chunk group. Runs once ('v5_ram_total_remap').
        try
        {
            using var probe5 = c.CreateCommand();
            probe5.CommandText = "SELECT COUNT(*) FROM migration_log WHERE name = 'v5_ram_total_remap'";
            if (Convert.ToInt64(probe5.ExecuteScalar()) == 0)
            {
                using var tx5 = c.BeginTransaction();
                // The remap can collide two old ids onto one new id; drop the unique
                // index for the duration and recreate it after the dedupe.
                using (var dropIdx = c.CreateCommand())
                {
                    dropIdx.Transaction = tx5;
                    dropIdx.CommandText = "DROP INDEX IF EXISTS ux_pp_run_model";
                    dropIdx.ExecuteNonQuery();
                }
                var oldRamRx = new System.Text.RegularExpressions.Regex(
                    @"^ram-(ddr3|ddr4|ddr5|ddr3-reg|ddr4-reg|ddr5-reg|ddr4-sodimm|ddr5-sodimm)-(\d+)gbx(\d+)-(std|fast)$");
                string? NewRamId(string id)
                {
                    var m = oldRamRx.Match(id);
                    if (!m.Success) return null;
                    var total = int.Parse(m.Groups[2].Value) * int.Parse(m.Groups[3].Value);
                    return $"ram-{m.Groups[1].Value}-{total}gb";
                }
                foreach (var (tbl, col) in new[] { ("price_points", "model_id"), ("listing_snapshots", "model_id") })
                {
                    var ids = new List<string>();
                    using (var sel = c.CreateCommand())
                    {
                        sel.Transaction = tx5;
                        sel.CommandText = $"SELECT DISTINCT {col} FROM {tbl} WHERE {col} LIKE 'ram-%gbx%'";
                        using var r = sel.ExecuteReader();
                        while (r.Read()) ids.Add(r.GetString(0));
                    }
                    foreach (var id in ids)
                    {
                        var newId = NewRamId(id);
                        if (newId == null || newId == id) continue;
                        using var upd = c.CreateCommand();
                        upd.Transaction = tx5;
                        upd.CommandText = $"UPDATE {tbl} SET {col} = $new WHERE {col} = $old";
                        upd.Parameters.AddWithValue("$new", newId);
                        upd.Parameters.AddWithValue("$old", id);
                        upd.ExecuteNonQuery();
                    }
                }
                // Collapse duplicate (run, model) points the remap may have created.
                using (var dedupe5 = c.CreateCommand())
                {
                    dedupe5.Transaction = tx5;
                    dedupe5.CommandText = "DELETE FROM price_points WHERE id NOT IN (SELECT MAX(id) FROM price_points GROUP BY run_id, model_id)";
                    dedupe5.ExecuteNonQuery();
                }
                // v5.0: PSU and motherboard items were deep-verified as junk because
                // their own leaf category was in the junk marker list. Drop those
                // false verdicts so the next scan re-verifies them (the real database
                // had 131 such rows, 15 of them for the exact target category).
                using (var fixVerdicts = c.CreateCommand())
                {
                    fixVerdicts.Transaction = tx5;
                    fixVerdicts.CommandText = "DELETE FROM part_verifications WHERE reason LIKE 'verified category: Power Supplies%' OR reason LIKE 'verified category: Motherboards%'";
                    fixVerdicts.ExecuteNonQuery();
                }
                using (var uniq5 = c.CreateCommand())
                {
                    uniq5.Transaction = tx5;
                    uniq5.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS ux_pp_run_model ON price_points(run_id, model_id)";
                    uniq5.ExecuteNonQuery();
                }
                // target_stats: old ramgrp-<fam>-<perStick>gb / ramgap-... merge onto
                // the family's first chunk group id.
                var stats5 = new List<(string id, string kind, long scans, long calls, long changes, string? ls, string? lc)>();
                using (var sel = c.CreateCommand())
                {
                    sel.Transaction = tx5;
                    sel.CommandText = "SELECT target_id, kind, scans, calls, changes, last_scan_utc, last_change_utc FROM target_stats WHERE target_id LIKE 'ramgrp-%' OR target_id LIKE 'ramgap-%'";
                    using var r = sel.ExecuteReader();
                    while (r.Read())
                        stats5.Add((r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4),
                            r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)));
                }
                var merged5 = new Dictionary<string, (string kind, long scans, long calls, long changes, string? ls, string? lc)>();
                foreach (var (id, kind, scans, calls, changes, ls, lc) in stats5)
                {
                    var fam = id.Contains("ddr3-reg") ? "ddr3-reg" : id.Contains("ddr4-reg") ? "ddr4-reg"
                            : id.Contains("ddr5-reg") ? "ddr5-reg" : id.Contains("ddr4-sodimm") ? "ddr4-sodimm"
                            : id.Contains("ddr5-sodimm") ? "ddr5-sodimm"
                            : id.Contains("ddr3") ? "ddr3" : id.Contains("ddr4") ? "ddr4" : "ddr5";
                    var newId = $"ramgrp-{fam}-a";
                    if (merged5.TryGetValue(newId, out var acc))
                        merged5[newId] = (acc.kind, acc.scans + scans, acc.calls + calls, acc.changes + changes,
                            string.CompareOrdinal(ls ?? "", acc.ls ?? "") > 0 ? ls : acc.ls,
                            string.CompareOrdinal(lc ?? "", acc.lc ?? "") > 0 ? lc : acc.lc);
                    else merged5[newId] = (kind, scans, calls, changes, ls, lc);
                }
                using (var del5 = c.CreateCommand())
                {
                    del5.Transaction = tx5;
                    del5.CommandText = "DELETE FROM target_stats WHERE target_id LIKE 'ramgrp-%' OR target_id LIKE 'ramgap-%'";
                    del5.ExecuteNonQuery();
                }
                using (var ins5 = c.CreateCommand())
                {
                    ins5.Transaction = tx5;
                    ins5.CommandText = "INSERT INTO target_stats(target_id, kind, scans, calls, changes, last_scan_utc, last_change_utc) VALUES($id, $kind, $scans, $calls, $changes, $ls, $lc)";
                    var pId5 = ins5.Parameters.Add("$id", SqliteType.Text);
                    var pKind5 = ins5.Parameters.Add("$kind", SqliteType.Text);
                    var pSc5 = ins5.Parameters.Add("$scans", SqliteType.Integer);
                    var pCa5 = ins5.Parameters.Add("$calls", SqliteType.Integer);
                    var pCh5 = ins5.Parameters.Add("$changes", SqliteType.Integer);
                    var pLs5 = ins5.Parameters.Add("$ls", SqliteType.Text);
                    var pLc5 = ins5.Parameters.Add("$lc", SqliteType.Text);
                    foreach (var (newId, acc) in merged5)
                    {
                        pId5.Value = newId; pKind5.Value = acc.kind; pSc5.Value = acc.scans;
                        pCa5.Value = acc.calls; pCh5.Value = acc.changes;
                        pLs5.Value = (object?)acc.ls ?? DBNull.Value;
                        pLc5.Value = (object?)acc.lc ?? DBNull.Value;
                        ins5.ExecuteNonQuery();
                    }
                }
                tx5.Commit();
                using var mark5 = c.CreateCommand();
                mark5.CommandText = "INSERT OR REPLACE INTO migration_log (name, applied_at) VALUES ('v5_ram_total_remap', datetime('now'))";
                mark5.ExecuteNonQuery();
            }
        }
        catch (SqliteException) { /* fresh database or already migrated */ }
        catch (InvalidOperationException) { /* column guard for remap races */ }

        // v6.0: cooler/case/monitor listing attributes as one compact string.
        try
        {
            using var m06 = c.CreateCommand();
            m06.CommandText = "ALTER TABLE listing_snapshots ADD COLUMN attrs TEXT";
            m06.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }

        // Migration for databases created before v2.3: scan_runs records whether the
        // run was a priority PARTIAL scan. Whole scans (is_partial = 0) are what the
        // smart-scanner learning gate counts - partials never count toward the 10
        // complete scans the user wants before priority mode engages.
        try
        {
            using var m = c.CreateCommand();
            m.CommandText = "ALTER TABLE scan_runs ADD COLUMN is_partial INTEGER NOT NULL DEFAULT 0";
            m.ExecuteNonQuery();
        }
        catch (SqliteException) { /* column already exists */ }
    }

    /// <summary>Cached deep-verification result for an item (null = not verified yet).
    /// ok=false + reason explains why the item failed the single-item API check;
    /// shipCost is the authoritative shipping cost captured from that call (null = eBay
    /// exposes none), reused without another API call on later scans. variationGroup is
    /// the item's multi-variation group id when it is a "drop-down" root (v3.1 - the
    /// pick-list reject gate); NULL on rows written before v3.1, which refetch once.</summary>
    public (bool ok, string reason, double? shipCost, string? variationGroup, DateTime? verifiedAt)? GetVerification(string itemId)
        => GetVer("item_verifications", itemId);

    public void SaveVerification(string itemId, bool ok, string reason, double? shipCost = null, string? variationGroup = null)
        => SaveVer("item_verifications", itemId, ok, reason, shipCost, variationGroup);

    /// <summary>Same cache as <see cref="GetVerification"/> but for RAM/drive items:
    /// a GPU verdict ("listed under Memory (RAM)" = junk for a GPU) must never reject
    /// a RAM listing, so the two caches are kept separate. variationGroup is the item's
    /// multi-variation group id when the item is a "drop-down" root (null/empty = not
    /// a variation, null never-fetched = treated as not-a-variation with the old rows).</summary>
    public (bool ok, string reason, double? shipCost, string? variationGroup, DateTime? verifiedAt)? GetPartVerification(string itemId)
        => GetVer("part_verifications", itemId);

    public void SavePartVerification(string itemId, bool ok, string reason, double? shipCost, string? variationGroup = null)
        => SaveVer("part_verifications", itemId, ok, reason, shipCost, variationGroup);

    /// <summary>Verification cache for CPU items (a GPU verdict must never judge a
    /// CPU listing, and vice versa) - same shape, variation group included.</summary>
    public (bool ok, string reason, double? shipCost, string? variationGroup, DateTime? verifiedAt)? GetCpuVerification(string itemId)
        => GetVer("cpu_verifications", itemId);

    public void SaveCpuVerification(string itemId, bool ok, string reason, double? shipCost, string? variationGroup = null)
        => SaveVer("cpu_verifications", itemId, ok, reason, shipCost, variationGroup);

    private (bool ok, string reason, double? shipCost, string? variationGroup, DateTime? verifiedAt)? GetVer(string table, string itemId)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            var wantsGroup = table is "part_verifications" or "cpu_verifications" or "item_verifications";   // v3.1: all three carry the variation group
            cmd.CommandText = wantsGroup
                ? $"SELECT ok, reason, shipping_cost, variation_group, verified_at FROM {table} WHERE item_id = $id"
                : $"SELECT ok, reason, shipping_cost, verified_at FROM {table} WHERE item_id = $id";
            cmd.Parameters.AddWithValue("$id", itemId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            double? ship = r.IsDBNull(2) ? null : r.GetDouble(2);
            string? group = null;
            // '' = verified NOT a variation (never refetch); NULL = a row written
            // before the column existed (GPU cache pre-v3.1) - the caller refetches once.
            if (wantsGroup && !r.IsDBNull(3) && r.GetValue(3) is string g) group = g;
            var verifiedAt = DateTime.TryParse(
                r.IsDBNull(wantsGroup ? 4 : 3) ? null : r.GetString(wantsGroup ? 4 : 3), null,
                System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : (DateTime?)null;
            return (r.GetInt64(0) != 0, r.GetString(1), ship, group, verifiedAt);
        }
    }

    private void SaveVer(string table, string itemId, bool ok, string reason, double? shipCost, string? variationGroup = null)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            var hasGroupCol = table is "part_verifications" or "cpu_verifications" or "item_verifications";
            cmd.CommandText = hasGroupCol
                ? $"""
                INSERT INTO {table}(item_id, ok, reason, verified_at, shipping_cost, variation_group)
                VALUES($id, $ok, $reason, $ts, $ship, $vg)
                ON CONFLICT(item_id) DO UPDATE SET ok=$ok, reason=$reason, verified_at=$ts, shipping_cost=$ship, variation_group=$vg
                """
                : $"""
                INSERT INTO {table}(item_id, ok, reason, verified_at, shipping_cost)
                VALUES($id, $ok, $reason, $ts, $ship)
                ON CONFLICT(item_id) DO UPDATE SET ok=$ok, reason=$reason, verified_at=$ts, shipping_cost=$ship
                """;
            cmd.Parameters.AddWithValue("$id", itemId);
            cmd.Parameters.AddWithValue("$ok", ok ? 1 : 0);
            cmd.Parameters.AddWithValue("$reason", reason ?? "");
            cmd.Parameters.AddWithValue("$ts", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("$ship", (object?)shipCost ?? DBNull.Value);
            if (hasGroupCol) cmd.Parameters.AddWithValue("$vg", (object?)variationGroup ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>v1.1 history scrub: re-runs the current filter over stored titles and
    /// deletes every row that would now be rejected. Junk that reached price statistics
    /// in v1.0.x (heatsinks, receivers, RAM matched to model numbers...) disappears from
    /// charts and the deal list; clean history is untouched.</summary>
    public (int pointsDeleted, int snapshotsDeleted) ScrubHistory(GpuCatalog catalog, ListingFilter filter)
    {
        int points = 0, snaps = 0;
        lock (_lock)
        using (var c = Open())
        {
            // price_points: drop rows whose lowest listing is now rejected
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT id, model_id, low1_title FROM price_points WHERE low1_title IS NOT NULL";
                using var rows = cmd.ExecuteReader();
                var doomed = new List<long>();
                while (rows.Read())
                {
                    var model = catalog.Find(rows.GetString(1));
                    if (model is null) continue;
                    var title = rows.GetString(2);
                    var verdict = filter.Evaluate(model, new ListingCandidate
                    {
                        ItemId = "scrub", Title = title, Price = 1000m, Currency = "USD",
                        Condition = "Used", CardCount = 1,
                    });
                    if (verdict != null) doomed.Add(rows.GetInt64(0));
                }
                rows.Close();
                if (doomed.Count > 0)
                {
                    using var del = c.CreateCommand();
                    del.Parameters.Add("$id", SqliteType.Integer);
                    del.CommandText = "DELETE FROM price_points WHERE id = $id";
                    foreach (var id in doomed)
                    {
                        del.Parameters["$id"].Value = id;
                        del.ExecuteNonQuery();
                    }
                    points = doomed.Count;
                }
            }

            // listing_snapshots: same treatment for every stored title
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT id, model_id, title FROM listing_snapshots WHERE title IS NOT NULL";
                using var rows = cmd.ExecuteReader();
                var doomed = new List<long>();
                while (rows.Read())
                {
                    var model = catalog.Find(rows.GetString(1));
                    if (model is null) continue;
                    var verdict = filter.Evaluate(model, new ListingCandidate
                    {
                        ItemId = "scrub", Title = rows.GetString(2), Price = 1000m, Currency = "USD",
                        Condition = "Used", CardCount = 1,
                    });
                    if (verdict != null) doomed.Add(rows.GetInt64(0));
                }
                rows.Close();
                if (doomed.Count > 0)
                {
                    using var del = c.CreateCommand();
                    del.Parameters.Add("$id", SqliteType.Integer);
                    del.CommandText = "DELETE FROM listing_snapshots WHERE id = $id";
                    foreach (var id in doomed)
                    {
                        del.Parameters["$id"].Value = id;
                        del.ExecuteNonQuery();
                    }
                    snaps = doomed.Count;
                }
            }
        }
        return (points, snaps);
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection($"Data Source={_path}");
        c.Open();
        return c;
    }

    /// <summary>Public connection for the test suite to inspect/mutate cache rows
    /// (e.g. simulating pre-migration rows). Keep production code on the typed APIs.</summary>
    public SqliteConnection OpenPublic() => Open();

    /// <summary>Runs one epoch-8 migration statement inside the open transaction.</summary>
    private static void remapCmd(SqliteConnection c, SqliteTransaction tx, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public long BeginRun(string trigger, bool isPartial = false)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO scan_runs(started_at, trigger_kind, is_partial) VALUES(@ts, @tr, @ip); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("@tr", trigger);
            cmd.Parameters.AddWithValue("@ip", isPartial ? 1 : 0);
            return (long)(cmd.ExecuteScalar() ?? 0L);
        }
    }

    public void FinishRun(long runId, int ok, int err, int empty, string? note, int apiCalls = -1)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "UPDATE scan_runs SET finished_at=@ts, models_ok=@ok, models_err=@err, models_empty=@em, note=@note, api_calls=@calls WHERE id=@id";
            cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("@ok", ok);
            cmd.Parameters.AddWithValue("@err", err);
            cmd.Parameters.AddWithValue("@em", empty);
            cmd.Parameters.AddWithValue("@note", note ?? (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@calls", apiCalls >= 0 ? apiCalls : (object)DBNull.Value);
            cmd.Parameters.AddWithValue("@id", runId);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------------- API quota bookkeeping (v2.1) ----------------

    /// <summary>Appends one burst of eBay API calls to the quota log, broken down by
    /// request kind ("search"/"item"/"group"/"token") when provided (v3.1).</summary>
    public void LogApiCalls(DateTime tsUtc, int calls, IReadOnlyDictionary<string, int>? byKind = null)
    {
        if (calls <= 0) return;
        lock (_lock)
        using (var c = Open())
        {
            if (byKind is { Count: > 0 })
            {
                using var tx = c.BeginTransaction();
                using (var cmd = c.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO api_call_log(ts_utc, calls, kind) VALUES(@ts, @n, @kind)";
                    var pTs = cmd.Parameters.Add("@ts", SqliteType.Text);
                    var pN = cmd.Parameters.Add("@n", SqliteType.Integer);
                    var pKind = cmd.Parameters.Add("@kind", SqliteType.Text);
                    foreach (var (kind, n) in byKind)
                    {
                        if (n <= 0) continue;
                        pTs.Value = tsUtc.ToString("o");
                        pN.Value = n;
                        pKind.Value = kind;
                        cmd.ExecuteNonQuery();
                    }
                }
                tx.Commit();
            }
            else
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO api_call_log(ts_utc, calls) VALUES(@ts, @n)";
                cmd.Parameters.AddWithValue("@ts", tsUtc.ToString("o"));
                cmd.Parameters.AddWithValue("@n", calls);
                cmd.ExecuteNonQuery();
            }
        }
    }

    /// <summary>Total API calls logged since the given UTC instant (inclusive),
    /// summed across every kind.</summary>
    public int SumApiCallsSince(DateTime sinceUtc)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT COALESCE(SUM(calls), 0) FROM api_call_log WHERE ts_utc >= @since";
            cmd.Parameters.AddWithValue("@since", sinceUtc.ToString("o"));
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
    }

    /// <summary>API calls since the given instant, grouped by request kind
    /// (v3.1 - the usage-tracker breakdown).</summary>
    public Dictionary<string, int> SumApiCallsByKindSince(DateTime sinceUtc)
    {
        var totals = new Dictionary<string, int>();
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT COALESCE(kind, 'search') AS kind, COALESCE(SUM(calls), 0) FROM api_call_log WHERE ts_utc >= @since GROUP BY 1";
            cmd.Parameters.AddWithValue("@since", sinceUtc.ToString("o"));
            using var r = cmd.ExecuteReader();
            while (r.Read())
                totals[r.IsDBNull(0) ? "search" : r.GetString(0)] = Convert.ToInt32(r.GetValue(1) ?? 0);
        }
        return totals;
    }

    /// <summary>The raw (timestamp, calls) rows since the given instant - used to
    /// rebuild the rolling-hour window after a restart.</summary>
    public List<(DateTime ts, int calls)> SumApiCallsSinceBuckets(DateTime sinceUtc)
    {
        var rows = new List<(DateTime, int)>();
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT ts_utc, calls FROM api_call_log WHERE ts_utc >= @since ORDER BY ts_utc";
            cmd.Parameters.AddWithValue("@since", sinceUtc.ToString("o"));
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add((DateTime.Parse(r.GetString(0), null, System.Globalization.DateTimeStyles.RoundtripKind), r.GetInt32(1)));
        }
        return rows;
    }

    // ---------------- v2.3: whole-scan counting + kicked listings + CPU lot scrub ----------------

    /// <summary>How many COMPLETE full sweeps finished cleanly (v2.3, user spec: the
    /// smart scanner "only takes effect after 10 or more whole scans"). A run counts
    /// when it was not a priority partial and finished without an early stop note
    /// (quota / cancelled runs stopped partway - they are not whole).</summary>
    public int CountWholeScans()
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM scan_runs WHERE COALESCE(is_partial,0) = 0 AND finished_at IS NOT NULL AND note IS NULL";
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
    }

    /// <summary>Removes one kicked listing everywhere it appears in the main database:
    /// every snapshot row (any model, any scan) and every price point whose lowest
    /// listing it was (the next scan rewrites those series from clean listings).
    /// Returns the number of rows removed.</summary>
    public int DeleteListingEverywhere(string itemId)
    {
        if (string.IsNullOrEmpty(itemId)) return 0;
        int removed = 0;
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM listing_snapshots WHERE item_id = $id";
            cmd.Parameters.AddWithValue("$id", itemId);
            removed += cmd.ExecuteNonQuery();
            cmd.Parameters.Clear();
            cmd.CommandText = "DELETE FROM price_points WHERE low1_item_id = $id";
            cmd.Parameters.AddWithValue("$id", itemId);
            removed += cmd.ExecuteNonQuery();
        }
        return removed;
    }

    /// <summary>v6.4: captures every snapshot + price-point row a kick is about to
    /// delete, as one JSON payload, so a misclick can be undone exactly. The payload
    /// is stored in kicked.db itself (survives restarts) and re-inserted by
    /// <see cref="RestoreListingRows"/>.</summary>
    public string CaptureListingRows(string itemId)
    {
        if (string.IsNullOrEmpty(itemId)) return "";
        lock (_lock)
        using (var c = Open())
        {
            var snaps = new List<object>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM listing_snapshots WHERE item_id = $id ORDER BY id";
                cmd.Parameters.AddWithValue("$id", itemId);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    snaps.Add(new
                    {
                        run_id = r.GetInt64(r.GetOrdinal("run_id")),
                        model_id = r.GetString(r.GetOrdinal("model_id")),
                        ts = r.GetString(r.GetOrdinal("ts")),
                        rank = r.GetInt32(r.GetOrdinal("rank")),
                        item_id = itemId,
                        title = GetS(r, "title"),
                        price = GetD(r, "price"),
                        ship = GetD(r, "ship"),
                        total = GetD(r, "total"),
                        seller = GetS(r, "seller"),
                        url = GetS(r, "url"),
                        condition = GetS(r, "condition"),
                        end_time = GetS(r, "end_time"),
                        lot_count = r.GetInt32(r.GetOrdinal("lot_count")),
                        flag = HasColumn(r, "flag") ? GetS(r, "flag") : "",
                        capacity_gb = HasColumn(r, "capacity_gb") ? GetNullableDouble(r, "capacity_gb") : null,
                        sticks = HasColumn(r, "sticks") ? GetNullableInt(r, "sticks") : null,
                        speed_mt = HasColumn(r, "speed_mt") ? GetNullableInt(r, "speed_mt") : null,
                        per_gb = HasColumn(r, "per_gb") ? GetNullableDouble(r, "per_gb") : null,
                        form_factor = HasColumn(r, "form_factor") ? GetS(r, "form_factor") : null,
                        attrs = HasColumn(r, "attrs") ? GetS(r, "attrs") : null,
                        thumb_url = HasColumn(r, "thumb_url") ? GetS(r, "thumb_url") : "",
                    });
                }
            }
            var points = new List<object>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM price_points WHERE low1_item_id = $id ORDER BY id";
                cmd.Parameters.AddWithValue("$id", itemId);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    points.Add(new
                    {
                        run_id = r.GetInt64(r.GetOrdinal("run_id")),
                        model_id = r.GetString(r.GetOrdinal("model_id")),
                        ts = r.GetString(r.GetOrdinal("ts")),
                        avg_low3 = r.GetDouble(r.GetOrdinal("avg_low3")),
                        low1_price = GetD(r, "low1_price"),
                        low1_ship = GetD(r, "low1_ship"),
                        low1_total = GetD(r, "low1_total"),
                        low1_item_id = itemId,
                        low1_title = GetS(r, "low1_title"),
                        low1_url = GetS(r, "low1_url"),
                        low1_seller = GetS(r, "low1_seller"),
                        low1_condition = GetS(r, "low1_condition"),
                        low1_end = GetS(r, "low1_end"),
                        low1_lot = r.GetInt32(r.GetOrdinal("low1_lot")),
                        listings_found = r.GetInt32(r.GetOrdinal("listings_found")),
                        listings_valid = r.GetInt32(r.GetOrdinal("listings_valid")),
                    });
                }
            }
            return System.Text.Json.JsonSerializer.Serialize(new { snapshots = snaps, points = points });
        }
    }

    /// <summary>v6.4: re-inserts the rows captured by <see cref="CaptureListingRows"/>
    /// (undo a misclick). Duplicate-safe: rows whose (run, model, rank, item) already
    /// exist are skipped, so a double-undo cannot duplicate anything.</summary>
    public int RestoreListingRows(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return 0;
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        int restored = 0;
        lock (_lock)
        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            if (doc.RootElement.TryGetProperty("snapshots", out var snaps))
                foreach (var s in snaps.EnumerateArray())
                {
                    var iid = GetStringProp(s, "item_id");
                    var run = s.GetProperty("run_id").GetInt64();
                    var mid = s.GetProperty("model_id").GetString();
                    var rank = s.GetProperty("rank").GetInt32();
                    using var exists = c.CreateCommand();
                    exists.Transaction = tx;
                    exists.CommandText = "SELECT COUNT(*) FROM listing_snapshots WHERE run_id=@run AND model_id=@mid AND rank=@rank AND item_id=@iid";
                    exists.Parameters.AddWithValue("@run", run);
                    exists.Parameters.AddWithValue("@mid", mid ?? "");
                    exists.Parameters.AddWithValue("@rank", rank);
                    exists.Parameters.AddWithValue("@iid", iid ?? "");
                    if (Convert.ToInt32(exists.ExecuteScalar()) > 0) continue;

                    using var cmd = c.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO listing_snapshots(run_id, model_id, ts, rank, item_id, title,
                          price, ship, total, seller, url, condition, end_time, lot_count, flag,
                          capacity_gb, sticks, speed_mt, per_gb, adj_per_gb, form_factor,
                          pcie_gen, modular_type, drive_era, attrs, thumb_url, source)
                        VALUES(@run, @mid, @ts, @rank, @iid, @ti, @p, @s, @t, @se, @u, @co, @en, @lot, @flag,
                          @cap, @sticks, @spd, @pgb, NULL, @ff, NULL, NULL, NULL, @attrs, @thumb, @source)
                        """;
                    cmd.Parameters.AddWithValue("@run", run);
                    cmd.Parameters.AddWithValue("@mid", mid ?? "");
                    cmd.Parameters.AddWithValue("@ts", GetStringProp(s, "ts"));
                    cmd.Parameters.AddWithValue("@rank", rank);
                    cmd.Parameters.AddWithValue("@iid", iid ?? "");
                    cmd.Parameters.AddWithValue("@ti", GetStringProp(s, "title"));
                    cmd.Parameters.AddWithValue("@p", GetDoubleProp(s, "price"));
                    cmd.Parameters.AddWithValue("@s", GetDoubleProp(s, "ship"));
                    cmd.Parameters.AddWithValue("@t", GetDoubleProp(s, "total"));
                    cmd.Parameters.AddWithValue("@se", GetStringProp(s, "seller"));
                    cmd.Parameters.AddWithValue("@u", GetStringProp(s, "url"));
                    cmd.Parameters.AddWithValue("@co", GetStringProp(s, "condition"));
                    cmd.Parameters.AddWithValue("@en", GetStringProp(s, "end_time"));
                    cmd.Parameters.AddWithValue("@lot", (int)GetDoubleProp(s, "lot_count", 1));
                    cmd.Parameters.AddWithValue("@flag", GetStringProp(s, "flag"));
                    cmd.Parameters.AddWithValue("@cap", (object?)GetNullableDoubleProp(s, "capacity_gb") ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@sticks", (object?)GetNullableDoubleProp(s, "sticks") ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@spd", (object?)GetNullableDoubleProp(s, "speed_mt") ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@pgb", (object?)GetNullableDoubleProp(s, "per_gb") ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@ff", (object?)GetStringProp(s, "form_factor", null) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@attrs", (object?)GetStringProp(s, "attrs", null) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@thumb", (object?)GetStringProp(s, "thumb_url", null) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@source", GetStringProp(s, "source", "ebay"));
                    cmd.ExecuteNonQuery();
                    restored++;
                }
            if (doc.RootElement.TryGetProperty("points", out var points))
                foreach (var p in points.EnumerateArray())
                {
                    var run = p.GetProperty("run_id").GetInt64();
                    var mid = p.GetProperty("model_id").GetString();
                    using var exists = c.CreateCommand();
                    exists.Transaction = tx;
                    exists.CommandText = "SELECT COUNT(*) FROM price_points WHERE run_id=@run AND model_id=@mid";
                    exists.Parameters.AddWithValue("@run", run);
                    exists.Parameters.AddWithValue("@mid", mid ?? "");
                    if (Convert.ToInt32(exists.ExecuteScalar()) > 0) continue;

                    using var cmd = c.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO price_points(run_id, model_id, ts, avg_low3, low1_price, low1_ship,
                          low1_total, low1_item_id, low1_title, low1_url, low1_seller, low1_condition,
                          low1_end, low1_lot, listings_found, listings_valid)
                        VALUES(@run, @mid, @ts, @avg, @p, @s, @t, @iid, @ti, @u, @se, @co, @en, @lot, @lf, @lv)
                        """;
                    cmd.Parameters.AddWithValue("@run", run);
                    cmd.Parameters.AddWithValue("@mid", mid ?? "");
                    cmd.Parameters.AddWithValue("@ts", GetStringProp(p, "ts"));
                    cmd.Parameters.AddWithValue("@avg", GetDoubleProp(p, "avg_low3"));
                    cmd.Parameters.AddWithValue("@p", GetDoubleProp(p, "low1_price"));
                    cmd.Parameters.AddWithValue("@s", GetDoubleProp(p, "low1_ship"));
                    cmd.Parameters.AddWithValue("@t", GetDoubleProp(p, "low1_total"));
                    cmd.Parameters.AddWithValue("@iid", GetStringProp(p, "low1_item_id"));
                    cmd.Parameters.AddWithValue("@ti", GetStringProp(p, "low1_title"));
                    cmd.Parameters.AddWithValue("@u", GetStringProp(p, "low1_url"));
                    cmd.Parameters.AddWithValue("@se", GetStringProp(p, "low1_seller"));
                    cmd.Parameters.AddWithValue("@co", GetStringProp(p, "low1_condition"));
                    cmd.Parameters.AddWithValue("@en", GetStringProp(p, "low1_end"));
                    cmd.Parameters.AddWithValue("@lot", (int)GetDoubleProp(p, "low1_lot"));
                    cmd.Parameters.AddWithValue("@lf", (int)GetDoubleProp(p, "listings_found"));
                    cmd.Parameters.AddWithValue("@lv", (int)GetDoubleProp(p, "listings_valid"));
                    cmd.ExecuteNonQuery();
                    restored++;
                }
            tx.Commit();
        }
        return restored;
    }

    private static string GetStringProp(System.Text.Json.JsonElement e, string name, string? fallback = "")
        => e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? (fallback ?? "") : (fallback ?? "");
    private static double GetDoubleProp(System.Text.Json.JsonElement e, string name, double fallback = 0)
        => e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble() : fallback;
    private static double? GetNullableDoubleProp(System.Text.Json.JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble() : null;

    // ---------------- v6.4: AI review cache ----------------

    /// <summary>The cached AI verdict for an item ("" = none). Caches by item id +
    /// title hash: a re-listed item with a new title gets a fresh review.</summary>
    public string? GetAiVerdict(string itemId, string titleHash)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT title_hash, verdict FROM ai_verdicts WHERE item_id = @id";
            cmd.Parameters.AddWithValue("@id", itemId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            if (r.GetString(0) != titleHash) return null;   // title changed - stale
            return r.GetString(1);
        }
    }

    public void SaveAiVerdict(string itemId, string titleHash, string verdict, string model)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO ai_verdicts(item_id, title_hash, verdict, model, created_at)
                VALUES(@id, @hash, @v, @model, @ts)
                ON CONFLICT(item_id) DO UPDATE SET
                  title_hash=@hash, verdict=@v, model=@model, created_at=@ts
                """;
            cmd.Parameters.AddWithValue("@id", itemId);
            cmd.Parameters.AddWithValue("@hash", titleHash);
            cmd.Parameters.AddWithValue("@v", verdict);
            cmd.Parameters.AddWithValue("@model", model ?? "");
            cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>v7.2: the most recent row of every listing seen in the last
    /// <paramref name="days"/> days, cheapest clean rows first. The background AI
    /// re-check walks this list: clean price leaders are what a wrong filter
    /// damages most, and flagged rows are already waiting for a human.</summary>
    public List<(string ItemId, string Title, string ModelId, string Flag)> RecentListingsForAiRecheck(
        int limit, int days = 30)
    {
        var rows = new List<(string, string, string, string)>();
        var before = DateTime.UtcNow.AddDays(-Math.Max(1, days)).ToString("o");
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                SELECT s.item_id, s.title, s.model_id, s.flag
                FROM listing_snapshots s
                JOIN (SELECT item_id, MAX(ts) AS mts FROM listing_snapshots
                      WHERE item_id IS NOT NULL AND ts >= @before GROUP BY item_id) t
                  ON s.item_id = t.item_id AND s.ts = t.mts
                WHERE s.item_id IS NOT NULL AND s.title IS NOT NULL AND s.title <> ''
                ORDER BY (CASE WHEN s.flag = '' THEN 0 ELSE 1 END), COALESCE(s.total, 999999)
                LIMIT @limit
                """;
            cmd.Parameters.AddWithValue("@before", before);
            cmd.Parameters.AddWithValue("@limit", Math.Max(1, limit));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetString(0);
                var title = r.GetString(1);
                var mid = r.GetString(2);
                var flag = r.IsDBNull(3) ? "" : r.GetString(3);
                if (!rows.Any(x => x.Item1 == id))
                    rows.Add((id, title, mid, flag));
            }
        }
        return rows;
    }

    /// <summary>v7.2: apply a background-AI decision to every stored row of one
    /// item and append it to the audit log. The original flag is kept when the
    /// action is a demotion; a promotion only clears judgment flags (factual
    /// flags like "shipping cost unknown" survive, as everywhere else).</summary>
    public void ApplyAiRecheck(string itemId, string titleHash, string? newFlag, string action, string reason)
    {
        lock (_lock)
        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            using (var upd = c.CreateCommand())
            {
                upd.CommandText = "UPDATE listing_snapshots SET flag = @flag WHERE item_id = @id";
                upd.Parameters.AddWithValue("@flag", newFlag ?? "");
                upd.Parameters.AddWithValue("@id", itemId);
                upd.ExecuteNonQuery();
            }
            using (var log = c.CreateCommand())
            {
                log.CommandText = """
                    INSERT INTO ai_recheck_log(item_id, title_hash, action, reason, ts_utc)
                    VALUES(@id, @hash, @action, @reason, @ts)
                    """;
                log.Parameters.AddWithValue("@id", itemId);
                log.Parameters.AddWithValue("@hash", titleHash);
                log.Parameters.AddWithValue("@action", action);
                log.Parameters.AddWithValue("@reason", reason ?? "");
                log.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("o"));
                log.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public int CountAiRechecks()
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM ai_recheck_log";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    // ---------------- v6.4: deal watcher ----------------

    /// <summary>The watcher's previous best for a series, plus the item that was
    /// the best (null when the series has never been seen).</summary>
    public (double best, string itemId)? GetWatchState(string modelId)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT last_best, last_item FROM watch_state WHERE model_id = @id";
            cmd.Parameters.AddWithValue("@id", modelId);
            using var r = cmd.ExecuteReader();
            return r.Read() ? (r.GetDouble(0), r.GetString(1)) : null;
        }
    }

    public void SetWatchState(string modelId, double best, string itemId)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO watch_state(model_id, last_best, last_item, updated_at)
                VALUES(@id, @best, @item, @ts)
                ON CONFLICT(model_id) DO UPDATE SET
                  last_best=@best, last_item=@item, updated_at=@ts
                """;
            cmd.Parameters.AddWithValue("@id", modelId);
            cmd.Parameters.AddWithValue("@best", best);
            cmd.Parameters.AddWithValue("@item", itemId ?? "");
            cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
        }
    }

    public void RecordDealAlert(string modelId, string seriesName, string title, string url, string thumbUrl,
        string itemId, double total, double baseline, double pctBelow)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO deal_alerts(model_id, series_name, title, url, thumb_url, item_id, total, baseline, pct_below, ts_utc)
                VALUES(@mid, @name, @title, @url, @thumb, @item, @total, @base, @pct, @ts)
                """;
            cmd.Parameters.AddWithValue("@mid", modelId ?? "");
            cmd.Parameters.AddWithValue("@name", seriesName ?? "");
            cmd.Parameters.AddWithValue("@title", title ?? "");
            cmd.Parameters.AddWithValue("@url", url ?? "");
            cmd.Parameters.AddWithValue("@thumb", thumbUrl ?? "");
            cmd.Parameters.AddWithValue("@item", itemId ?? "");
            cmd.Parameters.AddWithValue("@total", total);
            cmd.Parameters.AddWithValue("@base", baseline);
            cmd.Parameters.AddWithValue("@pct", pctBelow);
            cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Recent deal alerts, newest first.</summary>
    public List<(long id, string modelId, string seriesName, string title, string url, string thumbUrl,
        string itemId, double total, double baseline, double pctBelow, DateTime ts)> RecentDealAlerts(int max)
    {
        var list = new List<(long, string, string, string, string, string, string, double, double, double, DateTime)>();
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT id, model_id, series_name, title, url, thumb_url, item_id, total, baseline, pct_below, ts_utc FROM deal_alerts ORDER BY id DESC LIMIT @max";
            cmd.Parameters.AddWithValue("@max", max);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                DateTime.TryParse(r.GetString(9), null, System.Globalization.DateTimeStyles.RoundtripKind, out var ts);
                list.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                    r.GetString(5), r.GetString(6), r.GetDouble(7), r.GetDouble(8), r.GetDouble(9), ts));
            }
        }
        return list;
    }

    public void ClearDealAlerts()
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM deal_alerts";
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>v2.3 scrub: CPU lot pollution cleanup. Multi-CPU lot listings ("10x Ryzen",
    /// "lot of 12 Xeons") recorded before the lot detection learned 2-digit counts
    /// anchored per-CPU prices to whole-lot totals - the AM4 rows the user reported
    /// ("listings with like 10 cpus ... the actual cpu should be much more expensive").
    /// Deletes every CPU price point whose lowest listing was a lot and every CPU
    /// snapshot row that is a lot; the next scan re-records them lot-free.</summary>
    public (int pointsDeleted, int snapshotsDeleted) DeleteCpuLotRows()
    {
        int points, snaps;
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM price_points WHERE model_id LIKE 'cpu-%' AND low1_lot <> 0";
            points = cmd.ExecuteNonQuery();
            cmd.CommandText = "DELETE FROM listing_snapshots WHERE model_id LIKE 'cpu-%' AND lot_count > 1";
            snaps = cmd.ExecuteNonQuery();
        }
        return (points, snaps);
    }

    /// <summary>v2.4 scrub: multi-variation pick-list pollution cleanup. Variation
    /// listings (a single item with several selectable CPUs - the eBay page the user
    /// linked) expose only the CHEAPEST variant's price to search, so every row the
    /// old loose-match attribution recorded against them is wrong (scores 200-400
    /// points high). The predicate decides per title (multi-model pick-list or the
    /// standalone READ marker); matching CPU price points and snapshots are deleted
    /// so the next scan re-records them from the per-variant expansion.</summary>
    public (int pointsDeleted, int snapshotsDeleted) DeleteCpuPollutedRows(Func<string, bool> isPolluted)
    {
        var doomedPoints = new List<long>();
        var doomedSnaps = new List<long>();
        lock (_lock)
        using (var c = Open())
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT id, low1_title FROM price_points WHERE model_id LIKE 'cpu-%' AND low1_title IS NOT NULL";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    if (isPolluted(r.GetString(1))) doomedPoints.Add(r.GetInt64(0));
            }
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT id, title FROM listing_snapshots WHERE model_id LIKE 'cpu-%' AND title IS NOT NULL";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    if (isPolluted(r.GetString(1))) doomedSnaps.Add(r.GetInt64(0));
            }
            using var tx = c.BeginTransaction();
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                foreach (var id in doomedPoints)
                {
                    cmd.CommandText = "DELETE FROM price_points WHERE id = " + id;
                    cmd.ExecuteNonQuery();
                }
                foreach (var id in doomedSnaps)
                {
                    cmd.CommandText = "DELETE FROM listing_snapshots WHERE id = " + id;
                    cmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }
        return (doomedPoints.Count, doomedSnaps.Count);
    }

    /// <summary>Every series/model id that has at least one recorded price point -
    /// the "has data" set the v2.4 RAM gap sweep checks to find still-empty
    /// (per-stick x speed) combinations.</summary>
    public HashSet<string> SeriesIdsWithPricePoints()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT DISTINCT model_id FROM price_points";
            using var r = cmd.ExecuteReader();
            while (r.Read()) result.Add(r.GetString(0));
        }
        return result;
    }

    /// <summary>API-call counts of the last <paramref name="n"/> finished scans
    /// (newest first) - the quota scheduler's per-scan cost estimate input.</summary>
    public List<int> RecentScanCosts(int n)
    {
        var costs = new List<int>();
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT api_calls FROM scan_runs WHERE finished_at IS NOT NULL AND api_calls > 0 ORDER BY id DESC LIMIT @n";
            cmd.Parameters.AddWithValue("@n", n);
            using var r = cmd.ExecuteReader();
            while (r.Read()) costs.Add(r.GetInt32(0));
        }
        return costs;
    }

    /// <summary>Per-target scan accounting row (the yield data behind priority scans).</summary>
    public sealed record TargetStat(int Scans, int Calls, int Changes, DateTime? LastScanUtc, DateTime? LastChangeUtc);

    /// <summary>Adds one scan's worth of per-target accounting: calls spent and
    /// results changed (new listings + price moves) for that target.</summary>
    public void UpdateTargetStats(string targetId, string kind, int calls, int changes)
    {
        if (calls < 0) calls = 0;
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            var now = DateTime.UtcNow.ToString("o");
            cmd.CommandText = """
                INSERT INTO target_stats(target_id, kind, scans, calls, changes, last_scan_utc, last_change_utc)
                VALUES($id, $kind, 1, $calls, $changes, $now, $chg)
                ON CONFLICT(target_id) DO UPDATE SET
                  scans = scans + 1,
                  calls = calls + $calls,
                  changes = changes + $changes,
                  last_scan_utc = $now,
                  last_change_utc = CASE WHEN $changes > 0 THEN $now ELSE target_stats.last_change_utc END
                """;
            cmd.Parameters.AddWithValue("$id", targetId);
            cmd.Parameters.AddWithValue("$kind", kind);
            cmd.Parameters.AddWithValue("$calls", calls);
            cmd.Parameters.AddWithValue("$changes", changes);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$chg", changes > 0 ? (object)now : DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Every target's cumulative accounting, keyed by target id.</summary>
    public Dictionary<string, TargetStat> AllTargetStats()
    {
        var result = new Dictionary<string, TargetStat>();
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT target_id, scans, calls, changes, last_scan_utc, last_change_utc FROM target_stats";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                result[r.GetString(0)] = new TargetStat(
                    r.GetInt32(1), r.GetInt32(2), r.GetInt32(3),
                    TryDate(r, 4), TryDate(r, 5));
            }
        }
        return result;
    }

    private static DateTime? TryDate(SqliteDataReader r, int ord) =>
        r.IsDBNull(ord) ? null : DateTime.Parse(r.GetString(ord), null, System.Globalization.DateTimeStyles.RoundtripKind);

    public void InsertPricePoint(long runId, PricePoint p)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO price_points(run_id, model_id, ts, avg_low3,
                  low1_price, low1_ship, low1_total, low1_item_id, low1_title, low1_url,
                  low1_seller, low1_condition, low1_end, low1_lot, listings_found, listings_valid, low1_per_gb,
                  avg_low3_total, source)
                VALUES(@run, @mid, @ts, @avg,
                  @p1, @s1, @t1, @i1, @ti, @u1, @se, @co, @en, @lot, @lf, @lv, @lpgb, @avg3t, @source)
                ON CONFLICT(run_id, model_id) DO UPDATE SET
                  ts=excluded.ts, avg_low3=excluded.avg_low3,
                  low1_price=excluded.low1_price, low1_ship=excluded.low1_ship,
                  low1_total=excluded.low1_total, low1_item_id=excluded.low1_item_id,
                  low1_title=excluded.low1_title, low1_url=excluded.low1_url,
                  low1_seller=excluded.low1_seller, low1_condition=excluded.low1_condition,
                  low1_end=excluded.low1_end, low1_lot=excluded.low1_lot,
                  listings_found=MAX(price_points.listings_found, excluded.listings_found),
                  listings_valid=MAX(price_points.listings_valid, excluded.listings_valid),
                  low1_per_gb=excluded.low1_per_gb, avg_low3_total=excluded.avg_low3_total,
                  source=excluded.source;
                """;
            FillPoint(cmd, runId, p);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Bulk insert of price points in ONE transaction (demo-mode history
    /// seeding writes tens of thousands of rows - one connection per row took ~30 s).</summary>
    public void InsertPricePoints(IReadOnlyList<PricePoint> points)
    {
        if (points.Count == 0) return;
        lock (_lock)
        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO price_points(run_id, model_id, ts, avg_low3,
                  low1_price, low1_ship, low1_total, low1_item_id, low1_title, low1_url,
                  low1_seller, low1_condition, low1_end, low1_lot, listings_found, listings_valid, low1_per_gb,
                  avg_low3_total, source)
                VALUES(@run, @mid, @ts, @avg,
                  @p1, @s1, @t1, @i1, @ti, @u1, @se, @co, @en, @lot, @lf, @lv, @lpgb, @avg3t, @source);
                """;
            foreach (var p in points)
            {
                cmd.Parameters.Clear();
                FillPoint(cmd, p.RunId, p);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    private static void FillPoint(SqliteCommand cmd, long runId, PricePoint p)
    {
        cmd.Parameters.AddWithValue("@run", runId);
        cmd.Parameters.AddWithValue("@mid", p.ModelId);
        cmd.Parameters.AddWithValue("@ts", p.Ts.ToString("o"));
        cmd.Parameters.AddWithValue("@avg", p.AvgLow3);
        cmd.Parameters.AddWithValue("@p1", p.Low1Price);
        cmd.Parameters.AddWithValue("@s1", p.Low1Ship);
        cmd.Parameters.AddWithValue("@t1", p.Low1Total);
        cmd.Parameters.AddWithValue("@i1", p.Low1ItemId);
        cmd.Parameters.AddWithValue("@ti", p.Low1Title);
        cmd.Parameters.AddWithValue("@u1", p.Low1Url);
        cmd.Parameters.AddWithValue("@se", p.Low1Seller);
        cmd.Parameters.AddWithValue("@co", p.Low1Condition);
        cmd.Parameters.AddWithValue("@en", p.Low1End);
        cmd.Parameters.AddWithValue("@lot", p.Low1IsLot ? 1 : 0);
        cmd.Parameters.AddWithValue("@lf", p.ListingsFound);
        cmd.Parameters.AddWithValue("@lv", p.ListingsValid);
        cmd.Parameters.AddWithValue("@lpgb", (object?)p.Low1PerGb ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@avg3t", (object?)p.AvgLow3Total ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@source", string.IsNullOrWhiteSpace(p.Source) ? "ebay" : p.Source);
    }

    private const string SnapshotInsertSql = """
        INSERT INTO listing_snapshots(run_id, model_id, ts, rank, item_id, title,
          price, ship, total, seller, url, condition, end_time, lot_count, flag,
          capacity_gb, sticks, speed_mt, per_gb, adj_per_gb, form_factor,
          pcie_gen, modular_type, drive_era, attrs, thumb_url, source,
          ship_zip, ship_country, specs)
        VALUES(@run, @mid, @ts, @rank, @iid, @ti, @p, @s, @t, @se, @u, @co, @en, @lot, @flag,
          @cap, @sticks, @spd, @pgb, @apgb, @ff, @gen, @mod, @era, @attrs, @thumb, @source,
          @szip, @scountry, @specs);
        """;

    private static void FillSnapshot(SqliteCommand cmd, long runId, string modelId, DateTime ts, ListingSnapshotRow r)
    {
        cmd.Parameters.AddWithValue("@run", runId);
        cmd.Parameters.AddWithValue("@mid", modelId);
        cmd.Parameters.AddWithValue("@ts", ts.ToString("o"));
        cmd.Parameters.AddWithValue("@rank", r.Rank);
        cmd.Parameters.AddWithValue("@iid", r.ItemId);
        cmd.Parameters.AddWithValue("@ti", r.Title);
        cmd.Parameters.AddWithValue("@p", r.Price);
        cmd.Parameters.AddWithValue("@s", r.Ship);
        cmd.Parameters.AddWithValue("@t", r.Total);
        cmd.Parameters.AddWithValue("@se", r.Seller);
        cmd.Parameters.AddWithValue("@u", r.Url);
        cmd.Parameters.AddWithValue("@co", r.Condition);
        cmd.Parameters.AddWithValue("@en", r.EndTime);
        cmd.Parameters.AddWithValue("@lot", r.LotCount);
        cmd.Parameters.AddWithValue("@flag", r.Flag);
        cmd.Parameters.AddWithValue("@cap", (object?)r.CapacityGb ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@sticks", (object?)r.Sticks ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@spd", (object?)r.SpeedMt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@pgb", (object?)r.PerGb ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@apgb", (object?)r.AdjPerGb ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ff", (object?)r.FormFactor ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@gen", (object?)r.PcieGen ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@mod", (object?)r.ModularType ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@era", (object?)r.DriveEra ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@attrs", (object?)r.Attrs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@thumb", (object?)r.ThumbUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@source", string.IsNullOrWhiteSpace(r.Source) ? "ebay" : r.Source);
        cmd.Parameters.AddWithValue("@szip", (object?)r.ShipZip ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@scountry", (object?)r.ShipCountry ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@specs", (object?)r.Specs ?? DBNull.Value);
    }

    public void InsertSnapshots(long runId, string modelId, DateTime ts, IEnumerable<ListingSnapshotRow> rows)
    {
        lock (_lock)
        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            foreach (var r in rows)
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = SnapshotInsertSql;
                FillSnapshot(cmd, runId, modelId, ts, r);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>Replaces one (run, model) snapshot pool atomically (v5.0): the
    /// cross-routing scan can touch the same series from more than one search, so
    /// each write installs the merged pool instead of appending duplicates.</summary>
    public void ReplaceSnapshots(long runId, string modelId, DateTime ts, IEnumerable<ListingSnapshotRow> rows)
    {
        var list = rows.ToList();
        lock (_lock)
        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            using (var del = c.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM listing_snapshots WHERE run_id = @run AND model_id = @mid";
                del.Parameters.AddWithValue("@run", runId);
                del.Parameters.AddWithValue("@mid", modelId);
                del.ExecuteNonQuery();
            }
            foreach (var r in list)
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = SnapshotInsertSql;
                FillSnapshot(cmd, runId, modelId, ts, r);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    private static PricePoint ReadPoint(SqliteDataReader r)
    {
        return new PricePoint
        {
            Id = r.GetInt64(r.GetOrdinal("id")),
            RunId = r.GetInt64(r.GetOrdinal("run_id")),
            ModelId = r.GetString(r.GetOrdinal("model_id")),
            Ts = DateTime.Parse(r.GetString(r.GetOrdinal("ts")), null, System.Globalization.DateTimeStyles.RoundtripKind),
            AvgLow3 = r.GetDouble(r.GetOrdinal("avg_low3")),
            Low1Price = GetD(r, "low1_price"),
            Low1Ship = GetD(r, "low1_ship"),
            Low1Total = GetD(r, "low1_total"),
            Low1ItemId = GetS(r, "low1_item_id"),
            Low1Title = GetS(r, "low1_title"),
            Low1Url = GetS(r, "low1_url"),
            Low1Seller = GetS(r, "low1_seller"),
            Low1Condition = GetS(r, "low1_condition"),
            Low1End = GetS(r, "low1_end"),
            Low1IsLot = r.GetInt32(r.GetOrdinal("low1_lot")) != 0,
            ListingsFound = r.GetInt32(r.GetOrdinal("listings_found")),
            ListingsValid = r.GetInt32(r.GetOrdinal("listings_valid")),
            Low1PerGb = GetNullableDouble(r, "low1_per_gb"),
            AvgLow3Total = HasColumn(r, "avg_low3_total") ? GetNullableDouble(r, "avg_low3_total") : null,
            Source = HasColumn(r, "source") ? GetS(r, "source") : "ebay",
        };
    }

    private static double? GetNullableDouble(SqliteDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetDouble(i);
    }

    private static int? GetNullableInt(SqliteDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : (int)r.GetDouble(i);
    }

    private static double GetD(SqliteDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? 0 : r.GetDouble(i);
    }

    private static string GetS(SqliteDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? "" : r.GetString(i);
    }

    private static bool HasColumn(SqliteDataReader r, string col)
    {
        for (int i = 0; i < r.FieldCount; i++)
            if (r.GetName(i).Equals(col, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Latest price point for each model. By default only eBay points -
    /// the trend columns compare eBay with eBay. Pass null for the newest point
    /// of any store, or a store name for that store's newest point.</summary>
    public List<PricePoint> LatestPoints(string? source = "ebay")
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT p.* FROM price_points p
                JOIN (SELECT model_id, MAX(ts) AS mts FROM price_points
                      {SourceWhere("source", source)} GROUP BY model_id) t
                  ON p.model_id = t.model_id AND p.ts = t.mts
                GROUP BY p.model_id
                """;
            BindSource(cmd, source);
            var list = new List<PricePoint>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(ReadPoint(r));
            return list;
        }
    }

    /// <summary>"WHERE source = @source" (one store), "" (null: every store), or a
    /// list filter for several.</summary>
    private static string SourceWhere(string column, string? source) =>
        source == null ? "" : $"WHERE {column} = @source";

    private static void BindSource(SqliteCommand cmd, string? source)
    {
        if (source != null) cmd.Parameters.AddWithValue("@source", source);
    }

    /// <summary>Price history for the given models since a UTC timestamp. Every
    /// store is returned by default (each point carries its <see cref="PricePoint.Source"/>);
    /// pass "ebay" for the eBay market alone.</summary>
    public List<PricePoint> History(IEnumerable<string> modelIds, DateTime sinceUtc, string? source = null)
    {
        var ids = string.Join(",", System.Linq.Enumerable.Select(modelIds, s => $"'{s.Replace("'", "''")}'"));
        if (ids.Length == 0) return new List<PricePoint>();
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText =
                $"SELECT * FROM price_points WHERE model_id IN ({ids}) AND ts >= @since{SourceAnd("source", source)} ORDER BY ts";
            cmd.Parameters.AddWithValue("@since", sinceUtc.ToString("o"));
            BindSource(cmd, source);
            var list = new List<PricePoint>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(ReadPoint(r));
            return list;
        }
    }

    private static string SourceAnd(string column, string? source) =>
        source == null ? "" : $" AND {column} = @source";

    /// <summary>Closest point at or before the given time per model (for the 7-day change column).
    /// eBay points only unless another store is named (null = any store).</summary>
    public Dictionary<string, PricePoint> PointsAtOrBefore(IEnumerable<string> modelIds, DateTime utc, string? source = "ebay")
    {
        var result = new Dictionary<string, PricePoint>();
        var ids = System.Linq.Enumerable.ToList(modelIds);
        if (ids.Count == 0) return result;
        var idList = string.Join(",", System.Linq.Enumerable.Select(ids, s => $"'{s.Replace("'", "''")}'"));
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT p.* FROM price_points p
                JOIN (SELECT model_id, MAX(ts) AS mts FROM price_points
                      WHERE model_id IN ({idList}) AND ts <= @before{SourceAnd("source", source)} GROUP BY model_id) t
                  ON p.model_id = t.model_id AND p.ts = t.mts
                """;
            cmd.Parameters.AddWithValue("@before", utc.ToString("o"));
            BindSource(cmd, source);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var p = ReadPoint(r);
                result[p.ModelId] = p;
            }
        }
        return result;
    }

    /// <summary>v7.3: the landed cost of one build over time, sampled weekly.
    /// For each sample date every part takes its latest known clean price at or
    /// before that date; a date where any part has no history yet is skipped,
    /// so the line never silently drops a component from the total.</summary>
    public List<(DateTime Ts, double Total)> BuildCostHistory(IEnumerable<string> modelIds, int days = 90)
    {
        var ids = modelIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        var result = new List<(DateTime, double)>();
        if (ids.Count == 0) return result;
        var since = DateTime.UtcNow.AddDays(-Math.Max(7, days));
        var points = History(ids, since, "ebay");
        var byId = ids.ToDictionary(id => id, id => points.Where(p => p.ModelId == id).OrderBy(p => p.Ts).ToList());
        var start = since.Date;
        var end = DateTime.UtcNow.Date;
        for (var d = start; d <= end; d = d.AddDays(7))
        {
            double sum = 0;
            var complete = true;
            foreach (var id in ids)
            {
                var list = byId[id];
                var p = list.LastOrDefault(x => x.Ts <= d.AddDays(1).AddTicks(-1));
                if (p == null) { complete = false; break; }
                sum += p.Low1Total > 0 ? p.Low1Total : p.AvgLow3;
            }
            if (complete && sum > 0) result.Add((d, sum));
        }
        return result;
    }

    /// <summary>Most recent snapshot rows for a model (top listings for the details pane).</summary>
    public List<ListingSnapshotRow> LatestSnapshots(string modelId, int max, string? source = null)
        => LatestSnapshotsBatch(new[] { modelId }, max, source).TryGetValue(modelId, out var l) ? l : new List<ListingSnapshotRow>();

    /// <summary>Latest snapshot rows for a batch of models in ONE query (v1.6 performance
    /// fix: the parts lists used to open a connection per series - 56 round trips per
    /// refresh, all on the UI thread). Returns the rows of each model's most recent
    /// scan, up to <paramref name="max"/> per model, keyed by model id.
    ///
    /// v7.5: every store keeps its own newest pool. eBay and the web stores are
    /// scanned on different schedules, so the newest pool "regardless of store"
    /// used to hide one behind the other (a Newegg pool written at 14:00 made the
    /// eBay pool from 12:00 vanish from the list, and the other way round). Up to
    /// <paramref name="max"/> rows come back per store; pass a store name for
    /// that store alone ("ebay" for the deal watcher and the change accounting).</summary>
    public Dictionary<string, List<ListingSnapshotRow>> LatestSnapshotsBatch(
        IEnumerable<string> modelIds, int max, string? source = null)
    {
        var result = new Dictionary<string, List<ListingSnapshotRow>>();
        var ids = modelIds.ToList();
        if (ids.Count == 0) return result;
        var idList = string.Join(",", ids.Select(s => $"'{s.Replace("'", "''")}'"));
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT l.* FROM listing_snapshots l
                JOIN (SELECT model_id, source, MAX(ts) AS mts FROM listing_snapshots
                      WHERE model_id IN ({idList}){SourceAnd("source", source)} GROUP BY model_id, source) t
                  ON l.model_id = t.model_id AND l.source = t.source AND l.ts = t.mts
                ORDER BY l.model_id, l.rank, l.source
                """;
            BindSource(cmd, source);
            var counts = new Dictionary<string, int>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var mid = r.GetString(r.GetOrdinal("model_id"));
                var src = GetS(r, "source");
                var key = mid + "\u0001" + src;
                if (counts.TryGetValue(key, out var n) && n >= max) continue;
                counts[key] = n + 1;
                if (!result.TryGetValue(mid, out var list))
                    result[mid] = list = new List<ListingSnapshotRow>();
                list.Add(ReadSnapshot(r, mid));
            }
        }
        return result;
    }

    // ---------------- web-store specification cache (v7.5) ----------------

    /// <summary>The cached specification of a store product, when it was fetched
    /// within <paramref name="maxAge"/>. Product pages are the expensive part of a
    /// scrape (one navigation each); the specification of a case or a board does
    /// not change between runs, so it is read once and reused.</summary>
    public Dictionary<string, string>? GetScrapeSpecs(string source, string itemId, TimeSpan maxAge)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT specs, fetched_utc FROM scrape_specs WHERE source = @src AND item_id = @id";
            cmd.Parameters.AddWithValue("@src", source);
            cmd.Parameters.AddWithValue("@id", itemId);
            using var r = cmd.ExecuteReader();
            if (!r.Read() || r.IsDBNull(0)) return null;
            if (DateTime.TryParse(r.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind, out var ts) &&
                ts < DateTime.UtcNow - maxAge)
                return null;
            return Scraping.ScrapeSpecsCodec.Decode(r.GetString(0));
        }
    }

    public void PutScrapeSpecs(string source, string itemId, IReadOnlyDictionary<string, string> specs)
    {
        var encoded = Scraping.ScrapeSpecsCodec.Encode(specs);
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO scrape_specs(source, item_id, specs, fetched_utc) VALUES(@src, @id, @specs, @ts)
                ON CONFLICT(source, item_id) DO UPDATE SET specs = excluded.specs, fetched_utc = excluded.fetched_utc
                """;
            cmd.Parameters.AddWithValue("@src", source);
            cmd.Parameters.AddWithValue("@id", itemId);
            cmd.Parameters.AddWithValue("@specs", encoded);
            cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("o"));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>True when the store already has a price point for the series that
    /// is younger than <paramref name="minAge"/>. The web stores are scraped every
    /// few minutes; a history point every few minutes adds no information, so the
    /// scraper writes one per series per store every six hours.</summary>
    public bool HasRecentPoint(string modelId, string source, TimeSpan minAge)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT MAX(ts) FROM price_points WHERE model_id = @mid AND source = @src";
            cmd.Parameters.AddWithValue("@mid", modelId);
            cmd.Parameters.AddWithValue("@src", source);
            if (cmd.ExecuteScalar() is not string s) return false;
            return DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var ts) &&
                   ts >= DateTime.UtcNow - minAge;
        }
    }

    private static ListingSnapshotRow ReadSnapshot(SqliteDataReader r, string modelId)
    {
        return new ListingSnapshotRow
        {
            Id = r.GetInt64(r.GetOrdinal("id")),
            ModelId = modelId,
            Ts = DateTime.Parse(r.GetString(r.GetOrdinal("ts")), null, System.Globalization.DateTimeStyles.RoundtripKind),
            Rank = r.GetInt32(r.GetOrdinal("rank")),
            ItemId = GetS(r, "item_id"),
            Title = GetS(r, "title"),
            Price = GetD(r, "price"),
            Ship = GetD(r, "ship"),
            Total = GetD(r, "total"),
            Seller = GetS(r, "seller"),
            Url = GetS(r, "url"),
            Condition = GetS(r, "condition"),
            EndTime = GetS(r, "end_time"),
            LotCount = r.GetInt32(r.GetOrdinal("lot_count")),
            Flag = HasColumn(r, "flag") ? GetS(r, "flag") : "",
            Source = HasColumn(r, "source") ? GetS(r, "source") : "ebay",
            ShipZip = HasColumn(r, "ship_zip") && !r.IsDBNull(r.GetOrdinal("ship_zip")) ? GetS(r, "ship_zip") : null,
            ShipCountry = HasColumn(r, "ship_country") && !r.IsDBNull(r.GetOrdinal("ship_country"))
                ? GetS(r, "ship_country")
                : null,
            Specs = HasColumn(r, "specs") && !r.IsDBNull(r.GetOrdinal("specs")) ? GetS(r, "specs") : null,
            CapacityGb = HasColumn(r, "capacity_gb") ? GetNullableDouble(r, "capacity_gb") : null,
            Sticks = HasColumn(r, "sticks") ? GetNullableInt(r, "sticks") : null,
            SpeedMt = HasColumn(r, "speed_mt") ? GetNullableInt(r, "speed_mt") : null,
            PerGb = HasColumn(r, "per_gb") ? GetNullableDouble(r, "per_gb") : null,
            AdjPerGb = HasColumn(r, "adj_per_gb") ? GetNullableDouble(r, "adj_per_gb") : null,
            FormFactor = HasColumn(r, "form_factor") ? (GetS(r, "form_factor") is { Length: > 0 } ff ? ff : null) : null,
            PcieGen = HasColumn(r, "pcie_gen") ? GetNullableInt(r, "pcie_gen") : null,
            ModularType = HasColumn(r, "modular_type") ? (GetS(r, "modular_type") is { Length: > 0 } mt ? mt : null) : null,
            DriveEra = HasColumn(r, "drive_era") ? (GetS(r, "drive_era") is { Length: > 0 } era ? era : null) : null,
            Attrs = HasColumn(r, "attrs") ? (GetS(r, "attrs") is { Length: > 0 } at ? at : null) : null,
            ThumbUrl = HasColumn(r, "thumb_url") ? (GetS(r, "thumb_url") is { Length: > 0 } tu ? tu : "") : "",
        };
    }

    public DateTime? LastSuccessfulScanUtc()
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT MAX(ts) FROM price_points";
            var o = cmd.ExecuteScalar();
            if (o is string s && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
                return dt;
            return null;
        }
    }

    /// <summary>Up to <paramref name="maxPoints"/> most recent clean average prices for a model
    /// within the last <paramref name="days"/> days (newest first). Feeds the market-median check,
    /// so it reads eBay points only - a web-store price is not the eBay market.</summary>
    public List<double> RecentAverages(string modelId, int days, int maxPoints)
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT avg_low3 FROM price_points WHERE model_id = @mid AND ts >= @since AND source = 'ebay' ORDER BY ts DESC LIMIT @max";
            cmd.Parameters.AddWithValue("@mid", modelId);
            cmd.Parameters.AddWithValue("@since", DateTime.UtcNow.AddDays(-days).ToString("o"));
            cmd.Parameters.AddWithValue("@max", maxPoints);
            var list = new List<double>();
            using var r = cmd.ExecuteReader();
            while (r.Read() && !r.IsDBNull(0)) list.Add(r.GetDouble(0));
            return list;
        }
    }

    /// <summary>Deletes every price point and snapshot whose model/series id is no
    /// longer tracked (e.g. the renamed Titan X series, or rows left by experimental
    /// builds). Runs as part of the versioned history scrub.</summary>
    public (int pointsDeleted, int snapshotsDeleted) DeleteRowsForUnknownModels(IReadOnlyCollection<string> validIds)
    {
        int points = 0, snaps = 0;
        lock (_lock)
        using (var c = Open())
        {
            foreach (var (table, col) in new[] { ("price_points", "model_id"), ("listing_snapshots", "model_id") })
            {
                var ids = new HashSet<string>(validIds, StringComparer.Ordinal);
                var doomed = new List<string>();
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = $"SELECT DISTINCT {col} FROM {table}";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var id = r.GetString(0);
                        if (!ids.Contains(id)) doomed.Add(id);
                    }
                }
                foreach (var id in doomed)
                {
                    using var del = c.CreateCommand();
                    del.CommandText = $"DELETE FROM {table} WHERE {col} = @id";
                    del.Parameters.AddWithValue("@id", id);
                    var n = del.ExecuteNonQuery();
                    if (table == "price_points") points += n; else snaps += n;
                }
            }
        }
        return (points, snaps);
    }

    /// <summary>Deletes every recorded price point, snapshot and scan run (settings are kept).
    /// Use after filter rule changes so stale averages built from junk don't skew the market median.</summary>
    public void ClearPriceHistory()
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM price_points; DELETE FROM listing_snapshots; DELETE FROM scan_runs;";
            cmd.ExecuteNonQuery();
        }
        Vacuum();
    }

    public (int points, int runs, long sizeBytes) Stats()
    {
        lock (_lock)
        using (var c = Open())
        {
            long points = 0, runs = 0;
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM price_points";
                points = (long)(cmd.ExecuteScalar() ?? 0L);
                cmd.CommandText = "SELECT COUNT(*) FROM scan_runs";
                runs = (long)(cmd.ExecuteScalar() ?? 0L);
            }
            var fi = new FileInfo(_path);
            return ((int)points, (int)runs, fi.Exists ? fi.Length : 0);
        }
    }

    public void Vacuum()
    {
        lock (_lock)
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "VACUUM;";
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose() { }
}
