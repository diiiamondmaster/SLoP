using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SLoP.Core;

public enum PartKind { Ram, Drive, Psu, Motherboard, Cooler, Case, Monitor, Laptop, Charger, Accessory }

/// <summary>
/// v3.0: the eBay-side search layer for every scan target (docs/SEARCH_METHODOLOGY.md
/// is the design home). Category ids keep each search inside the right eBay category,
/// keyword-operator exclusions remove the unambiguous junk tokens before a result
/// slot is spent, and OR groups merge similar searches (PSU brand lists, RAM speed
/// buckets). All token lists follow the safety rules: single unambiguous tokens only,
/// nothing a good listing could legitimately say.
/// </summary>
public static class EbayCategory
{
    // ---- eBay US leaf category ids (verified 2026-12) ----
    public const int Gpu = 27386;      // Graphics/Video Cards
    public const int Ram = 170083;      // Computer Memory (RAM)
    public const int Ssd = 175669;      // Internal (Desktop) Solid State Drives (SATA/M.2/NVMe)
    public const int Hdd = 56083;       // Internal Hard Disk Drives
    public const int Psu = 42017;       // Computer Power Supplies
    public const int Motherboard = 1244; // Computer Motherboards
    public const int Cpu = 164;         // CPUs/Processors
    // v6.0 (live-verified 2026-12-05, scripts/probe_categories.py):
    public const int ComputerCase = 42014;   // Computer Cases
    public const int Laptop = 177;            // PC Laptops & Netbooks
    /// <summary>v6.3: laptop power adapters/chargers - the separate charger market
    /// the laptop list links to when a machine ships without one.</summary>
    public const int LaptopCharger = 31510;

    /// <summary>Used + used grades (7000 "for parts" never returns).</summary>
    public const string UsedConditionIds = "{1500|3000|4000|5000|6000}";
    /// <summary>NEW + like-new + used (x79/x99 boards: the new Chinese-board market).</summary>
    public const string UsedAndNewConditionIds = "{1000|1500|3000|4000|5000|6000}";

    // ---- single-token title exclusions per category ----
    // Safety rules (SEARCH_METHODOLOGY.md): single unambiguous tokens only - a
    // multi-word phrase ("for parts") would split into separate bare negations
    // ("-for -parts"), which is lethal; no token a good listing could contain
    // ("pc", "cables", "mining", "mac", "damaged" are all deliberately absent).

    /// <summary>GPU: dead/damaged wording, gutted boards, accessory nouns,
    /// the standalone READ marker, laptop/MXM modules.</summary>
    public static readonly string[] GpuTitleExclusions =
    {
        "broken", "bricked", "faulty", "defective", "untested", "dead", "died",
        "artifacts", "reball", "reflow", "gutted", "skeleton", "spares",
        "repairable", "salvage", "scrap", "cracked", "bent", "read", "bracket",
        "backplate", "waterblock", "shroud", "riser", "laptop", "notebook",
        "mxm", "empty", "keychain",
    };

    /// <summary>RAM: lots and wholesale pulls, dead wording, untested sticks.</summary>
    public static readonly string[] RamTitleExclusions =
    {
        "lot", "wholesale", "assorted", "broken", "faulty", "untested",
        "bricked", "dead", "spares", "salvage", "keychain",
    };

    /// <summary>SSD (SATA/M.2/NVMe): the "Upgrade for &lt;system&gt;" mass-listed
    /// clones, enclosures/adapters/external, lots, dead wording.</summary>
    public static readonly string[] SsdTitleExclusions =
    {
        "upgrade", "enclosure", "caddy", "adapter", "cable", "usb", "external",
        "portable", "box", "tray", "lot", "broken", "faulty", "assorted",
        "wholesale", "dead", "keychain",
    };

    /// <summary>HDD: SAS/SCSI enterprise pulls, caddies/enclosures, lots, dead wording.</summary>
    public static readonly string[] HddTitleExclusions =
    {
        "sas", "scsi", "enclosure", "caddy", "adapter", "cable", "usb",
        "external", "portable", "tray", "lot", "broken", "faulty", "assorted",
        "wholesale", "dead", "keychain",
    };

    /// <summary>PSU: lots, dead wording, PSU-tester products, the READ marker.</summary>
    public static readonly string[] PsuTitleExclusions =
    {
        "lot", "wholesale", "broken", "faulty", "untested", "dead", "read",
        "tester", "spares", "salvage", "keychain",
    };

    /// <summary>Motherboard: dead/bent-socket wording, combo listings, the READ marker.</summary>
    public static readonly string[] MoboTitleExclusions =
    {
        "broken", "bent", "faulty", "untested", "dead", "read", "bracket",
        "backplate", "spares", "salvage", "combo", "keychain",
    };

    /// <summary>v6.1 CPU cooler: the accessory trade around coolers (mounting
    /// brackets, screws, backplates, thermal paste) and the laptop heatsink/fan
    /// pool. v6.0 negated "radiator"/"pump"/"block"/"tube"/"mount"/"kit" - words
    /// legitimate AIO and air-cooler titles use ("240mm radiator", "mounting
    /// hardware included") - which emptied the search. The rest is judged locally.</summary>
    public static readonly string[] CoolerTitleExclusions =
    {
        // v6.3: "bracket", "backplate", "mounting" and "screws" were dropped -
        // legitimate coolers say "mounting hardware included" and "bracket for
        // AM4", and negating them was hiding the cheapest real towers. The
        // local accessory filter (bracket-only, screw-kit, laptop heatsink) is
        // the gate now.
        "laptop", "notebook", "macbook", "raspberry", "thermal", "paste",
        "adhesive", "keychain", "lot",
    };

    /// <summary>v6.1 PC case: lots, thumbscrews and non-PC enclosures. v6.0 also
    /// negated "fan"/"panel"/"psu"/"hdd"/"ssd" - words almost every real case title
    /// contains ("4 fans", "tempered glass side panel", "PSU shroud") - so the
    /// category search returned nothing. Accessories are rejected locally instead.</summary>
    public static readonly string[] CaseTitleExclusions =
    {
        // v6.3: screw/thumbscrew negations dropped - "thumbscrews included" is
        // a selling point on real cases, not an accessory marker.
        "lot", "raspberry", "docking", "keychain",
    };

    /// <summary>v6.1 monitor: lots, novelty keys and dead-screen units. v6.0
    /// negated "stand"/"cable"/"power"/"glass"/"board" - words that appear in
    /// perfectly good monitor titles ("with stand", "HDMI cable", "power cord",
    /// "glass panel") - which is why every monitor search came back empty.
    /// Stand-only / speaker / board listings are rejected by the local filter.</summary>
    public static readonly string[] MonitorTitleExclusions =
    {
        "lot", "keychain", "broken", "cracked", "repair", "parts",
    };

    /// <summary>v6.1 gaming laptop: the accessory trade (cooling pads, sleeves,
    /// bags, docks, skins, shells, hinges) and desktop/mini-PC look-alikes. v6.0
    /// also negated "ram"/"ssd"/"cpu"/"gpu"/"display"/"screen" - words that appear
    /// in virtually every gaming-laptop title ("16GB RAM 512GB SSD") - so no laptop
    /// ever passed. RAM/SSD/battery/charger wording is now parsed as listing state
    /// instead. "Keyboard" is NOT negated: "RGB backlit keyboard" is in most
    /// gaming-laptop titles; keyboard-replacement listings are rejected locally.</summary>
    public static readonly string[] LaptopTitleExclusions =
    {
        "sleeve", "bag", "dock", "skin", "shell", "hinge",
        "motherboard", "desktop", "lot", "keychain",
    };

    /// <summary>v6.3 laptop charger: the market is full of bricks for laptops,
    /// phones, cameras and power tools, plus dead pulls. Single-token negations
    /// only; "laptop" is deliberately NOT negated (every charger title says
    /// "laptop charger"), the local filter requires the charger noun instead.</summary>
    public static readonly string[] ChargerTitleExclusions =
    {
        "phone", "tablet", "camera", "drone", "tool", "lot",
        "broken", "dead", "keychain",
    };

    /// <summary>CPU: dead wording, lots, keychain novelties, the READ marker.</summary>
    public static readonly string[] CpuTitleExclusions =
    {
        "broken", "bent", "faulty", "dead", "read", "keychain", "spares",
        "salvage", "wholesale",
    };

    /// <summary>Appends stacked single-token negations to a base query:
    /// "RTX 3080 -broken -bricked ...".
    /// LIVE-VERIFIED 2026-12-03 against the Browse API (probe scripts in
    /// scripts/ebay_probe*.py): stacked single negations are accepted at every
    /// size tested (30 tokens, 255 chars, full filter chain + category_ids) and
    /// measurably narrow results (2067 -> 1503 -> 610 with the price floor), while
    /// negation GROUPS - "-(a,b,c)" - are the v3.0.0 scan killer: small groups are
    /// SILENTLY IGNORED (total unchanged) and large ones hard-fail with HTTP 400
    /// error 12023 "response too large to return", which burned the whole
    /// fallback ladder for every model. NEVER emit a comma negation group.
    /// Tokens past the char budget are dropped in list order (lists are
    /// ordered most-valuable-first), keeping the query inside eBay's q limit.</summary>
    public static string Query(string baseQuery, string[] exclusions, int maxQueryLength = 320)
    {
        if (exclusions is not { Length: > 0 }) return baseQuery;
        var q = baseQuery;
        foreach (var tok in exclusions)
        {
            var piece = " -" + tok;
            if (q.Length + piece.Length > maxQueryLength) break; // eBay q budget guard
            q += piece;
        }
        return q;
    }

    /// <summary>OR group: "(3000,3200,3600)" for merged speed buckets.</summary>
    public static string OrGroup(params string[] tokens) => $"({string.Join(",", tokens)})";

    /// <summary>The single-token spellings of reliable PSU brands that can ride in
    /// the query's OR group (multi-word brands - Cooler Master, be quiet!, Super
    /// Flower - stay local, where word boundaries are respected; the local
    /// allow-list in PartListingParser remains the gate either way).</summary>
    public static readonly string[] PsuQueryBrandTokens =
    {
        "Corsair", "EVGA", "Seasonic", "Thermaltake", "Antec", "Rosewill",
        "Silverstone", "FSP", "Enermax", "ASUS", "MSI", "Gigabyte",
        "NZXT", "Deepcool", "Cougar", "Phanteks", "Coolermaster", "Bequiet",
        "Superflower", "Lianli", "Bitfenix", "Arctic",
    };

    /// <summary>The 22 reliable-brand tokens split into two OR chunks (12 + 10).
    /// LIVE-VERIFIED 2026-12-03: a single 22-term positive OR group is rejected
    /// by eBay with HTTP 400 error 12023 ("response too large to return") -
    /// the same failure that killed the v3.0.0 negation groups - while 12- and
    /// 10-term chunks return 200 OK. Each chunk is one search per wattage, so
    /// every PSU result page stays brand-pure server-side (owner spec: basic
    /// reliable brands only), at the cost of two searches per wattage.</summary>
    public static readonly string[][] PsuBrandChunks =
    {
        PsuQueryBrandTokens.Take(12).ToArray(),
        PsuQueryBrandTokens.Skip(12).ToArray(),
    };
}

/// <summary>One tracked non-GPU market series.
/// v3.0 RAM rework (owner spec): speed is a BUCKET, not a series dimension -
/// every family splits at its JEDEC/OC boundary (DDR4 standard &lt;=2933 /
/// fast &gt;=3000), so a series is (family x per-stick x sticks x bucket) and
/// the exact MT/s of each listing parses and displays in its own row. Capacity
/// is the primary read: the label reads "64GB (4x16)". The SCAN unit stays one
/// search per (family x per-stick GB); the fast bucket gets ONE OR-grouped
/// speed search per group ("(3000,3200,3600,4000) 8GB DDR4 RAM") that
/// self-retires when the bucket has data. Drives: all NVMe generations are one
/// type - PCIe generation (3/4/5) is a listing attribute and a list filter,
/// not a series dimension. PSUs are wattage buckets; motherboards one per
/// socket (x79/x99 include new-condition boards).</summary>
public sealed class PartSeries
{
    public string Id { get; init; } = "";            // "ram-ddr4-8gbx2-fast", "drv-nvme-1tb", "psu-650w"
    public PartKind Kind { get; init; }
    /// <summary>Type id: "ddr3", "ddr4", "ddr5", "ddr4-sodimm", "ddr5-sodimm",
    /// "hdd", "sata-ssd", "nvme", "m2-sata", "atx-psu".</summary>
    public string TypeId { get; init; } = "";
    public string TypeName { get; init; } = "";      // "DDR4", "Laptop DDR4 (SO-DIMM)", "NVMe SSD", "SATA HDD", "ATX PSU"
    /// <summary>RAM only: per-stick capacity in GB (8 for a 2x8GB kit).</summary>
    public int PerStickGb { get; init; }
    /// <summary>RAM only: stick count of the kit (1, 2, 4 or 8).</summary>
    public int Sticks { get; init; }
    /// <summary>RAM only: "std" (the family's base speed pool) or "fast" (the
    /// premium bucket above the family's boundary). Empty for non-RAM.</summary>
    public string SpeedBucket { get; init; } = "";
    /// <summary>RAM: total kit capacity (per-stick x sticks); drives: bucket size.</summary>
    public int CapacityGb { get; init; }
    /// <summary>RAM: "16GB (2x8)" - total first, kit composition in parentheses
    /// (owner spec). Drives: "1TB". PSU: "650W".</summary>
    public string CapacityLabel { get; init; } = "";
    /// <summary>PSU only: the wattage bucket.</summary>
    public int WattageW { get; init; }
    /// <summary>NVMe only (v3.2): the series' PCIe generation (3/4/5). 0 = the type
    /// has no generation dimension (HDD/SATA/PSU/boards). Separate entries per gen
    /// AND per capacity, all visible at once and filterable - owner spec.</summary>
    public int Gen { get; init; }
    /// <summary>"DDR4 16GB (2x8) fast", "NVMe SSD Gen4 1TB", "PSU 650W".</summary>
    public string Name { get; init; } = "";
    public string SearchQuery { get; init; } = "";
    /// <summary>All eBay queries for this series - PSU only: one per brand chunk
    /// (two chunks of 12 + 10 brands, see PsuBrandChunks); every other series uses
    /// exactly one query (SearchQuery). Empty means "just SearchQuery".</summary>
    public string[] SearchQueries { get; init; } = Array.Empty<string>();
    /// <summary>eBay-side item-price floor for the search (skips the junk price band).</summary>
    public int SearchFloorUsd { get; init; }

    public bool IsRam => Kind == PartKind.Ram;

    /// <summary>Display bucket label: "standard" / "fast" / "".</summary>
    public string SpeedBucketLabel => SpeedBucket == "fast" ? "fast" : SpeedBucket == "std" ? "standard" : "";
}

/// <summary>The RAM scan unit (v5.0): one search per (family x capacity chunk).
/// The chunk's OR-grouped query ("(4GB,8GB,16GB) DDR4 RAM") returns every kit in
/// that capacity band, and the filter routes EVERY valid listing into its matching
/// (family, form factor, ECC, total GB) series - including listings from another
/// chunk's band, which is what keeps a series' history continuous when its own
/// search happens to return nothing one day.</summary>
public sealed class RamScanGroup
{
    public string Id { get; init; } = "";            // "ramgrp-ddr4-a"
    public string TypeId { get; init; } = "";        // "ddr4"
    public string Name { get; init; } = "";          // "DDR4 4/8/16GB"
    /// <summary>The capacity tokens this chunk's query asks for (GB).</summary>
    public int[] Capacities { get; init; } = Array.Empty<int>();
    public string SearchQuery { get; init; } = "";
    public int SearchFloorUsd { get; init; }
    /// <summary>EVERY series of the family - cross-routing means a listing found by
    /// this chunk can belong to any of the family's capacities.</summary>
    public IReadOnlyList<PartSeries> Series { get; init; } = Array.Empty<PartSeries>();
}

/// <summary>A RAM family: tracked TOTAL kit capacities (v5.0 - kit composition is a
/// listing attribute, not a series dimension) and the search chunks that cover
/// them. $/GB sanity bounds are the scam floor.</summary>
public sealed class RamTypeDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Laptop (SO-DIMM) section - RAM routing only, not a separate pipeline.</summary>
    public bool LaptopDimm { get; init; }
    /// <summary>Registered ECC section: RDIMM / server pulls get their own series
    /// so they stop polluting the consumer buckets.</summary>
    public bool RegisteredEcc { get; init; }
    /// <summary>Tracked TOTAL kit capacities, GB (v5.0: the series identity is the
    /// total - "DDR4 32GB" - and the kit composition is a listing attribute).</summary>
    public int[] TotalGb { get; init; } = Array.Empty<int>();
    /// <summary>Search chunks: capacity tokens OR-grouped into one query each
    /// (positive OR groups stay under 12 terms - eBay's operator limit).</summary>
    public int[][] SearchChunks { get; init; } = Array.Empty<int[]>();
    /// <summary>v5.1: extra targeted queries for coverage holes the capacity chunks
    /// cannot reach - the DDR4 16GB kit hotspot ("(2x8GB) DDR4 RAM") and the 32GB
    /// DDR4 laptop hole ("(32GB) DDR4 SODIMM"). Each extra query cross-routes into
    /// the whole family exactly like a chunk.</summary>
    public (string query, string name)[] ExtraQueries { get; init; } = Array.Empty<(string, string)>();
    /// <summary>One eBay-side item-price floor for the whole family.</summary>
    public int SearchFloorUsd { get; init; }
    public double MinPerGb { get; init; }
    public double MaxPerGb { get; init; }

    /// <summary>The DDR generation digit of a type id ("ddr4-sodimm" -> 4).</summary>
    public int Gen => Id.Contains("ddr5") ? 5 : Id.Contains("ddr4") ? 4 : 3;

    /// <summary>The family's base query: "DDR4 RAM", "DDR5 SODIMM",
    /// "DDR3 ECC Registered".</summary>
    public string BaseQuery =>
        RegisteredEcc ? $"DDR{Gen} ECC Registered" :
        LaptopDimm ? $"DDR{Gen} SODIMM" : $"DDR{Gen} RAM";

    /// <summary>One query naming a total capacity.</summary>
    public string QueryFor(int totalGb) => $"{totalGb}GB {BaseQuery}";

    /// <summary>One OR-grouped chunk query: "(4GB,8GB,16GB) DDR4 RAM".</summary>
    public string QueryForChunk(int[] caps) =>
        $"{EbayCategory.OrGroup(caps.Select(c => $"{c}GB").ToArray())} {BaseQuery}";
}

/// <summary>A drive family: HDD, SATA SSD, M.2 SATA or NVMe. v3.2 (owner
/// clarification, live): NVMe tracks SEPARATE series per PCIe generation AND per
/// capacity - "NVMe Gen4 1TB" is its own entry with its own price history - and all
/// of them are visible at once in the list (type selector + "All" capacity + the
/// gen filter). The SCAN unit stays one search per capacity ("1TB NVMe SSD"); the
/// parsed generation attributes each result to its gen series, exactly like RAM
/// groups attribute listings to (sticks x speed) series.</summary>
public sealed class DriveTypeDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";          // "SATA HDD", "SATA SSD 2.5\"", "NVMe SSD", "M.2 SATA"
    public int[] CapacitiesGb { get; init; } = Array.Empty<int>();
    public string[] CapacityLabels { get; init; } = Array.Empty<string>();
    /// <summary>Per-bucket eBay-side item-price floor (same order as capacities).</summary>
    public int[] SearchFloorsUsd { get; init; } = Array.Empty<int>();
    public double MinPerGb { get; init; }
    public double MaxPerGb { get; init; }
    /// <summary>v3.2: the PCIe generations this family tracks as separate series
    /// ({3,4,5} for NVMe). Empty = one series per capacity (no generation dimension).</summary>
    public int[] Gens { get; init; } = Array.Empty<int>();
    public string QueryFor(string capLabel) => Id switch
    {
        "hdd" => $"{capLabel} SATA hard drive",
        "sata-ssd" => $"{capLabel} SATA SSD",
        "nvme" => $"{capLabel} NVMe SSD",
        "m2-sata" => $"{capLabel} M.2 SATA SSD",
        _ => capLabel,
    };
}

/// <summary>The v3.2 NVMe series id suffix per generation ("nvme" + gen + "-").</summary>
public static class DriveGenExtensions
{
    /// <summary>"1TB" -> "nvme3-1tb" style series id fragment for a gen.</summary>
    public static string GenToken(int gen) => gen switch { 3 => "nvme3", 4 => "nvme4", 5 => "nvme5", _ => "nvme" };
}

/// <summary>The drive scan unit (v3.2): one search per (drive type x capacity) -
/// the direct counterpart of <see cref="RamScanGroup"/>. The group's query
/// ("1TB NVMe SSD") returns every generation of that capacity, and the filter
/// attributes each listing to the generation series inside the group
/// (explicit gen token > known model > Gen3 default). Non-NVMe types carry a
/// single series per group, so their scan behaves exactly as before.</summary>
public sealed class DriveScanGroup
{
    public string Id { get; init; } = "";            // "drvgrp-nvme-1tb", "drvgrp-hdd-2tb"
    public string TypeId { get; init; } = "";        // "nvme", "hdd", "sata-ssd", "m2-sata"
    public string Name { get; init; } = "";          // "NVMe SSD 1TB"
    public string CapacityLabel { get; init; } = ""; // "1TB"
    public int CapacityGb { get; init; }
    public string SearchQuery { get; init; } = "";
    public int SearchFloorUsd { get; init; }
    /// <summary>Every generation series built from this capacity, in catalog order
    /// (NVMe: Gen3/Gen4/Gen5; other types: the single plain series).</summary>
    public IReadOnlyList<PartSeries> Series { get; init; } = Array.Empty<PartSeries>();
}

/// <summary>PSU family: common wattage buckets. The brand allow-list rides in
/// the query as CHUNKED OR groups (12 + 10 brands - one 22-term OR group is
/// rejected by eBay with error 12023, live-verified 2026-12-03), plus the local
/// backstop; modular type (full / semi / non) is a listing attribute and a list
/// filter, per owner spec.</summary>
public sealed class PsuTypeDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int[] Wattages { get; init; } = Array.Empty<int>();
    public int[] SearchFloorsUsd { get; init; } = Array.Empty<int>();
    /// <summary>One query per brand chunk: "(Corsair,...) 650W ATX power supply".
    /// Two chunks - see EbayCategory.PsuBrandChunks.</summary>
    public string[] QueriesFor(int watts) =>
        EbayCategory.PsuBrandChunks
            .Select(c => $"{EbayCategory.OrGroup(c)} {watts}W ATX power supply")
            .ToArray();
}

/// <summary>Motherboard family: one series per tracked CPU socket. x79/x99
/// add NEW-condition listings to the used set (owner spec) - the new Chinese
/// boards (HUANANZHI/Jingsha/JGINYUE) are where that market's supply is.</summary>
public sealed class MoboTypeDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>(socket, query, includeNew) - one series per socket.</summary>
    public (string socket, string query, bool includeNew)[] Sockets { get; init; } = Array.Empty<(string, string, bool)>();
    public int[] SearchFloorsUsd { get; init; } = Array.Empty<int>();
}

/// <summary>v6.0: CPU coolers. One series per class (air / AIO size); the socket
/// list, TDP rating and ARGB are LISTING attributes parsed from the title. The
/// market is overwhelmingly NEW listings with color drop-downs, so cooler series
/// accept NEW condition and multi-variation parents (the search price is the
/// cheapest color of the same product).</summary>
public sealed class CoolerTypeDef
{
    public string Id { get; init; } = "";          // "air", "aio"
    public string Name { get; init; } = "";
    /// <summary>(series suffix, query, category id, max TDP this class handles).</summary>
    public (string suffix, string query, int category, int maxTdpW)[] Variants { get; init; } = Array.Empty<(string, string, int, int)>();
    public int SearchFloorUsd { get; init; }
}

/// <summary>v6.0: PC cases. One series per form factor; drive bays (3.5"/2.5"),
/// a tempered-glass side panel, the included fan count and ARGB fans are LISTING
/// attributes parsed from the title and (when the title is silent) from the
/// item aspects captured by the deep verify.</summary>
public sealed class CaseTypeDef
{
    public string Id { get; init; } = "";          // "atx", "matx"
    public string Name { get; init; } = "";
    public string SearchQuery { get; init; } = "";
    public int SearchFloorUsd { get; init; }
    /// <summary>The boards this case fits: an ATX case fits ATX and smaller; an
    /// mATX case fits mATX and ITX but not a full ATX board.</summary>
    public string[] FitsBoards { get; init; } = Array.Empty<string>();
    /// <summary>v6.3: side-panel class. "glass" is the base series (the
    /// decorative tempered-glass cases), "solid" the sheet-metal cases the
    /// owner asked to keep separate. "" on the shared type definition.</summary>
    public string SidePanel { get; init; } = "";
}

/// <summary>v6.0: monitors. One series per (size band x resolution x panel family);
/// the exact refresh rate, panel type and a minor-dead-pixel note are LISTING
/// attributes. OLED gets its own trackers (the owner's ask) because the price
/// band has nothing in common with a standard panel of the same size.</summary>
public sealed class MonitorTypeDef
{
    public static readonly (int inches, string label)[] Sizes = { (24, "24-25\""), (27, "27\""), (32, "32\"") };
    public static readonly string[] Resolutions = { "1080p", "1440p", "4K" };
    /// <summary>One search per (size x resolution) - the refresh and panel are
    /// parsed from titles, not searched separately (the full 60-240Hz matrix is a
    /// filter, not 60 queries). v6.1: the 24" band is one OR group
    /// ("(24,24.5,25) inch ..."), resolution synonyms ride a second OR group
    /// ("(1440p,QHD,WQHD)"), and "gaming" is gone - it was hiding the cheap
    /// office monitors that fill the low end of every size band.</summary>
    public static string QueryFor(int inches, string resolution)
    {
        var res = resolution switch
        {
            "1080p" => "(1080p,FHD)",
            "1440p" => "(1440p,QHD,WQHD)",
            _ => "(4K,UHD,2160p)",
        };
        // v6.3: the category id already means "monitor" - requiring the word in
        // the query was hiding every "24\" FHD 75Hz" title that never says it.
        return inches == 24
            ? $"(24,24.5,25) inch {res}"
            : $"{inches} inch {res}";
    }

    /// <summary>v6.3: the minor-defect panel search (scratches, dead pixels,
    /// backlight bleed) - its own series, so defect prices never contaminate the
    /// clean-panel market and clean buyers never see them by default. Live
    /// probes: "24\" monitor scratch" returns the real defect pool; adding the
    /// resolution OR group to the same query collapsed it to zero results, so
    /// the resolution is routed locally from each title instead.</summary>
    public static string DefectQueryFor(int inches, string resolution) =>
        inches == 24 ? "24\" monitor scratch" : $"{inches}\" monitor scratch";
    public const int Category = 80053;            // Monitors
}

/// <summary>v6.3 laptop chargers. One series per wattage - the market is
/// organized by watts, and the connector/brand is a listing attribute. The
/// laptop rows say which wattage/connector a machine needs, and this page is
/// where the missing-charger buyer lands.</summary>
public sealed class ChargerTypeDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int[] Wattages { get; init; } = Array.Empty<int>();
    public int[] SearchFloorsUsd { get; init; } = Array.Empty<int>();
    public string QueryFor(int watts) => $"{watts}W laptop charger";
}

/// <summary>Baked-in catalog of tracked RAM, drive and PSU series.</summary>
public static class PartsCatalog
{
    /// <summary>RAM families. v5.0: the series identity is the TOTAL kit capacity
    /// ("DDR4 32GB") - kit composition (2x16GB, 4x8GB...) and speed are listing
    /// attributes, so one search per capacity band covers every kit shape and a
    /// series' price history never fragments across stick counts or speed buckets.
    /// Each family searches 1-2 OR-grouped capacity chunks (positive OR groups stay
    /// under 12 terms - eBay's operator limit).</summary>
    public static readonly RamTypeDef[] RamTypes =
    {
        new() { Id = "ddr3", Name = "DDR3", TotalGb = new[] { 4, 8, 16, 32, 64 },
                SearchChunks = new[] { new[] { 4, 8 }, new[] { 16, 32 }, new[] { 64 } },
                SearchFloorUsd = 3, MinPerGb = 0.15, MaxPerGb = 10.0 },
        new() { Id = "ddr4", Name = "DDR4", TotalGb = new[] { 4, 8, 16, 32, 64, 128 },
                SearchChunks = new[] { new[] { 4, 8 }, new[] { 16, 32 }, new[] { 64, 128 } },
                ExtraQueries = new[]
                {
                    ("(2x8GB) DDR4 RAM", "16GB kits"), ("(2x16GB) DDR4 RAM", "32GB kits"),
                    ("(64GB) DDR4 RAM", "64GB"),
                },
                SearchFloorUsd = 4, MinPerGb = 0.20, MaxPerGb = 12.0 },
        new() { Id = "ddr5", Name = "DDR5", TotalGb = new[] { 8, 16, 24, 32, 48, 64, 96, 128, 192 },
                SearchChunks = new[] { new[] { 8, 16, 24 }, new[] { 32, 48 }, new[] { 64, 96, 128, 192 } },
                ExtraQueries = new[] { ("(48GB) DDR5 RAM", "48GB kits") },
                SearchFloorUsd = 15, MinPerGb = 0.50, MaxPerGb = 25.0 },
        // Registered ECC sections: server pulls are cheap per GB and get their
        // own series so consumer buckets stay pure.
        new() { Id = "ddr3-reg", Name = "DDR3 Reg ECC", RegisteredEcc = true,
                TotalGb = new[] { 4, 8, 16, 32, 64 },
                SearchChunks = new[] { new[] { 4, 8, 16 }, new[] { 32, 64 } },
                SearchFloorUsd = 3, MinPerGb = 0.12, MaxPerGb = 10.0 },
        new() { Id = "ddr4-reg", Name = "DDR4 Reg ECC", RegisteredEcc = true,
                TotalGb = new[] { 8, 16, 32, 64, 128 },
                SearchChunks = new[] { new[] { 8, 16, 32 }, new[] { 64, 128 } },
                SearchFloorUsd = 7, MinPerGb = 0.15, MaxPerGb = 12.0 },
        new() { Id = "ddr5-reg", Name = "DDR5 Reg ECC", RegisteredEcc = true,
                TotalGb = new[] { 16, 32, 64, 128 },
                SearchChunks = new[] { new[] { 16, 32 }, new[] { 64, 128 } },
                SearchFloorUsd = 20, MinPerGb = 0.50, MaxPerGb = 25.0 },
        // Laptop sections: SO-DIMMs only, routed by form-factor markers in the
        // title and (v3.0) OEM part-number patterns.
        new() { Id = "ddr4-sodimm", Name = "Laptop DDR4", LaptopDimm = true,
                TotalGb = new[] { 4, 8, 16, 32, 64 },
                SearchChunks = new[] { new[] { 4, 8 }, new[] { 16, 32 }, new[] { 64 } },
                ExtraQueries = new[] { ("(32GB) DDR4 SODIMM", "32GB laptop") },
                SearchFloorUsd = 4, MinPerGb = 0.30, MaxPerGb = 15.0 },
        new() { Id = "ddr5-sodimm", Name = "Laptop DDR5", LaptopDimm = true,
                TotalGb = new[] { 8, 16, 32, 64 },
                SearchChunks = new[] { new[] { 8, 16 }, new[] { 32, 64 } },
                SearchFloorUsd = 14, MinPerGb = 0.60, MaxPerGb = 25.0 },
    };

    /// <summary>Drive families. v3.2: NVMe tracks one series per (PCIe generation x
    /// capacity) - "NVMe SSD Gen4 1TB" is its own entry, its own price history and
    /// its own row in the list (owner spec: separate entries for all the speeds and
    /// capacities, visible all at once, filterable). Floors from the old Gen3 pool
    /// (the cheapest real NVMe market) so the merged search stays inclusive.</summary>
    public static readonly DriveTypeDef[] DriveTypes =
    {
        new() { Id = "hdd", Name = "SATA HDD", CapacitiesGb = new[] { 500, 1000, 2000, 3000, 4000, 6000 },
                CapacityLabels = new[] { "500GB", "1TB", "2TB", "3TB", "4TB", "6TB" },
                SearchFloorsUsd = new[] { 5, 8, 14, 20, 28, 40 },
                MinPerGb = 0.003, MaxPerGb = 0.08 },
        new() { Id = "sata-ssd", Name = "SATA SSD 2.5\"", CapacitiesGb = new[] { 256, 512, 1000, 2000 },
                CapacityLabels = new[] { "256GB", "512GB", "1TB", "2TB" },
                SearchFloorsUsd = new[] { 8, 13, 26, 50 },
                MinPerGb = 0.015, MaxPerGb = 0.35 },
        new() { Id = "nvme", Name = "NVMe SSD", CapacitiesGb = new[] { 256, 512, 1000, 2000 },
                CapacityLabels = new[] { "256GB", "512GB", "1TB", "2TB" },
                SearchFloorsUsd = new[] { 7, 12, 22, 42 },
                Gens = new[] { 3, 4, 5 },
                MinPerGb = 0.015, MaxPerGb = 0.60 },
        new() { Id = "m2-sata", Name = "M.2 SATA", CapacitiesGb = new[] { 256, 512, 1000, 2000 },
                CapacityLabels = new[] { "256GB", "512GB", "1TB", "2TB" },
                SearchFloorsUsd = new[] { 8, 13, 28, 55 },
                MinPerGb = 0.02, MaxPerGb = 0.40 },
    };

    public static readonly CoolerTypeDef[] CoolerTypes =
    {
        new() { Id = "air", Name = "Air cooler", SearchFloorUsd = 8,
                Variants = new[] { ("", "CPU cooler", 131486, 220) } },
        new() { Id = "aio", Name = "AIO liquid cooler", SearchFloorUsd = 18,
                Variants = new[]
                {
                    ("240", "240mm (AIO,liquid,water)", 131503, 250),
                    ("280", "280mm (AIO,liquid,water)", 131503, 280),
                    ("360", "360mm (AIO,liquid,water)", 131503, 320),
                } },
    };

    public static readonly CaseTypeDef[] CaseTypes =
    {
        new() { Id = "atx", Name = "ATX case (glass side panel)", SearchQuery = "ATX mid tower",
                SearchFloorUsd = 15, FitsBoards = new[] { "ATX", "mATX", "ITX" }, SidePanel = "glass" },
        new() { Id = "matx", Name = "mATX case (glass side panel)", SearchQuery = "micro ATX",
                SearchFloorUsd = 12, FitsBoards = new[] { "mATX", "ITX" }, SidePanel = "glass" },
        // v7.2: the sheet-metal cases the owner asked to keep separate from the
        // decorative tempered-glass ones. The old negated query ("ATX mid tower
        // -glass -tempered -window") returned ZERO results on live eBay scans
        // (target_stats: 10 scans, 0 changes) - negating three words that appear
        // in most case titles emptied the search. Both series now run the SAME
        // query and the local parser routes each listing: explicit solid/steel/
        // no-window wording -> the -solid series, glass or unstated -> the base
        // series. One extra search per form factor buys a section that fills.
        // v7.5: the web-store scraper splits by the store's own product
        // specification ("Side Panel Window: No"), so this section fills even
        // when a plain case's title says nothing about its panels.
        new() { Id = "atx-solid", Name = "ATX case (no window)",
                SearchQuery = "ATX mid tower",
                SearchFloorUsd = 12, FitsBoards = new[] { "ATX", "mATX", "ITX" }, SidePanel = "solid" },
        new() { Id = "matx-solid", Name = "mATX case (no window)",
                SearchQuery = "micro ATX",
                SearchFloorUsd = 10, FitsBoards = new[] { "mATX", "ITX" }, SidePanel = "solid" },
        // v7.6: Mini-ITX cases are their own series. v6 read the first board
        // word in a title and filed every ITX case under mATX, so the mATX
        // price history held 4-litre ITX shells. Both ITX series share one
        // search; the listing's own wording on the side panel routes it.
        new() { Id = "itx", Name = "ITX case (glass side panel)", SearchQuery = "Mini ITX case",
                SearchFloorUsd = 10, FitsBoards = new[] { "ITX" }, SidePanel = "glass" },
        new() { Id = "itx-solid", Name = "ITX case (no window)", SearchQuery = "Mini ITX case",
                SearchFloorUsd = 8, FitsBoards = new[] { "ITX" }, SidePanel = "solid" },
    };

    public static readonly ChargerTypeDef[] ChargerTypes =
    {
        new() { Id = "laptop-charger", Name = "Laptop charger",
                Wattages = new[] { 65, 90, 120, 150, 170, 180, 230, 280, 330 },
                SearchFloorsUsd = new[] { 6, 8, 10, 12, 14, 15, 20, 25, 30 } },
    };

    public static readonly PsuTypeDef[] PsuTypes =
    {
        new() { Id = "atx-psu", Name = "ATX PSU",
                // Common wattages only (user spec): the market's standard steps.
                Wattages = new[] { 400, 450, 500, 550, 600, 650, 750, 850, 1000, 1200 },
                SearchFloorsUsd = new[] { 10, 12, 14, 16, 18, 20, 25, 30, 40, 55 } },
    };

    /// <summary>Motherboards: one series per socket. x79/x99 include NEW
    /// condition ids (owner spec: "take new listings for the x79 and x99
    /// boards, as those are much more common").
    /// v4.0: LGA 1151 is TWO series - v1 (6th/7th gen, 100/200-series chipsets)
    /// and v2 (8th/9th gen, 300-series) - the build wizard's critical generation
    /// split. Both share the socket-name query "LGA 1151 motherboard" (the
    /// established per-socket pattern, immune to chipset-token keyword
    /// quirks); the generation is ROUTED locally by the MoboParser's chipset
    /// tokens - a title naming H110M routes to v1, one naming Z390 routes to
    /// v2, and a bare "LGA 1151" with no chipset names no generation and is
    /// rejected rather than attributed to either (filter doctrine layer 4:
    /// route look-alikes, reject only what belongs to none).</summary>
    public static readonly MoboTypeDef[] MoboTypes =
    {
        new() { Id = "motherboard", Name = "Motherboard",
                Sockets = new[]
                {
                    ("LGA 1155", "LGA 1155 motherboard", false),
                    ("LGA 1150", "LGA 1150 motherboard", false),
                    ("LGA 1151 v1", "LGA 1151 motherboard", false),
                    ("LGA 1151 v2", "LGA 1151 motherboard", false),
                    ("LGA 1200", "LGA 1200 motherboard", false),
                    ("LGA 1700", "LGA 1700 motherboard", false),
                    ("LGA 1851", "LGA 1851 motherboard", false),
                    ("LGA 2011", "X79 motherboard", true),
                    ("LGA 2011-3", "X99 motherboard", true),
                    ("LGA 3647", "LGA 3647 motherboard", false),
                    ("AM4", "AM4 motherboard", false),
                    ("AM5", "AM5 motherboard", false),
                    ("sTR4", "X399 motherboard", false),
                },
                SearchFloorsUsd = new[] { 28, 28, 28, 30, 35, 45, 60, 50, 55, 90, 35, 60, 70 } },
    };

    /// <summary>The paste syringe sizes (grams) the paste grid is split by -
    /// the main metric the owner asked for. 0 is the "size not stated" row,
    /// listed after the real buckets.</summary>
    public static readonly int[] PasteGrams = { 1, 2, 4, 8, 15, 30, 60 };

    /// <summary>The W/mK tiers the paste grid is split by - the second
    /// dimension. basic covers the owner's ~2 W/mK paste; liquid metal
    /// covers 30 W/mK and up (Conductonaut and friends).</summary>
    public static readonly string[] PasteTiers = { "basic", "low", "standard", "high", "liquid-metal", "unrated" };

    public static readonly IReadOnlyList<PartSeries> All = Build();

    /// <summary>One scan group per (RAM family x capacity chunk) - v5.0's
    /// cross-routing scan unit.</summary>
    public static readonly IReadOnlyList<RamScanGroup> RamGroups = BuildRamGroups();

    /// <summary>One scan group per (drive type x capacity) - the v3.2 drive scan
    /// unit (one search per capacity, attributed per NVMe generation).</summary>
    public static readonly IReadOnlyList<DriveScanGroup> DriveGroups = BuildDriveGroups();

    // ---------------- eBay-side search specs (v3.0) ----------------

    /// <summary>The eBay-side search for a RAM scan group: category-restricted,
    /// junk-token-excluded, floored.</summary>
    public static EbayClient.SearchSpec SpecFor(RamScanGroup g)
    {
        var t = RamType(g.TypeId);
        // v5.1: the item aspect is the authoritative form-factor gate. A title-only
        // gate cannot catch a laptop pull with no laptop word; eBay's Form Factor
        // aspect can. Reg ECC families are left unfiltered (server pulls use DIMM and
        // RDIMM wording that does not map cleanly onto the aspect).
        var aspect = t is { RegisteredEcc: false }
            ? $"categoryId:{EbayCategory.Ram},Form Factor:{{{(t.LaptopDimm ? "SO-DIMM" : "DIMM")}}}"
            : null;
        return new EbayClient.SearchSpec
        {
            Query = EbayCategory.Query(g.SearchQuery, EbayCategory.RamTitleExclusions),
            CategoryIds = new[] { EbayCategory.Ram },
            PriceMinUsd = g.SearchFloorUsd,
            AspectFilter = aspect,
        };
    }

    /// <summary>The eBay-side search for a DRIVE scan group (v3.2): one search per
    /// (type x capacity) - HDD keeps its own category/exclusion set, everything
    /// else rides the SSD category. The group's results are attributed per NVMe
    /// generation locally, so the gen split adds no searches.</summary>
    public static EbayClient.SearchSpec SpecFor(DriveScanGroup g)
    {
        var isHdd = g.TypeId == "hdd";
        return new EbayClient.SearchSpec
        {
            Query = EbayCategory.Query(g.SearchQuery,
                isHdd ? EbayCategory.HddTitleExclusions : EbayCategory.SsdTitleExclusions),
            CategoryIds = new[] { isHdd ? EbayCategory.Hdd : EbayCategory.Ssd },
            PriceMinUsd = g.SearchFloorUsd,
        };
    }

    /// <summary>v7.2: every eBay search for a drive scan group. The base query
    /// ("1TB NVMe SSD") is sorted by price and its first 100 results are almost
    /// all Gen3 OEM pulls, so Gen4/Gen5 listings never reached the local gen
    /// router and the Gen5 series stayed empty (owner report). The gen-specific
    /// queries run after the base one and are deduped by item id; their results
    /// route to the generation series exactly like the base results. Only NVMe
    /// groups pay the extra calls.</summary>
    public static IReadOnlyList<EbayClient.SearchSpec> SpecsFor(DriveScanGroup g)
    {
        var specs = new List<EbayClient.SearchSpec> { SpecFor(g) };
        if (g.TypeId != "nvme") return specs;
        foreach (var (gen, word) in new[] { (4, "Gen4"), (5, "Gen5") })
        {
            specs.Add(new EbayClient.SearchSpec
            {
                Query = EbayCategory.Query($"{word} NVMe SSD {g.CapacityLabel}",
                    EbayCategory.SsdTitleExclusions),
                CategoryIds = new[] { EbayCategory.Ssd },
                PriceMinUsd = g.SearchFloorUsd,
            });
            specs.Add(new EbayClient.SearchSpec
            {
                Query = EbayCategory.Query($"PCIe {gen}.0 NVMe SSD {g.CapacityLabel}",
                    EbayCategory.SsdTitleExclusions),
                CategoryIds = new[] { EbayCategory.Ssd },
                PriceMinUsd = g.SearchFloorUsd,
            });
        }
        return specs;
    }

    /// <summary>The eBay-side search for a non-RAM part series (drive/PSU/board):
    /// category-restricted, junk-token-excluded, floored; x79/x99 boards add
    /// NEW condition listings. Multi-query series (PSU brand chunks) return the
    /// FIRST query here - the scan driver iterates SpecsFor for all of them.</summary>
    public static EbayClient.SearchSpec SpecFor(PartSeries s) => SpecsFor(s)[0];

    /// <summary>Every eBay-side search for a non-RAM part series (v3.0.1): PSU
    /// series carry one query per brand chunk (12 + 10 brands - a single
    /// 22-brand OR group is rejected by eBay with error 12023, live-verified
    /// 2026-12-03), every other series exactly one. Item ids are deduped
    /// across queries by the scan driver, so chunks never double-count.</summary>
    public static IReadOnlyList<EbayClient.SearchSpec> SpecsFor(PartSeries s)
    {
        var queries = s.SearchQueries is { Length: > 0 } ? s.SearchQueries : new[] { s.SearchQuery };
        var exclusions = s.Kind switch
        {
            PartKind.Drive => DriveType(s.TypeId)?.Id == "hdd"
                ? EbayCategory.HddTitleExclusions : EbayCategory.SsdTitleExclusions,
            PartKind.Psu => EbayCategory.PsuTitleExclusions,
            PartKind.Motherboard => EbayCategory.MoboTitleExclusions,
            PartKind.Cooler => EbayCategory.CoolerTitleExclusions,
            PartKind.Case => EbayCategory.CaseTitleExclusions,
            PartKind.Monitor => EbayCategory.MonitorTitleExclusions,
            PartKind.Laptop => EbayCategory.LaptopTitleExclusions,
            PartKind.Charger => EbayCategory.ChargerTitleExclusions,
            _ => Array.Empty<string>(),
        };
        var category = s.Kind switch
        {
            PartKind.Drive => DriveType(s.TypeId)?.Id == "hdd" ? EbayCategory.Hdd : EbayCategory.Ssd,
            PartKind.Psu => EbayCategory.Psu,
            PartKind.Motherboard => EbayCategory.Motherboard,
            PartKind.Cooler => CoolerCategoryOf(s),
            PartKind.Case => EbayCategory.ComputerCase,
            PartKind.Monitor => MonitorTypeDef.Category,
            PartKind.Laptop => EbayCategory.Laptop,
            PartKind.Charger => EbayCategory.LaptopCharger,
            PartKind.Accessory => s.TypeId.StartsWith("fan", StringComparison.Ordinal) ? 573 : 31,
            _ => 0,
        };
        var conditionIds = s.Kind switch
        {
            PartKind.Motherboard when IncludesNewCondition(s.TypeId, s.CapacityLabel) => EbayCategory.UsedAndNewConditionIds,
            // v6.0: the cooler market is overwhelmingly NEW listings; cases and monitors
            // have a real used market too. v6.3: chargers are mostly new-old-stock /
            // new compatibles - include NEW or the charger scan is mostly empty.
            PartKind.Cooler or PartKind.Case or PartKind.Charger or PartKind.Accessory => EbayCategory.UsedAndNewConditionIds,
            _ => null,
        };
        return queries.Select(q => new EbayClient.SearchSpec
        {
            Query = EbayCategory.Query(q, exclusions),
            CategoryIds = category > 0 ? new[] { category } : null,
            ConditionIds = conditionIds,
            PriceMinUsd = s.SearchFloorUsd,
        }).ToList();
    }

    /// <summary>The cooler series' eBay category: air coolers live in CPU Fans &
    /// Heat Sinks (131486), AIOs in Water Cooling (131503) - live-verified
    /// 2026-12-05 (scripts/probe_categories.py).</summary>
    public static int CoolerCategoryOf(PartSeries s) =>
        s.TypeId == "aio" ? 131503 : 131486;

    /// <summary>True when the socket's searches include NEW condition boards.</summary>
    private static bool IncludesNewCondition(string typeId, string socket) =>
        MoboType(typeId)?.Sockets.Any(t => t.socket == socket && t.includeNew) == true;

    /// <summary>The eBay-side search for a GPU model: category-restricted to
    /// Graphics/Video Cards (receivers, LEGO sets and PC2-6400 RAM never return),
    /// with the unambiguous damage/accessory token exclusions.</summary>
    public static EbayClient.SearchSpec SpecFor(GpuModel model) => new()
    {
        Query = EbayCategory.Query(model.SearchQuery, EbayCategory.GpuTitleExclusions),
        CategoryIds = new[] { EbayCategory.Gpu },
        PriceMinUsd = model.ApiPriceFloor,
    };

    /// <summary>The eBay-side search for a CPU model: category-restricted and
    /// junk-token-excluded (the pick-list/lot logic stays local). Floor is the
    /// historical one (max of $10 and PassMark/900).</summary>
    public static EbayClient.SearchSpec SpecFor(CpuModel cpu) => new()
    {
        Query = EbayCategory.Query(cpu.SearchQuery, EbayCategory.CpuTitleExclusions),
        CategoryIds = new[] { EbayCategory.Cpu },
        PriceMinUsd = Math.Max(10, cpu.PassmarkMulti / 900),
    };

    public static IEnumerable<PartSeries> RamSeries => All.Where(s => s.Kind == PartKind.Ram);
    public static IEnumerable<PartSeries> DriveSeries => All.Where(s => s.Kind == PartKind.Drive);
    public static IEnumerable<PartSeries> PsuSeries => All.Where(s => s.Kind == PartKind.Psu);
    public static IEnumerable<PartSeries> MotherboardSeries => All.Where(s => s.Kind == PartKind.Motherboard);
    public static IEnumerable<PartSeries> CoolerSeries => All.Where(s => s.Kind == PartKind.Cooler);
    public static IEnumerable<PartSeries> CaseSeries => All.Where(s => s.Kind == PartKind.Case);
    public static IEnumerable<PartSeries> MonitorSeries => All.Where(s => s.Kind == PartKind.Monitor);
    public static IEnumerable<PartSeries> LaptopSeries => All.Where(s => s.Kind == PartKind.Laptop);
    public static IEnumerable<PartSeries> ChargerSeries => All.Where(s => s.Kind == PartKind.Charger);
    /// <summary>v7.4: Wi-Fi adapters and case fans - the local-store "bits and
    /// bobs" the owner asked for. One series per shape so the list page can
    /// filter them and the wizard can later add them as slots.</summary>
    public static IEnumerable<PartSeries> AccessorySeries => All.Where(s => s.Kind == PartKind.Accessory);

    /// <summary>The family an accessory series belongs to, for the Small parts
    /// page's category picker: Wi-Fi, fans, thermal paste, zip ties, cable
    /// extensions, RAM heatsinks, ARGB controllers. New accessory series fall into
    /// one of these buckets automatically by their TypeId prefix.</summary>
    public static string AccessoryFamily(PartSeries s) => s.TypeId switch
    {
        "wifi-usb" or "wifi-pcie" => "Wi-Fi",
        "fan-120" or "fan-140" or "fan-120-argb" or "fan-140-argb" => "Fans",
        "argb-controller" => "ARGB controllers",
        "zip-ties" => "Zip ties",
        "cable-ext" or "cable-ext-argb" => "Cable extensions",
        "ram-heatsink" or "ram-heatsink-argb" => "RAM heatsinks",
        _ when s.TypeId.StartsWith("paste-", StringComparison.Ordinal) => "Thermal paste",
        _ => "Other",
    };

    public static PartSeries? Find(string id) => All.FirstOrDefault(s => s.Id == id);

    public static RamTypeDef? RamType(string typeId) => RamTypes.FirstOrDefault(t => t.Id == typeId);
    public static CoolerTypeDef? CoolerType(string typeId) => CoolerTypes.FirstOrDefault(t => t.Id == typeId);
    public static CaseTypeDef? CaseType(string typeId) => CaseTypes.FirstOrDefault(t => t.Id == typeId);
    public static ChargerTypeDef? ChargerType(string typeId) => ChargerTypes.FirstOrDefault(t => t.Id == typeId);
    public static DriveTypeDef? DriveType(string typeId) => DriveTypes.FirstOrDefault(t => t.Id == typeId);
    public static PsuTypeDef? PsuType(string typeId) => PsuTypes.FirstOrDefault(t => t.Id == typeId);
    public static MoboTypeDef? MoboType(string typeId) => MoboTypes.FirstOrDefault(t => t.Id == typeId);

    /// <summary>RAM capacity bucket match with ~7% tolerance, so 480/500/512GB
    /// listings land in the nearest tracked total and a 2x16GB kit (32GB) never
    /// misses its bucket.</summary>
    public static bool RamCapacityMatches(int bucketGb, double parsedGb) =>
        parsedGb >= bucketGb * 0.93 && parsedGb <= bucketGb * 1.07;

    private static List<PartSeries> Build()
    {
        var list = new List<PartSeries>();
        // v5.0 RAM: one series per (family x TOTAL capacity) - "DDR4 32GB". Kit
        // composition and speed are listing attributes, never series dimensions.
        foreach (var t in RamTypes)
        foreach (var total in t.TotalGb)
            {
                list.Add(new PartSeries
                {
                    Id = $"ram-{t.Id}-{total}gb",
                    Kind = PartKind.Ram,
                    TypeId = t.Id,
                    TypeName = t.Name,
                    CapacityGb = total,
                    CapacityLabel = $"{total}GB",
                    Name = $"{t.Name} {total}GB",
                    SearchQuery = t.QueryFor(total),
                    SearchFloorUsd = t.SearchFloorUsd,
                });
            }
        foreach (var t in DriveTypes)
            for (int i = 0; i < t.CapacitiesGb.Length; i++)
            {
                // v3.2: gen-dimensioned types (NVMe) build one series per
                // (generation x capacity) - "drv-nvme4-1tb" - sharing the capacity's
                // single search; plain types keep one series per capacity as before.
                var gens = t.Gens is { Length: > 0 } ? t.Gens : new[] { 0 };
                foreach (var gen in gens)
                    list.Add(new PartSeries
                    {
                        // Gen-dimensioned types: "drv-nvme4-1tb"; plain types keep
                        // "drv-{typeId}-{cap}" (GenToken(0) must NOT leak a "nvme"
                        // prefix into the HDD/SATA ids - that collision was the
                        // first test run's failure).
                        Id = gen > 0
                            ? $"drv-{DriveGenExtensions.GenToken(gen)}-{t.CapacityLabels[i].ToLowerInvariant()}"
                            : $"drv-{t.Id}-{t.CapacityLabels[i].ToLowerInvariant()}",
                        Kind = PartKind.Drive,
                        TypeId = t.Id,
                        TypeName = t.Name,
                        CapacityGb = t.CapacitiesGb[i],
                        CapacityLabel = t.CapacityLabels[i],
                        Gen = gen,
                        Name = gen > 0 ? $"{t.Name} Gen{gen} {t.CapacityLabels[i]}" : $"{t.Name} {t.CapacityLabels[i]}",
                        SearchQuery = t.QueryFor(t.CapacityLabels[i]),
                        SearchFloorUsd = t.SearchFloorsUsd.Length == t.CapacitiesGb.Length ? t.SearchFloorsUsd[i] : 4,
                    });
            }
        foreach (var t in PsuTypes)
            for (int i = 0; i < t.Wattages.Length; i++)
            {
                // PSU: one query per brand chunk (12 + 10 - a single 22-brand OR
                // group is rejected by eBay with error 12023; see PsuBrandChunks).
                var queries = t.QueriesFor(t.Wattages[i]);
                list.Add(new PartSeries
                {
                    Id = $"psu-{t.Wattages[i]}w",
                    Kind = PartKind.Psu,
                    TypeId = t.Id,
                    TypeName = t.Name,
                    WattageW = t.Wattages[i],
                    CapacityLabel = $"{t.Wattages[i]}W",
                    Name = $"PSU {t.Wattages[i]}W",
                    SearchQuery = queries[0],
                    SearchQueries = queries,
                    SearchFloorUsd = t.SearchFloorsUsd.Length == t.Wattages.Length ? t.SearchFloorsUsd[i] : 10,
                });
            }
        foreach (var t in MoboTypes)
            for (int i = 0; i < t.Sockets.Length; i++)
                list.Add(new PartSeries
                {
                    Id = $"mobo-{t.Sockets[i].socket.ToLowerInvariant().Replace(" ", "-").Replace("(", "").Replace(")", "")}",
                    Kind = PartKind.Motherboard,
                    TypeId = t.Id,
                    TypeName = t.Name,
                    CapacityLabel = t.Sockets[i].socket,
                    Name = $"{t.Sockets[i].socket} board",
                    SearchQuery = t.Sockets[i].query,
                    SearchFloorUsd = t.SearchFloorsUsd.Length == t.Sockets.Length ? t.SearchFloorsUsd[i] : 28,
                });

        // v6.0: coolers - one series per class (air / AIO size); sockets, TDP and
        // ARGB are listing attributes.
        foreach (var t in CoolerTypes)
            foreach (var (suffix, query, _, _) in t.Variants)
                list.Add(new PartSeries
                {
                    Id = suffix.Length == 0 ? $"cooler-{t.Id}" : $"cooler-{t.Id}-{suffix}",
                    Kind = PartKind.Cooler, TypeId = t.Id, TypeName = t.Name,
                    CapacityLabel = suffix.Length == 0 ? "Air" : $"{suffix}mm AIO",
                    Name = suffix.Length == 0 ? $"{t.Name}" : $"AIO liquid cooler {suffix}mm",
                    SearchQuery = query, SearchFloorUsd = t.SearchFloorUsd,
                });

        // v6.0: cases - one series per form factor; bays/glass/fans are listing attributes.
        foreach (var t in CaseTypes)
            list.Add(new PartSeries
            {
                Id = $"case-{t.Id}", Kind = PartKind.Case, TypeId = t.Id, TypeName = t.Name,
                CapacityLabel = t.SidePanel == "solid"
                    ? $"{t.Id.Replace("-solid", "").ToUpperInvariant()} solid"
                    : t.Id.ToUpperInvariant(),
                Name = t.Name,
                SearchQuery = t.SearchQuery, SearchFloorUsd = t.SearchFloorUsd,
            });

        // v6.1: monitors - one series per (size band x resolution x panel family);
        // the refresh rate, panel type, stand state and dead-pixel note are listing
        // attributes. v6.0's flat $40 floor let $30 speaker/stand/board listings
        // through; the floor scales with the panel class. v6.3 lowers the floors:
        // the accessory junk is rejected locally now, and the old $35 floor was
        // hiding the cheapest working 24" panels.
        // v7.4: local-store accessories (Wi-Fi adapters and case fans).
        list.Add(new PartSeries
        {
            Id = "wifi-usb", Kind = PartKind.Accessory, TypeId = "wifi-usb",
            TypeName = "USB Wi-Fi adapter", Name = "USB Wi-Fi adapter",
            SearchQuery = "USB WiFi adapter", SearchFloorUsd = 8,
        });
        list.Add(new PartSeries
        {
            Id = "wifi-pcie", Kind = PartKind.Accessory, TypeId = "wifi-pcie",
            TypeName = "PCIe Wi-Fi adapter", Name = "PCIe Wi-Fi adapter",
            SearchQuery = "PCIe WiFi adapter", SearchFloorUsd = 10,
        });
        list.Add(new PartSeries
        {
            Id = "fan-120", Kind = PartKind.Accessory, TypeId = "fan-120",
            TypeName = "120mm case fan", Name = "120mm case fan",
            SearchQuery = "120mm case fan", SearchFloorUsd = 3,
        });
        list.Add(new PartSeries
        {
            Id = "fan-140", Kind = PartKind.Accessory, TypeId = "fan-140",
            TypeName = "140mm case fan", Name = "140mm case fan",
            SearchQuery = "140mm case fan", SearchFloorUsd = 4,
        });
        // v7.5: the AliExpress accessories the owner asked for. Every product
        // that exists with and without addressable lighting gets two series and
        // two searches (fans, PSU cable extensions, RAM heatsinks); the plain
        // series also takes 12 V RGB, which is not addressable. Thermal paste is
        // split by thermal conductivity (W/mK) as stated in the title. These
        // series are filled by the web-store scraper only - eBay scanning skips
        // accessories (v7.4.4).
        list.Add(Accessory("fan-120-argb", "120mm ARGB case fan", "120mm ARGB fan", 4));
        list.Add(Accessory("fan-140-argb", "140mm ARGB case fan", "140mm ARGB fan", 5));
        list.Add(Accessory("argb-controller", "ARGB controller with remote", "ARGB controller with remote", 5));
        // v7.5.0 follow-up: the owner asked for paste in grams as the main
        // metric, with the W/mK tier as the second dimension (still its own
        // filterable row, still directly searched). The grid covers their
        // ~2 W/mK daily driver too. Listings without a stated size get their
        // own "size not stated" row rather than a guessed bucket.
        foreach (var g in PasteGrams)
            foreach (var t in PasteTiers)
                list.Add(Accessory($"paste-{g}g-{t}", $"Thermal paste {g} g ({PasteTierName(t)})",
                    "thermal paste", PasteFloor(g, t)));
        foreach (var t in PasteTiers)
            list.Add(Accessory($"paste-0g-{t}", $"Thermal paste, size not stated ({PasteTierName(t)})",
                "thermal paste", PasteFloor(0, t)));
        list.Add(Accessory("zip-ties", "Zip ties", "zip ties", 1));
        list.Add(Accessory("cable-ext", "Sleeved PSU cable extension", "sleeved cable extension kit", 5));
        list.Add(Accessory("cable-ext-argb", "ARGB PSU cable extension", "ARGB cable extension", 8));
        list.Add(Accessory("ram-heatsink", "RAM heatsink", "RAM heatsink DDR5", 3));
        list.Add(Accessory("ram-heatsink-argb", "ARGB RAM heatsink", "ARGB RAM heatsink", 5));

        foreach (var (inches, sizeLabel) in MonitorTypeDef.Sizes)
            foreach (var res in MonitorTypeDef.Resolutions)
            {
                var floor = res == "1080p" ? 22 : res == "1440p" ? 32 : 45;
                list.Add(new PartSeries
                {
                    Id = $"mon-{inches}-{res.ToLowerInvariant()}",
                    Kind = PartKind.Monitor, TypeId = "monitor", TypeName = "Monitor",
                    CapacityLabel = $"{sizeLabel} {res}",
                    Name = $"{inches}\" {res} monitor",
                    SearchQuery = MonitorTypeDef.QueryFor(inches, res), SearchFloorUsd = floor,
                });
                // v6.3: minor-defect panels are their own series - the owner's
                // "partial defect ones are mixed in with the regular ones" report.
                list.Add(new PartSeries
                {
                    Id = $"mon-{inches}-{res.ToLowerInvariant()}-defect",
                    Kind = PartKind.Monitor, TypeId = "monitor", TypeName = "Monitor (minor defect)",
                    CapacityLabel = $"{sizeLabel} {res} defect",
                    Name = $"{inches}\" {res} monitor (minor defect)",
                    SearchQuery = MonitorTypeDef.DefectQueryFor(inches, res),
                    SearchFloorUsd = Math.Max(12, floor - 10),
                });
                if (res is "1440p" or "4K")
                    list.Add(new PartSeries
                    {
                        Id = $"mon-{inches}-{res.ToLowerInvariant()}-oled",
                        Kind = PartKind.Monitor, TypeId = "monitor", TypeName = "OLED monitor",
                        CapacityLabel = $"{sizeLabel} {res} OLED",
                        Name = $"{inches}\" {res} OLED",
                        SearchQuery = $"{inches} inch {res} OLED", SearchFloorUsd = 100,
                    });
            }

        // v6.3: laptop chargers - one series per wattage; connector and brand
        // are listing attributes. This is the separate market the laptop rows
        // point at when a machine ships without its brick.
        foreach (var t in ChargerTypes)
            for (int i = 0; i < t.Wattages.Length; i++)
                list.Add(new PartSeries
                {
                    Id = $"charger-{t.Wattages[i]}w",
                    Kind = PartKind.Charger, TypeId = t.Id, TypeName = t.Name,
                    CapacityLabel = $"{t.Wattages[i]}W", WattageW = t.Wattages[i],
                    Name = $"Laptop charger {t.Wattages[i]}W",
                    SearchQuery = t.QueryFor(t.Wattages[i]),
                    SearchFloorUsd = t.SearchFloorsUsd.Length == t.Wattages.Length ? t.SearchFloorsUsd[i] : 8,
                });
        return list;
    }

    /// <summary>A web-store accessory series: the series id doubles as the type id.</summary>
    private static PartSeries Accessory(string id, string name, string query, int floor) => new()
    {
        Id = id, Kind = PartKind.Accessory, TypeId = id, TypeName = name, Name = name,
        SearchQuery = query, SearchFloorUsd = floor,
    };

    /// <summary>Row label for a W/mK tier, shown in the accessory list.</summary>
    public static string PasteTierName(string tier) => tier switch
    {
        "basic" => "under 3 W/mK",
        "low" => "3 to 8 W/mK",
        "standard" => "8 to 12 W/mK",
        "high" => "12 to 30 W/mK",
        "liquid-metal" => "liquid metal, 30 W/mK and up",
        _ => "W/mK not stated",
    };

    /// <summary>Search floor for one paste row: pricier per row as the paste
    /// gets bigger and the tier more exotic (liquid metal starts at $4).</summary>
    private static int PasteFloor(int grams, string tier) =>
        (tier == "liquid-metal" ? 4 : 2) + (grams is 30 or 60 ? 1 : 0);

    /// <summary>RAM scan groups: one per (family x capacity chunk). Every group
    /// carries ALL of the family's series, because a listing found by one chunk
    /// can belong to any of the family's capacities (cross-routing).</summary>
    private static List<RamScanGroup> BuildRamGroups()
    {
        var groups = new List<RamScanGroup>();
        foreach (var t in RamTypes)
        {
            var familySeries = All.Where(s => s.Kind == PartKind.Ram && s.TypeId == t.Id).ToList();
            for (int i = 0; i < t.SearchChunks.Length; i++)
            {
                var caps = t.SearchChunks[i];
                groups.Add(new RamScanGroup
                {
                    Id = $"ramgrp-{t.Id}-{(char)('a' + i)}",
                    TypeId = t.Id,
                    Name = $"{t.Name} {string.Join("/", caps)}GB",
                    Capacities = caps,
                    SearchQuery = t.QueryForChunk(caps),
                    SearchFloorUsd = t.SearchFloorUsd,
                    Series = familySeries,
                });
            }
            for (int i = 0; i < t.ExtraQueries.Length; i++)
            {
                var (query, name) = t.ExtraQueries[i];
                groups.Add(new RamScanGroup
                {
                    Id = $"ramgrp-{t.Id}-x{i + 1}",
                    TypeId = t.Id,
                    Name = $"{t.Name} {name}",
                    Capacities = Array.Empty<int>(),
                    SearchQuery = query,
                    SearchFloorUsd = t.SearchFloorUsd,
                    Series = familySeries,
                });
            }
        }
        return groups;
    }

    /// <summary>The GPU families the laptop scan searches (declared on
    /// <see cref="LaptopCatalog.GpuFamilies"/> to avoid a static-init cycle).</summary>
    public static readonly string[] LaptopGpuFamilies = LaptopCatalog.GpuFamilies;

    private static List<LaptopScanGroup> BuildLaptopGroups() =>
        LaptopGpuFamilies.Select(gpu => new LaptopScanGroup
        {
            Id = $"laptopgrp-{gpu.ToLowerInvariant().Replace(" ", "-").Replace(".", "")}",
            Gpu = gpu,
            Name = $"Gaming laptop {gpu}",
            // v6.3 (owner report: "our lowest laptop is 25% over a quick search"):
            // the category id 177 already means PC laptops, and requiring the
            // words "gaming laptop" threw away every Dell G15 / Omen / Ideapad
            // title that names the GPU but never says "gaming". The GPU token
            // alone (plus the category) is the honest search; accessories and
            // parts machines are rejected by the local filter.
            SearchQuery = gpu,
            SearchFloorUsd = 100,
            Series = LaptopCatalog.AllSeries,
        }).ToList();

    /// <summary>The eBay-side search for a laptop group: the laptop category, the
    /// accessory exclusions and a floor that skips the shells.</summary>
    public static EbayClient.SearchSpec SpecFor(LaptopScanGroup g) => new()
    {
        Query = EbayCategory.Query(g.SearchQuery, EbayCategory.LaptopTitleExclusions),
        CategoryIds = new[] { EbayCategory.Laptop },
        PriceMinUsd = g.SearchFloorUsd,
    };

    /// <summary>v6.0: the gaming-laptop scan groups (one per GPU family). Declared
    /// AFTER its dependencies - static initializers run in textual order.</summary>
    public static readonly IReadOnlyList<LaptopScanGroup> LaptopGroups = BuildLaptopGroups();

    /// <summary>Drive scan groups (v3.2): one per (drive type x capacity), carrying
    /// that capacity's generation series (NVMe) or its single plain series.
    /// ~22 groups total - the same search count as the pre-v3.2 per-series drive
    /// scans, so the gen split adds ZERO API calls.</summary>
    private static List<DriveScanGroup> BuildDriveGroups()
    {
        var groups = new List<DriveScanGroup>();
        foreach (var t in DriveTypes)
            for (int i = 0; i < t.CapacitiesGb.Length; i++)
                groups.Add(new DriveScanGroup
                {
                    Id = $"drvgrp-{t.Id}-{t.CapacityLabels[i].ToLowerInvariant()}",
                    TypeId = t.Id,
                    Name = $"{t.Name} {t.CapacityLabels[i]}",
                    CapacityLabel = t.CapacityLabels[i],
                    CapacityGb = t.CapacitiesGb[i],
                    SearchQuery = t.QueryFor(t.CapacityLabels[i]),
                    SearchFloorUsd = t.SearchFloorsUsd.Length == t.CapacitiesGb.Length ? t.SearchFloorsUsd[i] : 4,
                    Series = All.Where(s => s.Kind == PartKind.Drive && s.TypeId == t.Id && s.CapacityLabel == t.CapacityLabels[i]).ToList(),
                });
        return groups;
    }

    /// <summary>RAM per-stick match with a small tolerance, so a parsed 7.9GB stick still
    /// lands in the 8GB group and a 12GB stick (no such product) never matches one.</summary>
    public static bool RamPerStickMatches(int perStickGb, double parsedPerStickGb) =>
        parsedPerStickGb >= perStickGb * 0.97 && parsedPerStickGb <= perStickGb * 1.03;

    /// <summary>True when the RAM family is a Registered ECC section.</summary>
    public static bool IsRegEcc(PartSeries s) => s.Kind == PartKind.Ram && RamType(s.TypeId)?.RegisteredEcc == true;

    /// <summary>Drive capacity bucket match with ~7% tolerance, so 480/500/512GB all land
    /// in the "512GB" bucket and 960/1000/1024GB in "1TB".</summary>
    public static bool CapacityMatches(int bucketGb, double parsedGb) =>
        parsedGb >= bucketGb * 0.93 && parsedGb <= bucketGb * 1.07;

    /// <summary>Display conversion from the internal $/GB to $/TB (drives).</summary>
    public static double PerTb(double perGb) => perGb * 1000.0;
}

/// <summary>Known consumer SSD models whose PCIe generation is baked in, for titles
/// that name the model but never say "Gen4"/"PCIe 5.0". Only models whose generation
/// is public, fixed knowledge are listed. Everything NVMe without a gen token and
/// without a known model defaults to Gen3 (the cheap used pool is overwhelmingly
/// Gen3 OEM pulls). Explicit gen tokens in the title always win.</summary>
public static class DriveGenModels
{
    public static readonly (Regex rx, int gen)[] Table =
    {
        // ---- PCIe 5.0 ----
        (Rx(@"\bt700\b|\bt705\b"), 5),
        (Rx(@"9100\s*pro"), 5),
        (Rx(@"\bmp700\b"), 5),
        (Rx(@"\bsn8100\b"), 5),
        (Rx(@"legend\s*970"), 5),
        (Rx(@"rocket\s*5\b"), 5),
        (Rx(@"firecuda\s*540"), 5),
        (Rx(@"gen5\s*(?:12000|14000)"), 5),
        (Rx(@"crucial\s*t705"), 5),
        // ---- PCIe 4.0 ----
        (Rx(@"sn850x?\b|sn770\b|sn580\b|sn810\b|sn5000\b"), 4),
        (Rx(@"980\s*pro|990\s*(pro|evo)"), 4),
        (Rx(@"pm9a1|pm9b1"), 4),
        (Rx(@"p5\s*plus|t500|p310"), 4),
        (Rx(@"kc3000|fury\s*renegade"), 4),
        (Rx(@"\bnv2\b|\bnv3\b|snv2s"), 4),
        (Rx(@"mp600|mp44\b|mp44q"), 4),
        (Rx(@"firecuda\s*5[234]"), 4),
        (Rx(@"rocket\s*4\b"), 4),
        (Rx(@"nm790"), 4),
        (Rx(@"gammix\s*s70|s70\s*pro"), 4),
        (Rx(@"platinum\s*p41|\bp41\b"), 4),
        (Rx(@"990\s*evo\s*plus"), 4),
        // ---- PCIe 3.0 ----
        (Rx(@"950\s*pro|96[05]\b|97[05]\b"), 3),
        (Rx(@"980\b(?! pro)"), 3),
        (Rx(@"pm981a?|pm991"), 3),
        (Rx(@"sn550|sn570|sn730|sn520|sn500|sn350"), 3),
        (Rx(@"\bp1\b|\bp2\b|\bp3\b(?! plus)|p3\s*plus"), 3),
        (Rx(@"\bp5\b(?! plus)"), 3),
        (Rx(@"660p|760p|670p"), 3),
        (Rx(@"a2000|sx8200"), 3),
        (Rx(@"mp32\b|mp33\b|mp34\b"), 3),
        (Rx(@"\bbg3\b|\bbg4\b"), 3),
        (Rx(@"rc500"), 3),
        (Rx(@"xg[3456]\b"), 3),
        (Rx(@"ex9[02]0"), 3),
    };

    private static Regex Rx(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
}

/// <summary>Best-effort hard-drive age estimation (owner spec: "try to find the age
/// of the hard drives... don't focus too hard on that"). A small table of very
/// well-known HDD model families maps to their market era; anything unrecognized
/// gets no badge (never a guess). Coarse eras only - the exact manufacture year of
/// an individual unit is not derivable from a title.</summary>
public static class DriveModelEras
{
    /// <summary>(regex, era label) - era labels are deliberately coarse.</summary>
    public static readonly (Regex rx, string era)[] Table =
    {
        // WD Caviar Blue/Black/Green and their 2010s successors (WD30EZRX = 3.0TB:
        // the digit run is the capacity code, 2-4 chars)
        (Rx(@"\bwd\d{2,4}(?:aa|bx|ex|zx|akx|ears|aavs|faex|azrz|yzx|ezrx|efzx|efax|fzbx)\b"), "c.2010-2015"),
        (Rx(@"\bwd[0-9a-z]{6,9}blue\b|\bwd[0-9a-z]{6,9}black\b|\bwd[0-9a-z]{6,9}green\b"), "c.2015+"),
        // HGST / WD Ultrastar generations
        (Rx(@"\bhus7222\w*\b|\bhua72[23]\w*\b"), "c.2012-2016"),
        (Rx(@"\bhus726\w*\b|\bhUS726\w*\b|\bdc hc\d"), "c.2015-2018"),
        (Rx(@"\bwd[0-9a-z]*?efax\b|\bwd[0-9a-z]*?fzbx\b"), "c.2018+"),
        // Toshiba enterprise families
        (Rx(@"\bdt01aca\w*\b|\bmg0[0-9]aca\w*"), "c.2013-2017"),
        (Rx(@"\bmg08\w*\b|\bmg09\w*\b|\bmg10\w*\b"), "c.2019+"),
        // Seagate Barracuda / IronWolf / Exos
        (Rx(@"\bst\w*dm00[0-4]\b|\bst[0-9]{4}dx\b"), "c.2012-2018"),
        (Rx(@"\bironwolf\b|\bnas\b.*\bhdd\b"), "c.2017+"),
        (Rx(@"\bst\w*ne0\w*\b|\bexos\b|\bconstellation\b"), "c.2013-2019"),
        // Samsung spinpoint (pre-Seagate HGST merger era)
        (Rx(@"\bhd[0-9]{3}dj\b|\bspinpoint\b"), "c.2008-2013"),
    };

    /// <summary>The era badge for a title, or null when unrecognized.</summary>
    public static string? EraOf(string title)
    {
        foreach (var (rx, era) in Table)
            if (rx.IsMatch(title)) return era;
        return null;
    }

    private static Regex Rx(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
}
