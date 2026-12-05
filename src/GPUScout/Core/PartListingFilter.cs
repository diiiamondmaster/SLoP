using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GPUScout.Core;

/// <summary>Options for the parts (RAM / drive) filter.</summary>
public sealed class PartFilterOptions
{
    public double SuspiciousMarketFraction { get; set; } = 0.40;
    /// <summary>Sellers below this positive-feedback percentage are flagged out of the
    /// stats. v1.7: 50% (was 90%) - eBay buyer protection makes 1-2-sale personal
    /// sellers perfectly fine, and the low-feedback-SCORE flag is gone entirely.</summary>
    public double MinSellerFeedbackPct { get; set; } = 50.0;
    /// <summary>Absolute minimum total price for any part listing (scam floor).</summary>
    public decimal MinTotalUsd { get; set; } = 4m;
}

/// <summary>A RAM or drive listing with its parsed attributes and computed values.
/// v2.2: for RAM, <see cref="Series"/> is the fine-grained series the listing was
/// attributed to (per-stick x sticks x speed), so the listing's Sticks / SpeedMt /
/// CapacityGb always mirror the series.</summary>
public sealed class PartListing
{
    public required ListingCandidate Candidate { get; init; }
    public required PartSeries Series { get; init; }
    /// <summary>Total kit capacity in GB (RAM: whole kit; drives: bucket capacity).</summary>
    public double CapacityGb { get; init; }
    /// <summary>RAM only: stick count (1, 2, 4 or 8).</summary>
    public int Sticks { get; init; }
    /// <summary>RAM only: parsed speed in MT/s (the listing's own speed; the SERIES
    /// is only the bucket now - the exact speed displays with the listing row).</summary>
    public int SpeedMt { get; init; }
    /// <summary>Drives only (v3.0): PCIe generation of an NVMe listing (3/4/5,
    /// 0 = unstated) - a filterable listing attribute, not a series dimension.</summary>
    public int PcieGen { get; init; }
    /// <summary>PSUs only (v3.0): "full", "semi" or "" (non-modular/unstated) -
    /// a filterable listing attribute.</summary>
    public string ModularType { get; init; } = "";
    /// <summary>Drives only (v3.0): best-effort HDD age era ("c.2015-2018") or null.</summary>
    public string? DriveEra { get; init; }

    // ---- v6.0: cooler / case / monitor listing attributes ----
    /// <summary>Coolers: socket tokens found in the title ("AM4,AM5,LGA1700").
    /// Empty = universal or unstated.</summary>
    public string Sockets { get; set; } = "";
    /// <summary>Coolers: rated TDP from the title (0 = unstated).</summary>
    public int TdpW { get; set; }
    /// <summary>Coolers: (AR)RGB lighting.</summary>
    public bool HasArgb { get; set; }
    /// <summary>Cases (and motherboards): board form factor (ATX/mATX/ITX).</summary>
    public string BoardForm { get; set; } = "";
    /// <summary>Cases: 3.5" drive bay count (-1 = unknown).</summary>
    public int Bays35 { get; set; } = -1;
    /// <summary>Cases: 2.5" drive bay count (-1 = unknown).</summary>
    public int Bays25 { get; set; } = -1;
    /// <summary>Cases: tempered-glass side panel.</summary>
    public bool Glass { get; set; }
    /// <summary>Cases: included fan count (-1 = unknown).</summary>
    public int Fans { get; set; } = -1;
    /// <summary>Cases: the included fans are (AR)RGB.</summary>
    public bool FanArgb { get; set; }
    /// <summary>Monitors: diagonal inches (0 = unknown).</summary>
    public int Inches { get; set; }
    /// <summary>Monitors: "1080p" / "1440p" / "4K" ("" = unknown).</summary>
    public string Resolution { get; set; } = "";
    /// <summary>Monitors: refresh rate in Hz (0 = unknown).</summary>
    public int RefreshHz { get; set; }
    /// <summary>Monitors: IPS / VA / TN / OLED ("" = unknown).</summary>
    public string Panel { get; set; } = "";
    /// <summary>Monitors: minor dead-pixel damage stated in the title.</summary>
    public bool DeadPixel { get; set; }

    /// <summary>All v6.0 attributes as one compact "k=v;k=v" string for the
    /// snapshot row (only the known values are written).</summary>
    public string AttrsString
    {
        get
        {
            var bits = new List<string>();
            if (Sockets.Length > 0) bits.Add($"sockets={Sockets}");
            if (TdpW > 0) bits.Add($"tdp={TdpW}");
            if (HasArgb) bits.Add("argb=1");
            if (BoardForm.Length > 0) bits.Add($"form={BoardForm}");
            if (Bays35 >= 0) bits.Add($"bays35={Bays35}");
            if (Bays25 >= 0) bits.Add($"bays25={Bays25}");
            if (Glass) bits.Add("glass=1");
            if (Fans >= 0) bits.Add($"fans={Fans}");
            if (FanArgb) bits.Add("fanargb=1");
            if (Inches > 0) bits.Add($"inches={Inches}");
            if (Resolution.Length > 0) bits.Add($"res={Resolution}");
            if (RefreshHz > 0) bits.Add($"hz={RefreshHz}");
            if (Panel.Length > 0) bits.Add($"panel={Panel}");
            if (DeadPixel) bits.Add("dp=1");
            return string.Join(";", bits);
        }
    }

    /// <summary>Reads one attribute back from the compact string.</summary>
    public static string? AttrOf(string? attrs, string key)
    {
        if (string.IsNullOrEmpty(attrs)) return null;
        foreach (var kv in attrs.Split(';'))
        {
            var idx = kv.IndexOf('=');
            if (idx > 0 && kv[..idx] == key) return kv[(idx + 1)..];
        }
        return null;
    }

    /// <summary>Legacy signal that a title lists several capacities/wattages (a
    /// "drop-down" listing). v3.1: such listings now carry a RejectReason instead
    /// (owner spec: kick out the big multi listings) and this flag stays false for
    /// every listing that reaches the pipeline - kept so old snapshots and tests
    /// keep compiling while the meaning changes to "was a drop-down, now rejected".</summary>
    public bool IsVariantCandidate { get; set; }

    public decimal Total => Candidate.Total;
    /// <summary>Raw dollars per gigabyte (price + shipping).</summary>
    public double PerGb => CapacityGb > 0 ? (double)Candidate.Total / CapacityGb : double.MaxValue;
    /// <summary>Motherboards only: ATX / MicroATX from the title.</summary>
    public string FormFactor { get; set; } = "";
    public string? RejectReason { get; set; }
    public string FlagReason { get; set; } = "";
}

/// <summary>
/// The deal-quality gate for RAM and drive listings. Same three-tier verdicts as the
/// GPU filter:
///   REJECT - certainly not a working part of this series (broken/parts, boxes, trays,
///            adapters, enclosures, SAS drives in the SATA bucket, wrong DDR speed,
///            wrong capacity, motherboards/GPUs caught by part queries, scam prices).
///   FLAG   - plausible but suspicious (untested/as-is, unknown shipping, price far
///            below the market median, seller with &lt;50% positive feedback, or a
///            multi-variation listing awaiting expansion). Visible in the UI,
///            excluded from stats.
///   CLEAN  - counts toward the recorded market price.
///
/// v1.7 routing rules (validated against live eBay data):
///  - Laptop DIMMs are ROUTED, not rejected: SO-DIMM / 204-260-262-pin / laptop /
///    notebook / chromebook / macbook markers send the listing to the laptop DDR4 /
///    DDR5 families; desktop families take exactly zero laptop DIMMs.
///  - ECC / registered / server wording is rejected outright - the ECC families were
///    removed from the catalog and those pulls were polluting the consumer buckets.
///  - Conditions are judged by conditionId (3000/4000/5000/6000 = used tier), so
///    localized conditions like "D'occasion" (French Canadian "Used") count as Used.
///  - Multi-variation ("drop-down") listings with several capacities in the title
///    are returned as FLAGGED "multi-variant" candidates instead of being dropped:
///    the pipeline expands them into per-selection items via the item-group endpoint.
/// </summary>
public sealed partial class PartListingFilter
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    /// <summary>Hard-reject patterns that apply to BOTH RAM and drive titles.</summary>
    /// <summary>"Choose"/"pick" phrasing is NO LONGER auto-rejected (v1.7): these are
    /// the multi-variation ("drop-down") listings the pipeline expands into per-
    /// selection items; a non-variation choose-list that reaches deep verification
    /// (and has no attributable capacity) is dropped there instead.</summary>
    private static readonly Regex[] SharedJunk =
    {
        // not working / damaged
        Rx(@"broken|bricked|\bfor parts\b|parts only|for spares?|spares? or repair|for repair|needs? repair|\brepairable\b"),
        Rx(@"not working|non[- ]?working|doesn'?t work|does not work|no power|won'?t (power|spin|detect|read)"),
        Rx(@"faulty|defective|\bdefects?\b|\bsalvage\b|\bscrap\b|\bdead\b|\bdied\b|\bfailed\b|\bfailing\b"),
        Rx(@"damaged\b(?!\s*(box|packaging))|\bcracked\b|\bbent\b|\bdented\b"),
        Rx(@"bad sectors?|pending sectors?|reallocated sectors?|smart (fail|error)|\bclicking\b|\bclicks\b|click of death"),
        Rx(@"not (detected|recognized|initializ)|no (boot|spin|read|write)|read (error|fail)"),
        // French Canadian listings (localized markets; judged by conditionId, never by string)
        Rx(@"pour\s*pi[eè]ces|bris[eé]s?\b|d[eé]fectueux|ne\s*fonctionne\s*pas"),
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
        Rx(@"chrome ?book(?!.*(?:ram|memory|ssd|hdd|drive))"),
        Rx(@"\bcpus?\b|\bxeon\b|\bryzen\b|\bceleron\b|processor\b|\bi[3579][-\s]\d"),
        Rx(@"video card|graphics card|videocard|\bgeforce\b|\bradeon\b|\bquadro\b|\bgtx\b|\brtx\b|\bgpu\b|graphics\b"),
        Rx(@"\bfans?\b|heatsinks?\b|heat ?sinks?\b|\bcooling\b|thermal pads?|thermal paste|heat ?spreaders?\b|spreaders?\b"),
        Rx(@"power supply|\bpsu\b|\bbatteries\b|\bbattery\b|\bchargers?\b"),
        Rx(@"\bmining\b|\bxbox\b|playstation"),
        // multi-item / pick-list / capacity-range listings (drives: multi-packs;
        // RAM pick lists are handled by the variation expansion instead)
        Rx(@"\bassorted\b|\bmixed lots?\b|\bwholesale lots?\b|bulk lots?"),
        // OS-preinstalled drives: "Windows 11 Pro installed" AND the "Win 10/11 Pro
        // Home" shorthand (v2.1 - that exact phrasing anchored the 1TB HDD bucket at
        // $16 for six identical listings).
        Rx(@"win\s*(?:10|11|7|vista|xp)\b|windows\s*(?:10|11|7|vista|xp)\b|windows\s*(pro|home)\b.*installed|installed windows"),
        // v2.4 (user report: a standalone READ in the title is the eBay "for parts"
        // signal - "*** READ ***", "FOR READ", "READ ONLY"). The lookahead keeps the
        // legitimate hardware phrasing alive: "read/write", "read / write", "read
        // speeds", "read errors", "READ 3500MB/s" (a number right behind).
        Rx(@"\bread\b(?!\s*(?:write\b|/\s*write|speeds?\b|errors?\b|level\b|\d))"),
    };

    /// <summary>RAM-specific reject patterns.</summary>
    private static readonly Regex[] RamJunk =
    {
        Rx(@"\blpddr\b|\bddr2\b|\bddr\b(?!r[345])"),                 // wrong generation / soldered
        Rx(@"ram coolers?\b|memory coolers?\b"),                       // heat-spreader products
        // v2.1 (database replay): Intel Optane / DCPMM persistent-memory modules are
        // NOT RAM - they only work in Xeon servers as PMem, and at $92 for "128GB"
        // they dragged the DDR4 128GB bucket down by a factor of ~3.
        Rx(@"\boptane\b|\bdcpmm\b|persistent\s+memory|\bpmem\b|3d\s*xpoint"),
        // v5.1: CAMM / CAMM2 is a laptop-only module format (not a DIMM or SO-DIMM);
        // it was leaking into the DDR5 desktop and laptop series.
        Rx(@"\bcamm2?\b"),
        // Multi-packs of singles ("lot of 4 sticks" without kit semantics) can't be
        // attributed to one capacity either - they ride the variation path or drop.
        Rx(@"(?<![0-9a-z])([5-9]|[1-9]\d)\s*x\s*(?:\d+(?:\.\d+)?\s*(?:gb|tb)\b|sticks?\b|modules?\b)"),
    };

    /// <summary>Drive-specific reject patterns.</summary>
    private static readonly Regex[] DriveJunk =
    {
        Rx(@"\b(?:nl-?|near[- ]line\s)?sas\b|\bscsi\b|\bfibre\b|\bsff-?8639\b|\bu\.?2\b"),     // enterprise interfaces (NLSAS included)
        Rx(@"\bmac ?book\b|\bsphoton\b|\bspolaris\b|\b655-\d{3,4}[a-z]?\b|\ba1[47]\d\d\b"),  // Apple blade SSDs
        Rx(@"\bsshd\b"),                                               // hybrids: neither clean bucket
        Rx(@"\bdasd\b|\bemc\b|\bnetapp\b|equallogic|compellent|\b3par\b"),  // storage-array pulls
        // Multi-pack ("3x 1TB SSD", "2x 512GB"): a drive listing whose price covers
        // several drives can never be attributed to one bucket. RAM kits ("2x8GB")
        // are NOT affected - that syntax is handled by the RAM kit parser.
        Rx(@"(?<![0-9a-z.])[2-9]\s*x\s*(?:\d+(?:\.\d+)?\s*(?:gb|tb)\b|ssd|hdd|nvme|drives?\b)"),
    };

    /// <summary>Memory-form markers that prove a title is the module itself (an OEM
    /// pull with a "for DELL HP Lenovo" compatibility suffix), not an accessory.
    /// v5.0 database replay fix.</summary>
    // ---------------- v6.0: coolers, cases, monitors ----------------

    /// <summary>Cooler junk: the accessory trade is enormous (brackets, screws,
    /// fans alone, spare parts).</summary>
    private static readonly Regex[] CoolerJunk =
    {
        Rx(@"bracket|screws?|standoffs?|backplate|mount(ing)?\s+kit|spare"),
        Rx(@"fans?\s+only|fan\s+3[-\s]?pack|case\s+fan"),
        Rx(@"thermal\s+(?:pad|paste)|paste|pad[s]?"),
        Rx(@"block|pump|reservoir|radiator(?!.*cooler)|tubing|o-?ring|fitting"),
    };

    /// <summary>Case junk: fans, panels, I/O boards and the drive/PSU accessories.</summary>
    private static readonly Regex[] CaseJunk =
    {
        Rx(@"fans?|panel|i/o|io\s+board|switch|cable|adapter|bracket|riser"),
        Rx(@"hdd|ssd|psu|power\s+supply|enclosure|docking|cover|thumbscrews?|screws?"),
        Rx(@"stand|doll|mini\s+itx\s+board|motherboard(?!.*case)"),
    };

    /// <summary>Monitor junk: stands, mounts, cables, controllers and dead screens.</summary>
    private static readonly Regex[] MonitorJunk =
    {
        Rx(@"stand|mount|arm|base(?!.{0,20}monitor)|cable|adapter|power\s+(?:cord|supply|brick)"),
        Rx(@"protector|protetor|glass|controller|board|kit"),
        Rx(@"broken|cracked|line[s]?\s+on|no\s+display|dead\s+screen|for\s+parts"),
    }

    ;
    private static readonly Regex OemPullMarkerRx =
        new(@"\b(?:u|so|r|lr)?dimm\b|\bpc[345]l?-?\d{4,5}\b|\d+\s*mt/?s\b|\b(?:m471|m425|hmcg|mtc|cms[ox]|kf5\d{2}s)[a-z0-9]*",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>(pattern, label) pairs whose match flags a listing for review.</summary>
    private static readonly (Regex rx, string label)[] FlagPatterns =
    {
        (Rx(@"\buntested\b"), "untested"),
        (Rx(@"\bas[- ]?is\b"), "sold as-is"),
        (Rx(@"renewed|refurbished|recertified"), "refurbished/renewed wording"),
        (Rx(@"read description|see description|check description"), "asks to read description"),
        (Rx(@"\bgrade [abc]\b|\bheavy use\b|\bwell used\b"), "cosmetic grade wording"),
        // v5.0 (database replay): OEM pulls legitimately end with a compatibility
        // suffix - "Samsung 8GB DDR5 4800 UDIMM Non-ECC PC5-4800B-U for DELL HP
        // Lenovo". Only flag the phrase when the title has no memory-form marker
        // (DIMM / UDIMM / SODIMM / RDIMM / a PCx speed code / MT/s), which is the
        // shape of an actual accessory listing ("8GB RAM for Dell OptiPlex").
        (Rx(@"\bfor\s+(?:dell|hp|lenovo|asus|acer|msi|toshiba|imac)"), "'for <system>' upgrade phrasing"),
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
        // v5.0 (database replay): PSUs and motherboards are scanned categories too -
        // their own leaf category must count as "this is the part", or the
        // single-item verification rejected every PSU/board as junk (131 ok=0 rows).
        "power supplies", "motherboards",
    };

    /// <summary>conditionIds that eBay's Used-tier listings carry. Localized display
    /// strings ("D'occasion") are ignored - the id is the truth (3000 Used, 4000 Very
    /// Good, 5000 Good, 6000 Acceptable; 7000 For Parts is filtered API-side).</summary>
    private static readonly HashSet<string> UsedTierConditionIds = new() { "1500", "3000", "4000", "5000", "6000" };
    /// <summary>NEW / like-new condition ids - accepted ONLY for sockets whose catalog
    /// entry carries includeNew (v3.0, owner spec: "take new listings for the x79 and
    /// x99 boards - those are much more common"; the new HUANANZHI/Jingsha market).
    private static readonly HashSet<string> NewTierConditionIds = new() { "1000", "1500" };

    /// <summary>True when this series' searches include NEW listings: the x79/x99
    /// boards (the catalog's includeNew flag), and v6.0's coolers, cases and
    /// monitors - the cooler market is overwhelmingly new listings.</summary>
    private static bool AcceptsNewCondition(PartSeries series) =>
        series.Kind == PartKind.Motherboard
            ? PartsCatalog.MoboType(series.TypeId)?.Sockets.Any(t => t.socket == series.CapacityLabel && t.includeNew) == true
            : series.Kind is PartKind.Cooler or PartKind.Case or PartKind.Monitor;

    private readonly PartFilterOptions _options;

    private static readonly string[] PsuCategoryGoodMarkers =
    {
        "power supplies", "computer components", "components & parts", "tower",
    };

    /// <summary>PSU-specific junk: dead/blown units, fan replacements, and the
    /// accessories that flood PSU queries. (SharedJunk deliberately does NOT run
    /// for PSUs - it rejects any title containing "power supply", which is every
    /// PSU listing.)</summary>
    private static readonly Regex[] PsuJunk =
    {
        Rx(@"broken|bricked|\bfor parts\b|parts only|not working|non[- ]?working|\bdead\b|\bdied\b|\bblown\b|\bsparks?\b|smoking|\bburnt\b|\bburned\b|capacitor\s+(?:bulge|pop)|trips?\s+(?:the\s+)?breaker"),
        Rx(@"replacement\s+(?:psu\s+)?fans?|\bfans?\s+only\b|\bfan\s+for\b|psu\s+fan\s+(?:replacement|kit)|fan\s+kit"),
        Rx(@"\bgrill\b|\bsleeve\s+d\b|\bdust\s+cover\b|\bbracket\s+for\b|\bfaceplate\b|\btest\s+report\b|\bservice\s+manual\b|\buser\s+guide\b"),
        // v2.4: standalone READ = the for-parts signal (no hardware phrasing to save).
        Rx(@"\bread\b"),
    };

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

    /// <summary>Drive-group evaluation (v3.2): the scan sweeps one search per
    /// (type x capacity) group, and this evaluation attributes each listing to the
    /// generation series inside the group (NVMe: explicit gen token &gt; known model
    /// &gt; Gen3 default). Market medians resolve lazily per attributed series, exactly
    /// like the RAM group path.</summary>
    public PartListing? Evaluate(DriveScanGroup group, ListingCandidate l, Func<string, double?> medianBySeriesId)
    {
        var title = l.Title ?? "";
        if (string.IsNullOrWhiteSpace(title)) return null;
        if (!string.IsNullOrEmpty(l.Currency) && !l.Currency.Equals("USD", StringComparison.OrdinalIgnoreCase))
            return null;

        // Condition by id (localized display strings are unreliable: "D'occasion").
        var cond = (l.Condition ?? "").ToLowerInvariant();
        var condId = l.ConditionId ?? "";
        if (condId.Length > 0)
        {
            if (!UsedTierConditionIds.Contains(condId)) return null;
        }
        else
        {
            if (cond.Contains("parts") || cond.Contains("not working") || cond.Contains("pièces")) return null;
            if (Regex.IsMatch(cond, @"(?<!like )\bnew\b|neuf")) return null;
        }

        if (IsJunkCategory(l.PrimaryCategory)) return null;
        foreach (var rx in SharedJunk) if (rx.IsMatch(title)) return null;
        foreach (var rx in DriveJunk) if (rx.IsMatch(title)) return null;

        var p = PartListingParser.ParseDrive(title, l.VariantLabel);
        var gen = ResolveDriveGen(group.TypeId, p);
        if (gen is null) return null;                       // conflicting gen evidence
        var series = group.Series.FirstOrDefault(s => s.Gen == gen.Value);
        if (series == null) return null;                    // this group has no such gen series

        var part = EvaluateDriveCore(series, l, title, p, gen.Value);
        if (part == null) return null;

        var medianPerGb = medianBySeriesId(series.Id);
        return FinishEvaluation(part, title, condId, cond, medianPerGb);
    }

    /// <summary>NVMe generation of a parsed drive: explicit title token &gt; known
    /// model &gt; Gen3 default (the cheap used pool is overwhelmingly Gen3 OEM pulls).
    /// Conflicting evidence rejects (null). 0 for non-NVMe types.</summary>
    private static int? ResolveDriveGen(string typeId, DriveParse p) =>
        typeId != "nvme" ? 0 :
        p.GenConflict || p.ModelGenConflict ? null :
        p.PcieGen > 0 ? p.PcieGen : p.ModelGen > 0 ? p.ModelGen : 3;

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

        // Condition by id (localized display strings are unreliable: "D'occasion").
        var cond = (l.Condition ?? "").ToLowerInvariant();
        var condId = l.ConditionId ?? "";
        var newOk = AcceptsNewCondition(series);   // x79/x99: NEW boards are in-scope
        if (condId.Length > 0)
        {
            if (!UsedTierConditionIds.Contains(condId) && !(newOk && NewTierConditionIds.Contains(condId)))
                return null;   // parts / new / open box
        }
        else
        {
            // No id exposed: fall back to the display string (English + French).
            if (cond.Contains("parts") || cond.Contains("not working") || cond.Contains("pièces")) return null;
            if (!newOk && Regex.IsMatch(cond, @"(?<!like )\bnew\b|neuf")) return null;
        }

        // PSU, motherboard, cooler, case and monitor series have their own gates
        // (categories, working-only, brand allow-list / form-factor attribution) -
        // the generic category check would reject their own categories, so they
        // dispatch before it.
        if (series.Kind == PartKind.Psu)
            return EvaluatePsu(series, l, title);
        if (series.Kind == PartKind.Motherboard)
            return EvaluateMobo(series, l, title);
        if (series.Kind == PartKind.Cooler)
            return EvaluateCooler(series, l, title, condId, cond, marketMedianPerUnit);
        if (series.Kind == PartKind.Case)
            return EvaluateCase(series, l, title, condId, cond, marketMedianPerUnit);
        if (series.Kind == PartKind.Monitor)
            return EvaluateMonitor(series, l, title, condId, cond, marketMedianPerUnit);

        if (IsJunkCategory(l.PrimaryCategory)) return null;

        foreach (var rx in SharedJunk) if (rx.IsMatch(title)) return null;
        foreach (var rx in series.Kind == PartKind.Ram ? RamJunk : DriveJunk)
            if (rx.IsMatch(title)) return null;

        PartListing? part = series.Kind == PartKind.Ram
            ? EvaluateRam(PartsCatalog.RamGroups.First(g => g.TypeId == series.TypeId), l, title)
            : EvaluateDrive(series, l, title);
        if (part == null) return null;

        return FinishEvaluation(part, title, condId, cond, marketMedianPerUnit);
    }



    /// <summary>v6.0 cooler evaluation: sockets / TDP / ARGB are listing attributes
    /// parsed from the title; the class (air vs AIO size) must match the series.</summary>
    private PartListing? EvaluateCooler(PartSeries series, ListingCandidate l, string title, string condId, string cond, double? median)
    {
        // The series' class must appear in the title: "AIO" for AIO series, an air
        // tower for the air series. AIO sizes (240/280/360) route by their token.
        var isAioSeries = series.TypeId == "aio";
        if (isAioSeries && !Regex.IsMatch(title, @"aio|all[-\s]?in[-\s]?one|liquid", O)) return null;
        if (!isAioSeries && Regex.IsMatch(title, @"aio|all[-\s]?in[-\s]?one|liquid\s+cooler", O)) return null;
        if (series.Id.EndsWith("240") && !title.Contains("240")) return null;
        if (series.Id.EndsWith("280") && !title.Contains("280")) return null;
        if (series.Id.EndsWith("360") && !title.Contains("360")) return null;

        var p = PartListingParser.ParseCooler(title);
        var part = new PartListing
        {
            Candidate = l, Series = series,
            Sockets = string.Join(",", p.Sockets),
            TdpW = p.TdpW, HasArgb = p.Argb,
        };
        return FinishEvaluation(part, title, condId, cond, median);
    }

    /// <summary>v6.0 case evaluation: the case's own form factor must fit the
    /// series (an mATX series does not take full ATX towers), and the drive bays,
    /// glass, fans and ARGB are listing attributes.</summary>
    private PartListing? EvaluateCase(PartSeries series, ListingCandidate l, string title, string condId, string cond, double? median)
    {
        var p = PartListingParser.ParseCase(title);
        var wantMatx = series.TypeId == "matx";
        var isMatx = p.FormFactor is "mATX" or "ITX";
        if (wantMatx != isMatx) return null;   // wrong form factor for this series

        var part = new PartListing
        {
            Candidate = l, Series = series,
            BoardForm = p.FormFactor, Bays35 = p.Bays35, Bays25 = p.Bays25,
            Glass = p.Glass, Fans = p.Fans, FanArgb = p.FanArgb,
        };
        return FinishEvaluation(part, title, condId, cond, median);
    }

    /// <summary>v6.0 monitor evaluation: the parsed size and resolution must match
    /// the series (size band x resolution x panel family); the refresh rate, panel
    /// type and dead-pixel note are listing attributes.</summary>
    private PartListing? EvaluateMonitor(PartSeries series, ListingCandidate l, string title, string condId, string cond, double? median)
    {
        var p = PartListingParser.ParseMonitor(title);
        if (p.Inches is < 20 or > 45) return null;              // not a monitor size
        var sizeBand = p.Inches <= 26 ? 24 : p.Inches <= 30 ? 27 : 32;
        var seriesInches = int.TryParse(
            series.Id.Split('-')[1], System.Globalization.CultureInfo.InvariantCulture, out var si) ? si : 0;
        if (seriesInches > 0 && sizeBand != seriesInches) return null;   // wrong size band
        var wantRes = series.Id.Contains("1080p") ? "1080p" : series.Id.Contains("1440p") ? "1440p" : "4K";
        if (p.Resolution.Length > 0 && p.Resolution != wantRes) return null;   // contradictory resolution
        if (p.Resolution.Length == 0) return null;               // resolution must be stated
        var isOledSeries = series.Id.EndsWith("-oled");
        if (isOledSeries && p.Panel != "OLED") return null;
        if (!isOledSeries && p.Panel == "OLED") return null;

        var part = new PartListing
        {
            Candidate = l, Series = series, Inches = p.Inches, Resolution = p.Resolution,
            RefreshHz = p.RefreshHz, Panel = p.Panel, DeadPixel = p.DeadPixel,
        };
        if (p.DeadPixel)
            part.FlagReason = "minor dead pixel(s) stated in title - priced accordingly, shown for review";
        return FinishEvaluation(part, title, condId, cond, median);
    }

    /// <summary>RAM evaluation, group-based (v2.2): the scan sweeps one search per
    /// (family x per-stick GB), and this evaluation attributes each listing to the
    /// exact (sticks x speed) series inside that group. The market median for the
    /// suspicious-price flag is resolved per attributed series via
    /// <paramref name="medianBySeriesId"/> (lazy, one SQLite lookup per new series).</summary>
    public PartListing? Evaluate(RamScanGroup group, ListingCandidate l, Func<string, double?> medianBySeriesId)
    {
        var title = l.Title ?? "";
        if (string.IsNullOrWhiteSpace(title)) return null;
        if (!string.IsNullOrEmpty(l.Currency) && !l.Currency.Equals("USD", StringComparison.OrdinalIgnoreCase))
            return null;

        // Condition by id (localized display strings are unreliable: "D'occasion").
        var cond = (l.Condition ?? "").ToLowerInvariant();
        var condId = l.ConditionId ?? "";
        if (condId.Length > 0)
        {
            if (!UsedTierConditionIds.Contains(condId)) return null;
        }
        else
        {
            if (cond.Contains("parts") || cond.Contains("not working") || cond.Contains("pièces")) return null;
            if (Regex.IsMatch(cond, @"(?<!like )\bnew\b|neuf")) return null;
        }

        if (IsJunkCategory(l.PrimaryCategory)) return null;

        foreach (var rx in SharedJunk) if (rx.IsMatch(title)) return null;
        foreach (var rx in RamJunk) if (rx.IsMatch(title)) return null;

        var part = EvaluateRam(group, l, title);
        if (part == null) return null;

        // The suspicious-price median is per attributed series (its own history).
        var medianPerGb = medianBySeriesId(part.Series.Id);
        return FinishEvaluation(part, title, condId, cond, medianPerGb);
    }

    /// <summary>Shared tail: sanity bounds + the review-flag assembly.</summary>
    private PartListing? FinishEvaluation(PartListing part, string title, string condId, string cond, double? marketMedianPerUnit)
    {
        // v3.1: multi-option ("drop-down") titles arrive with a RejectReason set
        // (owner spec: kick out the big multi listings) - bounds/flags never apply.
        if (part.RejectReason != null) return part;

        // Price sanity: $/GB bounds are the scam floor AND the typo ceiling.
        var perGb = part.PerGb;
        var (minPerGb, maxPerGb) = Bounds(part.Series);
        if (perGb < minPerGb || perGb > maxPerGb)
        {
            part.RejectReason = $"${perGb:F3}/GB outside sanity range ${minPerGb:F3}-${maxPerGb:F2}/GB";
            return part;
        }

        // ---- everything below only flags ----
        // Sub-evaluators may have seeded their own flags (drive: 2.5-inch form factor,
        // stated health band) - keep those first, then the generic review signals.
        var flags = new List<string>();
        if (!string.IsNullOrWhiteSpace(part.FlagReason))
            flags.AddRange(part.FlagReason.Split(';').Select(f => f.Trim()).Where(f => f.Length > 0));
        if (part.Total < _options.MinTotalUsd)
            flags.Add($"${part.Total:F2} total below ${_options.MinTotalUsd:F0} scam floor - click to check");
        foreach (var (rx, label) in FlagPatterns)
            if (rx.IsMatch(title)) { flags.Add(label); break; }
        // v5.0 (database replay): OEM pulls legitimately end with a compatibility
        // suffix - "Samsung 8GB DDR5 4800 UDIMM Non-ECC PC5-4800B-U for DELL HP
        // Lenovo". A memory-form marker in the title means this is the module
        // itself, not an accessory, so the "for <system>" review flag is dropped.
        if (part.Series.Kind == PartKind.Ram && flags.Contains("'for <system>' upgrade phrasing") &&
            OemPullMarkerRx.IsMatch(title))
            flags.Remove("'for <system>' upgrade phrasing");
        if (condId.Length == 0 && cond.Length > 0 && !cond.StartsWith("used") && !cond.Contains("occasion"))
            flags.Add($"condition: {part.Candidate.Condition}");
        if (part.Candidate.SellerFeedbackScore > 0 &&
            part.Candidate.SellerFeedbackPct is double pct && pct > 0 && pct < _options.MinSellerFeedbackPct)
            flags.Add($"seller feedback {pct:0.#}% positive");
        // v3.0: unknown shipping is not a suspicion signal (see ListingFilter's note).
        if (marketMedianPerUnit is > 0 && MedianUnit(part.Series, part) is { } unit &&
            unit < _options.SuspiciousMarketFraction * marketMedianPerUnit)
            flags.Add($"{UnitLabel(part.Series)} {unit:F2} = {(int)(100 * unit / marketMedianPerUnit)}% of market median");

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

    /// <summary>RAM attribution (v5.0): parse the title, route by family (generation /
    /// laptop / ECC), then bucket the listing's TOTAL capacity into the family's
    /// tracked series. Kit composition (2x8GB, 4x16GB...) and speed are listing
    /// attributes - a series is "DDR4 32GB", not "DDR4 32GB (2x16) fast", so a
    /// series' price history never fragments across kit shapes or speed buckets.
    /// A capacity this family does not track returns null (fuzzy search noise).</summary>
    private PartListing? EvaluateRam(RamScanGroup group, ListingCandidate l, string title)
    {
        var type = PartsCatalog.RamType(group.TypeId)!;
        var p = PartListingParser.ParseRam(title, l.VariantLabel);

        var gen = group.TypeId.Contains("ddr3") ? 3 : group.TypeId.Contains("ddr4") ? 4 : 5;
        if (p.DdrGeneration == 0 || p.WrongGeneration || p.DdrGeneration != gen) return null;
        // Laptop routing: SO-DIMM listings only ever belong to laptop families and
        // desktop families only ever take unmarked (UDIMM) listings. Registered ECC
        // families are full-height DIMMs, so laptop routing applies to them too.
        if (p.LaptopDimm != type.LaptopDimm) return null;

        // ---- ECC routing (v2.1, user request: registered ECC back as its own series) ----
        // Unbuffered ECC ("ECC unbuffered", "UDIMM ECC") fits neither side - reject.
        if (p.UnbufferedEcc) return null;
        if (type.RegisteredEcc)
        {
            // Reg ECC series take only registered/server/ECC-worded listings;
            // "Non-ECC" wording is already excluded by the parser.
            if (!p.RegisteredMention && !p.EccMention) return null;
        }
        else
        {
            // Consumer families stay pure: any ECC/registered/server wording routes out.
            if (p.EccOrServer) return null;
        }
        // v3.1 owner spec: multi-capacity ("drop-down") titles are REJECTED, not
        // expanded - the search price of such a listing is only its cheapest option
        // and can never be attributed honestly ("kick out the big multi listings,
        // they are never worth it"). The v2.4/v3.0 per-selection expansion is gone.
        if (p.TotalGb <= 0)
        {
            return new PartListing
            {
                Candidate = l, Series = group.Series[0], CapacityGb = 0, Sticks = 1, SpeedMt = 0,
                RejectReason = "multi-capacity pick-list (price is only the cheapest option)",
            };
        }
        // v5.0: kit composition is a listing attribute, so any stick count from 1 to
        // 8 is a valid total (a 3x8GB kit is 24GB of RAM). 5+ packs are already
        // rejected by RamJunk before this point.
        if (p.Sticks < 1 || p.Sticks > 8) return null;

        // v5.0: bucket the TOTAL capacity into the family's tracked series. Speed is
        // not required - a "16GB DDR4" title with no MT/s token is still 16GB of
        // DDR4, and dropping it is what emptied whole series before.
        var series = group.Series.FirstOrDefault(s => PartsCatalog.RamCapacityMatches(s.CapacityGb, p.TotalGb));
        if (series == null) return null;      // capacity not tracked for this family

        var perGb = (double)l.Total / p.TotalGb;
        return new PartListing
        {
            Candidate = l, Series = series, CapacityGb = p.TotalGb, Sticks = p.Sticks, SpeedMt = p.SpeedMt,
        };
    }

    // ---------------- Motherboards (v2.0) ----------------

    /// <summary>Motherboard junk: dead boards, accessories, OEM/laptop boards and
    /// combos. Kept separate from SharedJunk because motherboard titles legitimately
    /// name CPUs, RAM and GPUs ("supports Ryzen 5000", "4x DIMM DDR4", "PCIe x16").
    /// v2.1 (database replay): "DEFECTIVE" and "Missing Pin" boards reached the clean
    /// list - the word list was missing them; combo listings with a NAMED CPU
    /// ("+ Celeron G1820", "with Xeon E5-2687V2") and RAM amounts ("32GB") slipped
    /// past patterns that only knew the literal words "cpu"/"ram".</summary>
    private static readonly Regex[] MoboJunk =
    {
        Rx(@"broken|bricked|\bfor parts\b|parts only|not working|non[- ]?working|\bdead\b|\bdied\b|\bblown\b|bent pins?|damaged|corroded|corrosion|leaking|shorted"),
        Rx(@"\bdefective\b|\bfaulty\b|\bdoa\b|defect"),
        Rx(@"no (display|post|video|boot|power|bios)|won'?t (post|boot|power)|not (posting|booting|working)"),
        Rx(@"\buntested\b"),   // working boards only (user spec)
        Rx(@"fan (not working|dead|broken)|north ?bridge|south ?bridge|missing (cap|capacitor|mosfet|trace|pad)"),
        Rx(@"missing (pins?|pin socket|cpu pin|socket pins?)|\bno pins?\b|cpu socket (damaged|bent|broken)"),
        Rx(@"\bcases?\b|case\s+only|\bpsu\b|power supply(?! controller)|\bgpu\s+only\b|\bcpu\s+only\b"),
        Rx(@"refurbished|renewed"),
        // Combo bundles by component NAME, not just the literal word: "+ Celeron G1820",
        // "with Intel Xeon E5-2687V2", "w/ CPU", "DDR3*4 32GB" (RAM included).
        // "with" must be followed by a COMPONENT/CPU token - never the bare connector
        // (a bare "motherboard with ..." also matched "with I/O shield", rejecting the
        // exact listing shape the I/O-shield gate REQUIRES).
        Rx(@"(?:motherboard|board|mainboard)?\s*(?:\+|with|w/|includes?|bundled with)\s*(?:intel\s+|amd\s+)?(?:xeon|celeron|pentium|ryzen|epyc|i[3579][- ]?\d)"),
        Rx(@"motherboard\s*(?:\+|and|with|w/)\s*(?:cpu|processor|ram|memory|gpu|graphics|vga|psu|power supply|cooler|heatsink|dimm)"),
        Rx(@"\b(?:8|16|32|64|128)\s*gb\b(?!\s*(?:ssd|hdd|nvme|drive|storage))(?=.*\b(?:ddr|ram|memory)\b)"),
        Rx(@"(?:with|\+|and)\s*(?:\d+\s*gb\s+)?(?:ram|memory)\b(?=.*\b(?:ddr|dimms?)\b)"),
        // v2.4: standalone READ = the for-parts signal (no hardware phrasing to save).
        Rx(@"\bread\b"),
    };

    /// <summary>Good category markers for boards.</summary>
    private static readonly string[] MoboGoodCategories =
    {
        "motherboard", "mainboard", "combo motherboards", "computer components", "components & parts",
        "motherboards & combo boards", "server components",
    };

    /// <summary>Motherboard evaluation: working consumer boards, one series per CPU
    /// socket, ATX and mATX (ITX/EATX left for later - the schema is ready), I/O
    /// shield checked at the title level and again in the item specifics at deep
    /// verification. At least 5 clean listings are collected per scan (10 stored,
    /// 3 charted) so there is always a pool to choose from.</summary>
    private PartListing? EvaluateMobo(PartSeries series, ListingCandidate l, string title)
    {
        // Category gate: motherboards live in their own categories; laptop/AIO boards
        // live in laptop categories and are rejected below anyway.
        var cat = (l.PrimaryCategory ?? "").ToLowerInvariant();
        if (cat.Length > 0 && !MoboGoodCategories.Any(k => cat.Contains(k)) && JunkCategoryMarkers.Any(k => cat.Contains(k)))
            return null;

        // Condition by id (the authority for localized strings).
        var cond = (l.Condition ?? "").ToLowerInvariant();
        var condId = l.ConditionId ?? "";
        // v3.0: x79/x99 accept NEW boards too (owner spec).
        if (condId.Length > 0 && !UsedTierConditionIds.Contains(condId) &&
            !(AcceptsNewCondition(series) && NewTierConditionIds.Contains(condId))) return null;
        if (condId.Length == 0 && (cond.Contains("parts") || cond.Contains("not working") ||
            (!AcceptsNewCondition(series) && Regex.IsMatch(cond, @"(?<!like )\bnew\b|neuf")))) return null;

        foreach (var rx in MoboJunk) if (rx.IsMatch(title)) return null;

        var p = MoboParser.Parse(title);
        if (p.OemOrLaptop) return null;                     // Dell/HP/Lenovo/SFF/AIO/laptop
        if (p.ComboBundle) return null;                     // CPU/RAM/GPU bundles
        if (p.AccessoryProduct) return null;                // shields, brackets, cables
        if (p.ShieldMissing) return null;                   // user spec: boards WITH a shield
        if (p.SocketAmbiguous || p.Socket.Length == 0) return null;
        if (p.Socket != series.CapacityLabel) return null;  // socket must be confirmed
        // Form factor: ATX/mATX tracked today; ITX/EATX rejected but parsed for later.
        if (p.FormFactor is "MiniITX" or "EATX") return null;

        var part = new PartListing
        {
            Candidate = l, Series = series, CapacityGb = 0,
            FormFactor = p.FormFactor,
        };

        // Sanity: a working ATX consumer board costs ~$30+; under $0.5/W-equivalent
        // is a scam listing.
        if (l.Total < 18m || l.Total > 1600m)
        {
            part.RejectReason = $"${l.Total:F2} outside the board sanity range";
            return part;
        }

        var flags = new List<string>();
        foreach (var (rx, label) in FlagPatterns)
            if (rx.IsMatch(title)) { flags.Add(label); break; }
        // v3.0: unknown shipping is not a suspicion signal (see ListingFilter's note).
        part.FlagReason = string.Join("; ", flags);
        return part;
    }

    /// <summary>Deep verification for motherboards: item specifics carry the form
    /// factor and the I/O shield ("I/O Shield: Not Included" rejects the board -
    /// user spec: boards WITH a shield).</summary>
    public static string? VerifyMoboItemDetails(string categoryPath, IReadOnlyDictionary<string, string> aspects)
    {
        if (!string.IsNullOrWhiteSpace(categoryPath))
        {
            var c = categoryPath.ToLowerInvariant();
            if (!MoboGoodCategories.Any(k => c.Contains(k)) &&
                new[] { "laptop", "desktops & all-in-one", "processor", "memory (ram)", "fan", "cable" }.Any(k => c.Contains(k)))
                return $"verified category: {categoryPath.Split('|').Last().Trim()}";
        }
        foreach (var (name, value) in aspects)
        {
            var n = name.ToLowerInvariant();
            var v = value.ToLowerInvariant();
            if (n.Contains("i/o shield") && (v.Contains("not included") || v.Contains("no") && v.Length < 6))
                return "item specifics: I/O shield not included";
            if (n.Contains("form factor") &&
                (v.Contains("mini") || v.Contains("itx") || v.Contains("eatx") || v.Contains("extended")))
                return $"item specifics: form factor {value}";
        }
        return null;
    }

    // ---------------- PSUs (v1.8) ----------------

    /// <summary>PSU evaluation: working name-brand ATX units only, split by common
    /// wattage. The brand allow-list is the reliability gate (Cisco/Delta/AcBel
    /// switch supplies, no-name units and "too good to be true" brands never pass);
    /// modular units sold without cables and cable products are rejected; untested
    /// units are rejected (a bad PSU can take the rest of the build with it).</summary>
    private PartListing? EvaluatePsu(PartSeries series, ListingCandidate l, string title)
    {
        // PSUs live in their own eBay categories; server-switch supplies hide in
        // "Server Power Supplies" and the like. Any category containing "power suppl"
        // or generic components is fine.
        var cat = (l.PrimaryCategory ?? "").ToLowerInvariant();
        var knownGoodCat = PsuCategoryGoodMarkers.Any(k => cat.Contains(k));
        var junkCat = JunkCategoryMarkers.Any(k => cat.Contains(k));
        if (!knownGoodCat && junkCat) return null;

        // Condition: PSUs are judged hard - "untested" is a REJECT here (user spec:
        // working ones only; a bad PSU can damage everything it feeds).
        var cond = (l.Condition ?? "").ToLowerInvariant();
        var condId = l.ConditionId ?? "";
        if (condId.Length > 0 && !UsedTierConditionIds.Contains(condId)) return null;
        if (condId.Length == 0 && (cond.Contains("parts") || cond.Contains("not working") ||
            Regex.IsMatch(cond, @"(?<!like )\bnew\b|neuf") || cond.Contains("untested"))) return null;
        if (Regex.IsMatch(title, @"\buntested\b")) return null;

        // PSU-specific title rejects (beyond the shared junk list).
        var p = PartListingParser.ParsePsu(title, l.VariantLabel);
        foreach (var rx in PsuJunk) if (rx.IsMatch(title)) return null;
        if (p.NonAtxFormFactor) return null;                   // SFX/TFX/Flex/server-redundant
        if (p.CablesAreTheProduct) return null;                 // modular cable kits
        if (p.MultiPack) return null;                           // "2x 650W PSU"
        // Cables/UNIT-ONLY (v3.0, kicked-list report): a PSU sold without its cables
        // is close to worthless (OEM cable sets cost as much as the unit) - reject
        // regardless of modular wording, since half these listings never say
        // "modular" at all ("...Power Supply - UNIT ONLY", "PSU NO CABLES",
        // "No Cords Included", "(Missing Cables)" - each one a hand-kicked listing).
        if (p.UnitOnly || p.CablesMissing) return null;
        if (!p.NameBrand) return null;                          // reliability gate
        // v3.1 owner spec: multi-wattage ("drop-down") titles are REJECTED, not
        // expanded - the search price of such a listing is only its cheapest option
        // and can never be attributed to one wattage honestly.
        if (p.WattageAmbiguous)
        {
            return new PartListing
            {
                Candidate = l, Series = series, CapacityGb = 0,
                RejectReason = "multi-wattage pick-list (price is only the cheapest option)",
            };
        }
        // Wattage must be stated and match the bucket (~3%: "RM650x" says 650W,
        // "750 GQ" says 750W in the title or nothing at all).
        if (p.WattageW == 0) return null;
        if (Math.Abs(p.WattageW - series.WattageW) > Math.Max(15, series.WattageW * 0.03)) return null;

        var part = new PartListing
        {
            Candidate = l, Series = series, CapacityGb = 0,
            ModularType = p.SemiModular ? "semi" : p.FullyModular ? "full" : "",
        };

        // Sanity: a 650W name-brand unit for $3 or for $900 is not a real data point.
        var perWatt = (double)l.Total / series.WattageW;
        if (perWatt < 0.02 || perWatt > 1.20)
        {
            part.RejectReason = $"${(double)l.Total / series.WattageW:F3}/W outside sanity range";
            return part;
        }

        // Flags (never hides a plausible deal).
        var flags = new List<string>();
        if (part.Total < _options.MinTotalUsd) flags.Add($"${part.Total:F2} total below scam floor - click to check");
        foreach (var (rx, label) in FlagPatterns)
            if (rx.IsMatch(title)) { flags.Add(label); break; }
        // v3.0: unknown shipping is not a suspicion signal (see ListingFilter's note).
        part.FlagReason = string.Join("; ", flags);
        return part;
    }

    private static readonly Regex NvmeWordRx = new(@"\bnvme\b", O);

    /// <summary>Single-series drive evaluation (tests + direct call sites): parse,
    /// resolve the generation, and require the listing to belong to THIS series -
    /// with the v3.2 gen dimension, an NVMe series only takes listings whose parsed
    /// generation is its own.</summary>
    private PartListing? EvaluateDrive(PartSeries series, ListingCandidate l, string title)
    {
        var p = PartListingParser.ParseDrive(title, l.VariantLabel);
        var gen = ResolveDriveGen(series.TypeId, p);
        if (gen is null) return null;                           // conflicting gen evidence
        if (gen != series.Gen) return null;                     // belongs to another gen series
        return EvaluateDriveCore(series, l, title, p, gen.Value);
    }

    /// <summary>The drive checks after the parse: multi-capacity reject, capacity
    /// bucket match, wear gates, the per-type shape checks (HDD/SATA/M.2/NVMe).</summary>
    private PartListing? EvaluateDriveCore(PartSeries series, ListingCandidate l, string title, DriveParse p, int gen)
    {
        // v3.1 owner spec: multi-capacity ("drop-down") titles are REJECTED, not
        // expanded - the search price of such a listing is only its cheapest option
        // and can never be attributed to one capacity bucket honestly.
        if (p.CapacityGb <= 0)
        {
            if (p.CapacityAmbiguous)
            {
                return new PartListing
                {
                    Candidate = l, Series = series, CapacityGb = 0,
                    RejectReason = "multi-capacity pick-list (price is only the cheapest option)",
                };
            }
            return null;
        }
        if (!PartsCatalog.CapacityMatches(series.CapacityGb, p.CapacityGb)) return null;

        // ---- v2.1 wear gates (database replay): stated health decimates the price ----
        // A drive the seller admits is at 30-40% health is a worn-out data point; "Bad
        // Health" wording outright. 40-70% stays visible but out of the stats.
        if (p.HealthBad || p.HealthPct is >= 0 and < 40)
            return new PartListing { Candidate = l, Series = series, CapacityGb = p.CapacityGb,
                RejectReason = p.HealthPct is >= 0 and < 40 ? $"stated health {p.HealthPct}% - too worn to price" : "bad-health wording" };

        switch (series.TypeId)
        {
            case "hdd":
                if (!p.IsHdd || p.IsSsd || p.IsNvme || p.IsSas || p.IsM2Sata) return null;
                // v1.7: stated spindle/link speeds must meet the floor - 5400rpm
                // "green" drives and SATA I/II relics are not worth tracking. Unstated
                // specs pass (plenty of sellers never write them).
                if (p.Rpm > 0 && p.Rpm < 7000) return null;
                if (p.SataGbps > 0 && p.SataGbps < 6) return null;
                break;
            case "sata-ssd":
                if (!p.IsSsd || p.IsHdd || p.IsNvme || p.IsM2Sata || p.IsSas || p.AppleProprietary) return null;
                if (!p.IsSata) return null;
                break;
            case "m2-sata":
                if (!p.IsM2Sata || p.IsHdd || p.IsSas || p.AppleProprietary) return null;
                if (!p.IsSsd && !p.IsSata) return null;
                break;
            case "nvme":
                // v3.2: the generation is a SERIES dimension now - the case above
                // (EvaluateDriveCore's caller) already attributed the listing to its
                // gen series; these checks only confirm the NVMe shape.
                if (!p.IsSsd || p.IsHdd || !p.IsNvme || p.IsM2Sata || p.IsSas || p.AppleProprietary) return null;
                if (p.IsSata && !NvmeWordRx.IsMatch(title)) return null;
                break;
            default:
                return null;
        }

        var part = new PartListing
        {
            Candidate = l, Series = series, CapacityGb = p.CapacityGb,
            PcieGen = gen,
            DriveEra = series.TypeId == "hdd" ? DriveModelEras.EraOf(title) : null,
        };

        // Flags (visible, not counted): laptop-size 2.5" drives in the HDD buckets and
        // moderately worn stated health.
        var driveFlags = new List<string>();
        if (series.TypeId == "hdd" && p.Is25Inch) driveFlags.Add("2.5-inch laptop-size HDD - 3.5-inch series");
        if (p.HealthPct is >= 40 and < 70) driveFlags.Add($"stated health {p.HealthPct}%");
        part.FlagReason = string.Join("; ", driveFlags);
        return part;
    }
}

// ================================ v6.0: gaming laptops ================================

public partial class PartListingFilter
{

    /// <summary>The laptop's completeness state: what the seller says is missing.
    /// Each token becomes an attrs entry; "complete" listings carry none.</summary>
    private static readonly (Regex rx, string attr)[] LaptopStateTokens =
    {
        (new(@"no\s+ram| RAM\b.*\bnot\s+included", O), "noram"),
        (new(@"no\s+(?:ssd|drive|hard\s?drive|hdd|nvme)", O), "nodrive"),
        (new(@"no\s+charger|no\s+power\s+(?:adapter|cord)", O), "nocharger"),
        (new(@"no\s+(?:os|operating\s+system)", O), "noos"),
        (new(@"no\s+battery|battery\s+not\s+included", O), "nobattery"),
        (new(@"no\s+gpu|gpu\s+not\s+included", O), "nogpu"),
        (new(@"bad\s+battery|battery\s+(?:issue|problem)", O), "badbattery"),
    };

    /// <summary>Laptop junk: accessories (chargers, coolers, keyboards, screens),
    /// desktop parts that name laptop GPUs, and "for parts" shells.</summary>
    private static readonly Regex[] LaptopJunk =
    {
        new(@"\bcharger\b|\badapter\b|\bbattery\b|\bcooling\b|\bcooler\b|\bfans?\b", O),
        new(@"\bscreen\b|\blcd\b|\bdisplay\b|\bkeyboard\b|\bhinge\b|\bshell\b|\bcase\b|\bskin\b", O),
        new(@"\bmotherboard\b|\bgpu\b|\bcpu\b|\bram\b|\bssd\b|\bdock\b|\bstand\b|\bbag\b|\bsleeve\b", O),
        new(@"\bdesktop\b|\bmini\s?pc\b|\blot\b|\bkeychain\b|\bfor\s+parts\b|\bas[-\s]?is\b|\buntested\b", O),
    };

    /// <summary>v6.0 laptop evaluation: the title must name a catalog model (all
    /// match tokens) AND the model's GPU; the completeness state ("no ram", "no
    /// charger"...) is captured as attrs; missing-state listings are FLAGGED, not
    /// rejected - a no-drive laptop is a real discount, priced as listed.</summary>
    public PartListing? Evaluate(LaptopScanGroup group, ListingCandidate l, Func<string, double?> medianBySeriesId)
    {
        var title = l.Title ?? "";
        if (string.IsNullOrWhiteSpace(title)) return null;
        if (!string.IsNullOrEmpty(l.Currency) && !l.Currency.Equals("USD", StringComparison.OrdinalIgnoreCase))
            return null;

        var cond = (l.Condition ?? "").ToLowerInvariant();
        var condId = l.ConditionId ?? "";
        if (condId.Length > 0)
        {
            if (!UsedTierConditionIds.Contains(condId)) return null;
        }
        else
        {
            if (cond.Contains("parts") || cond.Contains("not working") || cond.Contains("pièces")) return null;
        }

        foreach (var rx in LaptopJunk) if (rx.IsMatch(title)) return null;

        // Model attribution: every match token + the GPU token (the GPU is part of
        // the model identity - a Legion 5 with a 3050 is a different model).
        var gpuToken = group.Gpu.ToLowerInvariant().Replace(" ", "");
        var gpuShort = gpuToken.Replace("gtx", "").Replace("rtx", "").Replace("rx", "");
        foreach (var model in LaptopCatalog.Models)
        {
            if (model.Gpu != group.Gpu) continue;
            if (!model.MatchTokens.All(t => title.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
            if (!title.Contains(gpuShort, StringComparison.OrdinalIgnoreCase)) continue;
            var part = new PartListing
            {
                Candidate = l, Series = LaptopCatalog.Series.First(s => s.Id == model.Id),
                Sockets = "", Resolution = model.Gpu,
            };
            var state = LaptopStateTokens.Where(t => t.rx.IsMatch(title)).Select(t => t.attr).ToList();
            if (state.Count > 0)
                part.FlagReason = $"state: {string.Join(", ", state)}";
            var median = medianBySeriesId(model.Id);
            return FinishEvaluation(part, title, condId, cond, median);
        }
        return null;   // no catalog model matches the title
    }
}
