using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GPUScout.Core;

public enum PartKind { Ram, Drive, Psu, Motherboard }

/// <summary>One tracked non-GPU market series.
/// v2.2 RAM rework (user spec: "one entry for one type of ram - 1 stick of 8GB at
/// 1666MT/s is one entry, a set of 2 sticks is another"): a RAM series is now
/// (family x per-stick GB x stick count x speed) - every distinct kit
/// configuration is its own row with its own price history, so the list filters
/// (max sticks, capacity range, speed range) operate on series that actually differ.
/// The SCAN unit for RAM is coarser - one <see cref="RamScanGroup"/> per (family x
/// per-stick GB), because a search for "8GB DDR4 RAM" returns every kit made of
/// 8GB sticks (1x8, 2x8, 4x8, 8x8) and the parser attributes each listing to its
/// exact series. Drive series are (interface x capacity bucket), PSUs are wattage
/// buckets, motherboards one per socket.</summary>
public sealed class PartSeries
{
    public string Id { get; init; } = "";            // "ram-ddr4-8gbx2-3200", "drv-nvme4-1tb", "psu-650w"
    public PartKind Kind { get; init; }
    /// <summary>Type id: "ddr3", "ddr4", "ddr5", "ddr4-sodimm", "ddr5-sodimm",
    /// "hdd", "sata-ssd", "nvme3", "nvme4", "nvme5", "m2-sata", "atx-psu".</summary>
    public string TypeId { get; init; } = "";
    public string TypeName { get; init; } = "";      // "DDR4", "Laptop DDR4 (SO-DIMM)", "NVMe Gen4", "SATA HDD", "ATX PSU"
    /// <summary>RAM only: per-stick capacity in GB (8 for a 2x8GB kit).</summary>
    public int PerStickGb { get; init; }
    /// <summary>RAM only: stick count of the kit (1, 2, 4 or 8).</summary>
    public int Sticks { get; init; }
    /// <summary>RAM only: the series speed in MT/s.</summary>
    public int SpeedMt { get; init; }
    /// <summary>RAM: total kit capacity (per-stick x sticks); drives: bucket size.</summary>
    public int CapacityGb { get; init; }
    /// <summary>RAM: "2x8GB"; drives: "1TB"; PSU: "650W".</summary>
    public string CapacityLabel { get; init; } = "";
    /// <summary>PSU only: the wattage bucket.</summary>
    public int WattageW { get; init; }
    public string Name { get; init; } = "";          // "DDR4 2x8GB 3200", "SATA HDD 2TB", "PSU 650W"
    public string SearchQuery { get; init; } = "";
    /// <summary>eBay-side item-price floor for the search (skips the junk price band).</summary>
    public int SearchFloorUsd { get; init; }

    public bool IsRam => Kind == PartKind.Ram;
}

/// <summary>The RAM scan unit (v2.2): one search per (family x per-stick GB).
/// The group's query ("8GB DDR4 RAM") returns every kit built from 8GB sticks,
/// and the filter attributes each listing to one of the group's fine series
/// ((sticks x speed) combinations). This keeps the search count flat (~26 RAM
/// searches) while the tracked series count grows to every distinct kit.</summary>
public sealed class RamScanGroup
{
    public string Id { get; init; } = "";            // "ramgrp-ddr4-8gb"
    public string TypeId { get; init; } = "";        // "ddr4"
    public string Name { get; init; } = "";          // "DDR4 8GB/stick"
    public int PerStickGb { get; init; }
    public string SearchQuery { get; init; } = "";
    public int SearchFloorUsd { get; init; }
    /// <summary>Every (sticks x speed) series built from this per-stick size, in
    /// catalog order.</summary>
    public IReadOnlyList<PartSeries> Series { get; init; } = Array.Empty<PartSeries>();
}

/// <summary>One speed-gap search (v2.4, user report: "make sure that you are
/// searching for everything we have filters for - I am noticing a lot of missing
/// ram options"). The base per-stick sweep sorts by price, so premium speeds
/// (DDR4 3600/4000, DDR5 6400+) never appear in the paginated cheap pages and
/// their series stayed empty - blank options in the RAM list. A gap search is a
/// speed-TARGETED query over the same (family x per-stick) series set; it runs
/// only while that (per-stick x speed) combination has no data yet, so the extra
/// API spend decays to zero as the gaps fill.</summary>
public sealed class RamGapSearch
{
    /// <summary>Stable target id ("ramgap-ddr4-8gb-3200") - gets its own
    /// target_stats row so the yield accounting and the planner see it.</summary>
    public required string Id { get; init; }
    /// <summary>The (family x per-stick) group this gap belongs to.</summary>
    public required string BaseGroupId { get; init; }
    public required string TypeId { get; init; }
    public required int PerStickGb { get; init; }
    public required int SpeedMt { get; init; }
    public string Name { get; init; } = "";          // "DDR4 8GB/stick 3200"
    public string SearchQuery { get; init; } = "";
    public int SearchFloorUsd { get; init; }
}

/// <summary>A RAM family: per-stick capacities and kit stick counts define the
/// tracked series (the cross product with <see cref="Speeds"/>), $/GB sanity bounds
/// are the scam floor. v2.2: the old speed-weighted $/GB adjustment is GONE - speed
/// is now a series dimension, so every listing inside one series shares the speed
/// and plain $/GB is apples-to-apples.</summary>
public sealed class RamTypeDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Laptop (SO-DIMM) section - RAM routing only, not a separate pipeline.</summary>
    public bool LaptopDimm { get; init; }
    /// <summary>Registered ECC section (v2.1, user request): RDIMM / server pulls get
    /// their own series so they stop polluting the consumer buckets (v1.7 removed them
    /// entirely; the correct fix is separation, not deletion).</summary>
    public bool RegisteredEcc { get; init; }
    /// <summary>Per-stick capacities tracked for this family, GB (the series are
    /// per-stick x sticks x speed).</summary>
    public int[] PerStickGb { get; init; } = Array.Empty<int>();
    /// <summary>Kit stick counts tracked (1 = single stick; laptops stop at 2).</summary>
    public int[] Sticks { get; init; } = Array.Empty<int>();
    /// <summary>Per-stick-capacity eBay price floors, same order as PerStickGb.</summary>
    public int[] SearchFloorsUsd { get; init; } = Array.Empty<int>();
    /// <summary>Tracked speeds (a series dimension now, not a sub-filter).</summary>
    public int[] Speeds { get; init; } = Array.Empty<int>();
    public double MinPerGb { get; init; }
    public double MaxPerGb { get; init; }
    /// <summary>The DDR generation digit of a type id ("ddr4-sodimm" -> 4).
    /// Live-test fix: the old Id[^1] produced "DDRm" for laptop families and their
    /// searches came back empty.</summary>
    private static int GenOf(string typeId) =>
        typeId.Contains("ddr5") ? 5 : typeId.Contains("ddr4") ? 4 : 3;

    /// <summary>One group search per per-stick size: a query naming the PER-STICK
    /// capacity returns every kit built from that stick size ("8GB DDR4 RAM" matches
    /// "16GB (2x8GB)" and bare "2x8GB" alike), so one search covers all kit counts.</summary>
    public string QueryFor(int perStickGb) =>
        RegisteredEcc ? $"{perStickGb}GB DDR{GenOf(Id)} ECC Registered" :
        LaptopDimm ? $"{perStickGb}GB DDR{GenOf(Id)} SODIMM" : $"{perStickGb}GB DDR{GenOf(Id)} RAM";

    /// <summary>Speed-targeted query for the v2.4 gap sweep: the base per-stick query
    /// returns the CHEAPEST kits first (eBay price sort), so fast premium speeds
    /// (DDR4 3600+, DDR5 6400+) never show up in the 2-3 paginated pages. This query
    /// names the speed so the page-1 results ARE that speed's kits.</summary>
    public string SpeedQueryFor(int perStickGb, int speedMt) =>
        RegisteredEcc ? $"{speedMt} {perStickGb}GB DDR{GenOf(Id)} ECC Registered" :
        LaptopDimm ? $"{speedMt} {perStickGb}GB DDR{GenOf(Id)} SODIMM" : $"{speedMt} {perStickGb}GB DDR{GenOf(Id)} RAM";
}

/// <summary>A drive family (interface + generation) with tracked capacity buckets.</summary>
public sealed class DriveTypeDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";          // "SATA HDD", "SATA SSD 2.5\"", ...
    public int[] CapacitiesGb { get; init; } = Array.Empty<int>();
    public string[] CapacityLabels { get; init; } = Array.Empty<string>();
    /// <summary>Per-bucket eBay-side item-price floor (same order as capacities):
    /// skips box-only/tray/wrong-capacity listings that flood the cheapest pages.</summary>
    public int[] SearchFloorsUsd { get; init; } = Array.Empty<int>();
    public double MinPerGb { get; init; }
    public double MaxPerGb { get; init; }
    public string QueryFor(string capLabel) => Id switch
    {
        "hdd" => $"{capLabel} SATA hard drive",
        "sata-ssd" => $"{capLabel} SATA SSD",
        "nvme3" => $"{capLabel} NVMe SSD",
        "nvme4" => $"{capLabel} NVMe Gen4",
        "nvme5" => $"{capLabel} NVMe Gen5",
        "m2-sata" => $"{capLabel} M.2 SATA SSD",
        _ => capLabel,
    };
}

/// <summary>PSU family: common wattage buckets (v1.8). Name-brand allow-list +
/// working-only + cables-present rules live in the filter; the series dimension is
/// the wattage (reliability is the brand gate, cost is the price column).</summary>
public sealed class PsuTypeDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int[] Wattages { get; init; } = Array.Empty<int>();
    public int[] SearchFloorsUsd { get; init; } = Array.Empty<int>();
    public string QueryFor(int watts) => $"{watts}W ATX power supply";
}

/// <summary>Motherboard family: one series per tracked CPU socket (v2.0). The
/// form-factor dimension (ATX / mATX today, ITX/EATX later) is a sub-filter backed
/// by a form_factor column on the snapshots, leaving room for a full spec database
/// on top without another schema break.</summary>
public sealed class MoboTypeDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>(socket, query) - one series per socket.</summary>
    public (string socket, string query)[] Sockets { get; init; } = Array.Empty<(string, string)>();
    public int[] SearchFloorsUsd { get; init; } = Array.Empty<int>();
}

/// <summary>Baked-in catalog of tracked RAM, drive and PSU series.
/// v1.7 rework: RAM series are capacity-based ("DDR4 32GB"), laptop SO-DIMMs got
/// their own families, and the ECC families were removed entirely (registered
/// server pulls were polluting the consumer buckets - any ECC/RDIMM wording is
/// now rejected outright by the filter).</summary>
public static class PartsCatalog
{
    /// <summary>RAM families. v2.2: per-stick capacities x stick counts x speeds -
    /// one series per distinct kit configuration (user spec: "1 stick of 8GB at
    /// 1666MT/s is one entry, a set of 2 sticks is another"). Empty combinations
    /// simply never get data; the search sweep is per (family x per-stick GB).
    /// Consumer DDR4/DDR5 sticks cap at 4-stick kits (8-stick consumer kits are not
    /// a real market); server (Reg ECC) kits go to 8 sticks; laptops stop at 2.</summary>
    public static readonly RamTypeDef[] RamTypes =
    {
        new() { Id = "ddr3", Name = "DDR3", PerStickGb = new[] { 4, 8, 16 },
                Sticks = new[] { 1, 2, 4, 8 },
                SearchFloorsUsd = new[] { 3, 5, 10 },
                Speeds = new[] { 1066, 1333, 1600, 1866, 2133 },
                MinPerGb = 0.15, MaxPerGb = 10.0 },
        new() { Id = "ddr4", Name = "DDR4", PerStickGb = new[] { 4, 8, 16, 32 },
                Sticks = new[] { 1, 2, 4, 8 },
                SearchFloorsUsd = new[] { 4, 6, 10, 20 },
                Speeds = new[] { 2133, 2400, 2666, 2933, 3000, 3200, 3600, 4000 },
                MinPerGb = 0.20, MaxPerGb = 12.0 },
        new() { Id = "ddr5", Name = "DDR5", PerStickGb = new[] { 8, 16, 24, 32, 48 },
                Sticks = new[] { 1, 2, 4 },
                SearchFloorsUsd = new[] { 15, 20, 28, 35, 55 },
                Speeds = new[] { 4800, 5200, 5600, 6000, 6400, 6800, 7200, 7600, 8000 },
                MinPerGb = 0.50, MaxPerGb = 25.0 },
        // Registered ECC sections (v2.1, user request: "add the registered ECC category
        // back to the regular size DIMMs"). Server pulls are cheap per GB and were BOTH
        // polluting consumer buckets when v1.4 mixed them AND disappearing entirely in
        // v1.7 - separate series is the stable end state. Unbuffered ECC stays excluded
        // from both (rare, genuinely ambiguous).
        new() { Id = "ddr3-reg", Name = "DDR3 Reg ECC", RegisteredEcc = true,
                PerStickGb = new[] { 4, 8, 16 }, Sticks = new[] { 1, 2, 4, 8 },
                SearchFloorsUsd = new[] { 3, 5, 12 },
                Speeds = new[] { 800, 1066, 1333, 1600, 1866 },
                MinPerGb = 0.12, MaxPerGb = 10.0 },
        new() { Id = "ddr4-reg", Name = "DDR4 Reg ECC", RegisteredEcc = true,
                PerStickGb = new[] { 8, 16, 32 }, Sticks = new[] { 1, 2, 4, 8 },
                SearchFloorsUsd = new[] { 7, 12, 25 },
                Speeds = new[] { 2133, 2400, 2666, 2933, 3200 },
                MinPerGb = 0.15, MaxPerGb = 12.0 },
        new() { Id = "ddr5-reg", Name = "DDR5 Reg ECC", RegisteredEcc = true,
                PerStickGb = new[] { 16, 32 }, Sticks = new[] { 1, 2, 4, 8 },
                SearchFloorsUsd = new[] { 20, 40 },
                Speeds = new[] { 4800, 5200, 5600, 6400 },
                MinPerGb = 0.50, MaxPerGb = 25.0 },
        // Laptop sections: SO-DIMMs only, routed by form-factor markers in the title.
        new() { Id = "ddr4-sodimm", Name = "Laptop DDR4", LaptopDimm = true,
                PerStickGb = new[] { 4, 8, 16 }, Sticks = new[] { 1, 2 },
                SearchFloorsUsd = new[] { 4, 6, 12 },
                Speeds = new[] { 2133, 2400, 2666, 2933, 3200 },
                MinPerGb = 0.30, MaxPerGb = 15.0 },
        new() { Id = "ddr5-sodimm", Name = "Laptop DDR5", LaptopDimm = true,
                PerStickGb = new[] { 8, 16, 32 }, Sticks = new[] { 1, 2 },
                SearchFloorsUsd = new[] { 14, 22, 40 },
                Speeds = new[] { 4800, 5200, 5600, 6000, 6400 },
                MinPerGb = 0.60, MaxPerGb = 25.0 },
    };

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
        new() { Id = "nvme3", Name = "NVMe Gen3", CapacitiesGb = new[] { 256, 512, 1000, 2000 },
                CapacityLabels = new[] { "256GB", "512GB", "1TB", "2TB" },
                SearchFloorsUsd = new[] { 7, 12, 22, 42 },
                MinPerGb = 0.015, MaxPerGb = 0.35 },
        new() { Id = "nvme4", Name = "NVMe Gen4", CapacitiesGb = new[] { 256, 512, 1000, 2000 },
                CapacityLabels = new[] { "256GB", "512GB", "1TB", "2TB" },
                SearchFloorsUsd = new[] { 13, 20, 38, 72 },
                MinPerGb = 0.02, MaxPerGb = 0.40 },
        // Gen5: no 256GB product exists on the market (smallest are 512GB), so the
        // family starts at 512GB on purpose - an always-empty 256GB bucket is noise.
        new() { Id = "nvme5", Name = "NVMe Gen5", CapacitiesGb = new[] { 512, 1000, 2000 },
                CapacityLabels = new[] { "512GB", "1TB", "2TB" },
                SearchFloorsUsd = new[] { 40, 65, 130 },
                MinPerGb = 0.03, MaxPerGb = 0.60 },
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

    public static readonly MoboTypeDef[] MoboTypes =
    {
        new() { Id = "motherboard", Name = "Motherboard",
                Sockets = new[]
                {
                    ("LGA 1155", "LGA 1155 motherboard"),
                    ("LGA 1150", "LGA 1150 motherboard"),
                    ("LGA 1200", "LGA 1200 motherboard"),
                    ("LGA 1700", "LGA 1700 motherboard"),
                    ("LGA 1851", "LGA 1851 motherboard"),
                    ("LGA 2011", "X79 motherboard"),
                    ("LGA 2011-3", "X99 motherboard"),
                    ("LGA 3647", "LGA 3647 motherboard"),
                    ("AM4", "AM4 motherboard"),
                    ("AM5", "AM5 motherboard"),
                    ("sTR4", "X399 motherboard"),
                },
                SearchFloorsUsd = new[] { 28, 28, 35, 45, 60, 50, 55, 90, 35, 60, 70 } },
    };

    public static readonly IReadOnlyList<PartSeries> All = Build();

    /// <summary>One scan group per (RAM family x per-stick GB) - the RAM search sweep
    /// iterates these, not the fine series (v2.2).</summary>
    public static readonly IReadOnlyList<RamScanGroup> RamGroups = BuildRamGroups();

    /// <summary>Every speed-gap search (v2.4): one per (family x per-stick x
    /// NON-base speed). The base speed of a family is the cheap pool the plain
    /// per-stick search already surfaces; every faster speed needs its own targeted
    /// query. ~134 combos in catalog order, ordered nearest-base-speed first so the
    /// likeliest markets are searched before the exotic ones.</summary>
    public static readonly IReadOnlyList<RamGapSearch> RamGapSearches = BuildRamGapSearches();

    public static IEnumerable<PartSeries> RamSeries => All.Where(s => s.Kind == PartKind.Ram);
    public static IEnumerable<PartSeries> DriveSeries => All.Where(s => s.Kind == PartKind.Drive);
    public static IEnumerable<PartSeries> PsuSeries => All.Where(s => s.Kind == PartKind.Psu);
    public static IEnumerable<PartSeries> MotherboardSeries => All.Where(s => s.Kind == PartKind.Motherboard);

    public static PartSeries? Find(string id) => All.FirstOrDefault(s => s.Id == id);

    public static RamTypeDef? RamType(string typeId) => RamTypes.FirstOrDefault(t => t.Id == typeId);
    public static DriveTypeDef? DriveType(string typeId) => DriveTypes.FirstOrDefault(t => t.Id == typeId);
    public static PsuTypeDef? PsuType(string typeId) => PsuTypes.FirstOrDefault(t => t.Id == typeId);
    public static MoboTypeDef? MoboType(string typeId) => MoboTypes.FirstOrDefault(t => t.Id == typeId);

    private static List<PartSeries> Build()
    {
        var list = new List<PartSeries>();
        // v2.2 RAM: one series per (per-stick x sticks x speed) - e.g. "DDR4 2x8GB 3200"
        // is its own series, distinct from "DDR4 1x8GB 3200" and from "DDR4 2x8GB 2666".
        // The scan still searches per (family x per-stick GB) via <see cref="RamGroups"/>,
        // so the API cost stays flat while the tracked granularity explodes.
        foreach (var t in RamTypes)
        foreach (var perStick in t.PerStickGb)
        foreach (var sticks in t.Sticks)
        foreach (var speed in t.Speeds)
            list.Add(new PartSeries
            {
                Id = $"ram-{t.Id}-{perStick}gbx{sticks}-{speed}",
                Kind = PartKind.Ram,
                TypeId = t.Id,
                TypeName = t.Name,
                PerStickGb = perStick,
                Sticks = sticks,
                SpeedMt = speed,
                CapacityGb = perStick * sticks,
                CapacityLabel = sticks == 1 ? $"{perStick}GB" : $"{sticks}x{perStick}GB",
                Name = $"{t.Name} {(sticks == 1 ? $"{perStick}GB" : $"{sticks}x{perStick}GB")} {speed}",
                SearchQuery = t.QueryFor(perStick),
                SearchFloorUsd = t.SearchFloorsUsd.Length == t.PerStickGb.Length
                    ? t.SearchFloorsUsd[Array.IndexOf(t.PerStickGb, perStick)] : 4,
            });
        foreach (var t in DriveTypes)
            for (int i = 0; i < t.CapacitiesGb.Length; i++)
                list.Add(new PartSeries
                {
                    Id = $"drv-{t.Id}-{t.CapacityLabels[i].ToLowerInvariant()}",
                    Kind = PartKind.Drive,
                    TypeId = t.Id,
                    TypeName = t.Name,
                    CapacityGb = t.CapacitiesGb[i],
                    CapacityLabel = t.CapacityLabels[i],
                    Name = $"{t.Name} {t.CapacityLabels[i]}",
                    SearchQuery = t.QueryFor(t.CapacityLabels[i]),
                    SearchFloorUsd = t.SearchFloorsUsd.Length == t.CapacitiesGb.Length ? t.SearchFloorsUsd[i] : 4,
                });
        foreach (var t in PsuTypes)
            for (int i = 0; i < t.Wattages.Length; i++)
                list.Add(new PartSeries
                {
                    Id = $"psu-{t.Wattages[i]}w",
                    Kind = PartKind.Psu,
                    TypeId = t.Id,
                    TypeName = t.Name,
                    WattageW = t.Wattages[i],
                    CapacityLabel = $"{t.Wattages[i]}W",
                    Name = $"PSU {t.Wattages[i]}W",
                    SearchQuery = t.QueryFor(t.Wattages[i]),
                    SearchFloorUsd = t.SearchFloorsUsd.Length == t.Wattages.Length ? t.SearchFloorsUsd[i] : 10,
                });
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
    /// (sticks x speed) series built from that stick size. ~26 groups total, so the
    /// search sweep stays cheap while the catalog tracks ~420 distinct kits.</summary>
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

    /// <summary>Speed-gap searches (v2.4): every (family x per-stick x non-base
    /// speed) combo, nearest-to-base first within a family (a DDR4 2400/2666 gap
    /// is a likelier market than 4000, so it is searched first).</summary>
    private static List<RamGapSearch> BuildRamGapSearches()
    {
        var gaps = new List<RamGapSearch>();
        foreach (var t in RamTypes)
        for (int i = 0; i < t.PerStickGb.Length; i++)
        {
            var perStick = t.PerStickGb[i];
            // Skip the family's base (slowest) speed - the plain per-stick search
            // already surfaces that pool in its first pages.
            foreach (var speed in t.Speeds.Skip(1).OrderBy(s => s))
            {
                gaps.Add(new RamGapSearch
                {
                    Id = $"ramgap-{t.Id}-{perStick}gb-{speed}",
                    BaseGroupId = $"ramgrp-{t.Id}-{perStick}gb",
                    TypeId = t.Id,
                    PerStickGb = perStick,
                    SpeedMt = speed,
                    Name = $"{t.Name} {perStick}GB/stick {speed}",
                    SearchQuery = t.SpeedQueryFor(perStick, speed),
                    SearchFloorUsd = t.SearchFloorsUsd.Length == t.PerStickGb.Length ? t.SearchFloorsUsd[i] : 4,
                });
            }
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
