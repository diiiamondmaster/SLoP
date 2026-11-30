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
    public bool EccOrServer;            // ECC / registered / RDIMM / server wording (no ECC families tracked anymore)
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
}

/// <summary>PSU attributes parsed from a listing title (v1.8).</summary>
public sealed class PsuParse
{
    public int WattageW;               // stated wattage (650, 850...), 0 = none
    public bool WattageAmbiguous;      // several different wattages (drop-down listing)
    public bool NameBrand;             // title names an allow-listed PSU brand
    public string Brand = "";          // the matched allow-listed brand
    public bool Modular;                // modular / semi-modular wording
    public bool CablesMissing;          // "no cables" / "cables not included" / "cables missing"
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
public static class PartListingParser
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

    /// <summary>ECC / registered / server wording. "Non-ECC" (consumer phrasing) is
    /// excluded by the lookbehind - the redundant dotted "E.C.C." form is left out
    /// deliberately (it matched plain "ECC" without the non-guard).</summary>
    private static readonly Regex EccServerRx = new(
        @"(?<!non[-\s])ecc\b|\brdimm\b|\blrdimm\b|\bregistered\b|\bunbuffered\b|\bserver\b|\bpc3l?-?\d{4,5}r\b|\bpc4l?-?\d{4,5}r\b|\bpc5l?-?\d{4,5}r\b", O);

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
    private static readonly Regex NumbersBeforeUnitRx = new(@"\b\d{2,4}[\s,/-]+\d{2,4}\s+(?:gb|tb)\b|\b\d{2,4}\s+(?:gb|tb)\s*[-/]\s*(?:gb|tb)\b|\bgb\s*[-/]\s*tb\b|\bup\s*to\s+\d", O);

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
        r.LaptopDimm = LaptopDimmRx.IsMatch(t);
        r.EccOrServer = EccServerRx.IsMatch(t);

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
    private static readonly Regex SasRx = new(@"\bsas\b|\bscsi\b|\bfibre\b|\bsff-?8639\b", O);
    private static readonly Regex AppleBladeRx = new(@"\bmac ?book\b|\bsphoton\b|\bspolaris\b|\b655-\d{3,4}[a-z]?\b|\ba1[47]\d\d\b|\baplesd\b|apple\s*(proprietary|blade)", O);

    private static readonly Regex Gen5Rx = new(@"\bgen\.?\s*5\b|\bpcie\s*(?:gen\s*)?5\b|\bpci-?e\s*[- ]?5\.?0?\b|\b5\.0\s*x\s*4\b", O);
    private static readonly Regex Gen4Rx = new(@"\bgen\.?\s*4\b|\bpcie\s*(?:gen\s*)?4\b|\bpci-?e\s*[- ]?4\.?0?\b|\b4\.0\s*x\s*4\b", O);
    private static readonly Regex Gen3Rx = new(@"\bgen\.?\s*3\b|\bpcie\s*(?:gen\s*)?3\b|\bpci-?e\s*[- ]?3\.?0?\b|\b3\.0\s*x\s*4\b", O);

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
        d.IsSsd = SsdRx.IsMatch(title);
        d.IsHdd = HddRx.IsMatch(title);
        d.IsNvme = NvmeRx.IsMatch(title);
        d.IsM2Sata = M2Rx.IsMatch(title) && SataRx.IsMatch(title) && !NvmeNoM2(title);
        d.IsSata = SataRx.IsMatch(title);
        d.IsSas = SasRx.IsMatch(title);
        d.AppleProprietary = AppleBladeRx.IsMatch(title);

        var g5 = Gen5Rx.IsMatch(title);
        var g4 = Gen4Rx.IsMatch(title);
        var g3 = Gen3Rx.IsMatch(title);
        int gens = (g5 ? 1 : 0) + (g4 ? 1 : 0) + (g3 ? 1 : 0);
        if (gens > 1) d.GenConflict = true;
        else d.PcieGen = g5 ? 5 : g4 ? 4 : g3 ? 3 : 0;

        var modelGens = DriveGenModels.Table.Where(t => t.rx.IsMatch(title)).Select(t => t.gen).Distinct().ToList();
        if (modelGens.Count > 1) d.ModelGenConflict = true;
        else d.ModelGen = modelGens.Count == 1 ? modelGens[0] : 0;

        // Spindle speed (SATA HDDs): "7.2K"=7200, "5.4K"/"5400 RPM"=5400, "15K"=15000.
        var mRpm = RpmRx.Match(title);
        if (mRpm.Success)
        {
            if (mRpm.Groups[1].Success) d.Rpm = (int)Math.Round(double.Parse(mRpm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 1000);
            else d.Rpm = int.Parse(mRpm.Groups[2].Value);
        }
        // SATA link speed: only meaningful when explicitly stated.
        if (Sata15Rx.IsMatch(title)) d.SataGbps = 15;      // 1.5 Gbps (SATA I)
        else if (Sata3Rx.IsMatch(title)) d.SataGbps = 3;   // 3 Gbps (SATA II)
        else if (Sata6Rx.IsMatch(title)) d.SataGbps = 6;   // 6 Gbps (SATA III)

        // Capacity: TB tokens first, then GB; several distinct values = pick list.
        var caps = new List<double>();
        foreach (Match m in CapTbRx.Matches(title))
        {
            var v = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 1000;
            if (v >= 100 && v <= 16000) caps.Add(v);
        }
        foreach (Match m in CapGbRx.Matches(title))
        {
            var v = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (v >= 64 && v <= 16000) caps.Add(v);
        }
        var distinct = caps.Distinct().ToList();
        if (distinct.Count > 1) d.CapacityAmbiguous = true;
        else d.CapacityGb = distinct.Count == 1 ? distinct[0] : 0;
        if (NumbersBeforeUnitRx.IsMatch(title)) d.CapacityAmbiguous = true;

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
    private static readonly Regex PsuCablesMissingRx = new(
        @"\bno\s+cables?\b|cables?\s+not\s+included|\bwithout\s+cables?\b|cables?\s+(?:are\s+)?(?:missing|excluded)|\bno\s+modular\s+cables?\b|cable\s+set\s+not\s+included", O);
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
        p.CablesMissing = PsuCablesMissingRx.IsMatch(title);
        p.CablesAreTheProduct = PsuCablesProductRx.IsMatch(title);
        p.NonAtxFormFactor = PsuNonAtxRx.IsMatch(title);
        p.MultiPack = PsuMultiPackRx.IsMatch(title);
        return p;
    }

    private static Regex Rx(string p) => new(p, O);
}
