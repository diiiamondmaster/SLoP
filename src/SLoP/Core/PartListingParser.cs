using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SLoP.Core;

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
    /// <summary>v7.9: pico / DC-input / external / NUC supply - not a standard ATX unit.</summary>
    public bool NonStandard;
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

    /// <summary>
    /// A wattage that rates a CABLE, not the supply: "Native 450W PCIe 5.1
    /// Connector", "12V-2x6 450W", "PCIe Gen.5 450W 12VHPWR". Modern titles
    /// carry both ("850W ATX 3.1 ... 450W PCIe 5.1 Connector"), and reading them
    /// as two wattages made the listing a pick-list. The number must touch the
    /// cable word - either directly before or directly after it.
    /// </summary>
    private static readonly Regex CableWattRx = new(
        @"\b(\d{3,4})\s*w(?:atts?)?\b\s*\(?\s*(?:pci-?e|12v-?2x6|12vhpwr|16-?pin|12\s*\+\s*4|type\s*5|connector|cable|gpu|cpu)\b" +
        @"|\b(?:pci-?e|12v-?2x6|12vhpwr|16-?pin|12\s*\+\s*4|type\s*5|5\.[01])\b[\s.]*[\d.]*\s*\(?\s*(\d{3,4})\s*w(?:atts?)?\b", O);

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
        @"\bsfx(?![a-z])|\btfx\b|\bflex\s?atx\b|\b1u\b\s+psu|redundant|\bserver\s+psu\b|\bswitch(ing)?\s+power\s+supply\b|\bhp\s+psu\b|\bdell\s+psu\b", O);
    /// <summary>
    /// v7.9: supplies that are not a standard ATX desktop PSU - pico boards
    /// ("Pico PSU", "DC ATX"), anything with a DC input ("24Pin 12V DC Input"),
    /// external bricks and NUC units ("For FSP Intel NUC9"). A DC-DC converter
    /// DESIGN inside an ATX unit ("Full Bridge LLC + DC-DC Design") is deliberately
    /// not matched: only the product-class wording counts, never a bare "DC-DC".
    /// </summary>
    private static readonly Regex PsuNonStandardRx = new(
        @"\bpico\b|\bdc\s*input\b|\bdc\s*-?\s*atx\b|\bdc\s*-?\s*dc\s+atx\b|\bnuc\d*\b|\bexternal\s+(?:psu|atx|power\s+suppl)|\bpsu\s+external\b", O);
    private static readonly Regex PsuMultiPackRx = new(
        @"\b[2-9]\s*x\s*(?:\d{3,4}\s*w|psu|power\s+suppl)|\b[2-9]\s*x\b[\w\s-]{0,40}\bpsus?\b|lot\s+of\s+\d\b[\w\s-]{0,40}(?:psus?|power)|\bpair\s+of\s+psu", O);

    /// <summary>
    /// The supply's rated wattage. Every wattage in the title is read, and the
    /// ones that rate a cable (see <see cref="CableWattRx"/>) are set aside: one
    /// remaining value is the unit's, several make the listing a pick-list. A
    /// title whose only wattage is a cable's states none - and
    /// <paramref name="variantLabel"/> (an eBay variant selection, or a store
    /// card's feature list, "Maximum Power: 850 W") is then asked for one.
    /// </summary>
    public static PsuParse ParsePsu(string title, string variantLabel = "")
    {
        var p = new PsuParse();
        // Where the cable ratings start, so each wattage can be told apart by
        // its position ("450W" can be the unit's figure and a cable's in one title).
        var cableStarts = CableWattRx.Matches(title)
            .Select(m => (m.Groups[1].Success ? m.Groups[1] : m.Groups[2]).Index)
            .ToHashSet();
        var rated = new HashSet<int>();
        foreach (Match m in WattageRx.Matches(title))
        {
            if (!int.TryParse(m.Groups[1].Value, out var w) || w is < 150 or > 2000) continue;
            if (!cableStarts.Contains(m.Groups[1].Index)) rated.Add(w);
        }
        // The label disambiguates a title that names no single rated wattage
        // (a multi-option parent, or a card whose title leaves the figure to
        // its feature list).
        if (rated.Count != 1 && !string.IsNullOrWhiteSpace(variantLabel))
        {
            var labelWatts = new HashSet<int>();
            foreach (Match m in WattageRx.Matches(variantLabel))
                if (int.TryParse(m.Groups[1].Value, out var w) && w is >= 150 and <= 2000)
                    labelWatts.Add(w);
            rated = labelWatts;
        }
        if (rated.Count > 1) p.WattageAmbiguous = true;
        else p.WattageW = rated.Count == 1 ? rated.First() : 0;

        foreach (var (rx, name) in PsuBrands)
            if (rx.IsMatch(title)) { p.NameBrand = true; p.Brand = name; break; }

        p.Modular = PsuModularRx.IsMatch(title);
        p.SemiModular = PsuSemiModularRx.IsMatch(title);
        p.FullyModular = PsuFullyModularRx.IsMatch(title);
        p.CablesMissing = PsuCablesMissingRx.IsMatch(title);
        p.UnitOnly = PsuUnitOnlyRx.IsMatch(title);
        p.CablesAreTheProduct = PsuCablesProductRx.IsMatch(title);
        p.NonAtxFormFactor = PsuNonAtxRx.IsMatch(title);
        p.NonStandard = PsuNonStandardRx.IsMatch(title);
        p.MultiPack = PsuMultiPackRx.IsMatch(title);
        return p;
    }

    private static Regex Rx(string p) => new(p, O);
}

// ---------------- v6.1: coolers, cases, monitors, laptops ----------------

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
    /// <summary>True for the accessory trade: a bracket, a mounting kit, a
    /// standalone fan, thermal paste, a laptop heatsink, a "box only".</summary>
    public bool Accessory;
    /// <summary>v7.2: laptop/OEM heatsink markers - the $8 "Toshiba Satellite
    /// heatsink / CPU cooling fan" pool that had taken over the air-cooler list.</summary>
    public bool Laptop;
    /// <summary>v7.2: desktop-cooler markers (socket, 120/140mm fan, heatpipes,
    /// TDP, a known cooler product family). Used only to tell a real tower cooler
    /// from a laptop pull when the title says just "cooling fan".</summary>
    public bool Desktop;
}

/// <summary>Case attributes parsed from a listing title.</summary>
public sealed class CaseParse
{
    /// <summary>ATX | mATX | ITX | E-ATX ("" = unknown - never guessed). v7.6:
    /// the largest board the case takes decides - a case "for Mini-ITX /
    /// Micro-ATX / ATX" is an ATX case (v6 read the first small board it met
    /// and filed it as mATX).</summary>
    public string FormFactor = "";
    public int Bays35 = -1;             // 3.5" bay count (-1 = unknown)
    public int Bays25 = -1;             // 2.5" bay count (-1 = unknown)
    public bool Glass;                  // tempered-glass side panel
    /// <summary>v6.3: "glass" | "solid" | "" (unstated). The owner wants the
    /// decorative glass cases and the sheet-metal cases kept apart.</summary>
    public string SidePanel = "";
    /// <summary>Largest radiator the case advertises (120/240/280/360/420, 0 = unstated).</summary>
    public int RadiatorMm;
    /// <summary>Maximum GPU length in mm when the title states it (0 = unstated).</summary>
    public int GpuLengthMm;
    /// <summary>Maximum CPU-cooler height in mm when stated (0 = unstated).</summary>
    public int CpuCoolerHeightMm;
    public int Fans = -1;               // included fan count (-1 = unknown)
    public bool FanArgb;               // included fans are (AR)RGB
    /// <summary>True for accessories: a front/side panel, a slot cover, a dust
    /// filter, a fan pack "for" a case, a replacement part.</summary>
    public bool Accessory;
    /// <summary>v7.6: the words that made <see cref="Accessory"/> true, for the
    /// reject reason and the test suite.</summary>
    public string AccessoryMatch = "";
    /// <summary>v7.6: the word "case" belongs to something else - a laptop bag
    /// or sleeve, a phone / tablet cover, a drive enclosure or caddy, an RC
    /// body shell. Store searches for "case" return plenty of these.</summary>
    public bool NotCase;
    /// <summary>The words that made <see cref="NotCase"/> true.</summary>
    public string NotCaseMatch = "";
}

/// <summary>Monitor attributes parsed from a listing title.</summary>
public sealed class MonitorParse
{
    /// <summary>Diagonal inches (0 = unknown). v6.1 parses 24", 24.5", 24in and
    /// 24-inch - v6.0 only understood the word "inch", which is why most titles
    /// parsed as size 0 and every monitor search came back empty.</summary>
    public int Inches;
    public string Resolution = "";      // "1080p" | "1440p" | "4K" ("" = unknown)
    public int RefreshHz;              // 0 = unknown
    public string Panel = "";           // IPS | VA | TN | PLS | OLED ("" = unknown)
    /// <summary>Minor dead-pixel damage ("1 dead pixel", "minor dead pixel").</summary>
    public bool DeadPixel;
    /// <summary>Sold without the stand ("no stand", "stand not included").</summary>
    public bool NoStand;
    /// <summary>Stated screen scratch / backlight bleed - a defect, not a reject.</summary>
    public bool CosmeticDamage;
    /// <summary>True for the accessory trade: stand-only, speakers for, button
    /// panel, main board, PCB, base panel, "accessories for".</summary>
    public bool Accessory;
    /// <summary>True when the title names several different diagonals
    /// ("22/23/24 inch", "24 27 32inch") - a multi-size listing whose search
    /// price cannot be attributed to one band.</summary>
    public bool AmbiguousSize;
    /// <summary>v7.9: an LCD / LED "screen" or "panel" for the repair trade in a title
    /// that never says "monitor" or "display" - not a monitor.</summary>
    public bool BarePanel;
    /// <summary>v7.6: the title names more than one resolution ("2K/4K",
    /// "1080P 2K 4K") - a pick-list, unless the panel is a dual-mode one.</summary>
    public bool AmbiguousResolution;
    /// <summary>v7.6: a resolution the app does not track, as the title wrote
    /// it ("5K", "1920x1200"). <see cref="Resolution"/> is then empty.</summary>
    public string UntrackedResolution = "";
}

/// <summary>Gaming-laptop attributes parsed from a listing title.</summary>
public sealed class LaptopParse
{
    public string Brand = "";
    public string Cpu = "";             // "i7-11800H" / "Ryzen 7 5800H" / "Core 5 210H"
    public string Gpu = "";             // "RTX 3060"
    public int RamGb;
    public int StorageGb;
    /// <summary>Completeness states the seller states ("no ram", "no charger"...).</summary>
    public List<string> States = new();
    /// <summary>Accessory listing (cooling pad, charger, keyboard, screen...).</summary>
    public bool Accessory;
    /// <summary>"For parts" / "as-is" / "not working" - not a working laptop.</summary>
    public bool PartsOnly;
    /// <summary>The seller's READ marker (disclosure in the description).</summary>
    public bool ReadMarker;
    /// <summary>v6.3: "yes" when the title says the charger/AC adapter is
    /// included, "no" when it says it is not, "" when unstated. The owner wants
    /// to know which machines need a separate charger purchase.</summary>
    public string ChargerState = "";
}

/// <summary>v6.3 laptop-charger attributes parsed from a listing title.</summary>
public sealed class ChargerParse
{
    public int WattageW;                 // stated wattage (65, 90, 180...), 0 = unstated
    public bool WattageAmbiguous;        // several wattages (drop-down listing)
    public string Brand = "";            // laptop brand the brick is built for
    public string Connector = "";        // USB-C / slim tip / barrel 7.4mm / ...
    public bool Universal;               // "universal" charger
    /// <summary>True for the accessory trade: a cable, a tip, a car charger,
    /// a power bank, a dock - not the AC brick itself.</summary>
    public bool Accessory;
    /// <summary>v7.9: a phone charger, not a laptop brick.</summary>
    public bool PhoneCharger;
    /// <summary>v7.9: a USB wall charger with several ports.</summary>
    public bool MultiPort;
}

public static partial class PartListingParser
{
    // ---- laptop charger (v6.3) ----
    private static readonly Regex ChargerWattRx = new(@"(?<![\d.])(\d{2,3})\s*w(?:atts?)?\b", O);
    private static readonly Regex ChargerNounRx = new(
        @"\bcharger\b|\b(?:ac|power)\s+adapter\b|\bpower\s+(?:supply|brick|cord)\b|\bpsu\b", O);
    private static readonly Regex ChargerBrandRx = new(
        @"\b(dell|hp|hewlett[-\s]?packard|lenovo|asus|acer|msi|alienware|razer|gigabyte|aorus" +
        @"|apple|macbook|microsoft|surface|samsung|toshiba|huawei|xiaomi|lg|sony|fujitsu|compal|clevo)\b", O);
    private static readonly Regex ChargerConnectorRx = new(
        @"\busb[-\s]?c\b|\btype[-\s]?c\b" +
        @"|\bslim\s?tip\b|\brectangular\b" +
        @"|\b7\.4\s*(?:mm)?\s*[x×*]\s*5\.0\s*(?:mm)?\b" +
        @"|\b5\.5\s*(?:mm)?\s*[x×*]\s*2\.5\s*(?:mm)?\b" +
        @"|\b6\.0\s*(?:mm)?\s*[x×*]\s*3\.7\s*(?:mm)?\b" +
        @"|\b7\.4\s*mm\b|\b5\.5\s*mm\b|\b6\.0\s*mm\b" +
        @"|\bmagnetic\b|\bproprietary\b", O);
    private static readonly Regex ChargerAccessoryRx = new(
        @"^\s*cable\b|\bcable\s+only\b|\busb-?c?\s*cable\b|\bcharging\s+cable\b|\b(?:tip|plug)\s+only\b|\bcar\s+charger\b|\bpower\s+bank\b|\bdock\b" +
        @"|\bbattery\b|\busb\s+hub\b|\bconnector\s+only\b", O);
    private static readonly Regex ChargerUniversalRx = new(@"\buniversal\b|\bmulti[-\s]?brand\b|\bfor\s+all\s+laptops\b", O);
    /// <summary>v7.9: phone-charger wording (a "phone charger", "for iPhone", a
    /// smart watch / earbud charger). A phone charger that carries "laptop" only as
    /// search spam is caught by "phone charger" once no laptop word backs it up;
    /// a telescopic cable is a phone charger whatever else the title says.</summary>
    private static readonly Regex PhoneChargerRx = new(
        @"\bphone\s+chargers?\b|\bsmart\s?phone\b|\bfor\s+(?:iphone|ipad|galaxy\s+s\d)\b|\bwatch\s+charger|\bearbuds?\b|\bairpods?\b", O);
    private static readonly Regex LaptopChargerRx = new(
        @"\b(?:laptop|notebook|macbook|ultrabook|chromebook)s?\b|\bxps\b|\bthinkpad\b|\bideapad\b|\blegion\b|\bpavilion\b|\bzenbook\b|\bvivobook\b" +
        @"|\belitebook\b|\bprobook\b|\binspiron\b|\bpredator\b|\bnitro\b|\bsurface\b|\bdell\b|\bhp\b|\blenovo\b|\basus\b|\bacer\b|\bmsi\b|\brazer\b|\balienware\b", O);
    /// <summary>A USB wall charger with several sockets: the stated wattage is the
    /// total, not what one port delivers.</summary>
    private static readonly Regex ChargerMultiPortRx = new(@"\b\d\s*-?\s*ports?\b|\bmulti\s*-?\s*ports?\b|\bdual\s+ports?\b", O);
    /// <summary>A brick with a DC output plus USB service ports is still one laptop charger.</summary>
    private static readonly Regex ChargerDcOutRx = new(@"\bdc\s+(?:out|output|jack)\b|\b\d\s*dc\s*[&+]\s*\d\s*usb", O);

    public static ChargerParse ParseCharger(string title)
    {
        var r = new ChargerParse();
        var watts = new HashSet<int>();
        foreach (Match m in ChargerWattRx.Matches(title))
            if (int.TryParse(m.Groups[1].Value, out var w) && w is >= 18 and <= 400)
                watts.Add(w);
        if (watts.Count > 1) r.WattageAmbiguous = true;
        else r.WattageW = watts.Count == 1 ? watts.First() : 0;
        var brand = ChargerBrandRx.Match(title);
        if (brand.Success) r.Brand = brand.Groups[1].Value.ToUpperInvariant();
        var conn = ChargerConnectorRx.Match(title);
        if (conn.Success)
        {
            var c = conn.Value.ToLowerInvariant();
            r.Connector = c.Contains("usb") || c.Contains("type") ? "USB-C"
                : c.Contains("slim") ? "slim tip"
                : c.Contains("7.4") ? "barrel 7.4mm"
                : c.Contains("5.5") ? "barrel 5.5mm"
                : c.Contains("6.0") ? "barrel 6.0mm"
                : c.Contains("magnetic") ? "magnetic"
                : "proprietary";
        }
        r.Universal = ChargerUniversalRx.IsMatch(title);
        r.Accessory = ChargerAccessoryRx.IsMatch(title);
        r.PhoneCharger = Regex.IsMatch(title, @"\btelescopic\b", O)
            || (PhoneChargerRx.IsMatch(title) && !LaptopChargerRx.IsMatch(title));
        r.MultiPort = ChargerMultiPortRx.IsMatch(title) && !ChargerDcOutRx.IsMatch(title);
        return r;
    }

    public static bool IsChargerTitle(string title) => ChargerNounRx.IsMatch(title);

    // v6.1: a bare number is NOT a socket - "1200RPM" and "24 inch" used to be
    private static readonly Regex CoolerSocketRx = new(
        @"(?:\bLGA\s?|\bsocket\s*)(115[0156]|115x|1200|1700|1851|2011(?:-3)?|2066|3647)\b" +
        @"|\b(115x)\b|\b(AM[2345]|AM3\+|TR4|TR5|sTR4|sTR5|sTRX4|sTRX5)\b" +
        @"|(?<!\d)(115[0156]|1200|1700|1851|2011(?:-3)?|2066|3647)\b(?!\s*(?:rpm|mm\b|w\b))", O);
    private static readonly Regex WattRx = new(@"(?<![\d.])(\d{2,3})\s*w(?:atts?)?\b", O);
    private static readonly Regex ArgbRx = new(@"\ba?rgb\b", O);
    private static readonly Regex CoolerAccessoryRx = new(
        @"\b(?:bracket|backplate|mounting|standoffs?|screws?|thermal|paste|adhesive|raspberry|keychain)\b" +
        @"|\bbox\s+only\b|\bheatsink\s+only\b|\bno\s+fan\b|\bfor\s+(?:dell|hp|lenovo|apple|macbook|asus|acer|msi)\b" +
        @"|\blaptop\b|\bnotebook\b|\bmacbook\b|\bcase\s+fan\b|\bchassis\s+fan\b" +
        // v6.3: OEM laptop/server heatsinks are the $8 junk that was reaching the
        // air-cooler clean list ("Dell OptiPlex CPU Cooler Heatsink & Fan").
        @"|\b(?:optiplex|latitude|poweredge|elitebook|probook|thinkpad|thinkcentre|inspiron|vostro|pavilion|server|workstation)\b" +
        @"|\bxps\b|\bbuckle\b|\bretention\s+(?:clip|module)\b", O);

    /// <summary>v7.2: laptop/OEM heatsink markers. A laptop pull can say "heatsink /
    /// CPU cooling fan" with no laptop word at all, so the laptop model names and
    /// the "genuine/OEM" phrasing are the signal. A desktop cooler never names a
    /// Satellite/ENVY/ThinkPad model, never cools the graphics chip and never ships
    /// as an "integrated heatsink".</summary>
    private static readonly Regex CoolerLaptopRx = new(
        @"\blaptop\b|\bnotebook\b|\bmacbook\b|\bchromebook\b|\bgenuine\b|\boem\s+(?:heatsink|cooling\s+fan|cpu\s+cooler)\b" +
        @"|\bintegrated\s+heatsink\b|\bgraphics\s+cooling\b|\b(?:gpu|vga|video)\s+(?:cooling|heatsink|cooler)\b" +
        @"|\bnorthbridge\b|\bsouthbridge\b|\bchipset\s+(?:heatsink|cooler|cooling)\b|\bmosfet\b|\bvr\s+heatsink\b" +
        @"|\bdell\b|\bhp\b|\bhpe\b|\blenovo\b|\bacer\b|\basus\b|\btoshiba\b|\bsamsung\b|\bintegrated\b" +
        @"|\bsatellite\b|\bvivobook\b|\benvy\s*x360\b|\bportege\b|\belitebook\b|\bprobook\b|\bthinkpad\b|\bthinkbook\b" +
        @"|\binspiron\b|\bvostro\b|\bpavilion\b|\blatitude\b|\bprecision\b|\bzenbook\b|\bideapad\b|\bomen\b|\bvictus\b" +
        @"|\blegion\b|\bpredator\b|\balienware\b|\brazer\s+blade\b|\bsurface\b|\bxps\b" +
        // part-number shaped tokens: "V000270070", "13NB00Z1AM0601", "936169-001"
        @"|\b[A-Z]{1,3}\d{5,}[A-Z0-9]*\b|\b\d{2}[A-Z]{2,}[A-Z0-9]{4,}\b", O);

    /// <summary>v7.2: desktop-cooler markers. A tower cooler title usually carries
    /// a socket, a 120/140mm fan, heatpipes, a TDP rating or one of the well-known
    /// product families. Used as the positive half of the laptop/cooler decision.</summary>
    private static readonly Regex CoolerDesktopRx = new(
        @"\bcpu\s+cooler\b|\bair\s+cooler\b|\btower\s+cooler\b|\bheat\s?pipes?\b|\bheatpipe\b" +
        @"|\b1[24]0\s*mm\b|\btdp\b|\bam[2345]\b|\blga\s?\d{3,4}\b|\bsocket\b|\baxp\b" +
        @"|\bhyper\s+212\b|\bpeerless\b|\bassassin\b|\bfrost\b|\bfreeze\b|\bchimera\b|\bpanorama\b" +
        @"|\bnoctua\b|\bnh[-\s]?d?\d|\bthermalright\b|\bcooler\s+master\b|\bbe\s+quiet!?\b|\bscythe\b" +
        @"|\bdeepcool\b|\bid[-\s]?cooling\b|\bvetroo\b|\barctic\b|\bsilverstone\b|\bcorsair\b|\bnzxt\b" +
        @"|\blian\s+li\b|\bphanteks\b|\bakasa\b|\bgelid\b|\braijintek\b|\bcryorig\b|\breeven\b|\benermax\b" +
        @"|\bantec\b|\bthermaltake\b|\bxigmatek\b|\bwater\s+cooler\b|\baio\b|\ball[-\s]in[-\s]one\b" +
        @"|\bclosed\s+loop\b|\bliquid\s+(?:cpu\s+)?cooler\b", O);

    public static CoolerParse ParseCooler(string title)
    {
        var r = new CoolerParse();
        foreach (Match m in CoolerSocketRx.Matches(title))
        {
            var tok = "";
            for (var g = 1; g < m.Groups.Count; g++)
                if (m.Groups[g].Success) { tok = m.Groups[g].Value; break; }
            if (tok.Length == 0) continue;
            tok = tok.ToUpperInvariant().Replace(" ", "");
            if (tok.StartsWith("AM") || tok.StartsWith("TR") || tok.StartsWith("STR"))
                tok = tok.Replace("STRX", "sTRX");
            else if (!tok.StartsWith("LGA"))
                tok = $"LGA{tok}";
            if (!r.Sockets.Contains(tok)) r.Sockets.Add(tok);
        }
        var w = WattRx.Match(title);
        if (w.Success && int.TryParse(w.Groups[1].Value, out var tdp) && tdp is >= 30 and <= 500)
            r.TdpW = tdp;
        r.Argb = ArgbRx.IsMatch(title);
        r.Accessory = CoolerAccessoryRx.IsMatch(title);
        r.Laptop = CoolerLaptopRx.IsMatch(title);
        r.Desktop = CoolerDesktopRx.IsMatch(title);
        return r;
    }

    // ---- case ----
    // v7.6: the largest board the case takes decides the form factor. v6 tested
    // ITX first, so "ATX case, supports Mini-ITX / Micro-ATX / ATX" was read as
    // a small case and every ITX case was filed under mATX. Unknown stays "" -
    // v6.0 defaulted every unmarked case to ATX, which silently swallowed the
    // mATX series' listings. AliExpress writes "Micro‑ATX" with a typographic
    // hyphen, so every optional dash below covers the whole dash range.
    private const string Dash = @"[\-\u2010-\u2014\s]?";
    /// <summary>"ATX power supply" / "ATX / SFX PSU" / "ATX 3.1" name the PSU's
    /// form factor or the PSU standard, not the board the case takes.</summary>
    private static readonly Regex PsuFormTokenRx = new(
        @"\b(?:atx|sfx|sfx-?l|tfx|flex)\s*(?:\S{0,3}\s*(?:atx|sfx|sfx-?l|tfx|flex)\s*)*(?:power(?:\s+suppl\w*)?|psu)s?\b" +
        @"|\batx\s*-?\s*12\s*v\w*\b|\batx\s*\d(?:\.\d)?\b", O);
    /// <summary>Board sizes other than ATX ("Micro-ATX", "M-ATX", "E-ATX",
    /// "EEB"): removed before the plain "ATX" test, because each contains "ATX".</summary>
    private static readonly Regex SmallBoardTokenRx = new(
        @"\b(?:e|extended|xl|micro|m|u|\u03bc|flex|mini)" + Dash + @"atx\b|\b(?:matx|uatx|eatx|eeb|ceb)\b", O);
    /// <summary>A glass panel that is the front one ("tempered glass front
    /// panel", "front glass") - removed before the window test, because the
    /// series split is about the side panel.</summary>
    private static readonly Regex FrontGlassRx = new(
        @"(?:tempered\s+)?glass\s+front\s+panels?|front\s+(?:tempered\s+)?glass(?:\s+panels?)?|front\s+acrylic\s+panel", O);
    /// <summary>A side window or glass side panel, in the usual wordings.</summary>
    private static readonly Regex WindowRx = new(
        @"\bwindow\b|tempered\s+glass|glass\s+(?:side\s+)?panels?|side\s+glass|acrylic\s+(?:side\s+)?panels?|glass\s+door|transparent\s+side", O);
    /// <summary>v6.3: explicit sheet-metal wording. Checked BEFORE the glass
    /// regex so "no glass / solid side panel" can never be read as a window.
    /// v7.5: the remaining no-window phrasings the web stores use.</summary>
    private static readonly Regex SolidPanelRx = new(
        @"\bsolid\s+(?:side\s+)?panel\b|\bsteel\s+(?:side\s+)?panel\b|\bno\s+(?:side\s+)?window\b" +
        @"|\bno\s+glass\b|\bwithout\s+glass\b|\bno\s+tempered\s+glass\b" +
        @"|\bwithout\s+(?:a\s+)?(?:side\s+)?window\b|\bwindowless\b|\bw/o\s+(?:side\s+)?window\b" +
        @"|\bmesh\s+(?:side\s+)?panel\b|\ball[-\s]steel\b", O);
    /// <summary>v7.6: the no-window half of the rule above on its own. It wins
    /// over everything; the material half (steel / mesh / solid) only wins when
    /// the title names no window at all - "steel side panel window" is a window
    /// case that happens to be made of steel.</summary>
    private static readonly Regex NoWindowRx = new(
        @"\bno\s+(?:side\s+)?window\b|\bno\s+glass\b|\bwithout\s+glass\b|\bno\s+tempered\s+glass\b" +
        @"|\bwithout\s+(?:a\s+)?(?:side\s+)?window\b|\bwindowless\b|\bw/o\s+(?:side\s+)?window\b", O);
    /// <summary>v7.6: "acrylic or mesh side panel" - the seller offers both
    /// variants under one price, so the panel class is not one value.</summary>
    private static readonly Regex EitherPanelRx = new(
        @"\b(?:glass|acrylic|window|mesh|steel|solid|tempered\s+glass)\s*(?:or|/|&|and)\s*" +
        @"(?:glass|acrylic|window|mesh|steel|solid|tempered\s+glass|spcc)\s+(?:side\s+)?panels?\b" +
        @"|\b(?:side\s+)?panels?\s*(?::|-)?\s*(?:acrylic|glass|mesh)\s+or\s+(?:acrylic|glass|mesh)\b", O);
    /// <summary>v7.6: "case" in the title belongs to something else - a laptop
    /// bag or sleeve, a tablet shell, a drive enclosure or caddy, an RC body.
    /// The store searches for a computer case return these by the dozen.</summary>
    private static readonly Regex CaseNotCaseRx = new(
        @"\b(?:laptops?|notebooks?|mac\s?books?|ipads?|tablets?|iphones?|smartphones?)\b.{0,40}\b(?:bags?|sleeves?|covers?|shells?|cases?|pouches?|skins?|pockets?)\b" +
        @"|\b(?:bags?|sleeves?|covers?|shells?|pouches?|skins?|pockets?)\b.{0,40}\b(?:laptops?|notebooks?|mac\s?books?|ipads?|tablets?|iphones?|smartphones?)\b" +
        @"|\bfor\s+(?:mac\s?book|apple|surface|ipad|iphone)\b|\bmac\s?book\s+(?:air|pro)\b" +
        @"|\brc\s+car\b|\bwheelbase\b|\bbody\s+shell\b|\btool\s*box(?:es)?\b|\bpencil\s+(?:case|box)\b|\bglasses\s+case\b" +
        @"|\bwatch\s+(?:case|box)\b|\bjewell?ery\b|\bcard\s+(?:case|holder)\b|\bwaterproof\b|\bshockproof\b|\bsleeves?\b|\bpu\s+leather\b" +
        @"|(?<!\b(?:chassis|tower|motherboard|mainboard)\b.{0,200})\b(?:hard\s+disk|hard\s+drive|hdd|ssd|nvme|optical|blu-?ray)\s+(?:external\s+)?(?:cases?|box(?:es)?|enclosures?|cadd(?:y|ies)|shells?)\b(?!.{0,30}\b(?:chassis|motherboard|mainboard)\b)" +
        @"|\bdrive\s+(?:enclosures?|cadd(?:y|ies)|racks?)\b|\bexternal\s+enclosures?\b|\bextraction\s+box\b|\bdisk\s+(?:box(?:es)?|storage\s+box)\b" +
        @"|\b(?:raspberry\s*pi|arduino|orange\s*pi|rock\s*pi)\b.{0,30}\b(?:cases?|box(?:es)?|shells?|enclosures?)\b" +
        @"|\b(?:router|tv)\s+(?:box|case|shell|cover)\b" +
        @"|(?<!\b(?:support\w*|for|with)\s+(?:\d+u\s+|small\s+|atx\s+|sfx\s+|flex\s+)?)\b(?:power\s+supply|psu)\s+(?:case|shell|cover)\b(?!\s+with\b)", O);
    /// <summary>v6.3: the case stats the owner asked to record - the largest
    /// radiator it mounts, the GPU length clearance and the CPU-cooler height
    /// clearance. Titles state these as "360mm radiator support", "GPU up to
    /// 400mm", "CPU cooler up to 170mm".</summary>
    private static readonly Regex[] RadiatorRx =
    {
        new(@"(\d{3})\s*mm\s*(?:radiator|aio|liquid|water)", O),
        new(@"(?:radiator|aio|liquid|water)\s*(?:support|compatib(?:le|ility))?\s*(?:up\s+to\s*)?(\d{3})\s*mm", O),
    };
    private static readonly Regex[] GpuLengthRx =
    {
        new(@"\bgpu\b[^.;]{0,24}?(\d{3})\s*mm", O),
        new(@"\bvga\b[^.;]{0,24}?(\d{3})\s*mm", O),
        new(@"graphics\s+card[^.;]{0,24}?(\d{3})\s*mm", O),
    };
    private static readonly Regex[] CpuHeightRx =
    {
        new(@"cpu\s+cooler[^.;]{0,24}?(\d{3})\s*mm", O),
        new(@"air\s+cooler[^.;]{0,24}?(\d{3})\s*mm", O),
    };
    private static readonly Regex Bay35Rx = new(@"(\d+)\s*[xX]\s*3\.5", O);
    private static readonly Regex Bay35WordsRx = new(@"3\.5\s*(?:in(?:ch)?\s*)?(?:bay|bays|slot|slots)?\s*[:xX]\s*(\d+)", O);
    private static readonly Regex Bay25Rx = new(@"(\d+)\s*[xX]\s*2\.5", O);
    private static readonly Regex Bay25WordsRx = new(@"2\.5\s*(?:in(?:ch)?\s*)?(?:bay|bays|slot|slots)?\s*[:xX]\s*(\d+)", O);
    private static readonly Regex FansRx = new(
        @"(\d+)\s*(?:x\s*)?(?:(?:pre-?installed|included|rgb|argb|pwm|silent)\s+)*fans?\b|\bfans?\s*[:xX]\s*(\d+)", O);
    private static readonly Regex FanRgbRx = new(@"\ba?rgb\b", O);
    /// <summary>v7.6: "front panel for ..." is an accessory only when no
    /// "with / including" leads it - "Mid-Tower Case with Side Panel for
    /// Desktop DIY" is a case (the v7.5 rule rejected it).</summary>
    private const string NotPartOfCase = @"(?<!\b(?:with|including|includes?|has|folding|removable|tool[-\s]?free|transparent)\b.{0,40})";
    /// <summary>v7.6: sold as a part for a named case maker's model ("side
    /// panel for JONSBO N5", "bracket compatible with Lian Li").</summary>
    private const string CaseBrandPart =
        @"\b(?:for|compatible\s+with|designed\s+for|replacement\s+for|fit\s+for|suitable\s+for)\s+" +
        @"(?:jonsbo|lian\s?li|corsair|nzxt|fractal|cooler\s+master|phanteks|thermaltake|deepcool|ssupd|sliger|ncase|formd|velka" +
        @"|be\s+quiet!|silverstone|antec|inwin|metallic\s+gear)\b";
    private static readonly Regex CaseAccessoryRx = new(
        @"\b(?:panel|slot|filter|grille|door)\s+(?:only|cover|replacement)\b" +
        @"|\b(?:front|side|rear)\s+panel\s+(?:only|replacement)\b|\breplacement\s+(?:front|side|rear)\s+panel\b" +
        @"|" + NotPartOfCase + @"\b(?:front|side|rear|left|right)\s+panel\s+for\b" +
        @"|" + NotPartOfCase + @"\b(?:left|right)\s+side\s+panels?\b(?![^,;]{0,20}\b(?:removable|opens?|opening|magnetic|hinge)\b)" +
        @"|\bslot\s+cover\b|\bdust\s+filter\b|\bfans?\s+for\b|\baccessor(?:y|ies)\s+for\b" +
        // v6.3: the test-bench / open-frame / whole-PC shapes that kept leaking
        // into the case list (owner report).
        @"|\btest\s?bench(?:\s+case)?\b|\bbench\s+table\b|\bopen\s+frame\b|\bopen[-\s]air\s+(?:case|frame|bench|pc)\b" +
        // v7.2: the open-air shapes that still slipped through - a bare "open air",
        // a mining/rack frame, an "exposed"/"open structure" build, a bench with
        // no side panels, and the "for ATX/Micro/ITX motherboards" compatibility
        // titles that describe an open test bench rather than a case model.
        @"|\bopen[-\s]?air\b|\bopen\s+structure\b|\bexposed\s+(?:frame|build|components)\b|\bopen[-\s]?(?:pc\s+|computer\s+)?case\b|\bopen\s+tilt\b" +
        @"|\bmining\s+r(?:ig|ack)\b|\brackmount\b|\bwall[-\s]?mount\b|\bpc\s+bench\b|\bdining\s+bench\b" +
        @"|\bno\s+side\s+panels?\b|\bside\s+panels?\s+(?:not\s+included|excluded|missing)\b" +
        @"|\bframe\s+(?:case|only)\b|\bcase\s+frame\b|\balloy\s+steel\s+(?:gaming\s+)?case\s+for\b" +
        @"|\bpc\s+test\s+bench\b|\bhardware\s+test\s+bench\b" +
        @"|\bpc\s+bench\b|\baccessories\s+only\b|\baccessory\s+only\b" +
        // v7.6: "Front Tempered Glass Panel Not PC Case", a case-less bundle.
        @"|\bnot\s+(?:a\s+)?(?:pc|computer|gaming)\s+case\b|\bcase\s+not\s+included\b|\bwithout\s+(?:the\s+)?case\b" +
        @"|" + CaseBrandPart +
        @"|\breplacement\s+part\b|\bcase\s+lid\b|\bfront\s+bezel\b|\btop\s+cover\b|\bpower\s+button\b" +
        // v7.6: the word "case" may stand before the "gaming PC" too ("Y70 ATX
        // Case ... Gaming PC Tower") - the look-ahead alone rejected the case.
        @"|\bpizza\s+box\b|\bprebuilt\b|\bgaming\s+pc\b(?!.{0,40}\bcase\b)(?<!\b(?:case|chassis|cabinet)\b.{0,200})" +
        @"|\bdesktop\s+pc\b(?!.{0,40}\bcase\b)(?<!\b(?:case|chassis|cabinet)\b.{0,200})|\bcomplete\s+(?:pc|system|build)\b" +
        @"|\bbarebones?\b|\bwhole\s+(?:pc|system)\b", O);

    /// <summary>
    /// Which boards a case takes - E-ATX | ATX | mATX | ITX - from the title,
    /// by the largest board it names. A bare tower word decides when no board
    /// is named; "" when nothing is.
    /// </summary>
    public static string CaseBoardSize(string title)
    {
        var t = PsuFormTokenRx.Replace(title, " ");
        if (Regex.IsMatch(t, @"\b(?:e|extended)" + Dash + @"atx\b|\beatx\b|\beeb\b|\bceb\b", O)) return "E-ATX";
        var rest = SmallBoardTokenRx.Replace(t, " ");
        if (Regex.IsMatch(rest, @"\batx\b", O)) return "ATX";
        if (Regex.IsMatch(t, @"\b(?:micro|m|u|\u03bc)" + Dash + @"atx\b|\bmatx\b|\buatx\b", O)) return "mATX";
        if (Regex.IsMatch(t, @"\b(?:mini" + Dash + @")?itx\b|\bdtx\b|\bhtpc\b|\b(?:flex|mini)" + Dash + @"atx\b", O)) return "ITX";
        if (Regex.IsMatch(t, @"\b(?:full|mid)" + Dash + @"tower\b", O)) return "ATX";
        if (Regex.IsMatch(t, @"\bmini" + Dash + @"tower\b", O)) return "mATX";
        return "";
    }

    public static CaseParse ParseCase(string title)
    {
        var r = new CaseParse();
        r.FormFactor = CaseBoardSize(title);
        var b = Bay35Rx.Match(title);
        if (b.Success && int.TryParse(b.Groups[1].Value, out var n35)) r.Bays35 = n35;
        if (r.Bays35 < 0)
        {
            b = Bay35WordsRx.Match(title);
            if (b.Success && int.TryParse(b.Groups[1].Value, out var n35w)) r.Bays35 = n35w;
        }
        var b2 = Bay25Rx.Match(title);
        if (b2.Success && int.TryParse(b2.Groups[1].Value, out var n25)) r.Bays25 = n25;
        if (r.Bays25 < 0)
        {
            b2 = Bay25WordsRx.Match(title);
            if (b2.Success && int.TryParse(b2.Groups[1].Value, out var n25w)) r.Bays25 = n25w;
        }
        // v7.6: "no window" beats everything; then a window or glass panel that
        // is not the front one ("steel side panel window" is a window case); a
        // glass front panel alone does not make the side panel glass; then the
        // sheet-metal wording. "Acrylic or mesh side panel" is two variants.
        var sides = FrontGlassRx.Replace(title, " ");
        if (NoWindowRx.IsMatch(title)) r.SidePanel = "solid";
        else if (WindowRx.IsMatch(sides)) r.SidePanel = "glass";
        else if (SolidPanelRx.IsMatch(title)) r.SidePanel = "solid";
        r.Glass = r.SidePanel == "glass";
        if (EitherPanelRx.IsMatch(title)) { r.SidePanel = ""; r.Glass = false; }
        foreach (var rx in RadiatorRx)
            foreach (Match m in rx.Matches(title))
                if (int.TryParse(m.Groups[1].Value, out var mm) && mm is >= 120 and <= 480 && mm > r.RadiatorMm)
                    r.RadiatorMm = mm;
        foreach (var rx in GpuLengthRx)
            foreach (Match m in rx.Matches(title))
                if (int.TryParse(m.Groups[1].Value, out var mm) && mm is >= 150 and <= 600 && mm > r.GpuLengthMm)
                    r.GpuLengthMm = mm;
        foreach (var rx in CpuHeightRx)
            foreach (Match m in rx.Matches(title))
                if (int.TryParse(m.Groups[1].Value, out var mm) && mm is >= 80 and <= 250 && mm > r.CpuCoolerHeightMm)
                    r.CpuCoolerHeightMm = mm;
        var f = FansRx.Match(title);
        var fanToken = f.Groups[1].Success ? f.Groups[1].Value : f.Groups[2].Success ? f.Groups[2].Value : "";
        if (int.TryParse(fanToken, out var fans) && fans is >= 0 and <= 16) r.Fans = fans;
        r.FanArgb = r.Fans != 0 && FanRgbRx.IsMatch(title);
        var acc = CaseAccessoryRx.Match(title);
        r.Accessory = acc.Success;
        r.AccessoryMatch = acc.Value;
        var nc = CaseNotCaseRx.Match(title);
        r.NotCase = nc.Success;
        r.NotCaseMatch = nc.Value;
        return r;
    }

    // ---- monitor ----
    // v6.1: parses 24", 24.5", 24in, 24-inch and 24 inch - the quote and the
    // bare "in" forms dominate real titles, and v6.0 understood neither.
    // v7.6: one-digit diagonals too ("6-inch camera field monitor"), so a small
    // screen is seen as small instead of reading as "size not stated".
    private static readonly Regex InchRx = new(
        @"(?<![\d.])(\d{1,2}(?:\.\d{1,2})?)\s*(?:-\s*)?(?:inch\b|in\b(?!\s+[1-9]\b)|in\.|[\x22\u2032\u2033\u201d])", O);
    private static readonly Regex HzRx = new(@"(?<![\d.])(\d{2,3})\s*hz\b", O);
    private static readonly Regex PanelRx = new(
        @"\b(fast\s+ips|nano\s+ips|super\s+ips|ips|va|tn|pls|oled|qdoled|woled|quad\s+dot\s+oled)\b", O);
    /// <summary>Width by height, with any of the separators store titles use
    /// ("2560x1440", "3840*2160", "2560×1440").</summary>
    private static readonly Regex WxHRx = new(@"(?<![\d.])(\d{3,5})\s*[x\u00d7*]\s*(\d{3,5})(?![\d.])", O);
    /// <summary>
    /// Every other way a title names a resolution. v7.6: the v6 list took the
    /// first token it met and fell back to "1080p" for a bare "1440" or "2160",
    /// so "2560×1440" (multiplication sign) was filed as a 1080p screen.
    /// </summary>
    private static readonly Regex NamedResRx = new(
        @"\b([1-6])\s*k\b|\b(2160|1440|1080|768|720)p?\b|\b(w?qhd|fhd|uhd)(\s*\+)?\b|\bfull\s*hd\b", O);
    /// <summary>"Dual mode" / "dual-mode": one panel that also shows a lower
    /// resolution at a higher refresh rate ("4K 160Hz / FHD 320Hz"). The panel's
    /// own resolution is the higher one; the lower one is not a second option.</summary>
    private static readonly Regex DualModeRx = new(@"\bdual[-\s]?mode\b", O);
    private static readonly Regex DeadPixelRx = new(
        @"dead\s*pixel|stuck\s*pixel|hot\s*pixel|minor\s+(?:screen\s+)?defect|minor\s+(?:dead|damage|blemish)", O);
    private static readonly Regex NoStandRx = new(
        @"no\s+stand|without\s+stand|stand\s+not\s+included|stand\s+missing|missing\s+stand", O);
    /// <summary>"22/23/24 inch" - a slash list of diagonals. Only the last number
    /// is followed by "inch", so the plain inch scan sees one size and would
    /// attribute a multi-size listing to the 24" band.</summary>
    private static readonly Regex MultiSizeRx = new(
        @"\d{1,2}(?:\.\d)?(?:\s*/\s*\d{1,2}(?:\.\d)?)+\s*(?:inch\b|in\b|[\x22\u2033\u201d])", O);
    /// <summary>Several diagonals in a row without separators between the last
    /// one and the unit ("24 27 32inch", "21.5 23.8 32Inch") - a pick-list.</summary>
    private static readonly Regex SizeListRx = new(
        @"(?<![\d.])\d{1,2}(?:\.\d{1,2})?(?:[\s,/&-]+\d{1,2}(?:\.\d{1,2})?){1,6}\s*(?:inch\b|in\b|[\x22\u2033\u201d])", O);
    private static readonly Regex MonitorDamageRx = new(
        @"scratch|backlight\s+bleed|backlight\s+issue|bright\s+spot|pressure\s+mark", O);
    private static readonly Regex MonitorAccessoryRx = new(
        @"\bstand\s+only\b|\bspeakers?\s+for\b|\bbutton\s+(?:control\s+)?panel\b|\bcontrol\s+panel\b" +
        @"|\bmain\s+board\b|\bpcb\b|\bbase\s+(?:led\s+)?panel\b|\baccessor(?:y|ies)\s+for\b" +
        @"|\bpower\s+board\b|\bscreen\s+only\b|\bpanel\s+only\b", O);
    /// <summary>v7.9: the repair-part trade. A title that calls its product an LCD/LED
    /// "screen" or "panel" and never says "monitor" or "display" is a bare panel
    /// ("Original 27 Inch LCD Screen LM270WQ4-SSA1 ..."). A real monitor may say
    /// "LED Screen" next to the word monitor and is not touched.</summary>
    private static readonly Regex BarePanelRx = new(
        @"\b(?:lcd|led)\s+(?:screen|panel)\b|\bscreen\s+(?:replacement|assembly)\b|\b(?:replacement|laptop)\s+(?:lcd\s+|led\s+)?(?:screen|panel)\b", O);
    private static readonly Regex MonitorWordRx = new(@"\bmonitors?\b|\bdisplays?\b", O);
    /// <summary>v7.9: a second diagonal right after "monitor / screen / display" that
    /// is not followed by a unit ("24 inch 144hz monitor 27 ultra-thin") - one title
    /// selling several sizes. "Monitor 27 inch" is the normal order and a refresh
    /// rate or model digit after the number cancels the match.</summary>
    private static readonly Regex SecondSizeRx = new(
        @"\b(?:monitors?|screens?|displays?)\s+(?:[a-z]+\s+){0,2}(\d{1,2}(?:\.\d)?)(?!\s*(?:inch|in\b|[\x22\u2033\u201d]|ms\b|hz\b|:|\d|k\b))", O);

    /// <summary>A width x height pair read like <see cref="SeriesMapper.ResolutionOf"/>:
    /// by the height, since that is what the names mean (1440 lines = "1440p").</summary>
    private static string ResClass(int w, int h)
    {
        if (h >= 2000 || w >= 3800) return "4K";
        if (h >= 1400 || w >= 2500) return "1440p";
        if (h >= 1000 || w >= 1900) return "1080p";
        return "";
    }

    public static MonitorParse ParseMonitor(string title)
    {
        var r = new MonitorParse();
        var sizes = new List<int>();
        foreach (Match m in InchRx.Matches(title))
        {
            if (double.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var raw))
            {
                var rounded = (int)Math.Round(raw, MidpointRounding.AwayFromZero);
                if (!sizes.Contains(rounded)) sizes.Add(rounded);
            }
        }
        if (sizes.Count > 0)
        {
            r.Inches = sizes[0];
            r.AmbiguousSize = sizes.Count > 1 || MultiSizeRx.IsMatch(title);
        }

        // Several diagonals in a row sharing one unit ("24 27 32inch") are a
        // pick-list: every number in the run counts as a size.
        foreach (Match m in SizeListRx.Matches(title))
            foreach (Match n in Regex.Matches(m.Value, @"\d{1,2}(?:\.\d{1,2})?"))
                if (double.TryParse(n.Value, System.Globalization.CultureInfo.InvariantCulture, out var listed))
                {
                    var rounded = (int)Math.Round(listed, MidpointRounding.AwayFromZero);
                    if (!sizes.Contains(rounded)) sizes.Add(rounded);
                }
        if (sizes.Count > 1) r.AmbiguousSize = true;

        // Every resolution the title states, in order. A width x height pair is
        // taken out of the text first so its numbers are not read a second time.
        var classes = new List<string>();
        var rest = WxHRx.Replace(title, " ");
        foreach (Match m in WxHRx.Matches(title))
        {
            var w = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var h = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            var cls = ResClass(w, h);
            if (cls.Length == 0) r.UntrackedResolution = w + "x" + h;
            else if (!classes.Contains(cls)) classes.Add(cls);
        }
        foreach (Match m in NamedResRx.Matches(rest))
        {
            var g = m.Groups;
            string cls;
            if (g[1].Success) cls = g[1].Value switch { "1" => "1080p", "2" => "1440p", "4" => "4K", _ => "" };
            else if (g[2].Success) cls = g[2].Value switch { "2160" => "4K", "1440" => "1440p", "1080" => "1080p", _ => "" };
            else if (g[3].Success) cls = g[3].Value.ToLowerInvariant() switch { "uhd" => "4K", "fhd" => "1080p", _ => "1440p" };
            else cls = "1080p";                                     // "full hd"
            if (cls.Length == 0) r.UntrackedResolution = m.Value.Trim();
            else if (!classes.Contains(cls)) classes.Add(cls);
        }
        if (classes.Count == 1) r.Resolution = classes[0];
        else if (classes.Count > 1)
        {
            r.Resolution = classes[0];
            r.AmbiguousResolution = !DualModeRx.IsMatch(title);
            // A dual-mode panel is sold by its own (higher) resolution.
            if (!r.AmbiguousResolution)
                r.Resolution = classes.OrderByDescending(c => c == "4K" ? 3 : c == "1440p" ? 2 : 1).First();
        }
        // The name of a resolution the app does not track ("5K", "2560x1600")
        // leaves the tracked one empty; the mapper says so.
        if (classes.Count == 0 && r.UntrackedResolution.Length > 0) r.Resolution = "";

        r.BarePanel = BarePanelRx.IsMatch(title) && !MonitorWordRx.IsMatch(title);
        // v7.9: a second diagonal behind the product word makes the title a pick-list.
        var second = SecondSizeRx.Match(title);
        if (second.Success && double.TryParse(second.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var extra))
        {
            var extraIn = (int)Math.Round(extra, MidpointRounding.AwayFromZero);
            if (extraIn is >= 15 and <= 45 && sizes.Count > 0 && !sizes.Contains(extraIn)) r.AmbiguousSize = true;
        }

        var hz = HzRx.Match(title);
        if (hz.Success && int.TryParse(hz.Groups[1].Value, out var hzVal) && hzVal is >= 24 and <= 500)
            r.RefreshHz = hzVal;
        var panel = PanelRx.Match(title);
        if (panel.Success)
        {
            var p = panel.Groups[1].Value.ToLowerInvariant();
            r.Panel = p.Contains("oled") ? "OLED" : p.ToUpperInvariant() switch
            {
                var x when x.Contains("IPS") => "IPS",
                "VA" => "VA",
                "TN" => "TN",
                "PLS" => "PLS",
                _ => r.Panel,
            };
        }
        r.DeadPixel = DeadPixelRx.IsMatch(title);
        r.NoStand = NoStandRx.IsMatch(title);
        r.CosmeticDamage = MonitorDamageRx.IsMatch(title);
        r.Accessory = MonitorAccessoryRx.IsMatch(title);
        return r;
    }

    // ---- gaming laptop ----
    private static readonly Regex LaptopBrandRx = new(
        @"\b(asus|msi|lenovo|acer|hp|hewlett[-\s]?packard|dell|alienware|razer|gigabyte|aorus" +
        @"|samsung|toshiba|microsoft|surface|origin|eluktronics|sager|xotic|maibenben|medion" +
        @"|huawei|xiaomi|gpd|ayn|one[-\s]?netbook|chui)\b", O);
    private static readonly Regex LaptopCpuRx = new(
        @"\b(i[3579][- ]?\d{4,5}[A-Z]*|ryzen\s+[3579]\s+\d{4}[A-Z]*|core\s+(?:ultra\s+)?[579]\s+\d{3}[A-Z]*" +
        @"|ultra\s+[579]\s+\d{3}[A-Z]*)\b", O);
    private static readonly Regex LaptopGpuRx = new(@"\b((?:rtx|gtx)\s*\d{3,4}(?:\s*ti)?|rx\s*\d{4}m?)\b", O);
    private static readonly Regex LaptopRamRx = new(@"(\d{1,3})\s*gb\s*(?:ram|ddr[45]|memory)", O);
    private static readonly Regex LaptopStorageRx = new(
        @"(\d{3,4})\s*gb\s*(?:ssd|nvme|storage|hard\s?drive|hdd)|(\d)\s*tb\b", O);
    private static readonly Regex LaptopAccessoryRx = new(
        @"\b(?:for|replacement|compatible\s+with)\b[^,]{0,50}\b(?:fan|cooler|keyboard|screen|lcd|hinge|shell|case|bezel|touchpad|motherboard|battery|charger|adapter)\b" +
        @"|^\s*(?:fan|cooler|keyboard|screen|lcd|hinge|shell|case|bezel|touchpad|motherboard|battery|charger|adapter)\b" +
        @"|\bcooling\s+pad\b|\blaptop\s+stand\b|\bsleeve\b|\bbag\b|\bdock\b|\bskin\b", O);
    private static readonly Regex LaptopPartsRx = new(
        @"\bfor\s+parts\b|\bparts\s+only\b|\bparts\s*/\s*repair\b|\brepair\s*/\s*parts\b|\bfor\s+repair\b|\bas[-\s]?is\b|\bnot\s+working\b|\bno\s+power\b|\bdead\s+(?:screen|display|battery|hinge)\b|\bcracked\s+screen\b|\bbroken\s+screen\b", O);
    private static readonly Regex LaptopReadRx = new(@"\bread\b", O);
    private static readonly Regex LaptopNoRamRx = new(@"no\s+ram|ram\s+not\s+included|without\s+ram", O);
    private static readonly Regex LaptopNoDriveRx = new(@"no\s+(?:ssd|drive|hard\s?drive|hdd|nvme)|storage\s+not\s+included", O);
    private static readonly Regex LaptopNoChargerRx = new(@"no\s+charger|charger\s+not\s+included|no\s+power\s+(?:adapter|cord)|without\s+charger", O);
    private static readonly Regex LaptopChargerYesRx = new(
        @"with\s+(?:oem\s+|original\s+)?(?:charger|ac\s+adapter|power\s+adapter|power\s+cord|ps\b|psu\b|power\s+supply)" +
        @"|(?:charger|ac\s+adapter|power\s+adapter|power\s+cord)\s+(?:is\s+)?included" +
        @"|includes?\s+(?:the\s+)?(?:charger|ac\s+adapter|power\s+adapter)" +
        @"|(?:charger|adapter)\s*(?:&|and|\+)\s*cable", O);
    private static readonly Regex LaptopChargerNoRx = new(
        // v7.9: "No PS", "No PSU", "w/o charger" (Eluktronics titles) and "no AC /
        // power adapter". "No Power Supply Needed" is deliberately not listed.
        @"no\s+(?:charger|ac\s+adapter|power\s+adapter|power\s+cord|ps|psu)\b|w/o\s+(?:charger|ac\s+adapter|power\s+adapter|power\s+cord)" +
        @"|(?:charger|ac\s+adapter|power\s+adapter|power\s+cord)\s+(?:not\s+included|missing|excluded)" +
        @"|without\s+(?:charger|ac\s+adapter|power\s+adapter|power\s+cord)", O);
    private static readonly Regex LaptopNoOsRx = new(@"no\s+os\b|no\s+operating\s+system", O);
    private static readonly Regex LaptopNoBatteryRx = new(@"no\s+battery|battery\s+not\s+included|without\s+battery", O);
    private static readonly Regex LaptopBadBatteryRx = new(@"bad\s+battery|battery\s+(?:issue|problem|dead)", O);
    private static readonly Regex LaptopNoGpuRx = new(@"no\s+gpu|gpu\s+not\s+included", O);
    /// <summary>"No RAM/SSD/OS/Batt" - one "no" governing a slash list. The
    /// individual state regexes only see the first token, so this expands the list.</summary>
    private static readonly Regex LaptopNoListRx = new(
        @"\bno\s+((?:ram|ssd|drive|hard\s?drive|hdd|nvme|os|operating\s+system|battery|batt)" +
        @"(?:\s*/\s*(?:ram|ssd|drive|hard\s?drive|hdd|nvme|os|operating\s+system|battery|batt))+)", O);

    public static LaptopParse ParseLaptop(string title)
    {
        var r = new LaptopParse();
        var brand = LaptopBrandRx.Match(title);
        if (brand.Success) r.Brand = brand.Groups[1].Value.ToUpperInvariant();
        var cpu = LaptopCpuRx.Match(title);
        if (cpu.Success) r.Cpu = System.Text.RegularExpressions.Regex.Replace(cpu.Groups[1].Value, @"\s+", " ").Trim();
        var gpu = LaptopGpuRx.Match(title);
        if (gpu.Success) r.Gpu = System.Text.RegularExpressions.Regex.Replace(gpu.Groups[1].Value, @"\s+", " ").ToUpperInvariant();
        var ram = LaptopRamRx.Match(title);
        if (ram.Success && int.TryParse(ram.Groups[1].Value, out var ramGb) && ramGb is >= 2 and <= 128) r.RamGb = ramGb;
        var storage = LaptopStorageRx.Match(title);
        if (storage.Success)
        {
            if (storage.Groups[1].Success && int.TryParse(storage.Groups[1].Value, out var stGb) && stGb is >= 64 and <= 8192)
                r.StorageGb = stGb;
            else if (storage.Groups[2].Success && int.TryParse(storage.Groups[2].Value, out var stTb) && stTb is >= 1 and <= 8)
                r.StorageGb = stTb * 1000;
        }
        void AddState(string s)
        {
            if (!r.States.Contains(s)) r.States.Add(s);
        }
        var noList = LaptopNoListRx.Match(title);
        if (noList.Success)
        {
            var toks = noList.Groups[1].Value.ToLowerInvariant();
            if (toks.Contains("ram")) AddState("noram");
            if (toks.Contains("ssd") || toks.Contains("drive") || toks.Contains("hdd") || toks.Contains("nvme")) AddState("nodrive");
            if (toks.Contains("os")) AddState("noos");
            if (toks.Contains("batt")) AddState("nobattery");
        }
        if (LaptopNoRamRx.IsMatch(title)) AddState("noram");
        if (LaptopNoDriveRx.IsMatch(title)) AddState("nodrive");
        if (LaptopNoChargerRx.IsMatch(title) ||
            (!LaptopChargerYesRx.IsMatch(title) && LaptopChargerNoRx.IsMatch(title))) AddState("nocharger");
        if (LaptopChargerYesRx.IsMatch(title)) r.ChargerState = "yes";
        else if (LaptopChargerNoRx.IsMatch(title)) r.ChargerState = "no";
        if (LaptopNoOsRx.IsMatch(title)) AddState("noos");
        if (LaptopNoBatteryRx.IsMatch(title)) AddState("nobattery");
        if (LaptopBadBatteryRx.IsMatch(title)) AddState("badbattery");
        if (LaptopNoGpuRx.IsMatch(title)) AddState("nogpu");
        r.Accessory = LaptopAccessoryRx.IsMatch(title);
        r.PartsOnly = LaptopPartsRx.IsMatch(title);
        r.ReadMarker = LaptopReadRx.IsMatch(title);
        return r;
    }
}
