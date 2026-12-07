using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SLoP.Core;

/// <summary>Options for the CPU filter (mirrors the GPU filter's seller rules).</summary>
public sealed class CpuFilterOptions
{
    public double SuspiciousMarketFraction { get; set; } = 0.40;
    /// <summary>Sellers below this positive-feedback percentage stay out of the stats.</summary>
    public double MinSellerFeedbackPct { get; set; } = 90.0;   // v6.4: bad reviews flag, unrated never does
    public decimal MinTotalUsd { get; set; } = 4m;
}

/// <summary>
/// The deal-quality gate for CPU listings. Same three-tier verdicts as the GPU filter:
/// REJECT (not a working CPU of this model - broken/parts, coolers, laptop/mobile chips,
/// engineering samples, lots, wrong model, non-Used condition), FLAG (untested/as-is,
/// unknown shipping, sub-50% seller, price far below median - visible but not counted),
/// CLEAN (counts toward the recorded market price).
/// Multi-model "you pick" listings are handled by the variation expansion: the
/// per-variant `model` aspect is matched against the catalog via the VariantLabel.
/// </summary>
public sealed class CpuListingFilter
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex[] Junk =
    {
        // not working / damaged
        Rx(@"broken|bricked|\bfor parts\b|parts only|for spares?|spares? or repair|for repair|needs? repair|\brepairable\b|repairble"),
        Rx(@"not working|non[- ]?working|doesn'?t work|no power|won'?t (power|post|boot)"),
        Rx(@"faulty|defective|\bdefects?\b|\bsalvage\b|\bscrap\b|\bdead\b|\bdied\b|\bblown\b|bent pins?|damaged"),
        Rx(@"\buntested\b"),   // CPUs are judged like PSUs: working ones only
        Rx(@"pour\s*pi[eè]ces|bris[eé]s?\b|d[eé]fectueux"),
        // not the CPU itself
        Rx(@"\bfan\b|\bcooler\b|\bcoolers?\b|heatsinks?|heat\s?sink|\bwraith\b|stock cooler|\bfan only\b|\bno cpu\b|cpu not included|processor not included"),
        // v2.1 (database replay): "Intel Xeon E5-1650 ... 6 Core No proc included" -
        // a listing for a motherboard/system WITHOUT the processor reached the clean list.
        Rx(@"\bno\s+(?:proc|cpu|processor|chip)\b|(?:proc|cpu|processor|chip)\s+not\s+included"),
        Rx(@"fan only|cooler only|cooling kit|\bno processor\b|\bnaked\b"),
        Rx(@"motherboard|mainboard|\bcpu\s+holder\b|socket cover|socket protector|protection cap|dust cover"),
        Rx(@"\bdigital\b|e-?delivery|activation code|voucher|gift card|\bnft\b|crypto"),
        Rx(@"keychain|poster|\bmug\b|t-?shirt|sticker|decal|\bskins?\b|3d printed|replica|paperweight"),
        // engineering samples (user spec: none) - QS chips included
        Rx(@"\bengineering sample\b|\bES\b|\bQS\b|qualification sample|\bOA3\b|oem tray es\b"),
        // laptop / mobile chips
        Rx(@"\blaptop\b|\bnotebook\b|\bmobile\b|chrome ?book|\bQM\b|\bHQ\b|\bMQ\b|\bU\b\s+processor|\bMX\b"),
        // v7.2: box-only / empty-box listings. The owner's kick list had three of
        // them: "AMD Ryzen 5 3600 empty box", "Lot of AMD Ryzen EMPTY Boxes w/
        // Inserts" and "Intel Core i9-9900K Processor - Box Only". None said
        // "no CPU", so every one reached the clean list and anchored a price to
        // cardboard. "Boxed" and "original box" are legitimate (a retail chip in
        // its box) and are deliberately NOT rejected.
        Rx(@"\bempty\s+box(?:es)?\b|\bbox\s+only\b|\bpackaging\s+only\b|\bretail\s+box\s+only\b" +
           @"|\bwithout\s+(?:the\s+)?(?:cpu|processor)\b|\bcpu\s+not\s+included\b|\bprocessor\s+not\s+included\b" +
           @"|\bcooler\s+(?:and|&|with)\s+box\b|\bbox\s+(?:and|&|with)\s+cooler\b"),
        // lots (per-CPU price can't be attributed; same-model pairs are rejected like GPU lots)
        // v2.1: "Matching pair", "Lot 2 HP Intel ...", "Lot of (2)", "4x Lot" all
        // reached the clean list and dragged per-chip prices down by 2-4x.
        // v2.3: two-digit lot sizes ("10x Ryzen", "lot of 12", "x10 CPUs") and job
        // lots are caught too - a 10-CPU lot anchored a whole-lot price onto a
        // single AM4 chip (user report: "the actual cpu in the list should be much
        // more expensive").
        Rx(@"\bpair of\b|\b(?:matched|matching) pairs?\b|\blot\s+(?:of\s+)?\(?\d{1,2}\)?\b|\b\d{1,2}\s*x\b|\bjob\s?lot\b|wholesale"),
        // whole systems
        Rx(@"gaming (pc|desktop|computer|rig)|desktop pc\b|custom pc|pre[- ]?built|\bworkstation\b|all[- ]in[- ]?one|thin client"),
        Rx(@"windows\s*(10|11|7)\b.*installed|installed windows|with windows"),
        // pick-lists that are not variation listings ("choose 3 CPUs")
        Rx(@"you (choose|pick)|pick \d|\bchoose \d\b|select \d+ cpus"),
        // v2.4 (user report: listings that clearly state READ in the title are the
        // same thing as "for parts" on eBay). Standalone word only - THREADRIPPER
        // and "ready"/"threaded" never match the word boundaries.
        Rx(@"\bread\b"),
    };

    /// <summary>Flags that review but never hide. v2.1: "tray CPU" and "OEM chip" are
    /// GONE - a tray/OEM chip is the same working silicon as a boxed retail unit (the
    /// used market is overwhelmingly tray pulls), and the flags excluded ~36 listings
    /// per scan from the stats for no reason. Same for "pulled from a system".</summary>
    private static readonly (Regex rx, string label)[] FlagPatterns =
    {
        (Rx(@"\bas[- ]?is\b"), "sold as-is"),
        (Rx(@"renewed|refurbished|recertified"), "refurbished/renewed wording"),
        (Rx(@"\bgrade [abc]\b|\bheavy use\b|\bwell used\b"), "cosmetic grade wording"),
    };

    private static readonly HashSet<string> UsedTierConditionIds = new() { "1500", "3000", "4000", "5000", "6000" };

    private readonly CpuFilterOptions _options;
    private readonly CpuCatalog _catalog;

    public CpuListingFilter(CpuCatalog catalog, CpuFilterOptions options)
    {
        _catalog = catalog;
        _options = options;
    }

    private static Regex Rx(string p) => new(p, O);

    /// <summary>Full evaluation. Returns a reject reason, or null (check FlagReason).</summary>
    public string? Evaluate(CpuModel model, ListingCandidate l, double? marketMedianUsd = null)
    {
        if (string.IsNullOrWhiteSpace(l.Title)) return "no title";
        if (!string.IsNullOrEmpty(l.Currency) && !l.Currency.Equals("USD", StringComparison.OrdinalIgnoreCase))
            return $"currency {l.Currency}";

        // 1. Title (or the variant's own model label for expanded pick-lists) must
        //    refer to this exact model.
        var matchText = !string.IsNullOrWhiteSpace(l.VariantLabel) ? l.VariantLabel : l.Title;
        if (!_catalog.TitleMatches(model, matchText)) return "different model";
        // v2.4: a variation selection without a model label falls back to the parent
        // pick-list title - and the loose path would then attribute it to every
        // high-value number in that title at this variant's price. Without a label
        // there is no attribution, so the selection is dropped.
        if (l.IsVariant && string.IsNullOrWhiteSpace(l.VariantLabel))
            return "variation selection without a model label";

        // 2. Condition by id (localized display strings are unreliable).
        var cond = (l.Condition ?? "").ToLowerInvariant();
        var condId = l.ConditionId ?? "";
        if (condId.Length > 0)
        {
            if (!UsedTierConditionIds.Contains(condId)) return $"conditionId {condId} - not a Used-tier listing";
        }
        else
        {
            if (cond.Contains("parts") || cond.Contains("not working") || cond.Contains("pièces")) return $"condition: {l.Condition}";
            if (Regex.IsMatch(cond, @"(?<!like )\bnew\b|neuf")) return $"condition: {l.Condition}";
        }

        // 3. Junk titles.
        foreach (var rx in Junk)
            if (rx.IsMatch(l.Title)) return "title filter (broken/parts/laptop/cooler/lot)";
        // For expanded variants the parent title is a pick-list - only the generic
        // junk (working/mobile/lot) words apply there, not the "no cpu"/cooler ones.
        if (!l.IsVariant)
        {
            if (Regex.IsMatch(l.Title, @"\bno cpu\b|cpu not included|processor not included|fan only|cooler only"))
                return "cooler/fan-only product";
        }

        // 4. Multi-CPU lots.
        if (l.CardCount > 1) return $"{l.CardCount}x lot";
        if (l.Price <= 0) return "invalid price";

        // ---- flags only ----
        var flags = new List<string>();
        foreach (var (rx, label) in FlagPatterns)
            if (rx.IsMatch(l.Title)) { flags.Add(label); break; }
        if (l.SellerFeedbackScore > 0 &&
            l.SellerFeedbackPct is double pct and > 0 && pct < _options.MinSellerFeedbackPct)
            flags.Add($"seller feedback {pct:0.#}% positive");
        // v3.0: unknown shipping is not a suspicion signal - see ListingFilter's note.
        if (marketMedianUsd is > 0 && l.Total < (decimal)(_options.SuspiciousMarketFraction * marketMedianUsd))
            flags.Add($"${l.Total:F0} = {(int)(100 * (double)l.Total / marketMedianUsd)}% of market median");
        l.FlagReason = string.Join("; ", flags);
        return null;
    }
}
