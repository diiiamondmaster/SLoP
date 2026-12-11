using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SLoP.Core;

/// <summary>Options for the parts (RAM / drive) filter.</summary>
public sealed class PartFilterOptions
{
    public double SuspiciousMarketFraction { get; set; } = 0.40;
    /// <summary>Sellers below this positive-feedback percentage are flagged out of the
    /// stats (v6.4 owner spec: unrated/new sellers are usually gamers selling old
    /// gear and stay CLEAN - only genuinely bad-review percentages flag). 90% is the
    /// used-parts norm; anything under it is a bad-review seller.</summary>
    public double MinSellerFeedbackPct { get; set; } = 90.0;
    /// <summary>Absolute minimum total price for any part listing (scam floor).</summary>
    public decimal MinTotalUsd { get; set; } = 4m;
    /// <summary>v7.4: local store scrapers (Newegg/AliExpress) sell NEW items;
    /// the eBay rules only accept NEW for the x79/x99 board market. Local
    /// listings are allowed through the condition gate when this is on.</summary>
    public bool AllowNewCondition { get; set; }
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
    /// <summary>v6.3: "glass" | "solid" | "" (unstated).</summary>
    public string SidePanel { get; set; } = "";
    /// <summary>v6.3: largest radiator the case mounts (0 = unstated).</summary>
    public int RadiatorMm { get; set; }
    /// <summary>v6.3: maximum GPU length clearance in mm (0 = unstated).</summary>
    public int GpuLengthMm { get; set; }
    /// <summary>v6.3: maximum CPU-cooler height clearance in mm (0 = unstated).</summary>
    public int CpuCoolerHeightMm { get; set; }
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
    /// <summary>Monitors: sold without the stand.</summary>
    public bool NoStand { get; set; }
    /// <summary>Monitors: stated scratch / backlight bleed (a defect, not a reject).</summary>
    public bool CosmeticDamage { get; set; }
    /// <summary>v6.3: minor-defect panel (dead pixel / scratch / bleed) - routed
    /// to the series' "-defect" twin so defect prices never mix with clean ones.</summary>
    public bool Defect { get; set; }

    // ---- v6.1 laptop attributes ----
    /// <summary>Laptops: the line/series the title names ("Legion 5", "TUF").</summary>
    public string Line { get; set; } = "";
    /// <summary>Laptops: the brand the title names ("ASUS").</summary>
    public string Brand { get; set; } = "";
    /// <summary>Laptops: the CPU the title names ("i7-11800H").</summary>
    public string Cpu { get; set; } = "";
    /// <summary>Laptops: RAM GB stated in the title (0 = unstated).</summary>
    public int RamGb { get; set; }
    /// <summary>Laptops: storage GB stated in the title (0 = unstated).</summary>
    public int StorageGb { get; set; }
    /// <summary>Laptops: the anchored GPU score (GTX 1080 Ti = 100, mobile derated).</summary>
    public double GpuScore { get; set; }
    /// <summary>Laptops: the CPU score (CGS scale).</summary>
    public double CpuScore { get; set; }
    /// <summary>Laptops: the completeness states ("noram,nocharger").</summary>
    public string LaptopState { get; set; } = "";
    /// <summary>Laptops: the seller's READ marker.</summary>
    public bool ReadMarker { get; set; }
    /// <summary>v6.3: "yes" / "no" / "" (unstated) - does the machine ship with
    /// its charger/AC adapter?</summary>
    public string ChargerState { get; set; } = "";

    // ---- v6.3 laptop-charger attributes ----
    /// <summary>Chargers: the laptop brand the brick is built for ("DELL").</summary>
    public string ChargerBrand { get; set; } = "";
    /// <summary>Chargers: connector family ("USB-C", "slim tip", "barrel 7.4mm").</summary>
    public string ChargerConnector { get; set; } = "";
    /// <summary>Chargers: a universal/multi-brand brick.</summary>
    public bool ChargerUniversal { get; set; }

    // ---- v6.3 motherboard attributes ----
    /// <summary>Motherboards: DIMM slot count stated in the title (0 = unstated).</summary>
    public int RamSlots { get; set; }

    /// <summary>All v6.0/v6.1 attributes as one compact "k=v;k=v" string for the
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
            if (SidePanel.Length > 0) bits.Add($"side={SidePanel}");
            if (RadiatorMm > 0) bits.Add($"rad={RadiatorMm}");
            if (GpuLengthMm > 0) bits.Add($"gpulen={GpuLengthMm}");
            if (CpuCoolerHeightMm > 0) bits.Add($"cpuheight={CpuCoolerHeightMm}");
            if (Fans >= 0) bits.Add($"fans={Fans}");
            if (FanArgb) bits.Add("fanargb=1");
            if (Inches > 0) bits.Add($"inches={Inches}");
            if (Resolution.Length > 0) bits.Add($"res={Resolution}");
            if (RefreshHz > 0) bits.Add($"hz={RefreshHz}");
            if (Panel.Length > 0) bits.Add($"panel={Panel}");
            if (DeadPixel) bits.Add("dp=1");
            if (NoStand) bits.Add("nostand=1");
            if (CosmeticDamage) bits.Add("damage=1");
            if (Defect) bits.Add("defect=1");
            if (Brand.Length > 0) bits.Add($"brand={Brand}");
            if (Line.Length > 0) bits.Add($"line={Line}");
            if (Cpu.Length > 0) bits.Add($"cpu={Cpu}");
            if (RamGb > 0) bits.Add($"ram={RamGb}");
            if (StorageGb > 0) bits.Add($"storage={StorageGb}");
            if (GpuScore > 0) bits.Add($"gpuscore={GpuScore:0}");
            if (CpuScore > 0) bits.Add($"cpuscore={CpuScore:0}");
            if (LaptopState.Length > 0) bits.Add($"state={LaptopState}");
            if (ChargerState.Length > 0) bits.Add($"charger={ChargerState}");
            if (ReadMarker) bits.Add("read=1");
            if (ChargerBrand.Length > 0) bits.Add($"cbrand={ChargerBrand}");
            if (ChargerConnector.Length > 0) bits.Add($"cconn={ChargerConnector}");
            if (ChargerUniversal) bits.Add("cuniversal=1");
            if (RamSlots > 0) bits.Add($"ramslots={RamSlots}");
            foreach (var (k, v) in ExtraAttrs)
                if (k.Length > 0 && v.Length > 0) bits.Add($"{k}={v}");
            return string.Join(";", bits);
        }
    }

    /// <summary>v7.5: attributes of the web-store accessory series that have no
    /// typed field above - a fan's size and pack count, a paste's conductivity
    /// ("wmk=8.5"), a zip tie's length, a Wi-Fi adapter's standard. Appended to
    /// <see cref="AttrsString"/> in sorted key order.</summary>
    public SortedDictionary<string, string> ExtraAttrs { get; } = new(StringComparer.Ordinal);

    /// <summary>Sets one extra attribute (ignored when the value is empty).</summary>
    public void Attr(string key, string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        ExtraAttrs[key] = value;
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
        (Rx(@"\bfor\s+(?:dell|hp|lenovo|asus|acer|msi|toshiba|imac)"), "'for <system>' upgrade phrasing"),
        // v7.9: "*SEE PICT", "see pics for condition", "as pictured" - the seller
        // points at the photos instead of stating the condition. "Fully tested,
        // see pictures" does not match (no "for/of", no asterisk marker).
        (Rx(@"\*\s*see\s+pic|see\s+pic(?:s|tures?)?\s+(?:for|of)\b|see\s+photos?\s+(?:for|of)\b|as\s+pictured"), "seller asks to look at the pictures"),
    };

    /// <summary>v7.9 (P1): a standalone READ marker ("*** READ ***", "FOR READ",
    /// "*read*"). A read speed or rating is hardware wording and stays clean:
    /// "Read 3500MB/s", "Up to 5500 MB/s Read Speed", "Seq. Read Speeds", "Read/Write".
    /// v2.4 flagged every "read" in a title, which put real NVMe listings in review.</summary>
    private static readonly Regex ReadMarkerRx = new(
        @"\bread\b(?!\s*(?:write\b|/\s*write|speeds?\b|errors?\b|level\b|\d|iops?\b|cache\b|intensive\b|performance\b))|\*read\*", O);

    /// <summary>v7.9 (P5): the drive words that prove a "for Dell/HP/Lenovo" title
    /// is the drive itself (an OEM pull), not an accessory - the drive counterpart
    /// of <see cref="OemPullMarkerRx"/>.</summary>
    private static readonly Regex DrivePullMarkerRx = new(
        @"\b(?:ssd|hdd|nvme|hard\s+drive|hard\s+disk|solid\s+state|m\.2|msata|m?sata)\b", O);

    /// <summary>True when a "for Dell/HP/Lenovo" title is the RAM or the drive
    /// itself (an OEM pull) rather than an upgrade accessory for that system.</summary>
    public static bool OemUpgradeExcused(PartKind kind, string title) =>
        (kind == PartKind.Ram && OemPullMarkerRx.IsMatch(title)) || (kind == PartKind.Drive && DrivePullMarkerRx.IsMatch(title));

    /// <summary>True when the title carries a standalone READ marker ("*** READ ***").
    /// A read speed ("Read 3500MB/s") is hardware wording, not a marker.</summary>
    public static bool ReadMarker(string title) => ReadMarkerRx.IsMatch(title ?? "");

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
            : series.Kind is PartKind.Cooler or PartKind.Case or PartKind.Monitor or PartKind.Charger;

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
        // v7.9 (P6): the short generic words ("cpu", "fan", "cable") must start a
        // word - a category that merely contains those letters is not a junk category.
        return segments.Any(seg => JunkCategoryMarkers.Any(k => k.Length > 5 || k.Contains(' ')
            ? seg.Contains(k) : Regex.IsMatch(seg, @"\b" + Regex.Escape(k))));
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
        var newOk = AcceptsNewCondition(series) || _options.AllowNewCondition;   // x79/x99 + local new stores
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
        if (series.Kind == PartKind.Charger)
            return EvaluateCharger(series, l, title, condId, cond, marketMedianPerUnit);
        if (series.Kind == PartKind.Accessory)
            return EvaluateAccessory(series, l, title, condId, cond, marketMedianPerUnit);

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
        var isAioSeries = series.TypeId == "aio";
        var saysAio = Regex.IsMatch(title, @"\baio\b|all[-\s]?in[-\s]?one|liquid\s+(?:cooler|cooling)", O);
        if (isAioSeries && !saysAio) return null;
        if (!isAioSeries && saysAio) return null;
        if (series.Id.EndsWith("240") && !title.Contains("240")) return null;
        if (series.Id.EndsWith("280") && !title.Contains("280")) return null;
        if (series.Id.EndsWith("360") && !title.Contains("360")) return null;

        var p = PartListingParser.ParseCooler(title);
        if (p.Accessory) return Reject(l, series, "cooler accessory (bracket, mounting kit, paste, laptop heatsink)");
        // v7.2: laptop/OEM heatsink pulls are not CPU coolers. They say "heatsink /
        // CPU cooling fan", "genuine HP ...", or name a Satellite/ENVY/ThinkPad
        // model - none of which a desktop cooler title does. A desktop cooler that
        // says only "cooling fan" still needs a desktop marker (socket, 120/140mm,
        // heatpipes, TDP, a known cooler family) to pass.
        if (!saysAio)
        {
            if (p.Laptop) return Reject(l, series, "laptop / OEM heatsink, not a desktop CPU cooler");
            if (!Regex.IsMatch(title, @"\bcpu\s+cooler\b|\bair\s+cooler\b|\btower\s+cooler\b|\bheat\s?pipes?\b|\bheat\s?sink\b|\bcooling\s+fan\b|\bcooler\b", O))
                return Reject(l, series, "not a CPU cooler");
            if (Regex.IsMatch(title, @"\bcooling\s+fan\b|\bheatsink\s*/\s*cpu\b|\bgenuine\b|\boem\b", O) &&
                !p.Desktop)
                return Reject(l, series, "laptop pull with no desktop-cooler marker");
        }
        // v7.2: custom-loop components and fan packs are not AIOs. A reservoir,
        // G1/4 fitting, tube, coolant or bare heat exchanger belongs to a custom
        // loop; a "fan for AIO radiators" is an accessory; a radiator with no
        // AIO/liquid-cooler noun is a parts listing.
        if (Regex.IsMatch(title,
                @"\bg1\s*/\s*4\b|\breservoir\b|\bwater\s+tank\b|\bfitting\b|\btub(?:e|ing)\b|\bcoolant\b" +
                @"|\bwater\s?block\b|\bcpu\s+block\b|\bheat\s+exchanger\b|\bpump\s+cover\b", O))
            return Reject(l, series, "custom-loop component, not an AIO cooler");
        if (Regex.IsMatch(title, @"\bradiator\b", O) &&
            !Regex.IsMatch(title, @"\baio\b|all[-\s]in[-\s]one|liquid\s+(?:cpu\s+)?cooler|cpu\s+cooler|closed\s+loop|water\s+cooler", O))
            return Reject(l, series, "radiator / parts listing, not an AIO cooler");
        if (Regex.IsMatch(title, @"\bfans?\s+for\b|\bfor\s+(?:aio\s+)?radiators?\b|\bradiator\s+fans?\b|\bfan\s+(?:pack|kit)\b", O))
            return Reject(l, series, "fan pack or radiator fan, not a cooler");
        if (Regex.IsMatch(title, @"\buntested\b|\bas[-\s]?is\b|\bfor\s+parts\b|\bnot\s+working\b", O))
            return Reject(l, series, "untested / as-is / for-parts cooler");
        // An AIO title often says only "AIO 360mm" / "Liquid Freezer II 360" -
        // the AIO/liquid token is the noun. An air cooler must name cooler/heatsink.
        if (!saysAio && !Regex.IsMatch(title, @"\bcooler\b|\bheatsink\b|heat\s+sink|cooling", O))
            return Reject(l, series, "not a CPU cooler");
        if (Regex.IsMatch(title, @"\bheatsink\s+only\b|\bno\s+fans?\b|\bradiator\s+only\b|\bpump\s+only\b", O))
            return Reject(l, series, "incomplete unit (heatsink / radiator / pump only)");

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
        if (p.Accessory || p.NotCase) return null;         // panel / filter / fan pack / replacement / test bench / whole PC / laptop bag
        if (Regex.IsMatch(title, @"\bas[-\s]?is\b|\bfor\s+parts\b|\bnot\s+working\b", O)) return null;

        // v7.6: three board sizes. An ITX case goes to the ITX series and an
        // mATX case to the mATX one; E-ATX is tracked with ATX, as on the web
        // store side. A series for a small board needs the title to confirm it.
        var typeId = series.TypeId.Replace("-solid", "", StringComparison.Ordinal);
        if (typeId == "itx")
        {
            if (p.FormFactor != "ITX") return null;
        }
        else if (typeId == "matx")
        {
            if (p.FormFactor != "mATX") return null;       // mATX series needs a confirmed small case
        }
        else if (p.FormFactor is "mATX" or "ITX")
        {
            return null;                                    // wrong form factor for the ATX series
        }

        // v6.3: glass and sheet-metal cases are separate series. The glass series
        // takes explicit glass/window wording AND unstated panels (most value
        // cases never say "tempered glass"); the "-solid" series takes only
        // explicit solid/steel/no-window wording, so a glass tower can never land
        // in the sheet-metal price history. Unknown panels stay in the base series
        // without a review flag - they are normal cases, not suspects.
        var wantSolid = series.TypeId.EndsWith("-solid", StringComparison.Ordinal);
        if (wantSolid && p.SidePanel != "solid") return null;
        if (!wantSolid && p.SidePanel == "solid") return null;

        var part = new PartListing
        {
            Candidate = l, Series = series,
            BoardForm = p.FormFactor, Bays35 = p.Bays35, Bays25 = p.Bays25,
            Glass = p.Glass, SidePanel = p.SidePanel,
            RadiatorMm = p.RadiatorMm, GpuLengthMm = p.GpuLengthMm,
            CpuCoolerHeightMm = p.CpuCoolerHeightMm,
            Fans = p.Fans, FanArgb = p.FanArgb,
        };
        if (p.FormFactor.Length == 0)
            part.FlagReason = "form factor not stated - assumed ATX, verify before buying";
        if (Regex.IsMatch(title, @"\bincludes?\s+(?:a\s+)?(?:\d{3,4}w\s+)?psu\b|\bwith\s+(?:a\s+)?(?:\d{3,4}w\s+)?psu\b|\bbare\s*bones?\b", O))
            part.FlagReason = string.Join("; ", new[] { part.FlagReason, "includes a PSU (budget avoids a duplicate)" }.Where(f => f.Length > 0));
        return FinishEvaluation(part, title, condId, cond, median);
    }

    /// <summary>v6.0 monitor evaluation: the parsed size and resolution must match
    /// the series (size band x resolution x panel family); the refresh rate, panel
    /// type and dead-pixel note are listing attributes.</summary>
    private PartListing? EvaluateMonitor(PartSeries series, ListingCandidate l, string title, string condId, string cond, double? median)
    {
        var p = PartListingParser.ParseMonitor(title);
        // v7.9: monitor rejects are counted with a reason (P8). A bare LCD panel
        // is the repair-part trade, not a monitor.
        if (p.BarePanel) return Reject(l, series, "bare LCD panel, not a monitor");
        if (p.Accessory) return Reject(l, series, "monitor accessory (stand, board or panel only)");
        if (p.AmbiguousSize) return Reject(l, series, "multi-size listing - the price is only the smallest size");
        if (p.Inches is < 20 or > 45)
            return Reject(l, series, p.Inches == 0 ? "screen size not stated" : $"{p.Inches} inch is not a tracked desktop monitor size");
        // v6.3: a monitor sold for parts / not working is never a working panel,
        // even when the seller left the condition id on a used grade.
        if (Regex.IsMatch(title, @"\bfor\s+parts\b|\bparts\s+only\b|\bas[-\s]?is\b|\bnot\s+working\b|\bno\s+power\b|\bcracked\s+screen\b|\bbroken\s+screen\b", O))
            return null;
        var sizeBand = MonitorBandOf(p.Inches);
        if (sizeBand == 0) return Reject(l, series, $"{p.Inches} inch is outside every tracked size band");
        var seriesInches = int.TryParse(
            series.Id.Split('-')[1], System.Globalization.CultureInfo.InvariantCulture, out var si) ? si : 0;
        if (seriesInches > 0 && sizeBand != seriesInches) return null;   // wrong size band
        var wantRes = series.Id.Contains("1080p") ? "1080p" : series.Id.Contains("1440p") ? "1440p" : "4K";
        if (p.Resolution.Length > 0 && p.Resolution != wantRes) return null;   // contradictory resolution
        if (p.Resolution.Length == 0) return null;               // resolution must be stated
        var isOledSeries = series.Id.EndsWith("-oled");
        if (isOledSeries && p.Panel != "OLED") return null;
        if (!isOledSeries && p.Panel == "OLED") return null;
        if (Regex.IsMatch(title, @"\bdead\s+screen\b|\bno\s+display\b|\bblack\s+screen\b|\blines\s+on\s+screen\b", O))
            return null;                                    // dead panel, not a working monitor

        // v6.3: minor defects (dead pixel / scratch / bleed) have their own
        // "-defect" series. A clean series never takes them; a defect series
        // never takes a clean panel. That is the separation the owner asked for.
        var defect = p.DeadPixel || p.CosmeticDamage;
        var defectSeries = series.Id.EndsWith("-defect", StringComparison.Ordinal);
        if (defect != defectSeries) return null;

        var part = new PartListing
        {
            Candidate = l, Series = series, Inches = p.Inches, Resolution = p.Resolution,
            RefreshHz = p.RefreshHz, Panel = p.Panel, DeadPixel = p.DeadPixel,
            NoStand = p.NoStand, CosmeticDamage = p.CosmeticDamage, Defect = defect,
        };
        var flags = new List<string>();
        // On the defect series the defect is the point - not a review flag. On
        // the clean series the defect gate above already returned null, so these
        // flags only ever describe stand state and the like.
        if (!defectSeries && p.DeadPixel)
            flags.Add("minor dead pixel(s) stated in title - priced accordingly, shown for review");
        if (p.NoStand)
            flags.Add("no stand included - VESA arm or a separate stand needed");
        if (!defectSeries && p.CosmeticDamage)
            flags.Add("cosmetic damage stated (scratch / backlight bleed) - priced accordingly");
        if (flags.Count > 0) part.FlagReason = string.Join("; ", flags);
        return FinishEvaluation(part, title, condId, cond, median);
    }

    /// <summary>v7.4: Wi-Fi adapters and case fans. These are simple
    /// single-item products: the title must name the product family, and a
    /// 140mm fan must not be sold as 120mm (or the reverse). Everything else is
    /// the shared junk/condition/price tail.</summary>
    private PartListing? EvaluateAccessory(PartSeries series, ListingCandidate l, string title,
        string condId, string cond, double? median)
    {
        var cat = (l.PrimaryCategory ?? "").ToLowerInvariant();
        if (cat.Contains("laptop") && !cat.Contains("adapter")) return null;
        if (Regex.IsMatch(title, @"\bfor\s+parts\b|\bbroken\b|\bnot\s+working\b", O)) return null;

        var t = series.TypeId;
        var flags = new List<string>();
        if (t.StartsWith("wifi", StringComparison.Ordinal))
        {
            if (!Regex.IsMatch(title, @"\bwi-?fi\b|wireless|802\.11", O)) return null;
            // v7.9: an M.2 / mini-PCIe / CNVi module is not a full-size PCIe card.
            if (series.Id.StartsWith("wifi-pcie", StringComparison.Ordinal) &&
                Regex.IsMatch(title, @"\bm\.?\s?2\b|\bngff\b|\bm(?:ini)?\s*-?\s*pci-?e\b|\bcmv?io2?\b|\bcnvi", O))
                flags.Add("M.2/mini-PCIe card, not a full-size PCIe card");
        }
        else if (t is "fan-120" or "fan-140")
        {
            if (!Regex.IsMatch(title, @"\bfan\b", O)) return null;
            var is140 = Regex.IsMatch(title, @"\b140\s*mm\b", O);
            if (t == "fan-140" && !is140) return null;
            if (t == "fan-120" && is140) return null;
        }
        else
        {
            // v7.9: a fan splitter / hub calls itself an extension cable too.
            if (series.Id.StartsWith("cable-ext", StringComparison.Ordinal) &&
                Regex.IsMatch(title, @"\bsplitters?\b|\bfan\s+hubs?\b|\b1\s*to\s*[234]\b", O))
                return Reject(l, series, "fan splitter/hub, not an extension cable");
            // v7.9 (P2): every other accessory family names its own product - a
            // paste title says paste/compound, an extension cable says extension, a
            // zip tie says tie. A title that names none of that is not this accessory.
            var word = series.Id.StartsWith("paste-", StringComparison.Ordinal) ? @"\bpaste\b|\bcompound\b|\bgrease\b"
                : series.Id.StartsWith("zip-ties", StringComparison.Ordinal) ? @"zip\s*-?\s*tie|cable\s*-?\s*tie"
                : series.Id.StartsWith("cable-ext", StringComparison.Ordinal) ? @"\bextensions?\b"
                : series.Id.StartsWith("ram-heatsink", StringComparison.Ordinal) ? @"heat\s?sink"
                : series.Id.StartsWith("argb-controller", StringComparison.Ordinal) ? @"\bcontrollers?\b|\bhubs?\b"
                : "";
            if (word.Length == 0 || !Regex.IsMatch(title, word, O))
                return Reject(l, series, "not this accessory product");
        }

        var part = new PartListing { Candidate = l, Series = series, CapacityGb = 0 };
        if (flags.Count > 0) part.FlagReason = string.Join("; ", flags);
        return FinishEvaluation(part, title, condId, cond, median);
    }

    /// <summary>v6.3 laptop-charger evaluation: the title must be the AC brick
    /// (charger/adapter/power supply), state the wattage this series tracks, and
    /// not be a cable/tip/car/power-bank accessory. Brand and connector are
    /// listing attributes so the laptop list can point at the right brick.</summary>
    private PartListing? EvaluateCharger(PartSeries series, ListingCandidate l, string title, string condId, string cond, double? median)
    {
        var cat = (l.PrimaryCategory ?? "").ToLowerInvariant();
        // The laptop itself lives in "PC Laptops & Netbooks"; a charger title can
        // legitimately sit in "Laptop Power Adapters/Chargers" or the generic
        // "Laptop & Desktop Accessories" leaf.
        if (cat.Contains("laptops & netbooks") || cat.Contains("pc laptops"))
            return null;
        if (Regex.IsMatch(title, @"\bfor\s+parts\b|\bparts\s+only\b|\bas[-\s]?is\b|\bnot\s+working\b|\bno\s+power\b|\bdead\b|\bbroken\b|\buntested\b", O))
            return null;
        if (!PartListingParser.IsChargerTitle(title)) return null;      // not the brick

        var p = PartListingParser.ParseCharger(title);
        if (p.PhoneCharger) return Reject(l, series, "phone charger");
        if (p.Accessory) return null;                                  // cable / tip / car charger / power bank
        if (p.WattageAmbiguous)
        {
            return new PartListing
            {
                Candidate = l, Series = series, CapacityGb = 0,
                RejectReason = "multi-wattage pick-list (price is only the cheapest option)",
            };
        }
        if (p.WattageW == 0) return null;
        if (Math.Abs(p.WattageW - series.WattageW) > Math.Max(5, series.WattageW * 0.03)) return null;

        var part = new PartListing
        {
            Candidate = l, Series = series,
            ChargerBrand = p.Brand, ChargerConnector = p.Connector,
            ChargerUniversal = p.Universal,
        };
        var flags = new List<string>();
        if (p.Universal)
            flags.Add("universal/multi-brand charger - verify the tip fits your model");
        if (p.Brand.Length == 0)
            flags.Add("brand not stated - verify connector compatibility");
        if (p.MultiPort)
            flags.Add("multi-port USB charger - check the wattage on one port");
        if (flags.Count > 0) part.FlagReason = string.Join("; ", flags);
        return FinishEvaluation(part, title, condId, cond, median);
    }

    /// <summary>The tracked size band for a parsed diagonal: nearest of 24/27/32
    /// within 1.5", else 0 (22" and 30" have no tracked band and must not pollute
    /// the 24" and 32" series).</summary>
    public static int MonitorBandOf(int inches)
    {
        int[] bands = { 24, 27, 32 };
        var best = bands.OrderBy(b => Math.Abs(b - inches)).First();
        return Math.Abs(best - inches) <= 1.5 ? best : 0;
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

        // Price sanity. RAM/drives are judged per GB (the scam floor and the typo
        // ceiling); every other kind is judged in absolute dollars. v6.0 called
        // Bounds() for coolers/cases/monitors/laptops too, and Bounds() answered
        // with DriveType(typeId)! - null for those kinds, the exact
        // NullReferenceException that killed every v6.0 cooler/monitor/laptop scan.
        if (part.Series.Kind is PartKind.Ram or PartKind.Drive)
        {
            var perGb = part.PerGb;
            var (minPerGb, maxPerGb) = Bounds(part.Series);
            if (perGb < minPerGb || perGb > maxPerGb)
            {
                part.RejectReason = $"${perGb:F3}/GB outside sanity range ${minPerGb:F3}-${maxPerGb:F2}/GB";
                return part;
            }
        }
        else
        {
            var (minUsd, maxUsd) = part.Series.Kind == PartKind.Accessory
                ? AccessoryBounds(part.Series) : AbsoluteBounds(part.Series.Kind);
            if ((double)part.Total < minUsd || (double)part.Total > maxUsd)
            {
                part.RejectReason = $"${(double)part.Total:F2} outside sanity range ${minUsd:F0}-${maxUsd:F0}";
                return part;
            }
        }

        // ---- everything below only flags ----
        // Sub-evaluators may have seeded their own flags (drive: 2.5-inch form factor,
        // stated health band) - keep those first, then the generic review signals.
        var flags = new List<string>();
        if (!string.IsNullOrWhiteSpace(part.FlagReason))
            flags.AddRange(part.FlagReason.Split(';').Select(f => f.Trim()).Where(f => f.Length > 0));
        // v7.9 (P10): the scam floor never sits above an accessory family's own
        // price floor - a $2.50 pack of zip ties is normal, a $2.50 cooler is not.
        var floor = part.Series.Kind == PartKind.Accessory
            ? Math.Min(_options.MinTotalUsd, (decimal)AccessoryBounds(part.Series).min) : _options.MinTotalUsd;
        if (part.Total < floor)
            flags.Add($"${part.Total:F2} total below ${floor:F0} scam floor - click to check");
        foreach (var (rx, label) in FlagPatterns)
            if (rx.IsMatch(title)) { flags.Add(label); break; }
        // v6.1: the READ marker is a disclosure signal everywhere, not just GPUs.
        if (ReadMarkerRx.IsMatch(title))
            flags.Add("seller asks to read the description");
        // v5.0 (database replay): OEM pulls legitimately end with a compatibility
        // suffix - "Samsung 8GB DDR5 4800 UDIMM Non-ECC PC5-4800B-U for DELL HP
        // Lenovo". A memory-form marker in the title means this is the module
        // itself, not an accessory, so the "for <system>" review flag is dropped.
        if (part.Series.Kind is PartKind.Ram or PartKind.Drive && flags.Contains("'for <system>' upgrade phrasing") &&
            OemUpgradeExcused(part.Series.Kind, title))
            flags.Remove("'for <system>' upgrade phrasing");
        // v7.2: "for Intel X399 socket TR4" is how board sellers phrase compatibility;
        // the 'for <system>' accessory flag is for RAM/PSU listings, not boards.
        if (part.Series.Kind == PartKind.Motherboard)
            flags.Remove("'for <system>' upgrade phrasing");
        if (condId.Length == 0 && cond.Length > 0 && !cond.StartsWith("used") && !cond.Contains("occasion"))
            flags.Add($"condition: {part.Candidate.Condition}");
        // v6.4 (owner spec): the feedback SCORE is never a signal - an unrated
        // seller is usually a gamer selling old gear, and eBay's buyer protection
        // makes that a bet worth taking. Only a genuinely bad positive-feedback
        // PERCENTAGE flags the listing (and only into the review queue).
        if (part.Candidate.SellerFeedbackPct is double pct and > 0 && pct < _options.MinSellerFeedbackPct)
            flags.Add($"seller feedback {pct:0.#}% positive");
        // v3.0: unknown shipping is not a suspicion signal (see ListingFilter's note).
        if (marketMedianPerUnit is > 0 && MedianUnit(part.Series, part) is { } unit &&
            unit < _options.SuspiciousMarketFraction * marketMedianPerUnit)
            flags.Add($"{UnitLabel(part.Series)} {unit:F2} = {(int)(100 * unit / marketMedianPerUnit)}% of market median");

        part.FlagReason = string.Join("; ", flags.Distinct());
        return part;
    }

    /// <summary>The market unit the suspicious-price check compares (RAM: $/GB, everything else: $).</summary>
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

    /// <summary>Absolute-dollar sanity bounds for the kinds that are not priced per
    /// GB (v6.1). Wide enough to keep real market spread, tight enough to drop the
    /// $5 "cooler" and the $9,999 typo.</summary>
    public static (double min, double max) AbsoluteBounds(PartKind kind) => kind switch
    {
        PartKind.Cooler => (8.0, 600.0),
        PartKind.Case => (10.0, 900.0),
        PartKind.Monitor => (18.0, 3500.0),
        PartKind.Laptop => (100.0, 6000.0),
        PartKind.Charger => (5.0, 400.0),
        PartKind.Accessory => (3.0, 300.0),
        PartKind.Psu or PartKind.Motherboard => (4.0, 2000.0),
        _ => (0.0, double.MaxValue),
    };

    /// <summary>v7.9 (P9): price bounds per accessory family. One $3-$300 range
    /// for every accessory let a $250 "zip tie" pass and flagged a $2.50 pack of
    /// ties as a scam. Fans and Wi-Fi keep the old floor so their flags do not move.</summary>
    public static (double min, double max) AccessoryBounds(PartSeries s)
    {
        var id = s.Id;
        if (id.StartsWith("paste-", StringComparison.Ordinal)) return (1.0, 120.0);
        if (id.StartsWith("zip-ties", StringComparison.Ordinal)) return (1.0, 40.0);
        if (id.StartsWith("cable-ext", StringComparison.Ordinal)) return (1.0, 80.0);
        if (id.StartsWith("ram-heatsink", StringComparison.Ordinal)) return (2.0, 90.0);
        if (id.StartsWith("argb-controller", StringComparison.Ordinal)) return (3.0, 80.0);
        if (id.StartsWith("fan-140", StringComparison.Ordinal)) return (3.0, 90.0);
        if (id.StartsWith("fan-120", StringComparison.Ordinal)) return (3.0, 60.0);
        if (id.StartsWith("wifi-usb", StringComparison.Ordinal)) return (3.0, 120.0);
        if (id.StartsWith("wifi-pcie", StringComparison.Ordinal)) return (3.0, 400.0);
        return (3.0, 300.0);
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
        // v7.2: "*BOARD ONLY*" and "*REPAIRED*" are not a working board - the
        // owner's live LGA1700 list had a repaired board-only listing at $49.
        Rx(@"\bboard\s+only\b|\bmotherboard\s+only\b|\brepaired\b|\brepair\s+required\b"),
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

    /// <summary>v7.9: a listing thrown out for a named reason (counted in the scan
    /// log, never in the stats) - the same shape the multi-wattage reject uses.</summary>
    private static PartListing Reject(ListingCandidate l, PartSeries series, string reason) =>
        new() { Candidate = l, Series = series, CapacityGb = 0, RejectReason = reason };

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
        // v3.0: x79/x99 accept NEW boards too (owner spec). v7.4: local stores
        // (Newegg/AliExpress) sell new boards too.
        var newOk = AcceptsNewCondition(series) || _options.AllowNewCondition;
        if (condId.Length > 0 && !UsedTierConditionIds.Contains(condId) &&
            !(newOk && NewTierConditionIds.Contains(condId))) return null;
        if (condId.Length == 0 && (cond.Contains("parts") || cond.Contains("not working") ||
            (!newOk && Regex.IsMatch(cond, @"(?<!like )\bnew\b|neuf")))) return null;

        foreach (var rx in MoboJunk) if (rx.IsMatch(title)) return null;

        var p = MoboParser.Parse(title);
        // v7.9: the junk rejects name their reason in the scan log.
        if (p.ServerBlade) return Reject(l, series, "server blade board");
        if (p.OemOrLaptop) return null;                     // Dell/HP/Lenovo/SFF/AIO/laptop
        if (p.ComboBundle) return Reject(l, series, "board + CPU/RAM bundle - the price is not for the board alone");
        if (p.AccessoryProduct) return null;                // shields, brackets, cables
        if (p.ShieldMissing) return null;                   // user spec: boards WITH a shield
        if (p.SocketAmbiguous || p.Socket.Length == 0) return null;
        if (p.Socket != series.CapacityLabel) return null;  // socket must be confirmed
        // v7.2: X99 is DDR4-only. A "X99 motherboard DDR3" title is either a mislabeled
        // LGA2011 board or a bundle - either way it cannot anchor an X99 price.
        if (p.Socket == "LGA 2011-3" && Regex.IsMatch(title, @"\bddr3\b", O)) return null;
        // Form factor: ATX/mATX tracked today; ITX/EATX rejected but parsed for later.
        if (p.FormFactor is "MiniITX" or "EATX") return null;

        var part = new PartListing
        {
            Candidate = l, Series = series, CapacityGb = 0,
            FormFactor = p.FormFactor,
            RamSlots = p.RamSlots,
        };

        // Sanity: a working ATX consumer board costs ~$30+; under $0.5/W-equivalent
        // is a scam listing.
        if (l.Total < 18m || l.Total > 1600m)
        {
            part.RejectReason = $"${l.Total:F2} outside the board sanity range";
            return part;
        }

        var flags = new List<string>();
        // v7.9: "Replacement for <CPU>" names a CPU next to the board (the owner's
        // data stored "X79 ... Replacement for E5 2660v2" as a board-only price).
        // Not a reject - the board may well be sold alone - but never counted.
        if (p.ComboSuspect) flags.Add("may be sold as a board + CPU set - verify the price is for the board alone");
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
        if (p.NonStandard) return Reject(l, series, "not a standard ATX power supply (pico / DC-DC / external unit)");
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
    /// <summary>v7.9: an M.2 2230 / 2242 stick needs an adapter in most desktops;
    /// 2280 is the normal size and is not flagged.</summary>
    private static readonly Regex ShortStickRx = Rx(@"\b(?:2230|2242)\b");
    /// <summary>v7.9: drive brands the owner's reliability list leaves out (the
    /// no-name labels at the cheap end of the stores). Only a NAMED off-list brand
    /// is flagged; a title that names no brand at all is not.</summary>
    private static readonly Regex DriveOffListBrandRx = Rx(
        @"\bfanxiang\b|\bkingspec\b|\boscoo\b|\bbestoss\b|\btimetec\b|\bgudga\b|\bhajaan\b|\bdogfish\b|\bkingshark\b|\bkingdata\b|\bztc\b");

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
        if (series.TypeId == "nvme" && ShortStickRx.IsMatch(title))
            driveFlags.Add("short 2230/2242 stick - needs an adapter in most desktops");
        if (DriveOffListBrandRx.IsMatch(title))
            driveFlags.Add("drive brand not on the reliability list - verify the capacity");
        if (p.HealthPct is >= 40 and < 70) driveFlags.Add($"stated health {p.HealthPct}%");
        part.FlagReason = string.Join("; ", driveFlags);
        return part;
    }
}

// ================================ v6.1: gaming laptops ================================

public partial class PartListingFilter
{
    /// <summary>v6.1 laptop evaluation. v6.0 required the title to name a catalog
    /// model with ALL match tokens, and its junk list negated ram/ssd/cpu/gpu/
    /// display - words in virtually every gaming-laptop title - so no laptop ever
    /// passed. Now: accessory and parts-only titles are rejected, the catalog model
    /// is matched when its line tokens + the GPU token appear, and everything else
    /// lands in the GPU family's GENERIC series. Completeness states are attrs and
    /// flags; missing RAM/SSD/charger is a real discount, not a reject.</summary>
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

        var p = PartListingParser.ParseLaptop(title);
        if (p.Accessory || p.PartsOnly) return null;

        // The GPU the title names must be the family this search asked for; a
        // title with no GPU token at all is accepted only when a catalog model
        // matched (the model implies the GPU).
        var gpuShort = group.Gpu.ToLowerInvariant().Replace(" ", "");
        var titleHasGpu = p.Gpu.Length > 0 &&
                          p.Gpu.Replace(" ", "").Equals(gpuShort, StringComparison.OrdinalIgnoreCase);

        // Model attribution: prefer the model with the MOST line tokens (so a
        // "Legion 5 Pro" never lands in the plain "Legion 5" series), and only
        // when the title's CPU agrees with the model's CPU. A mismatch (an i9
        // Omen 16 vs the catalog's i7 model) goes to the generic family series
        // instead of being attributed to the wrong model.
        LaptopModel? model = null;
        foreach (var m in LaptopCatalog.Models
                     .Where(m => m.Gpu == group.Gpu)
                     .Where(m => m.MatchTokens.All(t => title.Contains(t, StringComparison.OrdinalIgnoreCase)))
                     .Where(m => title.Contains(gpuShort.Replace("gtx", "").Replace("rtx", "").Replace("rx", ""), StringComparison.OrdinalIgnoreCase))
                     .Where(m => ModelTakesTitle(m, title))
                     .OrderByDescending(m => m.MatchTokens.Count))
        {
            if (!LaptopCpuMatches(m.Cpu, p.Cpu)) continue;
            model = m;
            break;
        }
        if (model == null && !titleHasGpu) return null;      // neither a model nor this GPU

        var series = model != null
            ? LaptopCatalog.Series.First(s => s.Id == model.Id)
            : LaptopCatalog.GenericSeries.First(s => s.Id == LaptopCatalog.GenericIdOf(group.Gpu));
        var gpuScore = model?.GpuScore ?? LaptopCatalog.GpuScoreOf(group.Gpu);
        var cpuScore = model?.Cgs ?? LaptopCatalog.CpuScoreOf(p.Cpu);

        var part = new PartListing
        {
            Candidate = l, Series = series,
            Sockets = "", Resolution = group.Gpu,
            Brand = p.Brand, Line = model?.Name ?? "", Cpu = p.Cpu,
            RamGb = p.RamGb, StorageGb = p.StorageGb,
            GpuScore = gpuScore, CpuScore = cpuScore,
            LaptopState = string.Join(",", p.States),
            ChargerState = p.ChargerState,
            ReadMarker = p.ReadMarker,
        };
        var flags = new List<string>();
        if (p.States.Count > 0)
            flags.Add($"state: {string.Join(", ", p.States)}");
        if (p.ReadMarker)
            flags.Add("seller asks to read the description");
        // v7.9: a laptop sold without its charger, or together with more than
        // itself, is not comparable with a complete unit of the same series.
        if (p.ChargerState == "no") flags.Add("no charger/AC adapter included");
        if (LaptopBundleRx.IsMatch(title)) flags.Add("sold with extra items (bundle)");
        if (flags.Count > 0) part.FlagReason = string.Join("; ", flags);
        var median = medianBySeriesId(series.Id);
        return FinishEvaluation(part, title, condId, cond, median);
    }

    /// <summary>v7.9: a laptop sold with more than itself ("+ Portable Monitor",
    /// "+ Bundle", "plus mouse"). Storage sums ("1TB+1TB SSD") are not bundles.</summary>
    private static readonly Regex LaptopBundleRx = Rx(
        @"\+\s*(?:portable\s+|external\s+)?monitors?\b|\+\s*bundle\b|\bbundles?\b|\bcombos?\b|plus\s+(?:monitor|mouse|headset|bag|dock|stand)");

    /// <summary>True when the laptop title says it is sold together with other items.</summary>
    public static bool LaptopBundle(string title) => LaptopBundleRx.IsMatch(title ?? "");

    /// <summary>The size class a laptop title states (15 for a 15.6" panel, 17 for a
    /// 17.3" one); 0 when it states none.</summary>
    public static int LaptopSizeOf(string title)
    {
        var m = LaptopInchRx.Match(title ?? "");
        if (!m.Success || !double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out var v)) return 0;
        return v < 15.5 ? (int)Math.Round(v) : v < 16 ? 15 : v < 17 ? 16 : (int)Math.Round(v);
    }

    private static readonly Regex LaptopInchRx = Rx(@"(?<![\d.])(1[0-9](?:\.\d)?)\s*(?:inch\b|in\b|[\x22\u2033\u201d])");
    /// <summary>The screen size a named series carries in its id ("-15-rtx3070").</summary>
    private static readonly Regex LaptopSeriesSizeRx = Rx(@"-(1\d)-(?:rtx|gtx|rx)");

    /// <summary>v7.9: a named series whose id carries a screen size must not take
    /// another size: a 17.3" Nitro 5 is a different, dearer machine than the 15"
    /// one, so it goes to the GPU family's generic series instead.</summary>
    private static bool ModelTakesTitle(LaptopModel m, string title)
    {
        var size = LaptopSeriesSizeRx.Match(m.Id);
        if (!size.Success) return true;
        var want = int.Parse(size.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var have = LaptopSizeOf(title);
        return have == 0 || have == want;
    }

    /// <summary>True when the title's CPU is compatible with the catalog model's
    /// CPU. A bare family token ("i7", "Ryzen 7") accepts; a full model token
    /// ("i9-12900H") must match the model's own token, otherwise the listing is
    /// not that model.</summary>
    private static bool LaptopCpuMatches(string modelCpu, string titleCpu)
    {
        if (string.IsNullOrWhiteSpace(modelCpu) || string.IsNullOrWhiteSpace(titleCpu)) return true;
        static string Norm(string s)
        {
            var lower = s.ToLowerInvariant().Replace("intel", "").Replace("amd", "");
            return new string(lower.Where(char.IsLetterOrDigit).ToArray());
        }
        var want = Norm(modelCpu);
        var have = Norm(titleCpu);
        if (have.Length <= 4) return true;                    // "i7" / "ryzen7" - family only
        return want.Contains(have) || have.Contains(want);
    }
}
