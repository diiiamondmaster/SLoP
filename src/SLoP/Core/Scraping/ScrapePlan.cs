using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SLoP.Core.Scraping;

/// <summary>
/// One scrape target: a store, a search query, the URL it loads (empty for
/// AliExpress, whose search URL is built from the query), the tracked category
/// its listings are filed under, and what the search already fixes about the
/// product (a "micro ATX case" search is about mATX cases even when a title
/// forgets to say so).
/// </summary>
/// <param name="Tier">1 = the parts a build needs (cases, monitors, boards,
/// coolers), 2 = power and the small goods, 3 = storage and memory. A pass that
/// runs out of time finishes the lower tiers on the next one.</param>
/// <param name="FormHint">Board size a case search is about ("ATX", "mATX",
/// "ITX", "E-ATX"); used only when the listing itself does not say.</param>
/// <param name="SizeHint">Screen size in inches a monitor search is about.</param>
/// <param name="ResHint">Resolution a monitor search is about ("1080p").</param>
public sealed record LocalScrapeTarget(string Source, string Query, string Url, string Category, int MaxPages = 1,
    int Tier = 2, string? FormHint = null, string? SizeHint = null, string? ResHint = null)
{
    /// <summary>Stable identity across passes - the store, the category and the
    /// search - so the saved position in the plan survives a restart.</summary>
    public string Key => Source.ToLowerInvariant() + "|" + Category + "|" + Query.Trim().ToLowerInvariant();
}

/// <summary>
/// v7.6: the search plan. Instead of a few broad categories filtered by hand
/// afterwards, every tracked series family gets the searches that already
/// describe it: a case search per board size, a monitor search per size and
/// resolution, a board search per socket, cooler searches per type, a power
/// supply and a charger search per tracked wattage, a drive search per type and
/// capacity, and one search per accessory family. The listings a store returns
/// for those are the right products far more often, so far fewer of them are
/// thrown away and the series fill with data that belongs to them.
///
/// The plan is generated from the catalog, so a series added to
/// <see cref="PartsCatalog"/> is searched without touching this file.
/// </summary>
public static class ScrapePlan
{
    /// <summary>Raised whenever the list of searches changes. A saved position
    /// that belongs to an older plan is discarded, so the new plan is covered
    /// from its first search.</summary>
    public const int Version = 7602;

    /// <summary>Newegg's search results page. Keyword order is free; a page
    /// number is appended for the pages after the first.</summary>
    public static string NeweggSearch(string query) => "https://www.newegg.com/p/pl?d=" + Uri.EscapeDataString(query);

    /// <summary>The Newegg plan, in the order a pass runs it (tier 1 first).</summary>
    public static LocalScrapeTarget[] Newegg()
    {
        var s = NeweggScraper.Source;
        var t = new List<LocalScrapeTarget>();
        LocalScrapeTarget N(string query, string category, int pages = 1, int tier = 2,
            string? form = null, string? size = null, string? res = null) =>
            new(s, query, NeweggSearch(query), category, pages, tier, form, size, res);

        foreach (var c in Cases()) t.Add(N(c.query, SeriesMapper.Case, c.pages, 1, c.form));
        foreach (var m in Monitors()) t.Add(N(m.query, SeriesMapper.Monitor, 1, 1, null, m.size, m.res));
        foreach (var q in CoolerQueries()) t.Add(N(q, SeriesMapper.Cooler, q.Contains("air") ? 2 : 1, 1));
        foreach (var series in PartsCatalog.MotherboardSeries) t.Add(N(MoboQuery(series), SeriesMapper.Motherboard, 1, 1));
        foreach (var w in PartsCatalog.PsuTypes.SelectMany(p => p.Wattages))
            t.Add(N($"{w}W power supply", SeriesMapper.Psu));
        foreach (var w in PartsCatalog.ChargerTypes.SelectMany(c => c.Wattages))
            t.Add(N($"{w}W laptop charger", SeriesMapper.Charger));
        foreach (var q in AccessoryQueries(storeFans: false)) t.Add(N(q, AccessoryCategory(q)));
        foreach (var type in PartsCatalog.DriveTypes)
            foreach (var cap in type.CapacityLabels)
                t.Add(N(type.QueryFor(cap), SeriesMapper.Drive, 1, 3));
        foreach (var family in PartsCatalog.RamTypes)
            foreach (var chunk in family.SearchChunks)
                t.Add(N(RamQuery(family, chunk), SeriesMapper.Ram, 1, 3));
        return t.ToArray();
    }

    /// <summary>The AliExpress plan, in the order a pass runs it. Fans, Wi-Fi and
    /// the other small goods stay AliExpress-only (the owner's ask); drives and
    /// memory are Newegg-only, where a capacity on the box is the capacity on
    /// the drive.</summary>
    public static LocalScrapeTarget[] AliExpress()
    {
        var s = AliExpressScraper.Source;
        var t = new List<LocalScrapeTarget>();
        LocalScrapeTarget A(string query, string category, int pages = 1, int tier = 2,
            string? form = null, string? size = null, string? res = null) =>
            new(s, query, "", category, pages, tier, form, size, res);

        foreach (var c in Cases()) t.Add(A(c.query.Replace("CPU", "cpu", StringComparison.Ordinal), SeriesMapper.Case, c.pages, 1, c.form));
        foreach (var m in Monitors()) t.Add(A(m.query, SeriesMapper.Monitor, 1, 1, null, m.size, m.res));
        foreach (var q in CoolerQueries()) t.Add(A(q.Replace("CPU", "cpu", StringComparison.Ordinal), SeriesMapper.Cooler, 1, 1));
        foreach (var series in PartsCatalog.MotherboardSeries) t.Add(A(MoboQuery(series), SeriesMapper.Motherboard, 1, 1));
        foreach (var w in PartsCatalog.PsuTypes.SelectMany(p => p.Wattages))
            t.Add(A($"{w}W power supply", SeriesMapper.Psu));
        foreach (var w in PartsCatalog.ChargerTypes.SelectMany(c => c.Wattages))
            t.Add(A($"{w}W laptop charger", SeriesMapper.Charger));
        foreach (var q in AccessoryQueries(storeFans: true))
            t.Add(A(q, AccessoryCategory(q), q.Contains("fan", StringComparison.Ordinal) ? 2 : 1));
        return t.ToArray();
    }

    // ---------------------------------------------------------------- the pieces

    /// <summary>Case searches: one per board size, then the panel wording and the
    /// broad catch-all. The no-window series depends on volume plus each case's
    /// product specification, so the glass-neutral searches carry two pages.</summary>
    private static IEnumerable<(string query, int pages, string? form)> Cases()
    {
        yield return ("ATX mid tower case", 2, "ATX");
        yield return ("micro ATX case", 2, "mATX");
        yield return ("Mini ITX case", 1, "ITX");
        yield return ("ATX full tower case", 1, "ATX");
        yield return ("E-ATX case", 1, "E-ATX");
        yield return ("HTPC case", 1, "ITX");
        yield return ("computer case no window", 1, null);
        yield return ("pc case steel side panel", 1, null);
        yield return ("computer case", 2, null);
    }

    /// <summary>One search per tracked size band and resolution, plus OLED.</summary>
    private static IEnumerable<(string query, string size, string res)> Monitors()
    {
        foreach (var (inches, _) in MonitorTypeDef.Sizes)
            foreach (var res in MonitorTypeDef.Resolutions)
                yield return ($"{inches} inch {res} monitor", inches.ToString(), res);
    }

    /// <summary>Cooler searches per type: the two air-cooler shapes and every
    /// tracked AIO radiator size.</summary>
    private static IEnumerable<string> CoolerQueries()
    {
        yield return "CPU air cooler";
        yield return "low profile CPU cooler";
        yield return "240mm AIO";
        yield return "280mm AIO";
        yield return "360mm AIO";
        yield return "AIO liquid cooler";
    }

    /// <summary>One search per accessory family. Fans and Wi-Fi are AliExpress-only
    /// (the owner's ask), so <paramref name="storeFans"/> decides whether they are
    /// in the list.</summary>
    private static IEnumerable<string> AccessoryQueries(bool storeFans)
    {
        // Paste: one search per grams bucket so each size row is filled directly,
        // plus tier-direct searches for the ends of the range (the owner's ~2
        // W/mK paste, and liquid metal).
        yield return "thermal paste 1g";
        yield return "thermal paste 2g";
        yield return "thermal paste 4g";
        yield return "thermal paste 8g";
        yield return "thermal paste 15g";
        yield return "thermal paste 30g";
        yield return "thermal grease";
        yield return "low thermal conductivity paste";
        yield return "liquid metal thermal compound";
        yield return "PTM7950";
        yield return "zip ties";
        yield return "nylon cable ties";
        yield return "sleeved cable extension kit";
        yield return "argb psu cable extension";
        yield return "ddr5 ram heatsink";
        yield return "argb ram heatsink";
        yield return "argb controller with remote";
        yield return "argb controller remote";
        if (!storeFans) yield break;
        yield return "120mm PWM fan";
        yield return "120mm fan no rgb";
        yield return "140mm PWM fan";
        yield return "120mm ARGB fan";
        yield return "120mm argb fan 3 pack";
        yield return "140mm ARGB fan";
        yield return "USB wifi adapter";
        yield return "PCIe wifi card";
        yield return "wifi 6 pcie card";
        yield return "wifi 7 usb adapter";
        yield return "wifi 7 pcie card";
    }

    /// <summary>The tracked category an accessory search is filed under.</summary>
    public static string AccessoryCategory(string query)
    {
        var q = query.ToLowerInvariant();
        if (q.Contains("paste") || q.Contains("grease") || q.Contains("ptm7950") || q.Contains("compound")) return SeriesMapper.ThermalPaste;
        if (q.Contains("ties")) return SeriesMapper.ZipTies;
        if (q.Contains("cable extension")) return SeriesMapper.CableExtension;
        if (q.Contains("ram heatsink")) return SeriesMapper.RamHeatsink;
        if (q.Contains("controller")) return SeriesMapper.ArgbController;
        if (q.Contains("wifi")) return SeriesMapper.Wifi;
        return SeriesMapper.Fan;
    }

    /// <summary>A motherboard search per socket. A few sockets sell under a
    /// platform name ("X99", "Z390") rather than the socket number.</summary>
    public static string MoboQuery(PartSeries series) => series.CapacityLabel switch
    {
        "LGA 1151 v1" => "LGA 1151 motherboard",
        "LGA 1151 v2" => "Z390 motherboard",
        "LGA 2011" => "X79 motherboard",
        "LGA 2011-3" => "X99 motherboard",
        "sTR4" => "X399 motherboard",
        var label => label + " motherboard",
    };

    /// <summary>A store search for one capacity chunk of a RAM family: the
    /// largest capacity of the chunk names the search ("DDR4 32GB RAM" also
    /// returns the 16 GB kits beside it); the mapper files each listing by the
    /// capacity its own title states.</summary>
    public static string RamQuery(RamTypeDef family, int[] chunk)
    {
        var cap = chunk.Max();
        var name = family.Id switch
        {
            "ddr3" => "DDR3",
            "ddr4" => "DDR4",
            "ddr5" => "DDR5",
            "ddr3-reg" => "DDR3 ECC",
            "ddr4-reg" => "DDR4 ECC",
            "ddr5-reg" => "DDR5 ECC",
            "ddr4-sodimm" => "DDR4 SODIMM",
            "ddr5-sodimm" => "DDR5 SODIMM",
            _ => family.Name,
        };
        return $"{name} {cap}GB RAM";
    }

    /// <summary>The plan of one store, starting at the search that was not
    /// covered yet (<paramref name="cursor"/>): the rest of the rotation first,
    /// then the top of the list.</summary>
    public static LocalScrapeTarget[] From(LocalScrapeTarget[] plan, int cursor)
    {
        if (plan.Length == 0) return plan;
        var start = ((cursor % plan.Length) + plan.Length) % plan.Length;
        return plan.Skip(start).Concat(plan.Take(start)).ToArray();
    }
}

/// <summary>Where one store's rotation stands.</summary>
public sealed class ScrapeSourceState
{
    /// <summary>Index of the next search to run: a search a security check held
    /// up comes first, then the plan goes on from the saved position.</summary>
    public int Cursor { get; set; }
    /// <summary>How many searches of the plan the rotation stepped over - finished,
    /// held over or left for the next rotation. The saved position
    /// (<see cref="Cursor"/>) is where the rotation stopped.</summary>
    public int RotationDone { get; set; }
    /// <summary>Keys of the searches that ran to their end in this rotation. What
    /// a check held up or what did not load is not covered until it runs.</summary>
    public List<string> Loaded { get; set; } = new();
    /// <summary>Keys of the searches a security check held up. They run first in
    /// the next pass, so one blocked page never leaves a hole in the rotation.</summary>
    public List<string> Deferred { get; set; } = new();
    /// <summary>When the store may be asked again after a check or a refusal.</summary>
    public DateTime? CooldownUntilUtc { get; set; }
    public int Planned { get; set; }
    public DateTime? LastPassUtc { get; set; }
    public int LastListings { get; set; }
    public int LastMapped { get; set; }
    public int LastHumanChecks { get; set; }
    public string LastNote { get; set; } = "";
}

/// <summary>
/// v7.6: the checkpoint of the web-store scraper, kept in
/// <c>web_scrape_state.json</c> next to the settings. It is written after every
/// store pass with the position in the plan and the store's rest time, so a
/// pass that is cut short - the app closed, the computer restarted, a check in
/// the way - continues with the searches that did not run instead of starting
/// the same first few over and over.
/// </summary>
public sealed class ScrapeState
{
    public int PlanVersion { get; set; }
    public Dictionary<string, ScrapeSourceState> Sources { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public ScrapeSourceState For(string source)
    {
        if (!Sources.TryGetValue(source, out var st))
            Sources[source] = st = new ScrapeSourceState();
        return st;
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Reads the checkpoint; a missing or damaged file starts a fresh
    /// one, and a position saved for an older plan restarts at the top.</summary>
    public static ScrapeState Load(string? path)
    {
        ScrapeState? state = null;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            try { state = JsonSerializer.Deserialize<ScrapeState>(File.ReadAllText(path), Json); }
            catch { /* a damaged checkpoint is the same as none */ }
        }
        state ??= new ScrapeState();
        state.Sources ??= new Dictionary<string, ScrapeSourceState>(StringComparer.OrdinalIgnoreCase);
        if (state.PlanVersion != ScrapePlan.Version)
        {
            state.PlanVersion = ScrapePlan.Version;
            foreach (var s in state.Sources.Values)
            {
                s.Cursor = 0;
                s.RotationDone = 0;
                s.Loaded.Clear();
                s.Deferred.Clear();
            }
        }
        return state;
    }

    /// <summary>Writes the checkpoint through a temporary file, so a power cut
    /// leaves either the old or the new version, never a half-written one.</summary>
    public void Save(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn("[scrape] the checkpoint could not be saved: " + ex.Message);
        }
    }
}
