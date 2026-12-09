using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SLoP.Core;

/// <summary>A tracked CPU model (from the baked-in PassMark-scored catalog).</summary>
public sealed class CpuModel
{
    public string Id { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Name { get; set; } = "";
    public string Socket { get; set; } = "";
    /// <summary>PassMark CPU Mark (multi-core). The catalog only contains models >= 1000.</summary>
    public int PassmarkMulti { get; set; }
    /// <summary>PassMark single-thread rating.</summary>
    public int PassmarkSingle { get; set; }
    // ---- v3.3 spec columns (the CGS/MTS scoring inputs, docs/PERF_SCORES.md) ----
    /// <summary>Physical core count (P+E on hybrid Intel parts). CGS input.</summary>
    public int Cores { get; set; }
    /// <summary>Last-level cache MB: L3, falling back to L2 when L3 is 0.
    /// CGS cache multiplier input.</summary>
    public double L3Mb { get; set; }
    /// <summary>"DDR3" | "DDR4" | "DDR5" | "DDR4/DDR5" (dual-capable). CGS
    /// memory multiplier input and the wizard's RAM-generation compatibility.</summary>
    public string MemType { get; set; } = "";
    /// <summary>Board power (watts) - the wizard's PSU sizing input.</summary>
    public int TdpW { get; set; }
    /// <summary>Chiplet count (Ryzen CCDs; Threadripper dies). >1 with >8 cores
    /// applies the cross-CCD gaming penalty in CGS.</summary>
    public int Ccd { get; set; } = 1;
    public string SearchQuery { get; set; } = "";

    // Compiled at load time
    [NonSerialized] public Regex[]? IncludeRegex;
    [NonSerialized] public Regex[]? ExcludeRegex;
    [NonSerialized] public Regex[]? LooseRegex;
    [NonSerialized] public Regex[]? MentionRegex;

    /// <summary>Price-to-performance, multi-core: PassMark CPU Mark per dollar of trend avg.</summary>
    public double MultiPerDollar(double trendUsd) => trendUsd > 0 ? PassmarkMulti / trendUsd : 0;
    /// <summary>Price-to-performance, single-core: single-thread rating per dollar.</summary>
    public double SinglePerDollar(double trendUsd) => trendUsd > 0 ? PassmarkSingle / trendUsd : 0;

    /// <summary>Combined Gaming Score, anchored Ryzen 5 3600 = 100 (v3.3).</summary>
    public double Cgs => PerfScores.Cgs(this);
    /// <summary>Multi-Tasking Score, anchored Ryzen 5 3600 = 100 (v3.3).</summary>
    public double Mts => PerfScores.Mts(this);
}

/// <summary>Loads the baked-in CPU catalog (embedded JSON, PassMark multi + single scores)
/// and matches listing titles to models. Matching patterns are auto-derived from the
/// model names: the 4-digit core number with flexible separators, the version/suffix
/// letters (K/KF/F/X/X3D/v2/v3/v4/WX) required for suffixed models, cross-model
/// suffix exclusions between same-number siblings (12400 vs 12400F), and version-or-
/// socket evidence for Xeon families (E5-2680 v3 needs v3 OR 2011-3/X99 in the title).</summary>
public sealed class CpuCatalog
{
    public IReadOnlyList<CpuModel> Models { get; }
    public IReadOnlyList<string> Sockets { get; }
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    public CpuCatalog(IReadOnlyList<CpuModel> models)
    {
        Models = models;
        Sockets = models.Select(m => m.Socket).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        foreach (var m in models)
        {
            var (include, exclude, loose) = PatternsFor(m, models);
            m.IncludeRegex = Compile(include);
            m.ExcludeRegex = Compile(exclude);
            m.LooseRegex = Compile(loose);
            m.MentionRegex = m.IncludeRegex;
        }
    }

    private static Regex[] Compile(string[] patterns) =>
        patterns.Select(p => new Regex(p, O)).ToArray();

    private static CpuCatalog? _default;

    /// <summary>The catalog is immutable and deserializing the embedded JSON is
    /// non-trivial, so the default catalog is built once per process. Callers that
    /// need a separate instance (tests that mutate models) use the constructor.</summary>
    public static CpuCatalog LoadDefault() => _default ??= LoadDefaultCore();

    private static CpuCatalog LoadDefaultCore()
    {
        var asm = Assembly.GetExecutingAssembly();
        var resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("cpu_catalog.json", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("cpu_catalog.json embedded resource not found");
        using var stream = asm.GetManifestResourceStream(resName)!;
        using var reader = new StreamReader(stream);
        var doc = JsonSerializer.Deserialize<CatalogDoc>(reader.ReadToEnd(),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("cpu_catalog.json could not be parsed");
        return new CpuCatalog(doc.Models);
    }

    public CpuModel? Find(string id) => Models.FirstOrDefault(m => m.Id == id);

    public bool TitleMatches(CpuModel model, string title)
        => TitleMatches(model, title, HasContext(title));

    /// <summary>TitleMatches with the CPU-context word check precomputed (it only
    /// depends on the title, so multi-model counting hoists it out of the loop).</summary>
    public bool TitleMatches(CpuModel model, string title, bool titleHasContext)
    {
        var strict = model.IncludeRegex is { Length: > 0 } && model.IncludeRegex.Any(r => r.IsMatch(title));
        // Loose match: the bare number needs CPU context (a "3600" could be a price,
        // a camera, a Ryzen 5 3600 - require brand/part words around it).
        var loose = !strict && titleHasContext && model.LooseRegex is { Length: > 0 } &&
                    model.LooseRegex.Any(r => r.IsMatch(title));
        if (!strict && !loose) return false;
        if (model.ExcludeRegex is { Length: > 0 })
            foreach (var r in model.ExcludeRegex)
                if (r.IsMatch(title)) return false;
        return true;
    }

    /// <summary>How many DISTINCT tracked models this title could be selling.
    /// v2.4 (the AM4 multi-variation report): the count uses the FULL match semantics
    /// (strict OR loose-with-context, minus excludes) - the same verdict a single
    /// model's filter gives the title. The old strict-only count let a pick-list
    /// title like "AMD Ryzen 5 5500 5600 5600X 5700 5700X 5800 5900 5950" match
    /// only the first number strictly (count = 1), so it was NOT classified as a
    /// pick-list - and then the loose path attributed the listing to EVERY suffixed
    /// model in the title at the listing's price, which is eBay's CHEAPEST variant
    /// (a $29 Ryzen 3 anchoring the 5600X/5700X/5900X stats). Two or more matched
    /// models = the price can never be attributed to one model: route to the
    /// pick-list path (per-variant expansion), never to the single-model stats.</summary>
    public int CountMatchedModels(string title)
    {
        if (string.IsNullOrEmpty(title)) return 0;
        var hasContext = HasContext(title);
        int count = 0;
        foreach (var m in Models)
            if (TitleMatches(m, title, hasContext)) count++;
        return count;
    }

    /// <summary>CPU-context words that make a bare model number meaningful.</summary>
    private static readonly Regex ContextRx = new(
        @"\bintel\b|\bxeon\b|\bryzen\b|\bthreadripper\b|\bamd\b|\bcpu\b|\bprocessor\b|lga\s?\d{3,4}|socket\s?\w+|\bcore\b|ghz|mhz|\bcooler\b|\boem\b|\btray\b|\bes\b|\bchip\b", O);

    private static bool HasContext(string title) => ContextRx.IsMatch(title);

    // ---------------- pattern derivation ----------------

    /// <summary>The model's core number ("i7-2600K" -> 2600, "E5-2680 v3" -> 2680,
    /// "Ryzen 5 3600" -> 3600, "Threadripper 1950X" -> 1950, "Core Ultra 5 245K" -> 245).
    /// Takes the LAST 3-5 digit token with its suffix letters (no \b after the digits -
    /// "2600K" must capture the K).</summary>
    private static (int core, string suffix) CoreNumber(CpuModel m)
    {
        var t = m.Name;
        var all = Regex.Matches(t, @"\b(\d{3,5})([a-z0-9]*)", O);
        if (all.Count == 0) return (0, "");
        var last = all[^1];
        if (!int.TryParse(last.Groups[1].Value, out var core)) return (0, "");
        return (core, last.Groups[2].Value.ToLowerInvariant());
    }

    /// <summary>Auto-derived (include, exclude, loose) patterns for one model.</summary>
    public static (string[] include, string[] exclude, string[] loose) PatternsFor(CpuModel m, IReadOnlyList<CpuModel> all)
    {
        var (core, suffix) = CoreNumber(m);
        var n = core.ToString();
        var inc = new List<string>();
        var exc = new List<string>();
        var loose = new List<string>();

        if (m.Name.Contains("Xeon", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(m.Name, @"\bE[35]\b", O))
        {
            // Xeon E5-2680 v3: the version (or socket evidence) identifies the exact chip.
            var v = Regex.Match(m.Name, @"\bv(\d)\b", O).Groups[1].Value;
            if (v.Length > 0)
            {
                inc.Add($@"\be[35][\s-]*{n}\s*v[\s.]?{v}\b");                       // "E5-2680 v3" / "E5-2680v3"
                inc.Add($@"\b{n}\s*v[\s.]?{v}\b");                                    // "2680 V3"
                if (v is "3" or "4")
                    inc.Add($@"\be[35][\s-]*{n}\b(?=[\s\S]{{0,40}}(?:2011-?3|x99))");  // "E5-2680 ... LGA 2011-3"
                // v3.2: versions whose socket CANNOT identify them (v2 shares LGA 2011
                // with the versionless v1; E3 v5/v6 share LGA 1151 with each other)
                // get NO socket-context include - they match only their explicit
                // version token. The old code gave v2 the x79-context include, so a
                // plain "Intel Xeon E5-2680 ... LGA 2011" (the v1, the most common
                // x79 listing!) matched BOTH v1 and v2 and died as a multi-model
                // pick-list reject.
                // Other versions of the same number are different chips.
                foreach (var other in all.Where(o => !ReferenceEquals(o, m) && CoreNumber(o).core == core && o.Name.Contains("Xeon") && Regex.IsMatch(o.Name, @"\bv\d\b", O)))
                    exc.Add($@"\b{n}\s*v[\s.]?{Regex.Match(other.Name, @"\bv(\d)\b", O).Groups[1].Value}\b");
                // Loose for versioned Xeons must stay VERSIONED - a versionless
                // "E5-2680" title is the v1 chip, never a loose v3/v4.
                loose.Add($@"\b{n}\s*v[\s.]?{v}\b");
            }
            else
            {
                // Version-less E5/E3 (the base chip): a bare "E5-2680" title is the v1;
                // every other version names its version in the title. v3.2 fix: the
                // excluded versions are the ACTUAL versioned siblings in the catalog
                // (E3-1230's are v2/v5/v6) - the old hardcoded [2-4] set predates the
                // E3 v5/v6 and LGA 1151 entries and would have let "E3-1230 v5" match
                // the plain E3-1230.
                inc.Add($@"\be[35][\s-]*{n}\b");
                foreach (var other in all.Where(o => !ReferenceEquals(o, m) && CoreNumber(o).core == core && o.Name.Contains("Xeon") && Regex.IsMatch(o.Name, @"\bv\d\b", O)))
                    exc.Add($@"\b{n}\s*v[\s.]?{Regex.Match(other.Name, @"\bv(\d)\b", O).Groups[1].Value}\b");
                loose.Add($@"\be[35][\s-]*{n}\b");
            }
        }
        else if (m.Name.Contains("Xeon", StringComparison.OrdinalIgnoreCase))
        {
            // Xeon Silver/Gold/Platinum (LGA 3647): family word + number.
            var family = Regex.Match(m.Name, @"Xeon\s+(Silver|Gold|Platinum)", O).Groups[1].Value;
            inc.Add($@"\b{family}[\s-]*{n}\b");
            inc.Add($@"\b{n}\b(?=[\s\S]{{0,30}}\b(?:xeon|lga\s*3647)\b)");
            loose.Add($@"\b{n}\b");
        }
        else if (m.Name.Contains("Threadripper", StringComparison.OrdinalIgnoreCase))
        {
            var suf = suffix switch { "wx" => @"w?x", _ => suffix is { Length: > 0 } ? suffix : "" };
            if (suf.Length > 0) inc.Add($@"\bthreadripper[\s-]*{n}\s*-?\s*{suf}\b");
            else inc.Add($@"\bthreadripper[\s-]*{n}\b(?!\s*-?\s*[wx])");
            loose.Add($@"\b{n}{suf}\b");
            if (suf.Length == 0) exc.Add($@"\b{n}\s*-?\s*[wx]");
        }
        else if (m.Name.Contains("Ultra", StringComparison.OrdinalIgnoreCase))
        {
            var k = suffix.Contains('k') ? @"kf?" : @"(?!f)";
            inc.Add($@"\bultra[\s-]*\d[\s-]*{n}\s*-?\s*k?f?\b");
            inc.Add($@"\b{n}kf?\b");
            loose.Add($@"\b{n}kf?\b");
        }
        else if (m.Name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase))
        {
            var fam = Regex.Match(m.Name, @"Ryzen\s+(\d)", O).Groups[1].Value;
            var suf = suffix switch { "x3d" => @"x\s*3d", "xt" => @"xt", _ => suffix };
            if (suf.Length > 0) inc.Add($@"\bryzen[\s-]*{fam}[\s-]*{n}\s*-?\s*{suf}\b");
            else inc.Add($@"\bryzen[\s-]*{fam}[\s-]*{n}\b(?!\s*-?\s*[gx])");
            loose.Add($@"\b{n}{(suf.Length > 0 ? suf : "")}\b");
            if (suf.Length == 0) exc.Add($@"\b{n}\s*-?\s*[gx]");
            else exc.Add($@"\bryzen[\s-]*{fam}[\s-]*{n}\b(?!\s*-?\s*{suf})");
        }
        else
        {
            // Intel Core iN-NNNN(K|KF|F|X)
            var fam = Regex.Match(m.Name, @"i(\d)\s*-\s*\d", O).Groups[1].Value;
            var s = suffix.ToLowerInvariant();
            var token = s switch
            {
                "k" => $@"{n}\s*-?\s*kf?\b",
                "kf" => $@"{n}\s*-?\s*kf\b",
                "f" => $@"{n}\s*-?\s*f\b",
                // v3.2 fix (surfaced by the new i7-4960X): the old default token
                // "{n}\b(?!...[kf])" has a word BOUNDARY after the digits, which can
                // never match "4960X" (no boundary between 0 and X) - so the i7-3960X
                // and i7-4960X listings never matched their own models.
                "x" => $@"{n}\s*-?\s*x\b",
                _ => $@"{n}\b(?!\s*-?\s*[kf])",
            };
            // Suffixed siblings never match the plain model: an F model's bare "12400"
            // without the F is a different (untracked or tracked-as-plain) chip.
            if (s.Length > 0)
                exc.Add($@"\b{n}\b(?!\s*-?\s*{s})");
            inc.Add($@"\bi{fam}[\s-]*{token}");
            inc.Add($@"\b{token}(?=[\s\S]{{0,30}}\b(?:intel|cpu|processor|ghz|lga|core)\b)");
            loose.Add($@"\b{n}\b");
            if (s.Length == 0)
            {
                exc.Add($@"\b{n}\s*-?\s*[kf]");
            }
            else if (s is "k" or "kf")
            {
                // a plain 12700 or a 12700F is a different model
                exc.Add($@"\bi{fam}[\s-]*{n}\b(?!\s*-?\s*kf?)");
            }
        }
        return (inc.ToArray(), exc.ToArray(), loose.ToArray());
    }

    private sealed class CatalogDoc
    {
        public int SchemaVersion { get; set; }
        public List<CpuModel> Models { get; set; } = new();
    }
}
