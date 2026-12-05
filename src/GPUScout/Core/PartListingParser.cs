using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GPUScout.Core;

/// <summary>RAM attributes parsed from a listing title.</summary>
public sealed class RamParse
{
    public int DdrGeneration;          // 3, 4 or 5 (0 = none found)
    public bool LaptopDimm;             // SO-DIMM / 204-260-262-pin / laptop / notebook / chromebook markers
    /// <summary>Any ECC wording ("ECC", "PC4-21300E"); "Non-ECC" is excluded.
    /// v2.1: ECC wording now ROUTES to the Registered ECC families instead of rejecting.</summary>
    public bool EccMention;
    /// <summary>Registered / server wording ("Registered", "RDIMM", "Reg Memory",
    /// "D-R", PC4-21300R suffix, "server"). Routes to the Reg ECC families.</summary>
    public bool RegisteredMention;
    /// <summary>Unbuffered wording with ECC ("ECC unbuffered", "UDIMM ECC") - a rare
    /// product that belongs to neither consumer nor registered series.</summary>
    public bool UnbufferedEcc;
    /// <summary>Legacy combined flag: true for any ECC/registered/server wording.</summary>
    public bool EccOrServer;
    public bool WrongGeneration;       // DDR2 / LPDDR / DDR (ancient) tokens
    public int SpeedMt;                // 0 = unknown
    public bool SpeedAmbiguous;        // two different speeds in the title
    public double TotalGb;             // 0 = unknown
    public int Sticks = 1;             // 1, 2, 4 or 8 (others = -1 => unsupported kit)
    public bool SticksUnsupported;     // 3/6-stick kits and such
}

/// <summary>Drive attributes parsed from a listing title.</summary>
public sealed class DriveParse
{
    public bool IsSsd;                 // "ssd"/"solid state" token
    public bool IsHdd;                 // "hdd"/"hard drive"/"hard disk" token
    public bool IsNvme;                // nvme/pcie/m.2 token
    public bool IsM2Sata;              // M.2/NGFF + SATA
    public bool IsSata;                // bare SATA token (2.5" SSD world)
    public bool IsSas;                 // SAS enterprise interface
    public bool AppleProprietary;      // Apple blade SSD (macbook/655-xxxx/SSPOLARIS...)
    public int PcieGen;                // explicit generation token: 3/4/5, 0 = none
    public bool GenConflict;           // e.g. "PCIe 4.0 x4 / Gen3" or Gen5+Gen4 in one title
    public int ModelGen;               // from the known-model table (0 = unknown)
    public bool ModelGenConflict;      // title names models of two generations
    public double CapacityGb;          // 0 = unknown
    public bool CapacityAmbiguous;     // multiple different capacities / pick lists
    public int Rpm;                    // stated spindle speed (7200, 5400...), 0 = unstated
    public int SataGbps;              // stated SATA link speed (6, 3, 1.5), 0 = unstated
    /// <summary>Stated drive health percentage ("89% Health", "Low Health (40%)"),
    /// -1 = unstated. v2.1: deeply worn drives are rejects, not data points.</summary>
    public int HealthPct = -1;
    /// <summary>Health wording that is a reject outright ("bad health", "failing").</summary>
    public bool HealthBad;
    /// <summary>2.5-inch form factor stated (HDD series: laptop-size drives).</summary>
    public bool Is25Inch;
}

/// <summary>PSU attributes parsed from a listing title (v1.8).</summary>
public sealed class PsuParse
{
    public int WattageW;               // stated wattage (650, 850...), 0 = none
    public bool WattageAmbiguous;      // several different wattages (drop-down listing)
    public bool NameBrand;             // title names an allow-listed PSU brand
    public string Brand = "";          // the matched allow-listed brand
    public bool Modular;                // modular / semi-modular wording
    public bool SemiModular;             // "semi-modular" (v3.0: a filter dimension)
    public bool FullyModular;            // "fully/full modular"
    public bool CablesMissing;          // "no cables" / "cables not included" / "cables missing"
    public bool UnitOnly;               // "UNIT ONLY" / "PSU only" (v3.0)
    public bool CablesAreTheProduct;   // "cables only" / "modular cable kit"
    public bool NonAtxFormFactor;      // SFX / TFX / Flex ATX / server-redundant units
    public bool MultiPack;              // "2x PSU", "lot of 2 power supplies"
}

/// <summary>Parses RAM, drive and PSU listing titles into structured attributes.
/// Every pattern here was validated against live eBay search results; when a
/// title does not clearly state an attribute, the result is "unknown" and the
/// filter rejects the listing - never guesses.
///
/// v1.7 rules that came in with this parser:
///  - Laptop DIMMs are DETECTED (SO-DIMM/204-260-262-pin/laptop/notebook/chromebook/
///    macbook markers) so the filter can route them to the laptop families instead
///    of rejecting them; desktop DDR4/DDR5 series now contain exactly zero laptop
///    DIMMs and laptop RAM has its own families.
///  - Kit notation ("2x8GB", "(1x16GB)", "Only 1 Stick 4GB") takes precedence over
///    bare capacity tokens, and provenance phrases ("pulled from a 32GB kit",
///    "out of a 32GB kit") are stripped before capacity parsing - so a single 16GB
///    stick that used to land in the 32GB bucket (kit it came FROM) now lands in
///    16GB / 1 stick.
///  - Multi-capacity titles ("128GB 256GB 512GB") are marked ambiguous instead of
///    silently using the largest token; the pipeline expands those listings into
///    per-variant items via the item-group endpoint.</summary>
public static partial class PartListingParser
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    // ---------------- RAM ----------------

    private static readonly Regex DdrGenRx = new(@"\bddr\s?([345])l?\b|\bpc([345])l?\b", O);
    private static readonly Regex WrongGenRx = new(@"\bddr2\b|\bddr\b(?!r[345])|\blpddr", O);

    /// <summary>SO-DIMM markers: the physical form factor words, the pin counts unique
    /// to SO-DIMMs (204-pin DDR3, 260-pin DDR4, 262-pin DDR5) and the machine types
    /// that only ever take SO-DIMMs. A desktop UDIMM title never carries any of these.</summary>
    private static readonly Regex LaptopDimmRx = new(
        @"\bso\s?-?\s?dimm\b|\bsodimm\b|\b204\s*-?\s*pin\b|\b260\s*-?\s*pin\b|\b262\s*-?\s*pin\b" +
        @"|\blaptop\b|\blaptops\b|\bnotebook\b|\bchrome ?book\b|\bmac ?book\b|\bnote ?book\b|\bmini\s?-?\s?pc\b", O);

    /// <summary>v3.0 SO-DIMM OEM part numbers: the kicked-database analysis showed
    /// laptop pulls whose titles carry NO laptop word at all - "Samsung M471A5244CB0"
    /// (M471* = Samsung SODIMM prefix), "Hynix HMA81GS6AFR8N / HMA851S6AFR6N"
    /// (the S after HMA8xG = SODIMM family code; desktop is HMA81GU6...), "Crucial
    /// CT8G4SFS8266" (CT..G4S.. = Crucial SODIMM; desktop is CT..G4D..). Desktop
    /// families must never take these. v5.0 (database replay): DDR5 SODIMM pulls use
    /// a different code family entirely - Samsung M425R*/M425A*, SK hynix HMCG*,
    /// Micron MTC*, Crucial CT..G..C..S*, Corsair CMSX*/CMSO*, Kingston Fury
    /// KF5..S.. - all added. Desktop DDR5 never carries these prefixes.</summary>
    private static readonly Regex LaptopPartNumberRx = new(
        @"\bm471[a-z0-9]{6,}\b" +                                  // Samsung DDR4 SODIMM
        @"|\bhma[0-9a-z]{2,4}s[0-9][a-z0-9]{5,}\b" +               // Hynix ..S6/..S8 SODIMM codes
        @"|\bct\d{1,2}g[45]s[0-9a-z]+\b" +                         // Crucial CT..G4S.. SODIMM
        @"|\bhmt[0-9a-z]{2,3}s[0-9a-z]{5,}\b" +                    // SK hynix DDR3 SODIMM (HMT351S6..)
        @"|\bm425[a-z0-9]{6,}\b" +                                 // Samsung DDR5 SODIMM (M425R4GA3BB0)
        @"|\bhmcg[0-9a-z]{6,}\b" +                                 // SK hynix DDR5 SODIMM (HMCG88AGBSA)
        @"|\bct\d{1,2}g\d{2}[a-z]\d{2}s\d[0-9a-z]*\b" +            // Crucial DDR5 SODIMM (CT16G48C40S5)
        @"|\bcms[ox][0-9a-z]{6,}\b" +                              // Corsair SODIMM (CMSX32GX5M1A)
        @"|\bkf5\d{2}s[0-9a-z]{4,}\b", O);                         // Kingston Fury SODIMM (KF556S40IBK2)

    /// <summary>v2.1 ECC routing regexes (replaced the old combined EccServerRx, which
    /// only produced a single reject flag and could not tell registered from
    /// unbuffered ECC). Grounded in the v2.0 database replay:
    ///   - "593913-B21 HP 8GB D-R x4 PC3-10600 DDR3-1333 Reg Memory" leaked CLEAN into
    ///     ram-ddr3-8gb ("Reg" / "D-R" were not in any pattern);
    ///   - "Hynix 16GB PC3-14900 HMT42GR7BFR4C-RD" (the R in HMT4xG R = registered)
    ///     leaked into ram-ddr3-16gb;
    ///   - "Samsung Desktop 32GB M393A2G40DB0" (M393 = Samsung registered-ECC server
    ///     prefix) leaked into ram-ddr4-32gb at $124.99.
    /// Suffix letters on the PCx speed code: R = registered, E = ECC unbuffered,
    /// U = unbuffered non-ECC (consumer).</summary>
    private static readonly Regex EccWordRx = new(@"(?<!non[-\s])ecc\b", O);
    private static readonly Regex PcEccSuffixRx = new(@"\bpc[345]l?-?\d{4,5}e\b", O);
    private static readonly Regex UnbufferedRx = new(@"\bunbuffered\b|\budimm\b", O);
    private static readonly Regex PcUnbufferedSuffixRx = new(@"\bpc[345]l?-?\d{4,5}u\b", O);
    /// <summary>Registered/server wording, including seller shorthands and the
    /// manufacturer part-number prefixes that mark registered DIMMs.</summary>
    private static readonly Regex RegisteredRx = new(
        @"\brdimm\b|\br-dimm\b|\blrdimm\b|\bregistered\b|\breg\b|\bd\s?-\s?r\b|\br\s?-\s?d\b|\bserver\b", O);
    private static readonly Regex PcRegSuffixRx = new(@"\bpc[345]l?-?\d{4,5}r\b", O);
    /// <summary>Samsung M393* (registered ECC server DIMMs) vs M391/M392 (unbuffered
    /// ECC / consumer-ish); Hynix HMT4xG{R|U}: the letter right after the G position
    /// is the register flag (HMT42GR7... = registered, HMT451U6... = unbuffered).</summary>
    private static readonly Regex SamsungRegRx = new(@"\bm393[a-z0-9]", O);
    private static readonly Regex HynixRegRx = new(@"\bhmt4\dg[ru]", O);

    /// <summary>"DDR4-3200", "3200MHz", "6000 MT/s", "PC4-25600", "PC5-6000", "DDR4-25600".</summary>
    private static readonly Regex SpeedDdrRx = new(@"\bddr\s?[345]l?\s?-?\s?(\d{4})\b", O);
    private static readonly Regex SpeedDdrWideRx = new(@"\bddr\s?[345]l?\s?-?\s?(\d{5})\b", O);
    private static readonly Regex SpeedUnitRx = new(@"\b(\d{4})\s*m(?:hz|t/?s)\b", O);
    private static readonly Regex SpeedPcRx = new(@"\bpc([345])l?\s?-?\s?(\d{4,5})\b", O);

    /// <summary>Provenance phrases: the kit the stick(s) came FROM is not what is being
    /// sold. Stripped before capacity parsing so "16GB (from a 32GB kit)" = 16GB.</summary>
    private static readonly Regex ProvenanceRx = new(
        @"\(?\s*(?:from|out of|pulled from|removed from|taken from|was (?:in|part of)|formerly)\s+(?:a\s+|an\s+|the\s+)?[0-9.]+\s*(?:gb|tb)?\s*(?:kit|set|pack|pair)[^)]*\)?", O);

    /// <summary>Explicit single-stick claims: "(1 STICK ONLY) 32GB (2x16GB)",
    /// "single stick", "one stick". When the title also carries a full kit notation,
    /// only ONE stick of that kit is being sold - the per-stick capacity wins over
    /// the kit total (live-data case: a lone 16GB stick of a 32GB (2x16GB) kit).
    /// SINGULAR only - "sticks only" (plural) is a whole kit without extras.</summary>
    private static readonly Regex SingleStickOnlyRx = new(
        @"\b(?:only\s+)?(?:single|one|solo|1)\s+stick\b|\bstick\s+only\b", O);

    /// <summary>"2x8GB", "2 x 8GB", "(2x16GB)", "8GBx2", "1 X 16GB".</summary>
    private static readonly Regex KitCountFirstRx = new(@"(?<![0-9a-z])([1-8])\s*[x\u00D7]\s*(\d+(?:\.\d+)?)\s*g[bk]?\b", O);
    private static readonly Regex KitCountLastRx = new(@"\b(\d+(?:\.\d+)?)\s*g[bk]?\s*[x\u00D7]\s*([1-8])\b", O);
    private static readonly Regex KitCountOnlyRx = new(
        @"\bkit\s+of\s+([1-8])\b|\blot\s+of\s+([1-8])\b|\b([1-8])\s*sticks?\b|\b([1-8])\s*modules?\b|\b(single|only\s+one|one|solo)\s+stick\b|\bdual\s*(channel)?\s*kit\b|\bpair\b|\bquad\b", O);
    private static readonly Regex CapacityGbRx = new(@"\b(\d+(?:\.\d+)?)\s*gb\b", O);
    /// <summary>Capacity-range / multi-capacity shapes: "80GB-3000GB" (no spaces),
    /// "1TB/2TB", "80GB to 2TB", "128 256 512GB 1TB", "up to 2TB". v2.1: the no-space
    /// "GB-GB" range form leaked through ("choice 80GB-3000GB").</summary>
    private static readonly Regex NumbersBeforeUnitRx = new(
        @"\b\d+(?:\.\d+)?\s*(?:gb|tb)\s*[-/]\s*\d+(?:\.\d+)?\s*(?:gb|tb)?\b" +
        @"|\b\d{2,4}[\s,/-]+\d{2,4}\s+(?:gb|tb)\b|\b\d{2,4}\s+(?:gb|tb)\s*[-/]\s*(?:gb|tb)\b|\bgb\s*[-/]\s*tb\b" +
        @"|\bup\s*to\s+\d|\b\d+\s*(?:gb|tb)\s+to\s+\d+", O);

    /// <summary>Parses a RAM title. When <paramref name="variantLabel"/> is given
    /// (an expanded multi-variation selection, e.g. "32GB (2x16GB)"), its capacity
    /// tokens override the title's - the parent title lists every option and is
    /// therefore always ambiguous.</summary>
    public static RamParse ParseRam(string title, string variantLabel = "")
    {
        var r = new RamParse();
        // Provenance phrases first: strip the source kit before any capacity work.
        var t = ProvenanceRx.Replace(title, " ");
        var genMatch = DdrGenRx.Match(t);
        if (genMatch.Success)
            r.DdrGeneration = int.Parse(genMatch.Groups[1].Value is { Length: > 0 } a ? a : genMatch.Groups[2].Value);
        r.WrongGeneration = WrongGenRx.IsMatch(t);
        r.LaptopDimm = LaptopDimmRx.IsMatch(t) || LaptopPartNumberRx.IsMatch(t);

        // ---- ECC / registered routing (v2.1) ----
        // ECC word (with the PCx-#####E unbuffered-ECC speed-code suffix);
        // registered wording (incl. "D-R"/"Reg" shorthands, PCx-#####R suffix,
        // Samsung M393* / Hynix HMT4xGR server part numbers);
        // unbuffered-ECC = unbuffered wording AND ECC word (fits neither side).
        r.EccMention = EccWordRx.IsMatch(t) || PcEccSuffixRx.IsMatch(t);
        r.RegisteredMention = RegisteredRx.IsMatch(t) || PcRegSuffixRx.IsMatch(t) ||
                              SamsungRegRx.IsMatch(t) || HynixRegRx.IsMatch(t);
        var unbufferedWord = UnbufferedRx.IsMatch(t) || PcUnbufferedSuffixRx.IsMatch(t);
        r.UnbufferedEcc = r.EccMention && unbufferedWord;
        r.EccOrServer = r.EccMention || r.RegisteredMention || r.UnbufferedEcc;

        // Speed: collect every explicit speed token, snap each to the family's
        // standard speeds; two different snapped values = ambiguous title.
        var speeds = new HashSet<int>();
        foreach (Match m in SpeedDdrRx.Matches(t)) speeds.Add(Snap(int.Parse(m.Groups[1].Value)));
        foreach (Match m in SpeedDdrWideRx.Matches(t)) speeds.Add(Snap((int)Math.Round(int.Parse(m.Groups[1].Value) / 8.0)));
        foreach (Match m in SpeedUnitRx.Matches(t)) speeds.Add(Snap(int.Parse(m.Groups[1].Value)));
        foreach (Match m in SpeedPcRx.Matches(t))
        {
            var n = int.Parse(m.Groups[2].Value);
            speeds.Add(Snap(n >= 10000 ? (int)Math.Round(n / 8.0) : n));
        }
        if (speeds.Count > 1) r.SpeedAmbiguous = true;
        else r.SpeedMt = speeds.Count == 1 ? speeds.First() : 0;

        // Capacity: explicit kit notation beats bare tokens (v1.7 - this is what put a
        // single 16GB stick "out of a 32GB kit" into the 32GB bucket before).
        ParseCapacity(t, r);

        // A variant label ("32GB", "16GB (2x8GB)") disambiguates a multi-option title:
        // its kit notation/capacity overrides whatever the parent title said.
        if (!string.IsNullOrWhiteSpace(variantLabel))
        {
            var v = new RamParse { Sticks = 1 };
            ParseCapacity(variantLabel, v);
            if (v.TotalGb > 0)
            {
                r.TotalGb = v.TotalGb;
                r.Sticks = v.Sticks;
                r.SticksUnsupported = v.SticksUnsupported;
            }
        }
        return r;
    }

    /// <summary>Capacity + sticks from one text: kit notation first, then bare tokens.</summary>
    private static void ParseCapacity(string text, RamParse r)
    {
        var caps = CapacityGbRx.Matches(text).Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .Where(c => c >= 1 && c <= 512).Distinct().ToList();
        double kitTotal = 0;
        var sticks = 0;
        var mKit = KitCountFirstRx.Match(text);
        if (mKit.Success)
        {
            sticks = int.Parse(mKit.Groups[1].Value);
            kitTotal = double.Parse(mKit.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) * sticks;
        }
        else if ((mKit = KitCountLastRx.Match(text)).Success)
        {
            sticks = int.Parse(mKit.Groups[2].Value);
            kitTotal = double.Parse(mKit.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * sticks;
        }
        else
        {
            var mCount = KitCountOnlyRx.Match(text);
            if (mCount.Success)
            {
                if (mCount.Groups[1].Success) sticks = int.Parse(mCount.Groups[1].Value);
                else if (mCount.Groups[2].Success) sticks = int.Parse(mCount.Groups[2].Value);
                else if (mCount.Groups[3].Success) sticks = int.Parse(mCount.Groups[3].Value);
                else if (mCount.Groups[4].Success) sticks = int.Parse(mCount.Groups[4].Value);
                else if (mCount.Groups[5].Success) sticks = 1;               // "single stick" / "only one stick"
                else sticks = mCount.Value.Contains("quad", StringComparison.OrdinalIgnoreCase) ? 4 : 2; // dual kit / pair
            }
        }
        // Kit total wins over any smaller per-stick token: "2x8GB" alone means 16GB,
        // "16GB (2x8GB)" stays 16, "4GB (4x1GB)" stays 4.
        if (kitTotal > 0) r.TotalGb = Math.Max(kitTotal, caps.Count > 0 ? caps.Max() : 0);
        else if (caps.Count > 1) { r.TotalGb = 0; r.Sticks = sticks; return; }   // pick list: no attribution without a variant
        else if (caps.Count == 1) r.TotalGb = caps[0];

        if (sticks > 0)
        {
            if (sticks is 1 or 2 or 4 or 8) r.Sticks = sticks;
            else { r.Sticks = sticks; r.SticksUnsupported = true; }
        }
        else if (caps.Count > 0)
        {
            r.Sticks = 1;                                  // bare "16GB" = single stick
        }
        else
        {
            r.Sticks = 2;                                  // "16GB kit" without a count
        }

        // "(1 STICK ONLY) 32GB (2x16GB)": an explicit single-stick claim overrides the
        // kit notation - only one stick of the kit is for sale, so the KIT TOTAL must be
        // divided down to the per-stick capacity (32GB 2-stick kit -> one 16GB stick).
        if (sticks > 1 && kitTotal > 0 && SingleStickOnlyRx.IsMatch(text))
        {
            r.TotalGb = kitTotal / sticks;
            r.Sticks = 1;
        }
    }

    /// <summary>Snaps a parsed MT/s number to the nearest standard DDR speed
    /// (PC3-10600 -> 1325 -> 1333; 25600/8 -> 3200).</summary>
    private static int Snap(int mt)
    {
        int[] std = { 800, 1066, 1333, 1600, 1866, 2133, 2400, 2666, 2933, 3000, 3200, 3400, 3600, 3733, 3800, 4000, 4133, 4266, 4400, 4600, 4800, 5000, 5200, 5400, 5600, 5800, 6000, 6200, 6400, 6600, 6800, 7000, 7200, 7400, 7600, 7800, 8000, 8200, 8400 };
        var best = std[0];
        foreach (var s in std)
            if (Math.Abs(s - mt) < Math.Abs(best - mt)) best = s;
        return Math.Abs(best - mt) <= Math.Max(40, mt * 0.025) ? best : mt;
    }

    // ---------------- Drives ----------------

    private static readonly Regex SsdRx = new(@"\bssd\b|solid\s*state", O);
    private static readonly Regex HddRx = new(@"\bhdd\b|hard\s*[- ]?\s*(drive|disk|hrd)|harddisk", O);
    private static readonly Regex NvmeRx = new(@"\bnvme\b|\bpci-?e\b|\bpcie\b|\bm\.?\s?2\b|\bngff\b", O);
    private static readonly Regex M2Rx = new(@"\bm\.?\s?2\b|\bngff\b", O);
    private static readonly Regex SataRx = new(@"\bsata\b|\b2\.5\s*(?:inch|""|''|in\b)", O);
    /// <summary>SAS and Near-Line SAS ("NLSAS", "NL-SAS") - the Dell enterprise pulls
    /// that leak into SATA queries. v2.1: the NL- prefix forms were missing.</summary>
    private static readonly Regex SasRx = new(@"\b(?:nl-?|near[- ]line\s)?sas\b|\bscsi\b|\bfibre\b|\bsff-?8639\b", O);
    private static readonly Regex AppleBladeRx = new(@"\bmac ?book\b|\bsphoton\b|\bspolaris\b|\b655-\d{3,4}[a-z]?\b|\ba1[47]\d\d\b|\baplesd\b|apple\s*(proprietary|blade)", O);

    /// <summary>PCIe generation tokens, ANCHORED to storage context (v2.1 fix). A bare
    /// "Gen 5" in "Lenovo X1 Carbon Gen 5 ... SSD" is the LAPTOP's generation, not the
    /// drive's - the old parser took it as PCIe Gen5 and let a $155 Gen3 pull anchor the
    /// Gen5 price bucket. Anchored forms: "PCIe Gen5"/"PCIe 5.0"/"PCI-E 4.0",
    /// "Gen4 x4", "5.0 x4", and Gen N immediately before/after an SSD-context word.</summary>
    private static readonly Regex[] GenAnchoredRx =
    {
        new(@"\bpcie\s*(?:gen\.?\s*)?([345])(?:\.0)?\b", O),
        new(@"\bpci-?e\s*[- ]?([345])\.0\b", O),
        new(@"\bgen\.?\s*([345])\b(?=\s*(?:x\s*[2-8]\b|ssd\b|nvme\b|m\.?\s?2\b|2280\b))", O),
        new(@"(?<=\bnvme\s)gen\.?\s*([345])\b", O),
        new(@"(?<=\bssd\s)gen\.?\s*([345])\b", O),
        new(@"\b([345])\.0\s*x\s*[2-8]\b", O),
    };

    /// <summary>Laptop/product-generation phrasings ("X1 Carbon Gen 5", "ThinkPad T14
    /// Gen 3") - neutralized before gen matching so they can never read as PCIe gens.</summary>
    private static readonly Regex LaptopGenRx = new(
        @"\b(?:carbon|thinkpad|thinkbook|latitude|elitebook|precision|zbook|probook|yoga|zenbook|vivobook|ideapad|blade|legion|victus)\s+gen\.?\s*\d{1,2}\b|\bgen\.?\s*\d{1,2}\b(?=\s*(?:thinkpad|carbon|laptop|notebook|chromebook))", O);

    /// <summary>Stated drive health (v2.1): "89% Health", "Health 90%", "Low Health
    /// (40%)", "30-39% Health". The lowest stated number is the conservative read.</summary>
    private static readonly Regex HealthRx = new(@"(\d{1,3})\s*%\s*(?:\bof\s+)?\s*health\b|health\b[^.;]{0,10}?(\d{1,3})\s*%", O);
    private static readonly Regex HealthBadRx = new(@"\b(bad|failing|critical|poor)\s+health\b|health\s+\b(bad|failing|critical)\b", O);

    private static readonly Regex Is25InchRx = new(@"\b2\.5\s*(?:inch|""|''|in\b|-\s?inch)", O);

    private static readonly Regex CapTbRx = new(@"\b(\d+(?:\.\d+)?)\s*tbs?\b", O);
    private static readonly Regex CapGbRx = new(@"\b(\d+(?:\.\d+)?)\s*gbs?\b", O);

    /// <summary>Stated spindle speed: "7200 RPM", "7.2K", "5400RPM", "15k". 0 = unstated.</summary>
    private static readonly Regex RpmRx = new(@"\b(\d{1,2}(?:\.\d)?)\s*[kK]\b(?:\s*rpm)?|\b(\d{3,5})\s*(?:rpm|rpms)\b", O);
    /// <summary>Stated SATA link speed: "6Gbps", "SATA III", "SATA 6G", "6Gb/s",
    /// "SATA 3.0Gb/s", "SATA II". Bare "SATA 3" is deliberately NOT 6Gbps - it
    /// collides with "SATA 3.5-inch" form factors.</summary>
    private static readonly Regex Sata6Rx = new(@"6\s*g\s*b?(?:ps|/\s*s)?\b|sata\s*(?:iii|6)", O);
    private static readonly Regex Sata3Rx = new(@"3\s*(?:\.\d)?\s*g\s*b?(?:ps|/\s*s)?\b|sata\s*(?:ii\b|3\.0)", O);
    private static readonly Regex Sata15Rx = new(@"1\.5\s*g\s*b?(?:ps|/\s*s)?\b|sata\s*i\b", O);

    public static DriveParse ParseDrive(string title, string variantLabel = "")
    {
        var d = new DriveParse();
        // Laptop generations neutralized first ("X1 Carbon Gen 5" - the laptop's gen).
        var t = LaptopGenRx.Replace(title, " ");
        d.IsSsd = SsdRx.IsMatch(t);
        d.IsHdd = HddRx.IsMatch(t);
        d.IsNvme = NvmeRx.IsMatch(t);
        d.IsM2Sata = M2Rx.IsMatch(t) && SataRx.IsMatch(t) && !NvmeNoM2(t);
        d.IsSata = SataRx.IsMatch(t);
        d.IsSas = SasRx.IsMatch(t);
        d.Is25Inch = Is25InchRx.IsMatch(t);
        d.AppleProprietary = AppleBladeRx.IsMatch(t);

        // PCIe generation from ANCHORED tokens only (see GenAnchoredRx docs).
        var gens = new HashSet<int>();
        foreach (var rx in GenAnchoredRx)
            foreach (Match m in rx.Matches(t))
                gens.Add(int.Parse(m.Groups[1].Value));
        if (gens.Count > 1) d.GenConflict = true;
        else d.PcieGen = gens.Count == 1 ? gens.First() : 0;

        var modelGens = DriveGenModels.Table.Where(x => x.rx.IsMatch(t)).Select(x => x.gen).Distinct().ToList();
        if (modelGens.Count > 1) d.ModelGenConflict = true;
        else d.ModelGen = modelGens.Count == 1 ? modelGens[0] : 0;

        // Drive health: the LOWEST stated percentage is the drive's real condition.
        foreach (Match m in HealthRx.Matches(t))
        {
            var raw = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (int.TryParse(raw, out var hp) && hp >= 0 && hp <= 100)
                d.HealthPct = d.HealthPct < 0 ? hp : Math.Min(d.HealthPct, hp);
        }
        d.HealthBad = HealthBadRx.IsMatch(t);

        // Spindle speed (SATA HDDs): "7.2K"=7200, "5.4K"/"5400 RPM"=5400, "15K"=15000.
        var mRpm = RpmRx.Match(t);
        if (mRpm.Success)
        {
            if (mRpm.Groups[1].Success) d.Rpm = (int)Math.Round(double.Parse(mRpm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 1000);
            else d.Rpm = int.Parse(mRpm.Groups[2].Value);
        }
        // SATA link speed: only meaningful when explicitly stated.
        if (Sata15Rx.IsMatch(t)) d.SataGbps = 15;      // 1.5 Gbps (SATA I)
        else if (Sata3Rx.IsMatch(t)) d.SataGbps = 3;   // 3 Gbps (SATA II)
        else if (Sata6Rx.IsMatch(t)) d.SataGbps = 6;   // 6 Gbps (SATA III)

        // Capacity: TB tokens first, then GB; several distinct values = pick list.
        var caps = new List<double>();
        foreach (Match m in CapTbRx.Matches(t))
        {
            var v = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 1000;
            if (v >= 100 && v <= 16000) caps.Add(v);
        }
        foreach (Match m in CapGbRx.Matches(t))
        {
            var v = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (v >= 64 && v <= 16000) caps.Add(v);
        }
        var distinct = caps.Distinct().ToList();
        if (distinct.Count > 1) d.CapacityAmbiguous = true;
        else d.CapacityGb = distinct.Count == 1 ? distinct[0] : 0;
        if (NumbersBeforeUnitRx.IsMatch(t)) d.CapacityAmbiguous = true;

        // A variant label ("256GB") overrides the ambiguous parent title.
        if (!string.IsNullOrWhiteSpace(variantLabel))
        {
            var vCaps = new List<double>();
            foreach (Match m in CapTbRx.Matches(variantLabel))
            {
                var v = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 1000;
                if (v >= 100 && v <= 16000) vCaps.Add(v);
            }
            foreach (Match m in CapGbRx.Matches(variantLabel))
            {
                var v = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (v >= 64 && v <= 16000) vCaps.Add(v);
            }
            var vDistinct = vCaps.Distinct().ToList();
            if (vDistinct.Count == 1)
            {
                d.CapacityGb = vDistinct[0];
                d.CapacityAmbiguous = false;
            }
            else if (vDistinct.Count > 1)
            {
                d.CapacityGb = 0;
                d.CapacityAmbiguous = true;
            }
            // single/0 = the variant itself is a non-capacity selection ("Adapter Only")
        }
        return d;
    }

    /// <summary>True when the title references NVMe without needing the M.2 token
    /// (nvme/pcie) - distinguishes "M.2 SATA" from "M.2 NVMe" titles.</summary>
    private static bool NvmeNoM2(string title) =>
        new Regex(@"\bnvme\b|\bpci-?e\b|\bpcie\b|\bgen\s*[345]\b", O).IsMatch(title);

    // ---------------- PSU ----------------

    private static readonly Regex WattageRx = new(@"\b(\d{3,4})\s*w(?:atts?)?\b", O);

    /// <summary>Name brands that build reliable PSUs (the reliability gate: anything
    /// else - Cisco/Delta/AcBel switch supplies, no-name units - is rejected).</summary>
    public static readonly (Regex rx, string name)[] PsuBrands =
    {
        (Rx(@"corsair"), "Corsair"),
        (Rx(@"\bevga\b"), "EVGA"),
        (Rx(@"seasonic"), "Seasonic"),
        (Rx(@"be\s?quiet"), "be quiet!"),
        (Rx(@"thermaltake"), "Thermaltake"),
        (Rx(@"cooler\s?master"), "Cooler Master"),
        (Rx(@"silverstone"), "SilverStone"),
        (Rx(@"\bfsp\b"), "FSP"),
        (Rx(@"\bxfx\b"), "XFX"),
        (Rx(@"\bnzxt\b"), "NZXT"),
        (Rx(@"\bantec\b"), "Antec"),
        (Rx(@"phanteks?"), "Phanteks"),
        (Rx(@"fractal(\s+design)?"), "Fractal"),
        (Rx(@"lian\s?li"), "Lian Li"),
        (Rx(@"super\s?flower"), "Super Flower"),
        (Rx(@"enermax"), "Enermax"),
        (Rx(@"\basus\b|\brog\b"), "ASUS"),
        (Rx(@"gigabyte|aorus"), "Gigabyte"),
        (Rx(@"\bmsi\b"), "MSI"),
        (Rx(@"\barctic\b"), "ARCTIC"),
        (Rx(@"\brosewill\b"), "Rosewill"),
    };

    private static readonly Regex PsuModularRx = new(@"\b(?:semi[-\s]?|fully[-\s]?|full[-\s]?)?modular\b", O);
    private static readonly Regex PsuSemiModularRx = new(@"\bsemi[-\s]?modular\b", O);
    private static readonly Regex PsuFullyModularRx = new(@"\b(?:fully|full)[-\s]?modular\b", O);
    private static readonly Regex PsuCablesMissingRx = new(
        @"\bno\s+cables?\b|cables?\s+not\s+included|\bwithout\s+cables?\b|cables?\s+(?:are\s+)?(?:missing|excluded)|\bmissing\s+cables?\b|\bno\s+modular\s+cables?\b|cable\s+set\s+not\s+included|\bno\s+cords?\b|cords?\s+not\s+included|\bmissing\s+cords?\b|\bno\s+cables\s+or\s+cords?\b", O);
    private static readonly Regex PsuUnitOnlyRx = new(
        @"\bunit\s+only\b|\bpsu\s+only\b|\bpower\s+supply\s+only\b|\bno\s+cables\b.*\bincluded\b", O);
    private static readonly Regex PsuCablesProductRx = new(
        @"cables?\s+only\b|modular\s+cable|cable\s+(?:kit|set|sleeve)|\bkit\s+of\s+cables?\b|\bpci-?e\s+cables?\b|\bsata\s+(?:power\s+)?cables?\b|\beps\s+cables?\b|\b24\s*-?\s*pin\s+cable\b", O);
    private static readonly Regex PsuNonAtxRx = new(
        @"\bsfx\b|\btfx\b|\bflex\s?atx\b|\b1u\b\s+psu|redundant|\bserver\s+psu\b|\bswitch(ing)?\s+power\s+supply\b|\bhp\s+psu\b|\bdell\s+psu\b", O);
    private static readonly Regex PsuMultiPackRx = new(
        @"\b[2-9]\s*x\s*(?:\d{3,4}\s*w|psu|power\s+suppl)|\b[2-9]\s*x\b[\w\s-]{0,40}\bpsus?\b|lot\s+of\s+\d\b[\w\s-]{0,40}(?:psus?|power)|\bpair\s+of\s+psu", O);

    public static PsuParse ParsePsu(string title, string variantLabel = "")
    {
        var p = new PsuParse();
        var wattages = new HashSet<int>();
        foreach (Match m in WattageRx.Matches(title))
            if (int.TryParse(m.Groups[1].Value, out var w) && w is >= 150 and <= 2000)
                wattages.Add(w);
        // A variant label ("650W") overrides an ambiguous parent title.
        if (!string.IsNullOrWhiteSpace(variantLabel))
        {
            var labelWatts = new HashSet<int>();
            foreach (Match m in WattageRx.Matches(variantLabel))
                if (int.TryParse(m.Groups[1].Value, out var w) && w is >= 150 and <= 2000)
                    labelWatts.Add(w);
            wattages = labelWatts;
        }
        if (wattages.Count > 1) p.WattageAmbiguous = true;
        else p.WattageW = wattages.Count == 1 ? wattages.First() : 0;

        foreach (var (rx, name) in PsuBrands)
            if (rx.IsMatch(title)) { p.NameBrand = true; p.Brand = name; break; }

        p.Modular = PsuModularRx.IsMatch(title);
        p.SemiModular = PsuSemiModularRx.IsMatch(title);
        p.FullyModular = PsuFullyModularRx.IsMatch(title);
        p.CablesMissing = PsuCablesMissingRx.IsMatch(title);
        p.UnitOnly = PsuUnitOnlyRx.IsMatch(title);
        p.CablesAreTheProduct = PsuCablesProductRx.IsMatch(title);
        p.NonAtxFormFactor = PsuNonAtxRx.IsMatch(title);
        p.MultiPack = PsuMultiPackRx.IsMatch(title);
        return p;
    }

    private static Regex Rx(string p) => new(p, O);
}

// ---------------- v6.0: coolers, cases, monitors ----------------

/// <summary>Cooler attributes parsed from a listing title.</summary>
public sealed class CoolerParse
{
    /// <summary>Socket tokens found ("AM4,AM5,LGA1700") - empty = universal/unknown.</summary>
    public List<string> Sockets = new();
    /// <summary>Rated TDP in watts when the title states one (0 = unstated).</summary>
    public int TdpW;
    /// <summary>ARGB lighting (title says "ARGB"; plain "RGB" also counts - the
    /// owners' ARGB ask covers addressable lighting of any branding).</summary>
    public bool Argb;
}

/// <summary>Case attributes parsed from a listing title.</summary>
public sealed class CaseParse
{
    public string FormFactor = "";      // ATX | mATX | ITX ("" = unknown)
    public int Bays35 = -1;             // 3.5" bay count (-1 = unknown)
    public int Bays25 = -1;             // 2.5" bay count (-1 = unknown)
    public bool Glass;                  // tempered-glass side panel
    public int Fans = -1;               // included fan count (-1 = unknown)
    public bool FanArgb;               // included fans are (AR)RGB
}

/// <summary>Monitor attributes parsed from a listing title.</summary>
public sealed class MonitorParse
{
    public int Inches;                  // 0 = unknown
    public string Resolution = "";      // "1080p" | "1440p" | "4K" ("" = unknown)
    public int RefreshHz;              // 0 = unknown
    public string Panel = "";           // IPS | VA | TN | OLED ("" = unknown)
    /// <summary>Minor dead-pixel damage ("1 dead pixel", "minor dead pixel").</summary>
    public bool DeadPixel;
}

public static partial class PartListingParser
{
    private static readonly Regex CoolerSocketRx = new(
        @"\b(am4|am5|lga\s?115[0156]|lga\s?1200|lga\s?1700|lga\s?1851|lga\s?2011(-3)?|lga\s?2066|2011(-3)?|115[0156]|1200|1700|1851|2066)\b", O);
    private static readonly Regex WattRx = new(@"(\d{2,3})\s*w(?:atts?)?\b", O);
    private static readonly Regex ArgbRx = new(@"\ba?rgb\b", O);

    public static CoolerParse ParseCooler(string title)
    {
        var r = new CoolerParse();
        foreach (Match m in CoolerSocketRx.Matches(title))
        {
            var tok = m.Groups[1].Value.ToUpperInvariant().Replace(" ", "");
            tok = tok.StartsWith("LGA") ? tok : (tok.Length <= 4 && !tok.StartsWith("AM") ? $"LGA{tok}" : tok);
            if (!r.Sockets.Contains(tok)) r.Sockets.Add(tok);
        }
        var w = WattRx.Match(title);
        if (w.Success && int.TryParse(w.Groups[1].Value, out var tdp) && tdp is >= 30 and <= 500)
            r.TdpW = tdp;
        r.Argb = ArgbRx.IsMatch(title);
        return r;
    }

    private static readonly Regex CaseFormRx = new(@"\bm[-\s]?atx\b|\bmicro\s+atx\b|\bmatx\b|\buatx\b", O);
    private static readonly Regex ItxRx = new(@"\b(mini[-\s]?itx|itx)\b", O);
    private static readonly Regex EatxRx = new(@"\b(e[-\s]?atx|eatx)\b", O);
    private static readonly Regex GlassRx = new(@"tempered\s+glass|glass\s+side|side\s+glass|\bglass\b", O);
    private static readonly Regex Bay35Rx = new(@"(\d)\s*x\s*3\.5", O);
    private static readonly Regex Bay35Rx2 = new(@"(\d)\s*x\s*3\.5\s*in", O);
    private static readonly Regex Bay25Rx = new(@"(\d)\s*x\s*2\.5", O);
    private static readonly Regex FansRx = new(@"(\d)\s*(?:x\s*)?(?:pre-?installed\s+)?fans?\b", O);
    private static readonly Regex FanRgbRx = new(@"(?:a)?rgb\s+fan|fan[s]?\s+.*(?:a)?rgb|(?:a)?rgb", O);

    public static CaseParse ParseCase(string title)
    {
        var r = new CaseParse();
        if (EatxRx.IsMatch(title)) r.FormFactor = "E-ATX";
        else if (ItxRx.IsMatch(title)) r.FormFactor = "ITX";
        else if (CaseFormRx.IsMatch(title)) r.FormFactor = "mATX";
        else r.FormFactor = "ATX";
        var b = Bay35Rx.Match(title);
        if (!b.Success) b = Bay35Rx2.Match(title);
        if (b.Success && int.TryParse(b.Groups[1].Value, out var n35)) r.Bays35 = n35;
        var b2 = Bay25Rx.Match(title);
        if (b2.Success && int.TryParse(b2.Groups[1].Value, out var n25)) r.Bays25 = n25;
        r.Glass = GlassRx.IsMatch(title);
        var f = FansRx.Match(title);
        if (f.Success && int.TryParse(f.Groups[1].Value, out var fans) && fans is >= 0 and <= 12) r.Fans = fans;
        r.FanArgb = FanRgbRx.IsMatch(title) && r.Fans != 0;
        return r;
    }

    private static readonly Regex InchRx = new(@"(\d{2}(?:\.\d)?)\s*(?:inch|in\b)", O);
    private static readonly Regex HzRx = new(@"(\d{3})\s*(?:hz|hz\b)", O);
    private static readonly Regex PanelRx = new(@"\b(ips|va|tn|oled|qdoled)\b", O);
    private static readonly Regex ResRx = new(@"\b(4k|2160p|1440p|2k|1080p|qhd|fhd|uhd)\b", O);
    private static readonly Regex DeadPixelRx = new(@"dead\s*pixel|stuck\s*pixel|minor\s+(?:screen\s+)?defect", O);

    public static MonitorParse ParseMonitor(string title)
    {
        var r = new MonitorParse();
        var inch = InchRx.Match(title);
        if (inch.Success && double.TryParse(inch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var inches))
            r.Inches = (int)Math.Round(inches);
        var res = ResRx.Match(title);
        if (res.Success)
            r.Resolution = res.Groups[1].Value.ToLowerInvariant() switch
            {
                "4k" or "2160p" or "uhd" => "4K",
                "1440p" or "2k" or "qhd" => "1440p",
                _ => "1080p",
            };
        var hz = HzRx.Match(title);
        if (hz.Success && int.TryParse(hz.Groups[1].Value, out var hzVal) && hzVal is >= 24 and <= 500)
            r.RefreshHz = hzVal;
        var panel = PanelRx.Match(title);
        if (panel.Success)
            r.Panel = panel.Groups[1].Value.ToUpperInvariant() == "QDOLED" ? "OLED" : panel.Groups[1].Value.ToUpperInvariant();
        r.DeadPixel = DeadPixelRx.IsMatch(title);
        return r;
    }
}
