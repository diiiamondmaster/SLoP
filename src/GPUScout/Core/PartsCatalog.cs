using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GPUScout.Core;

public enum PartKind { Ram, Drive, Psu, Motherboard }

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

    /// <summary>Used + used grades (7000 "for parts" never returns).</summary>
    public const string UsedConditionIds = "{3000|4000|5000|6000}";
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

/// <summary>The RAM scan unit: one search per (family x per-stick GB).
/// The group's query ("8GB DDR4 RAM") returns every kit built from 8GB sticks,
/// and the filter attributes each listing to one of the group's bucket series
/// ((sticks x speed-bucket) combinations). The fast bucket additionally gets
/// one OR-grouped speed search ("(3000,3200,3600,4000) 8GB DDR4 RAM").</summary>
public sealed class RamScanGroup
{
    public string Id { get; init; } = "";            // "ramgrp-ddr4-8gb"
    public string TypeId { get; init; } = "";        // "ddr4"
    public string Name { get; init; } = "";          // "DDR4 8GB/stick"
    public int PerStickGb { get; init; }
    public string SearchQuery { get; init; } = "";
    public int SearchFloorUsd { get; init; }
    /// <summary>Every (sticks x bucket) series built from this per-stick size, in
    /// catalog order.</summary>
    public IReadOnlyList<PartSeries> Series { get; init; } = Array.Empty<PartSeries>();
}

/// <summary>One speed-bucket gap search (v3.0): the premium bucket of a
/// (family x per-stick) group - ONE OR-grouped query over the family's fast
/// speeds with the base query, replacing the v2.4 per-exact-speed gap ladder
/// (~134 searches) with one per group (~26). Runs only while the group's fast
/// bucket has no recorded data and gives up after several fruitless tries.</summary>
public sealed class RamGapSearch
{
    /// <summary>Stable target id ("ramgap-ddr4-8gb-fast").</summary>
    public required string Id { get; init; }
    /// <summary>The (family x per-stick) group this gap belongs to.</summary>
    public required string BaseGroupId { get; init; }
    public required string TypeId { get; init; }
    public required int PerStickGb { get; init; }
    /// <summary>The bucket this search feeds ("fast").</summary>
    public required string BucketName { get; init; }
    public string Name { get; init; } = "";          // "DDR4 8GB/stick fast bucket"
    public string SearchQuery { get; init; } = "";
    public int SearchFloorUsd { get; init; }
}

/// <summary>A RAM family: per-stick capacities and kit stick counts define the
/// tracked series (crossed with the family's two SPEED BUCKETS), $/GB sanity
/// bounds are the scam floor.</summary>
public sealed class RamTypeDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Laptop (SO-DIMM) section - RAM routing only, not a separate pipeline.</summary>
    public bool LaptopDimm { get; init; }
    /// <summary>Registered ECC section: RDIMM / server pulls get their own series
    /// so they stop polluting the consumer buckets.</summary>
    public bool RegisteredEcc { get; init; }
    /// <summary>Per-stick capacities tracked for this family, GB.</summary>
    public int[] PerStickGb { get; init; } = Array.Empty<int>();
    /// <summary>Kit stick counts tracked (1 = single stick; laptops stop at 2).</summary>
    public int[] Sticks { get; init; } = Array.Empty<int>();
    /// <summary>Per-stick-capacity eBay price floors, same order as PerStickGb.</summary>
    public int[] SearchFloorsUsd { get; init; } = Array.Empty<int>();
    /// <summary>The family's speed ladder (parse snapping + the fast-bucket OR group).</summary>
    public int[] Speeds { get; init; } = Array.Empty<int>();
    /// <summary>v3.0: the standard/fast bucket boundary (MT/s) - the family's
    /// speeds at or above this are the "fast" bucket series, below it the
    /// "standard" pool the plain per-stick search already surfaces first.</summary>
    public int FastBucketMinMt { get; init; }
    public double MinPerGb { get; init; }
    public double MaxPerGb { get; init; }

    /// <summary>The DDR generation digit of a type id ("ddr4-sodimm" -> 4).</summary>
    private static int GenOf(string typeId) =>
        typeId.Contains("ddr5") ? 5 : typeId.Contains("ddr4") ? 4 : 3;

    /// <summary>One group search per per-stick size: a query naming the PER-STICK
    /// capacity returns every kit built from that stick size ("8GB DDR4 RAM"
    /// matches "16GB (2x8GB)" and bare "2x8GB" alike), so one search covers all
    /// kit counts and both speed buckets' base pool.</summary>
    public string QueryFor(int perStickGb) =>
        RegisteredEcc ? $"{perStickGb}GB DDR{GenOf(Id)} ECC Registered" :
        LaptopDimm ? $"{perStickGb}GB DDR{GenOf(Id)} SODIMM" : $"{perStickGb}GB DDR{GenOf(Id)} RAM";

    /// <summary>The fast-bucket OR-grouped gap query (v3.0): the price-sorted base
    /// search surfaces the cheap pool first, so the premium speeds need their own
    /// targeted query - one per group now, instead of one per speed.</summary>
    public string FastBucketQueryFor(int perStickGb)
    {
        var fastSpeeds = Speeds.Where(s => s >= FastBucketMinMt).Select(s => s.ToString()).ToArray();
        if (fastSpeeds.Length == 0) return QueryFor(perStickGb);
        return $"{EbayCategory.OrGroup(fastSpeeds)} {QueryFor(perStickGb)}";
    }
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

/// <summary>Baked-in catalog of tracked RAM, drive and PSU series.</summary>
public static class PartsCatalog
{
    /// <summary>RAM families. v3.0: series are (per-stick x sticks x speed-BUCKET) -
    /// "1 stick of 8GB" and "2x8GB kit" are separate entries, speed splits into
    /// the family's standard/fast buckets, and each entry reads like
    /// "DDR4 16GB (2x8) fast" with every listing showing its exact MT/s.</summary>
    public static readonly RamTypeDef[] RamTypes =
    {
        new() { Id = "ddr3", Name = "DDR3", PerStickGb = new[] { 4, 8, 16 },
                Sticks = new[] { 1, 2, 4, 8 },
                SearchFloorsUsd = new[] { 3, 5, 10 },
                Speeds = new[] { 1066, 1333, 1600, 1866, 2133 },
                FastBucketMinMt = 1866,
                MinPerGb = 0.15, MaxPerGb = 10.0 },
        new() { Id = "ddr4", Name = "DDR4", PerStickGb = new[] { 4, 8, 16, 32 },
                Sticks = new[] { 1, 2, 4, 8 },
                SearchFloorsUsd = new[] { 4, 6, 10, 20 },
                Speeds = new[] { 2133, 2400, 2666, 2933, 3000, 3200, 3600, 4000 },
                FastBucketMinMt = 3000,
                MinPerGb = 0.20, MaxPerGb = 12.0 },
        new() { Id = "ddr5", Name = "DDR5", PerStickGb = new[] { 8, 16, 24, 32, 48 },
                Sticks = new[] { 1, 2, 4 },
                SearchFloorsUsd = new[] { 15, 20, 28, 35, 55 },
                Speeds = new[] { 4800, 5200, 5600, 6000, 6400, 6800, 7200, 7600, 8000 },
                FastBucketMinMt = 6000,
                MinPerGb = 0.50, MaxPerGb = 25.0 },
        // Registered ECC sections: server pulls are cheap per GB and get their
        // own series so consumer buckets stay pure.
        new() { Id = "ddr3-reg", Name = "DDR3 Reg ECC", RegisteredEcc = true,
                PerStickGb = new[] { 4, 8, 16 }, Sticks = new[] { 1, 2, 4, 8 },
                SearchFloorsUsd = new[] { 3, 5, 12 },
                Speeds = new[] { 800, 1066, 1333, 1600, 1866 },
                FastBucketMinMt = 1600,
                MinPerGb = 0.12, MaxPerGb = 10.0 },
        new() { Id = "ddr4-reg", Name = "DDR4 Reg ECC", RegisteredEcc = true,
                PerStickGb = new[] { 8, 16, 32 }, Sticks = new[] { 1, 2, 4, 8 },
                SearchFloorsUsd = new[] { 7, 12, 25 },
                Speeds = new[] { 2133, 2400, 2666, 2933, 3200 },
                FastBucketMinMt = 3200,
                MinPerGb = 0.15, MaxPerGb = 12.0 },
        new() { Id = "ddr5-reg", Name = "DDR5 Reg ECC", RegisteredEcc = true,
                PerStickGb = new[] { 16, 32 }, Sticks = new[] { 1, 2, 4, 8 },
                SearchFloorsUsd = new[] { 20, 40 },
                Speeds = new[] { 4800, 5200, 5600, 6400 },
                FastBucketMinMt = 6400,
                MinPerGb = 0.50, MaxPerGb = 25.0 },
        // Laptop sections: SO-DIMMs only, routed by form-factor markers in the
        // title and (v3.0) OEM part-number patterns.
        new() { Id = "ddr4-sodimm", Name = "Laptop DDR4", LaptopDimm = true,
                PerStickGb = new[] { 4, 8, 16 }, Sticks = new[] { 1, 2 },
                SearchFloorsUsd = new[] { 4, 6, 12 },
                Speeds = new[] { 2133, 2400, 2666, 2933, 3200 },
                FastBucketMinMt = 3000,
                MinPerGb = 0.30, MaxPerGb = 15.0 },
        new() { Id = "ddr5-sodimm", Name = "Laptop DDR5", LaptopDimm = true,
                PerStickGb = new[] { 8, 16, 32 }, Sticks = new[] { 1, 2 },
                SearchFloorsUsd = new[] { 14, 22, 40 },
                Speeds = new[] { 4800, 5200, 5600, 6000, 6400 },
                FastBucketMinMt = 6000,
                MinPerGb = 0.60, MaxPerGb = 25.0 },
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

    public static readonly IReadOnlyList<PartSeries> All = Build();

    /// <summary>One scan group per (RAM family x per-stick GB).</summary>
    public static readonly IReadOnlyList<RamScanGroup> RamGroups = BuildRamGroups();

    /// <summary>One scan group per (drive type x capacity) - the v3.2 drive scan
    /// unit (one search per capacity, attributed per NVMe generation).</summary>
    public static readonly IReadOnlyList<DriveScanGroup> DriveGroups = BuildDriveGroups();

    /// <summary>Every fast-bucket gap search (v3.0): one per (family x per-stick)
    /// group - a single OR-grouped query over the family's fast speeds.</summary>
    public static readonly IReadOnlyList<RamGapSearch> RamGapSearches = BuildRamGapSearches();

    // ---------------- eBay-side search specs (v3.0) ----------------

    /// <summary>The eBay-side search for a RAM scan group: category-restricted,
    /// junk-token-excluded, floored.</summary>
    public static EbayClient.SearchSpec SpecFor(RamScanGroup g) => new()
    {
        Query = EbayCategory.Query(g.SearchQuery, EbayCategory.RamTitleExclusions),
        CategoryIds = new[] { EbayCategory.Ram },
        PriceMinUsd = g.SearchFloorUsd,
    };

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
            _ => Array.Empty<string>(),
        };
        var category = s.Kind switch
        {
            PartKind.Drive => DriveType(s.TypeId)?.Id == "hdd" ? EbayCategory.Hdd : EbayCategory.Ssd,
            PartKind.Psu => EbayCategory.Psu,
            PartKind.Motherboard => EbayCategory.Motherboard,
            _ => 0,
        };
        var conditionIds = s.Kind == PartKind.Motherboard && IncludesNewCondition(s.TypeId, s.CapacityLabel)
            ? EbayCategory.UsedAndNewConditionIds : null;
        return queries.Select(q => new EbayClient.SearchSpec
        {
            Query = EbayCategory.Query(q, exclusions),
            CategoryIds = category > 0 ? new[] { category } : null,
            ConditionIds = conditionIds,
            PriceMinUsd = s.SearchFloorUsd,
        }).ToList();
    }

    /// <summary>True when the socket's searches include NEW condition boards.</summary>
    private static bool IncludesNewCondition(string typeId, string socket) =>
        MoboType(typeId)?.Sockets.Any(t => t.socket == socket && t.includeNew) == true;

    /// <summary>The eBay-side search for a fast-bucket gap: the OR-grouped speed
    /// query over the same category/conditions/floor as its group.</summary>
    public static EbayClient.SearchSpec SpecFor(RamGapSearch gap) => new()
    {
        Query = EbayCategory.Query(gap.SearchQuery, EbayCategory.RamTitleExclusions),
        CategoryIds = new[] { EbayCategory.Ram },
        PriceMinUsd = gap.SearchFloorUsd,
    };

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

    public static PartSeries? Find(string id) => All.FirstOrDefault(s => s.Id == id);

    public static RamTypeDef? RamType(string typeId) => RamTypes.FirstOrDefault(t => t.Id == typeId);
    public static DriveTypeDef? DriveType(string typeId) => DriveTypes.FirstOrDefault(t => t.Id == typeId);
    public static PsuTypeDef? PsuType(string typeId) => PsuTypes.FirstOrDefault(t => t.Id == typeId);
    public static MoboTypeDef? MoboType(string typeId) => MoboTypes.FirstOrDefault(t => t.Id == typeId);

    /// <summary>RAM bucket for a parsed speed (v3.0): "fast" at/above the family's
    /// boundary, "std" below it.</summary>
    public static string BucketOfSpeed(string typeId, int speedMt)
    {
        var t = RamType(typeId);
        if (t == null) return "std";
        return speedMt >= t.FastBucketMinMt ? "fast" : "std";
    }

    private static List<PartSeries> Build()
    {
        var list = new List<PartSeries>();
        // v3.0 RAM: one series per (per-stick x sticks x bucket) - "DDR4 16GB (2x8)
        // fast" is its own series; the exact speed is a listing attribute now.
        foreach (var t in RamTypes)
        foreach (var perStick in t.PerStickGb)
        foreach (var sticks in t.Sticks)
        foreach (var bucket in new[] { "std", "fast" })
            {
                var capacity = perStick * sticks;
                var capLabel = sticks == 1 ? $"{capacity}GB (1x{perStick})" : $"{capacity}GB ({sticks}x{perStick})";
                list.Add(new PartSeries
                {
                    Id = $"ram-{t.Id}-{perStick}gbx{sticks}-{bucket}",
                    Kind = PartKind.Ram,
                    TypeId = t.Id,
                    TypeName = t.Name,
                    PerStickGb = perStick,
                    Sticks = sticks,
                    SpeedBucket = bucket,
                    CapacityGb = capacity,
                    CapacityLabel = capLabel,
                    Name = $"{t.Name} {capLabel}{(bucket == "fast" ? " fast" : "")}",
                    SearchQuery = t.QueryFor(perStick),
                    SearchFloorUsd = t.SearchFloorsUsd.Length == t.PerStickGb.Length
                        ? t.SearchFloorsUsd[Array.IndexOf(t.PerStickGb, perStick)] : 4,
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
        return list;
    }

    /// <summary>RAM scan groups: one per (family x per-stick GB), each carrying every
    /// (sticks x bucket) series built from that stick size. ~26 groups total.</summary>
    private static List<RamScanGroup> BuildRamGroups()
    {
        var groups = new List<RamScanGroup>();
        foreach (var t in RamTypes)
        for (int i = 0; i < t.PerStickGb.Length; i++)
        {
            var perStick = t.PerStickGb[i];
            groups.Add(new RamScanGroup
            {
                Id = $"ramgrp-{t.Id}-{perStick}gb",
                TypeId = t.Id,
                Name = $"{t.Name} {perStick}GB/stick",
                PerStickGb = perStick,
                SearchQuery = t.QueryFor(perStick),
                SearchFloorUsd = t.SearchFloorsUsd.Length == t.PerStickGb.Length ? t.SearchFloorsUsd[i] : 4,
                Series = All.Where(s => s.Kind == PartKind.Ram && s.TypeId == t.Id && s.PerStickGb == perStick).ToList(),
            });
        }
        return groups;
    }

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

    /// <summary>Fast-bucket gap searches (v3.0): one per (family x per-stick) group,
    /// OR-grouping every fast speed of the family into a single query.</summary>
    private static List<RamGapSearch> BuildRamGapSearches()
    {
        var gaps = new List<RamGapSearch>();
        foreach (var t in RamTypes)
        for (int i = 0; i < t.PerStickGb.Length; i++)
        {
            if (t.Speeds.All(s => s < t.FastBucketMinMt)) continue;   // no fast bucket in this family
            var perStick = t.PerStickGb[i];
            gaps.Add(new RamGapSearch
            {
                Id = $"ramgap-{t.Id}-{perStick}gb-fast",
                BaseGroupId = $"ramgrp-{t.Id}-{perStick}gb",
                TypeId = t.Id,
                PerStickGb = perStick,
                BucketName = "fast",
                Name = $"{t.Name} {perStick}GB/stick fast bucket",
                SearchQuery = t.FastBucketQueryFor(perStick),
                SearchFloorUsd = t.SearchFloorsUsd.Length == t.PerStickGb.Length ? t.SearchFloorsUsd[i] : 4,
            });
        }
        return gaps;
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
        // ---- PCIe 4.0 ----
        (Rx(@"sn850x?|sn770|sn580|sn810|sn5000"), 4),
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
