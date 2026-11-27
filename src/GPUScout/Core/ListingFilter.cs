using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GPUScout.Core;

/// <summary>Options controlling the listing filter engine (all user-configurable).</summary>
public sealed class FilterOptions
{
    /// <summary>When false, multi-card lots ("2x RTX 3080") are rejected.</summary>
    public bool IncludeMultiCardLots { get; set; } = false;
    /// <summary>Absolute minimum price+shipping in USD (any model).</summary>
    public decimal MinTotalFloorUsd { get; set; } = 20m;
    /// <summary>Per-model floor = max(MinTotalFloorUsd, MsrpUsd * this fraction).</summary>
    public double MsrpFloorFraction { get; set; } = 0.10;
    /// <summary>Generic title exclusion patterns; null means the built-in defaults.</summary>
    public List<string>? GenericExclusions { get; set; }
    /// <summary>Extra exclusion patterns added on top of the generic list.</summary>
    public List<string> ExtraExclusions { get; set; } = new();
}

/// <summary>
/// The deal-quality gate: rejects broken/parts-only/box-only/laptop/scam listings and
/// model mismatches. Every listing must pass Evaluate() before it can ever be counted
/// toward a price point or shown as a deal.
/// </summary>
public sealed class ListingFilter
{
    private static readonly RegexOptions RxOpts = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    /// <summary>
    /// Default generic title exclusion patterns (regex, case-insensitive), applied to every model.
    /// Users can edit this list in Settings. Each pattern rejects a listing if it matches the title.
    /// </summary>
    public static readonly string[] DefaultExclusions = new[]
    {
        // --- Not working / damaged ---
        @"broken|bricked",
        @"\buntested\b",
        @"\bas[- ]is\b",
        @"\bfor parts\b|\bparts only\b|for spares?|spares? or repair|spare parts|for repair|needs? repair|\brepairable\b|repair kit",
        @"not working|non[- ]?working|doesn'?t work|does not work|won'?t (power|post|boot|turn on)|no power[- ]?on|fails? to (boot|post)|no post",
        @"faulty|defective|\bdefects?\b|\bsalvage\b|\bscrap\b",
        @"damaged\b(?!\s*(box|packaging|carton))",
        @"\bcracked\b|\bbent\b",
        @"(?<!no )artefacts?|(?<!no )artifacts?|artifacting",
        @"no display (out|output|signal)|no signal|no video (out|output|signal)",
        @"\bdead\b|\bdied\b",
        @"overheat|over heat|runs? hot|thermal (issue|throttl)|shut(s|ting)? ?(itself )?down|randomly (shut|restart)|\bbsod\b|driver (crash|timeout)|\bcrash(es|ing)?\b",
        @"fans? (not working|dead|broken|missing|issues?|problems?|fail)|no fans?\b|fan fail",
        @"missing (fan|fans|heatsink)",
        @"bios (mod|flashed|modded)|modded bios|flashed bios|vbios mod",
        @"reball|reflow|\bbaked\b",
        // --- Not the actual card (accessories / boxes / parts) ---
        @"bracket only|backplate only|box only|empty box|no card|card not included|gpu not included|graphics card not included",
        @"shroud only|cooler only|heatsink only|fans? only|fan assembly|fan shroud|replacement fan|fan kit|replacement fans",
        @"i/?o\s*(shield|plate)|\bio shield\b|\bio plate\b",
        @"case badge|driver (cd|disk|dvd)|manual only|\bsticker\b|key ?chain|key ?ring|lanyard",
        @"water ?-?block",
        @"\briser\b",
        @"3d printed",
        @"\bdummy\b|\breplica\b|\bfake\b|paperweight|display (model|unit)|store display",
        // --- Wrong hardware ---
        @"\blaptop\b|\bnotebook\b|\bmxm\b|\bmobile\b|gaming (laptop|notebook)",
        @"p10[246]",                                  // P102/P104/P106 mining cards
        // --- Problem words, unless negated ("no issues", "zero problems") ---
        @"(?<!no )(?<!zero )(?<!without )\bissues?\b",
        @"(?<!no )(?<!zero )(?<!without )\bproblems?\b",
    };

    private readonly List<Regex> _generic;
    private readonly GpuCatalog _catalog;

    public ListingFilter(GpuCatalog catalog, FilterOptions options)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        Options = options ?? new FilterOptions();
        var patterns = options.GenericExclusions ?? DefaultExclusions.ToList();
        patterns = patterns.Concat(options.ExtraExclusions ?? new List<string>()).ToList();
        _generic = new List<Regex>();
        foreach (var p in patterns)
        {
            try { _generic.Add(new Regex(p, RxOpts)); }
            catch (ArgumentException) { /* skip user-entered invalid regex, validated in UI */ }
        }
    }

    public FilterOptions Options { get; }

    /// <summary>
    /// How many cards this listing sells ("2x RTX 3080" => 2). 1 = normal single card.
    /// Careful: "Ventus 3X", "Gaming 2X", "2x 8pin", "3x fans", "PCIe x16" must NOT count as lots.
    /// </summary>
    public static int DetectCardCount(string title)
    {
        var t = (title ?? "").ToLowerInvariant();

        // "2x RTX 3080", "2x nvidia geforce", "2x gpu", "2x card" - only counts when the word
        // right after "Nx" is GPU/brand-ish, so cooler names ("Ventus 3X 10G", "Gaming 3X OC")
        // and connector/fan counts ("2x 8pin", "3x fans") never trigger.
        var afterNx = @"(?=(rtx|gtx|\bgt\b|\brx\b|radeon|geforce|nvidia|evga|msi|asus|gigabyte|zotac|sapphire|xfx|powercolor|asrock|pny|palit|gainward|inno3d|leadtek|dell|hp\b|card|cards|gpu|graphic|graphics|used|tested|working|nib\b))";
        var m = Regex.Match(t, @"(?<![0-9a-z])([2-6])\s*x\s*" + afterNx, RxOpts);
        if (m.Success) return int.Parse(m.Groups[1].Value);

        // "3080 x2" style suffix - but never "PCIe x4", "Gen4 x16", "M.2 x4", "USB x2"
        if (!Regex.IsMatch(t, @"(gen\s*\d*|pcie|m\.?\s*2|usb|nvme|sata)\s*x\s*\d", RxOpts))
        {
            m = Regex.Match(t, @"(?<![0-9a-z])x\s*([2-6])\b", RxOpts);
            if (m.Success) return int.Parse(m.Groups[1].Value);
        }

        m = Regex.Match(t, @"lot of ([2-6])\b", RxOpts);
        if (m.Success) return int.Parse(m.Groups[1].Value);
        m = Regex.Match(t, @"\b([2-6])\s*(pcs|pieces|cards)\b", RxOpts);
        if (m.Success) return int.Parse(m.Groups[1].Value);
        if (Regex.IsMatch(t, @"\bpair of\b", RxOpts)) return 2;

        return 1;
    }

    /// <summary>
    /// Full evaluation. Returns null when the listing is a valid working-card listing for this
    /// model, otherwise a human-readable rejection reason.
    /// </summary>
    public string? Evaluate(GpuModel model, ListingCandidate l)
    {
        if (string.IsNullOrWhiteSpace(l.Title)) return "no title";
        if (!string.IsNullOrEmpty(l.Currency) && !l.Currency.Equals("USD", StringComparison.OrdinalIgnoreCase))
            return $"currency {l.Currency}";

        // 1. Title must actually refer to this exact model (not Ti/Super/VRAM siblings).
        if (!_catalog.TitleMatches(model, l.Title)) return "different model";

        // 2. Defense in depth: eBay-side conditionIds filter should have handled this, but
        //    sellers miscategorize, so check the returned condition text again.
        var cond = (l.Condition ?? "").ToLowerInvariant();
        if (cond.Contains("parts") || cond.Contains("not working")) return $"condition: {l.Condition}";
        if (Regex.IsMatch(cond, @"(?<!like )\bnew\b")) return $"condition: {l.Condition}"; // not a Used listing

        // 3. Generic junk / broken / accessories exclusions on the title.
        foreach (var rx in _generic)
            if (rx.IsMatch(l.Title))
                return "title filter (broken/parts/accessory)";

        // 4. Multi-card lots.
        if (l.CardCount > 1 && !Options.IncludeMultiCardLots) return $"{l.CardCount}x lot";

        // 5. Scam floor: price+shipping far below what any working card of this model costs.
        var floor = Options.MinTotalFloorUsd;
        var msrpFloor = Options.MsrpFloorFraction > 0
            ? (decimal)(model.MsrpUsd * Options.MsrpFloorFraction)
            : 0m;
        if (msrpFloor > floor) floor = msrpFloor;
        if (l.PerCardTotal < floor) return $"below scam floor (${floor:F0})";

        // 6. Sanity: price+shipping must be positive.
        if (l.Price <= 0) return "invalid price";

        return null;
    }
}
