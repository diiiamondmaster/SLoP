using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GPUScout.Core;

/// <summary>Options for the parts (RAM / drive) filter.</summary>
public sealed class PartFilterOptions
{
    /// <summary>When false, 4-stick RAM kits are skipped entirely (single + 2-stick kits only).</summary>
    public bool Include4StickKits { get; set; } = true;
    public double SuspiciousMarketFraction { get; set; } = 0.40;
    public int MinSellerFeedback { get; set; } = 10;
    public double MinSellerFeedbackPct { get; set; } = 90.0;
    /// <summary>Absolute minimum total price for any part listing (scam floor).</summary>
    public decimal MinTotalUsd { get; set; } = 4m;
}

/// <summary>A RAM or drive listing with its parsed attributes and computed values.</summary>
public sealed class PartListing
{
    public required ListingCandidate Candidate { get; init; }
    public required PartSeries Series { get; init; }
    /// <summary>Total kit capacity in GB (RAM: whole kit; drives: bucket capacity).</summary>
    public double CapacityGb { get; init; }
    /// <summary>RAM only: stick count (1, 2 or 4).</summary>
    public int Sticks { get; init; }
    /// <summary>RAM only: parsed speed in MT/s (== series speed).</summary>
    public int SpeedMt { get; init; }

    public decimal Total => Candidate.Total;
    /// <summary>Raw dollars per gigabyte (price + shipping).</summary>
    public double PerGb => CapacityGb > 0 ? (double)Candidate.Total / CapacityGb : double.MaxValue;
    /// <summary>Speed-weighted $/GB (RAM only; equal to PerGb for drives).</summary>
    public double AdjustedPerGb { get; set; }
    public string? RejectReason { get; set; }
    public string FlagReason { get; set; } = "";
}

/// <summary>
/// The deal-quality gate for RAM and drive listings. Same three-tier verdicts as the
/// GPU filter:
///   REJECT - certainly not a working part of this series (broken/parts, boxes, trays,
///            adapters, enclosures, SAS drives in the SATA bucket, wrong DDR speed,
///            wrong capacity, motherboards/GPUs caught by part queries, scam prices).
///   FLAG   - plausible but suspicious (untested/as-is, unknown shipping, new seller,
///            price far below the market median). Visible in the UI, excluded from stats.
///   CLEAN  - counts toward the recorded market price.
/// Patterns are built from a live eBay corpus of RAM/drive search results.
/// </summary>
public sealed class PartListingFilter
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    /// <summary>Words after "laptop"/"notebook" that mean the part itself is being sold
    /// (SO-DIMM pulls), not the whole machine.</summary>
    private const string LaptopOkAfter = @"(?!.*(?:ram|memory|ssd|hdd|drive|so-?dimm|dimm|ddr|pc[345]|module|stick))";

    /// <summary>Hard-reject patterns that apply to BOTH RAM and drive titles.</summary>
    private static readonly Regex[] SharedJunk =
    {
        // not working / damaged
        Rx(@"broken|bricked|\bfor parts\b|parts only|for spares?|spares? or repair|for repair|needs? repair|\brepairable\b"),
        Rx(@"not working|non[- ]?working|doesn'?t work|does not work|no power|won'?t (power|spin|detect|read)"),
        Rx(@"faulty|defective|\bdefects?\b|\bsalvage\b|\bscrap\b|\bdead\b|\bdied\b|\bfailed\b|\bfailing\b"),
        Rx(@"damaged\b(?!\s*(box|packaging))|\bcracked\b|\bbent\b|\bdented\b"),
        Rx(@"bad sectors?|pending sectors?|reallocated sectors?|smart (fail|error)|\bclicking\b|\bclicks\b|click of death"),
        Rx(@"not (detected|recognized|initializ)|no (boot|spin|read|write)|read (error|fail)"),
        // box / tray / accessory instead of the part
        Rx(@"box only|empty box|packaging only|no (ssd|hdd|drive|ram|memory|module|stick)s?\b|not included|solo caja|shipping box|\bbox for\b"),
        Rx(@"tray only|caddy|drive caddy|\btray\b.*\bno drive|\bno drive\b"),
        Rx(@"\bpcbs?\b|circuit board|controller board|board only|logic board"),
        Rx(@"\badapters?\b|\benclosures?\b|\bcables?\b|cable for|\brisers?\b|expanders?\b|backplane|hot ?swap (tray|caddy)|\bbrackets?\b|\bsleds?\b"),
        Rx(@"\busb\b|external|portable|flash drive|thumb drive|card reader|micro ?sd|\bsd card\b|memory card"),
        Rx(@"stickers?\b|key ?chain|lanyard|poster|\bmugs?\b|t-?shirt|decals?\b|\bskins?\b|3d printed|replica|paperweight"),
        Rx(@"repair(ing)? service|we repair|recovery service|data recovery|installation service|install service"),
        Rx(@"\bdigital\b|e-?delivery|activation code|voucher|gift card|\bnft\b|crypto"),
        // whole systems and other hardware caught by part queries
        Rx(@"motherboard|mainboard|thin client|all[- ]in[- ]?one|gaming (pc|desktop|computer|rig)|desktop pc\b|custom pc|pre[- ]?built|\bworkstation\b"),
        Rx(@"\blaptop\b" + LaptopOkAfter + @"|\bnotebook\b" + LaptopOkAfter + @"|chrome ?book(?!.*(?:ram|memory|ssd|hdd|drive))"),
        Rx(@"\bcpus?\b|\bxeon\b|\bryzen\b|\bceleron\b|processor\b|\bi[3579][-\s]\d"),
        Rx(@"video card|graphics card|videocard|\bgeforce\b|\bradeon\b|\bquadro\b|\bgtx\b|\brtx\b|\bgpu\b|graphics\b"),
        Rx(@"\bfans?\b|heatsinks?\b|heat ?sinks?\b|\bcooling\b|thermal pads?|thermal paste|heat ?spreaders?\b|spreaders?\b"),
        Rx(@"power supply|\bpsu\b|\bbatteries\b|\bbattery\b|\bchargers?\b"),
        Rx(@"\bmining\b|\bxbox\b|playstation"),
        // multi-item / pick-list / capacity-range listings
        Rx(@"\bchoose\b|pick (your|a|one)|select \d|\bassorted\b|\bmixed lots?\b|\bwholesale lots?\b|bulk lots?"),
        Rx(@"windows\s*(10|11|7|vista|xp)\b|windows\s*(pro|home)\b.*installed|installed windows"),
    };

    /// <summary>RAM-specific reject patterns.</summary>
    private static readonly Regex[] RamJunk =
    {
        Rx(@"\blpddr\b|\bddr2\b|\bddr\b(?!r[345])"),                 // wrong generation / soldered
        Rx(@"(?<!non[-\s])ecc\b.*unbuffered|unbuffered.*(?<!non[-\s])ecc\b"), // ECC unbuffered: neither bucket
        Rx(@"ram coolers?\b|memory coolers?\b"),                       // heat-spreader products
    };

    /// <summary>Drive-specific reject patterns.</summary>
    private static readonly Regex[] DriveJunk =
    {
        Rx(@"\bsas\b|\bscsi\b|\bfibre\b|\bsff-?8639\b|\bu\.?2\b"),     // enterprise interfaces
        Rx(@"\bmac ?book\b|\bsphoton\b|\bspolaris\b|\b655-\d{3,4}[a-z]?\b|\ba1[47]\d\d\b"),  // Apple blade SSDs
        Rx(@"\bsshd\b"),                                               // hybrids: neither clean bucket
        Rx(@"\bdasd\b|\bemc\b|\bnetapp\b|equallogic|compellent|\b3par\b"),  // storage-array pulls
        // Multi-pack ("3x 1TB SSD", "2x 512GB"): a drive listing whose price covers
        // several drives can never be attributed to one bucket. RAM kits ("2x8GB")
        // are NOT affected - that syntax is handled by the RAM kit parser.
        Rx(@"(?<![0-9a-z.])[2-9]\s*x\s*(?:\d+(?:\.\d+)?\s*(?:gb|tb)\b|ssd|hdd|nvme|drives?\b)"),
    };

    /// <summary>(pattern, label) pairs whose match flags a listing for review.</summary>
    private static readonly (Regex rx, string label)[] FlagPatterns =
    {
        (Rx(@"\buntested\b"), "untested"),
        (Rx(@"\bas[- ]?is\b"), "sold as-is"),
        (Rx(@"\bpulled\b|\bpull\b"), "pulled from a system"),
        (Rx(@"renewed|refurbished|recertified"), "refurbished/renewed wording"),
        (Rx(@"read description|see description|check description"), "asks to read description"),
        (Rx(@"\bgrade [abc]\b|\bheavy use\b|\bwell used\b"), "cosmetic grade wording"),
        (Rx(@"\bnew\b(?! other)"), "listed as new in title"),
        (Rx(@"\bfor\s+(?:dell|hp|lenovo|asus|acer|msi|toshiba|imac|macbook)"), "'for <system>' upgrade phrasing"),
    };

    /// <summary>eBay categories that never contain the tracked part (checked against
    /// every level of the category path). Deliberately NARROW: laptop RAM and laptop
    /// SSD pulls legitimately live in "Other Laptop Replacement Parts".</summary>
    private static readonly string[] JunkCategoryMarkers =
    {
        "graphics/video cards", "motherboard", "processor", "cpu",
        "fan", "heat sink", "heatsink", "cooling", "thermal management",
        "cable", "docking", "power suppl", "battery", "computer case",
        "laptops & notebooks", "pc laptops", "desktops & all-in-one", "monitors",
        "keyboard", "video games", "collectibles", "consumer electronics parts",
        "electronic components", "business & industrial", "networking",
    };

    /// <summary>Category fast-paths: any of these levels means the item IS the part.</summary>
    private static readonly string[] GoodCategoryMarkers =
    {
        "memory (ram)", "internal hard disk drives", "solid state drives",
        "hard drives (hdd, ssd & nas)", "drives, storage", "laptop replacement parts",
        "computer components",
    };

    private readonly PartFilterOptions _options;

    public PartListingFilter(PartFilterOptions options) => _options = options ?? new PartFilterOptions();

    public PartFilterOptions Options => _options;

    private static Regex Rx(string p) => new(p, O);

    /// <summary>Deep-verification for parts: category path from the single-item
    /// endpoint. Returns a reject reason or null.</summary>
    public static string? VerifyItemDetails(string categoryPath)
    {
        if (string.IsNullOrWhiteSpace(categoryPath)) return null;
        if (!IsJunkCategory(categoryPath)) return null;
        return $"verified category: {categoryPath.Split('|').Last().Trim()}";
    }

    private static bool IsJunkCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return false;
        var segments = category.Split('|').Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0).ToList();
        if (segments.Count == 0) return false;
        // Good markers only count on a LEAF segment (first or last - eBay's search
        // response puts the leaf first, the single-item endpoint last), so
        // "Computer Components & Parts|Motherboards" is junk while
        // "Computer Components & Parts|Memory (RAM)" is not.
        var leaves = new[] { segments[0], segments[^1] };
        if (leaves.Any(l => GoodCategoryMarkers.Any(k => l.Contains(k)))) return false;
        return segments.Any(seg => JunkCategoryMarkers.Any(k => seg.Contains(k)));
    }

    /// <summary>Full evaluation of a candidate against a RAM or drive series.
    /// Returns the parsed listing with RejectReason / FlagReason set, or null when
    /// the listing does not belong to this series (most search results simply
    /// belong to another series - not an error).</summary>
    public PartListing? Evaluate(PartSeries series, ListingCandidate l, double? marketMedianPerUnit)
    {
        var title = l.Title ?? "";
        if (string.IsNullOrWhiteSpace(title)) return null;
        if (!string.IsNullOrEmpty(l.Currency) && !l.Currency.Equals("USD", StringComparison.OrdinalIgnoreCase))
            return null;

        // Condition: sellers miscategorize even with the API-side filter.
        var cond = (l.Condition ?? "").ToLowerInvariant();
        if (cond.Contains("parts") || cond.Contains("not working")) return null;
        if (Regex.IsMatch(cond, @"(?<!like )\bnew\b")) return null;

        if (IsJunkCategory(l.PrimaryCategory)) return null;

        foreach (var rx in SharedJunk) if (rx.IsMatch(title)) return null;
        foreach (var rx in series.Kind == PartKind.Ram ? RamJunk : DriveJunk)
            if (rx.IsMatch(title)) return null;

        PartListing? part = series.Kind == PartKind.Ram
            ? EvaluateRam(series, l, title)
            : EvaluateDrive(series, l, title);
        if (part == null) return null;

        if (part.RejectReason != null) return part;     // e.g. 4-stick kit disabled

        // Price sanity: $/GB bounds are the scam floor AND the typo ceiling.
        var perGb = part.PerGb;
        var (minPerGb, maxPerGb) = Bounds(series);
        if (perGb < minPerGb || perGb > maxPerGb)
        {
            part.RejectReason = $"${perGb:F3}/GB outside sanity range ${minPerGb:F3}-${maxPerGb:F2}/GB";
            return part;
        }

        // ---- everything below only flags ----
        var flags = new List<string>();
        if (part.Total < _options.MinTotalUsd)
            flags.Add($"${part.Total:F2} total below ${_options.MinTotalUsd:F0} scam floor - click to check");
        foreach (var (rx, label) in FlagPatterns)
            if (rx.IsMatch(title)) { flags.Add(label); break; }
        if (cond.Length > 0 && !cond.StartsWith("used"))
            flags.Add($"condition: {l.Condition}");
        if (l.SellerFeedbackScore is int score && score >= 0 && score < _options.MinSellerFeedback)
            flags.Add(score == 0 ? "seller has 0 feedback" : $"new seller ({score} fb)");
        if (l.SellerFeedbackScore is int score2 && score2 > 0 &&
            l.SellerFeedbackPct is double pct && pct < _options.MinSellerFeedbackPct)
            flags.Add($"seller feedback {pct:0.#}%");
        if (l.Shipping is null)
            flags.Add("shipping cost not exposed by eBay API - excluded from stats (click to check)");
        if (marketMedianPerUnit is > 0 && MedianUnit(series, part) is { } unit &&
            unit < _options.SuspiciousMarketFraction * marketMedianPerUnit)
            flags.Add($"{UnitLabel(series)} {unit:F2} = {(int)(100 * unit / marketMedianPerUnit)}% of market median");

        part.FlagReason = string.Join("; ", flags);
        return part;
    }

    /// <summary>The market unit the suspicious-price check compares (RAM: $/GB, drives: $).</summary>
    private static double? MedianUnit(PartSeries s, PartListing p) => s.Kind == PartKind.Ram ? p.PerGb : (double)p.Total;
    private static string UnitLabel(PartSeries s) => s.Kind == PartKind.Ram ? "$/GB" : "price";

    private static (double min, double max) Bounds(PartSeries s)
    {
        if (s.Kind == PartKind.Ram)
        {
            var t = PartsCatalog.RamType(s.TypeId)!;
            return (t.MinPerGb, t.MaxPerGb);
        }
        var d = PartsCatalog.DriveType(s.TypeId)!;
        return (d.MinPerGb, d.MaxPerGb);
    }

    // ---------------- RAM ----------------

    private PartListing? EvaluateRam(PartSeries series, ListingCandidate l, string title)
    {
        var type = PartsCatalog.RamType(series.TypeId)!;
        var p = PartListingParser.ParseRam(title);

        var gen = series.TypeId.Contains("ddr3") ? 3 : series.TypeId.Contains("ddr4") ? 4 : 5;
        if (p.DdrGeneration == 0 || p.WrongGeneration || p.DdrGeneration != gen) return null;
        if (type.RegisteredEcc != p.RegisteredEcc) return null;
        if (!type.RegisteredEcc && p.EccMentioned) return null;    // consumer bucket takes no ECC
        if (p.SpeedAmbiguous || p.SpeedMt == 0 || p.SpeedMt != series.SpeedMt) return null;
        if (p.TotalGb <= 0) return null;                           // no capacity = no $/GB
        if (p.Sticks is not (1 or 2 or 4)) return null;            // 3/6/8-stick kits unsupported
        if (!_options.Include4StickKits && p.Sticks == 4)
        {
            return new PartListing
            {
                Candidate = l, Series = series, CapacityGb = p.TotalGb, Sticks = 4, SpeedMt = p.SpeedMt,
                AdjustedPerGb = double.MaxValue, RejectReason = "4-stick kit (disabled in settings)",
            };
        }

        var perGb = (double)l.Total / p.TotalGb;
        return new PartListing
        {
            Candidate = l, Series = series, CapacityGb = p.TotalGb, Sticks = p.Sticks, SpeedMt = p.SpeedMt,
            AdjustedPerGb = PartsCatalog.AdjustedPerGb(type, p.SpeedMt, perGb),
        };
    }

    // ---------------- Drives ----------------

    private static readonly Regex NvmeWordRx = new(@"\bnvme\b", O);

    private PartListing? EvaluateDrive(PartSeries series, ListingCandidate l, string title)
    {
        var p = PartListingParser.ParseDrive(title);
        if (p.CapacityAmbiguous || p.CapacityGb <= 0) return null;
        if (!PartsCatalog.CapacityMatches(series.CapacityGb, p.CapacityGb)) return null;

        switch (series.TypeId)
        {
            case "hdd":
                if (!p.IsHdd || p.IsSsd || p.IsNvme || p.IsSas || p.IsM2Sata) return null;
                break;
            case "sata-ssd":
                if (!p.IsSsd || p.IsHdd || p.IsNvme || p.IsM2Sata || p.IsSas || p.AppleProprietary) return null;
                if (!p.IsSata) return null;
                break;
            case "m2-sata":
                if (!p.IsM2Sata || p.IsHdd || p.IsSas || p.AppleProprietary) return null;
                if (!p.IsSsd && !p.IsSata) return null;
                break;
            case "nvme3":
            case "nvme4":
            case "nvme5":
                if (!p.IsSsd || p.IsHdd || !p.IsNvme || p.IsM2Sata || p.IsSas || p.AppleProprietary) return null;
                if (p.IsSata && !NvmeWordRx.IsMatch(title)) return null;
                break;
            default:
                return null;
        }

        var gen = series.TypeId == "nvme3" ? 3 : series.TypeId == "nvme4" ? 4 : series.TypeId == "nvme5" ? 5 : 0;
        if (gen > 0)
        {
            if (p.GenConflict || p.ModelGenConflict) return null;
            if (p.PcieGen > 0) { if (p.PcieGen != gen) return null; }
            else if (p.ModelGen > 0) { if (p.ModelGen != gen) return null; }
            else if (gen != 3) return null;   // Gen4/Gen5 need explicit evidence; unmarked NVMe defaults to Gen3
        }

        var perGb = (double)l.Total / p.CapacityGb;
        return new PartListing { Candidate = l, Series = series, CapacityGb = p.CapacityGb, AdjustedPerGb = perGb };
    }
}
