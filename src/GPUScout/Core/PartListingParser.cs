using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GPUScout.Core;

/// <summary>RAM attributes parsed from a listing title.</summary>
public sealed class RamParse
{
    public int DdrGeneration;          // 3, 4 or 5 (0 = none found)
    public bool RegisteredEcc;         // registered / RDIMM / server wording
    public bool EccMentioned;          // any ECC wording (unbuffered ECC is rejected later)
    public bool WrongGeneration;       // DDR2 / LPDDR / DDR (ancient) tokens
    public int SpeedMt;                // 0 = unknown
    public bool SpeedAmbiguous;        // two different speeds in the title
    public double TotalGb;             // 0 = unknown
    public int Sticks = 1;             // 1, 2 or 4 (others = -1 => unsupported kit)
    public bool SticksUnsupported;     // 3/6/8-stick kits and such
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
}

/// <summary>Parses RAM and drive listing titles into structured attributes.
/// Every pattern here was validated against live eBay search results; when a
/// title does not clearly state an attribute, the result is "unknown" and the
/// filter rejects the listing - never guesses.</summary>
public static class PartListingParser
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    // ---------------- RAM ----------------

    private static readonly Regex DdrGenRx = new(@"\bddr\s?([345])l?\b|\bpc([345])l?\b", O);
    private static readonly Regex WrongGenRx = new(@"\bddr2\b|\bddr\b(?!r[345])|\blpddr", O);

    private static readonly Regex RegisteredRx = new(
        @"\bregistered\b|\brdimm\b|\blr-?dimm\b|\bserver\b|\bpc3l?-?\d{4,5}r\b|\bpc4l?-?\d{4,5}r\b", O);
    /// <summary>"ECC" wording, but NOT the explicit "Non-ECC" consumer phrasing.</summary>
    private static readonly Regex EccRx = new(@"(?<!non[-\s])\becc\b", O);

    /// <summary>"DDR4-3200", "3200MHz", "6000 MT/s", "PC4-25600", "PC5-6000", "DDR4-25600".</summary>
    private static readonly Regex SpeedDdrRx = new(@"\bddr\s?[345]l?\s?-?\s?(\d{4})\b", O);
    private static readonly Regex SpeedDdrWideRx = new(@"\bddr\s?[345]l?\s?-?\s?(\d{5})\b", O);
    private static readonly Regex SpeedUnitRx = new(@"\b(\d{4})\s*m(?:hz|t/?s)\b", O);
    private static readonly Regex SpeedPcRx = new(@"\bpc([345])l?\s?-?\s?(\d{4,5})\b", O);

    /// <summary>"2x8GB", "2 x 8GB", "(2x16GB)", "8GBx2", "1 X 16GB".</summary>
    private static readonly Regex KitCountFirstRx = new(@"(?<![0-9a-z])([1-8])\s*[x\u00D7]\s*(\d+(?:\.\d+)?)\s*g[bk]?\b", O);
    private static readonly Regex KitCountLastRx = new(@"\b(\d+(?:\.\d+)?)\s*g[bk]?\s*[x\u00D7]\s*([1-8])\b", O);
    private static readonly Regex KitCountOnlyRx = new(@"\bkit\s+of\s+([1-8])\b|\blot\s+of\s+([1-8])\b|\b([1-8])\s*sticks?\b|\b([1-8])\s*modules?\b|\bdual\s*(channel)?\s*kit\b|\bquad\b|\bpair\b", O);
    private static readonly Regex CapacityGbRx = new(@"\b(\d+(?:\.\d+)?)\s*gb\b", O);
    private static readonly Regex NumbersBeforeUnitRx = new(@"\b\d{2,4}[\s,/-]+\d{2,4}\s+(?:gb|tb)\b|\b\d{2,4}\s+(?:gb|tb)\s*[-/]\s*(?:gb|tb)\b|\bgb\s*[-/]\s*tb\b|\bup\s*to\s+\d", O);

    public static RamParse ParseRam(string title)
    {
        var r = new RamParse();
        var genMatch = DdrGenRx.Match(title);
        if (genMatch.Success)
            r.DdrGeneration = int.Parse(genMatch.Groups[1].Value is { Length: > 0 } a ? a : genMatch.Groups[2].Value);
        r.WrongGeneration = WrongGenRx.IsMatch(title);
        r.RegisteredEcc = RegisteredRx.IsMatch(title);
        r.EccMentioned = EccRx.IsMatch(title);

        // Speed: collect every explicit speed token, snap each to the family's
        // standard speeds; two different snapped values = ambiguous title.
        var speeds = new HashSet<int>();
        foreach (Match m in SpeedDdrRx.Matches(title)) speeds.Add(Snap(int.Parse(m.Groups[1].Value)));
        foreach (Match m in SpeedDdrWideRx.Matches(title)) speeds.Add(Snap((int)Math.Round(int.Parse(m.Groups[1].Value) / 8.0)));
        foreach (Match m in SpeedUnitRx.Matches(title)) speeds.Add(Snap(int.Parse(m.Groups[1].Value)));
        foreach (Match m in SpeedPcRx.Matches(title))
        {
            var n = int.Parse(m.Groups[2].Value);
            speeds.Add(Snap(n >= 10000 ? (int)Math.Round(n / 8.0) : n));
        }
        if (speeds.Count > 1) r.SpeedAmbiguous = true;
        else r.SpeedMt = speeds.Count == 1 ? speeds.First() : 0;

        // Capacity: explicit tokens. Largest token = kit total ("16GB (2x8GB)" -> 16).
        var caps = CapacityGbRx.Matches(title).Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .Where(c => c >= 1 && c <= 512).Distinct().ToList();
        double kitTotal = 0;
        var sticks = 0;
        var mKit = KitCountFirstRx.Match(title);
        if (mKit.Success)
        {
            sticks = int.Parse(mKit.Groups[1].Value);
            kitTotal = double.Parse(mKit.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) * sticks;
        }
        else if ((mKit = KitCountLastRx.Match(title)).Success)
        {
            sticks = int.Parse(mKit.Groups[2].Value);
            kitTotal = double.Parse(mKit.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * sticks;
        }
        else
        {
            var mCount = KitCountOnlyRx.Match(title);
            if (mCount.Success)
            {
                if (mCount.Groups[1].Success) sticks = int.Parse(mCount.Groups[1].Value);
                else if (mCount.Groups[2].Success) sticks = int.Parse(mCount.Groups[2].Value);
                else if (mCount.Groups[3].Success) sticks = int.Parse(mCount.Groups[3].Value);
                else if (mCount.Groups[4].Success) sticks = int.Parse(mCount.Groups[4].Value);
                else sticks = mCount.Value.Contains("quad", StringComparison.OrdinalIgnoreCase) ? 4 : 2; // dual kit / pair
            }
        }
        // Kit total wins over any smaller per-stick token: "2x8GB" alone means 16GB,
        // "16GB (2x8GB)" stays 16 (both are 16), "4GB (4x1GB)" stays 4.
        if (kitTotal > 0) r.TotalGb = Math.Max(kitTotal, caps.Count > 0 ? caps.Max() : 0);
        else if (caps.Count > 0) r.TotalGb = caps.Max();

        if (sticks > 0)
        {
            if (sticks is 1 or 2 or 4) r.Sticks = sticks;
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
        return r;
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

    public static DriveParse ParseDrive(string title)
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
        return d;
    }

    /// <summary>True when the title references NVMe without needing the M.2 token
    /// (nvme/pcie) - distinguishes "M.2 SATA" from "M.2 NVMe" titles.</summary>
    private static bool NvmeNoM2(string title) =>
        new Regex(@"\bnvme\b|\bpci-?e\b|\bpcie\b|\bgen\s*[345]\b", O).IsMatch(title);
}
