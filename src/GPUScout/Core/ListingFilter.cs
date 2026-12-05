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
    /// <summary>Absolute minimum price+shipping in USD (any model). Below = flagged for review, not hidden.</summary>
    public decimal MinTotalFloorUsd { get; set; } = 20m;
    /// <summary>Per-model floor = max(MinTotalFloorUsd, MsrpUsd * this fraction). Below = flagged for review.</summary>
    public double MsrpFloorFraction { get; set; } = 0.10;
    /// <summary>Generic title exclusion patterns; null means the built-in defaults.</summary>
    public List<string>? GenericExclusions { get; set; }
    /// <summary>Extra exclusion patterns added on top of the generic list.</summary>
    public List<string> ExtraExclusions { get; set; } = new();
    /// <summary>
    /// A listing priced (per card, incl. shipping) below this fraction of the model's recent
    /// market median is flagged "too good to be true" for review - never silently dropped.
    /// </summary>
    public double SuspiciousMarketFraction { get; set; } = 0.40;
    /// <summary>Sellers with fewer feedback points than this are flagged (new seller).</summary>
    public int MinSellerFeedback { get; set; } = 10;
    /// <summary>Sellers with feedback percentage below this are flagged.
    /// v1.7: 50 (was 90) - eBay buyer protection makes 1-2-sale personal sellers
    /// perfectly fine; only genuinely bad-rep sellers stay out of the stats.</summary>
    public double MinSellerFeedbackPct { get; set; } = 50.0;
}

/// <summary>
/// The deal-quality gate. Every listing gets one of three verdicts:
///
///   REJECT  - certainly not a working single card of this model (broken/parts, accessories,
///             boxes, merch, digital scams, whole PCs, wrong/other model, non-Used condition,
///             lots when disabled, non-USD). Never shown, never counted.
///   FLAG    - plausible but suspicious (untested/as-is, scam-level price, brand-new seller,
///             odd eBay category, accessory phrasing, mentions another GPU model, ...).
///             Excluded from price statistics but SHOWN in the Deal List with the reason,
///             so a genuinely great deal is never hidden - it just never pollutes the data.
///   CLEAN   - counts toward the recorded market price.
/// </summary>
public sealed class ListingFilter
{
    private static readonly RegexOptions RxOpts = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    /// <summary>
    /// Default hard-reject title patterns (regex, case-insensitive). Certain junk only -
    /// anything that could describe a real working card belongs to the flag rules below.
    /// Users can edit this list in Settings.
    /// Built from a live eBay corpus (960 real search results) plus the junk that reached
    /// real users' databases: replacement fans/coolers, laptop parts, power adapters,
    /// backplates, brackets, water blocks, whole PCs, trades, box-only listings and
    /// Chinese clone phrasing ("be suitable for").
    /// </summary>
    public static readonly string[] DefaultExclusions = new[]
    {
        // --- Not working / damaged ---
        @"broken|bricked",
        @"\bfor parts\b|\bparts only\b|for spares?|spares? or repair|spare parts|for repair|needs? repair|\brepairable\b|repair kit|repairble|repairible|reparable|repiarable|repaidable",
        @"not working|non[- ]?working|doesn'?t work|does not work|won'?t (power|post|boot|turn on)|no power[- ]?on|fails? to (boot|post)|no post|doesn'?t power|does not power",
        @"faulty|defective|\bdefects?\b|\bsalvage\b|\bscrap\b",
        @"damaged\b(?!\s*(box|packaging|carton))",
        @"\bcracked\b|\bbent\b",
        @"(?<!no )artefacts?|(?<!no )artifacts?|artifacting",
        @"no display (out|output|signal)|no signal|no video (out|output|signal)|no image",
        @"\bdead\b|\bdied\b",
        @"overheat|over heat|thermal (issue|throttl)|shut(s|ting)? ?(itself )?down|randomly (shut|restart)|\bbsod\b|driver (crash|timeout)|\bcrash(es|ing)?\b",
        @"fans? (not working|dead|broken|missing|issues?|problems?|fail|wobble|wobbles|noisy|noise)|no fans?\b|fan fail",
        @"bios (mod|flashed|modded)|modded bios|flashed bios|vbios mod",
        @"reball|reflow|\bbaked\b",
        // --- Gutted / no core / no VRAM (dead card sold as PCB or cooler) ---
        // Real-world phrasings from live eBay data: "No PCB NO CORE NO VRAM",
        // "(No Core & VRAM)", "(No Core VRAM)", "No GPU/VRAM", "without PCB board",
        // "*No PCB*", "Core and VRAM removed", "vram harvested".
        @"\bcore only\b|bare (die|core|pcb)|\bpcb only\b|board only|no (vram|memory|gpu core|core|gpu|chip|die|pcb|board|memory chips?|vram chips?)\b|without (vram|memory|core|gpu|chip|die|pcb|board)|\bstripped\b|no gpu and no|not included",
        @"(core|vram|gpu|chip|die|memory)[\s/&+,-]{0,14}(vram|memory|core|chip|die)?[\s/&+,-]{0,14}(removed|missing|taken|harvested)",
        @"missing (the )?(core|vram|gpu|chip|die|memory|ic\b)|\bharvested\b|\bgutted\b|\bskeleton\b",
        // --- Cooling parts / fans sold as the product (NOT cards described as dual-fan) ---
        @"\bheatsinks?\b|\bheat\s?-?sinks?\b|\bheat\s?pipes?\b|\bradiators?\b(?!\s*(for|cover))",
        @"\bcooling\b|\bcoolers?\s+(for|kit)\b|cooling\s+fan|\bcooler shroud\s+(for|kit|cover)\b|cooler (cover|plate) for",
        @"(cooling|card|gpu|graphic|graphics|vga|video|case)\s+fans?\b|fans?\s+for\b|^fans?\b|(?<!dual )(?<!single )(?<!triple )(?<!twin )fan\s*$|\bfans?\s+(kit|set|pair|only|assembly)\b|replacement fans?|fans? replacement",
        @"\bfan\s+and\s+heatsink\b|\bheatsink\s*(\+|and|&)?\s*fan\b|\bheatsink\s*\+?\s*pcb\b",
        @"shroud only|fan shroud|fan kit|blower fan|\bturbine fan\b|shell only",
        // --- Not the actual card: parts / accessories ---
        @"bracket only|copper backplate|replacement backplate|back ?plate (tag|rear|cover)|brackets?\s*(and|&|\+|,)\s*(back ?plates?|shrouds?)|back ?plates?\s*(and|&|\+|,)\s*brackets?",
        @"vga\s+(holder|stand|bracket)|\bcase for\b|case holder",
        @"box only|empty box|no card\b|card not included|gpu not included|graphics card not included|no gpu\b|no dgpu\b|solo caja|shipping box|retail (box|packaging).*no (gpu|card)|\bbox for\b|packaging only|box / packaging",
        @"i/?o\s*(shield|plate)|\bio shield\b|\bio plate\b",
        @"case badge|driver (cd|disk|dvd)|drivers?\s*(?:&|and)?\s*(?:utilities\s*)?(?:cd|disc|disk|dvd)|manual only|\bsticker\b|key ?chain|key ?ring|keycap|lanyard|mouse ?-?pad|desk ?mat|poster|art print|canvas|t-?shirt|\bmug\b|phone case|\bdecal\b|\bskins?\b|stands? for|trading cards?",
        @"ek[- ]?(vector|quantum|fe)\b|heatkiller|eisblock|alphacool|bykski|\bbarrow\b|water\s?-?blocks?\s+(for|only|kit)|distro plate|\bgpu\s+water\s?-?blocks?\b",
        @"\briser\b|extension cable|adapter cable|power cable|cable for|\bcables?\s+for\b|y-?splitter|molex|pcie\s?-?cable|power adapter|\bcharger\b|ac adapter|power supply|12vhpwr|8-?pin (cable|adapter|extension)|6-?pin (cable|adapter|extension)|screw set|screws for|thermal pads?|thermal paste|pad set|\bbaffle\b|iron strip|programming cable",
        @"\b\d{1,2}(\.\d+)?\s*v\b|\b\d{2,4}\s*w\b|\b\d+\.\d+\s*a\b|\bmm\s+pin\b|\bpin\s+\d+(\.\d)?\s*mm\b",   // 19.5V / 330W / 9.23A / 7.4mm pin (chargers)
        @"anti[- ]?sag|support (bracket|stand)|gpu (stand|mount|holder)|vertical mount|gpu bracket|replacement (shroud|cover)|holder bracket|bracket for|graphics card holder",
        @"\bnvlink\b|sli bridge|bridge for|\begpu\b|dock station|\bdocking\b|\benclosure\b|breakaway puck|thunderbolt",
        @"3d printed|\bdummy\b|\breplica\b|\bfake\b|paperweight|display (model|unit)|store display|test (card|er)\b|diagnosis|no item|service only|repair service",
        @"\blaptop\b|\bnotebook\b|\bmxm|\bmobile\b|gaming (laptop|notebook)|max-?q|graphics module|gpu module|gpu board|\bbga\b|\bchipset\b|gpu chip|die only|\bn1[678][ep]-\w|\bgn\d{2}\b|\bms-1\d{3}\b|\btu10[246]\b|\bga10[024]m?\b|\bclevo\b|\b(?:gtx|rtx|rx)[\s-]*\d{3,4}\s?m\b|\bmotherboards?\b",
        // v2.4 (user report): a standalone READ in the title is the eBay "for parts"
        // signal ("*** READ ***", "FOR READ", "READ ONLY"). Word boundaries keep
        // "ready"/"spread"/"threaded" out; the lookahead keeps "read/write" alive.
        @"\bread\b(?!\s*(?:write\b|/\s*write|speeds?\b|\d))",
        @"area.?51m|alienware (?:m1[57]|m16|m18|x1[57]|x16|x14)|\bblade 1[4-8]\b|\blegion\b|\by540\b|\by7000\b|\bgs[67][65]\b|\bgl6[35]\b|\bge[678][65]\b|zephyrus|vivobook|\baspire\b|inspiron|\bvostro\b|\blatitude\b|\bprecision 7[57]\d\b|zbook|elitebook|probook|conceptd|\bvictus\b|\bkatana\b|\braider ge\b|cyborg 15|tuf gaming f1[57]|tuf gaming a1[57]|\bxps\b|\brazer\b|palmrest|touchpad|bottom base|base cover|top cover|lcd\b|screens?\s+(only|assembly|replacement|panel|for)|touch screens?|\bpanel\b|\bwebcam\b|hd cam|camera cable|speakers?\b|usb ports?|io circuit|io board|\bbattery\b|\bomen (?:1[57]|16|17|x\d)\b|predator|helios|\bnitro 5\b|\bnitro 7\b|\bnitro v\b|\bnitro 1[67]\b|rog strix scar|rog strix g1[567]\b|rog flow|\bdell g1[56]\b|\bg3 3590\b|sword 15|crosshair 1[56]|vector 1[67]|\bstealth 1[567]\b|\bmsi ge\b|\bmsi gs\b",
        @"all[- ]?in[- ]?one(?!\s*(liquid|water|cool|hybrid))|\baio\b(?!\s*(liquid|water|cooler|hybrid))|pavilion (gaming )?(laptop|15|17|aio)",
        @"\bcmp\b|\b(30|40|50|90)hx\b|cmp ?170|\binstinct\b",      // NVIDIA CMP / AMD Instinct (not consumer cards)
        @"\bp10[246]\b",                                // P102/P104/P106 mining cards
        // v2.1 (from the v2.0 database replay): Dell Precision mobile-GPU modules -
        // "Dell Precision 7670 ... RTX 3080 Ti DGFF" reached the clean list as a
        // $310 "3080 Ti" that is actually a laptop module. 7x00 Precision numbers are
        // laptops (towers carry a T prefix), DGFF is Dell's mobile GPU form factor,
        // and A-series workstation GPUs ride the same listings.
        @"\bdgff\b|\bdell\s+(mobile|laptop)\s+(gpu|graphics|module)\b|precision\s*7\d{2}\b|mobile\s+workstation\b",
        // v2.1: bare "parts" as a noun ("... Ventus 3X 12GB Graphics PARTS") - a
        // real card listing never calls itself parts.
        @"(?<!\bfor\s)\bparts\b(?!\s+and\s+(accessories|screws)|\s+included)",
        @"\bryzen\b|\bxeon\b|\bcpu\b|\bi[3579][\s-]*\d{3,5}[a-z]{0,2}\b",
        @"\bxbox\b|playstation|trade for|will trade|trade only|for trade\b|up for trade",
        @"be ?suitable|\bsuitable for\b|besuitable",
        @"\bagp\b|\bddr[123]\b|\bsdram\b|\bpparts\b",
        @"\blego\b|gundam|g-?shock|\bwatch\b|diecast|hot wheels|maisto|scale model|\bnissan\b|\btundra\b",
        // --- Digital / service scams ---
        @"\bdigital\b|e-?delivery|instant delivery|activation code|code only|voucher|coupon|gift card|promo code|\bnft\b|crypto ?currency|mining contract|cloud mining",
        @"repair(ing)? service|reballing service|reflow service|we repair|gpu repair\b",
        @"\bmining\s+(rig|farm)\b",
        // --- Problem words, unless negated ("no issues", "zero problems") ---
        @"(?<!no )(?<!zero )(?<!without )\bissues?\b",
        @"(?<!no )(?<!zero )(?<!without )\bproblems?\b",
    };

    /// <summary>The v1.0.x default exclusion list - used to migrate saved settings forward.</summary>
    public static readonly string[] LegacyV101Exclusions = new[]
    {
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
        @"missing (fan|heatsink)",
        @"bios (mod|flashed|modded)|modded bios|flashed bios|vbios mod",
        @"reball|reflow|\bbaked\b",
        @"bracket only|backplate only|box only|empty box|no card|card not included|gpu not included|graphics card not included",
        @"shroud only|cooler only|heatsink only|fans? only|fan assembly|fan shroud|replacement fan|fan kit|replacement fans",
        @"i/?o\s*(shield|plate)|\bio shield\b|\bio plate\b",
        @"case badge|driver (cd|disk|dvd)|manual only|\bsticker\b|key ?chain|key ?ring|lanyard",
        @"water ?-?block",
        @"\briser\b",
        @"3d printed",
        @"\bdummy\b|\breplica\b|\bfake\b|paperweight|display (model|unit)|store display",
        @"\blaptop\b|\bnotebook\b|\bmxm\b|\bmobile\b|gaming (laptop|notebook)",
        @"p10[246]",
        @"(?<!no )(?<!zero )(?<!without )\bissues?\b",
        @"(?<!no )(?<!zero )(?<!without )\bproblems?\b",
    };

    /// <summary>Bumped every time <see cref="DefaultExclusions"/> changes, so a saved
    /// settings list written by an older build can be upgraded underneath the user's own
    /// custom entries (see AppSettings.UpgradeSavedExclusions).
    /// 0 = v1.0.x (no stamp existed), 1 = v1.1/v1.2, 2 = this build, 3 = v2.0.1,
    /// 4 = v2.1, 5 = v2.4 (the standalone-READ for-parts rule).</summary>
    public const int DefaultsVersion = 5;

    /// <summary>Union of every pattern that has EVER been part of the default exclusion
    /// list (v1.0.1, v1.1, v1.2). A saved list entry found in here is a default (possibly
    /// from an old build), not a user customization - the migration below may replace it
    /// with the current defaults. Entries NOT in here are the user's own and are kept.</summary>
    public static readonly HashSet<string> KnownDefaultPatterns = new(StringComparer.Ordinal)
    {
        // v1.0.1 legacy defaults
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
        @"missing (fan|heatsink)",
        @"bios (mod|flashed|modded)|modded bios|flashed bios|vbios mod",
        @"reball|reflow|\bbaked\b",
        @"bracket only|backplate only|box only|empty box|no card|card not included|gpu not included|graphics card not included",
        @"shroud only|cooler only|heatsink only|fans? only|fan assembly|fan shroud|replacement fan|fan kit|replacement fans",
        @"i/?o\s*(shield|plate)|\bio shield\b|\bio plate\b",
        @"case badge|driver (cd|disk|dvd)|manual only|\bsticker\b|key ?chain|key ?ring|lanyard",
        @"water ?-?block",
        @"\briser\b",
        @"3d printed",
        @"\bdummy\b|\breplica\b|\bfake\b|paperweight|display (model|unit)|store display",
        @"\blaptop\b|\bnotebook\b|\bmxm\b|\bmobile\b|gaming (laptop|notebook)",
        @"p10[246]",
        @"(?<!no )(?<!zero )(?<!without )\bissues?\b",
        @"(?<!no )(?<!zero )(?<!without )\bproblems?\b",
    };

    static ListingFilter()
    {
        // v1.1 and v1.2 default lists are also "known defaults" - capture them at startup
        // before any build replaces them (kept verbatim so old settings round-trip cleanly).
        foreach (var p in V11Defaults) KnownDefaultPatterns.Add(p);
        foreach (var p in V12Defaults) KnownDefaultPatterns.Add(p);
        foreach (var p in DefaultExclusions) KnownDefaultPatterns.Add(p);
    }

    /// <summary>The v1.1.0 default exclusion list (before the v1.2 hardening).</summary>
    public static readonly string[] V11Defaults = new[]
    {
        @"broken|bricked",
        @"\bfor parts\b|\bparts only\b|for spares?|spares? or repair|spare parts|for repair|needs? repair|\brepairable\b|repair kit",
        @"not working|non[- ]?working|doesn'?t work|does not work|won'?t (power|post|boot|turn on)|no power[- ]?on|fails? to (boot|post)|no post",
        @"faulty|defective|\bdefects?\b|\bsalvage\b|\bscrap\b",
        @"damaged\b(?!\s*(box|packaging|carton))",
        @"\bcracked\b|\bbent\b",
        @"(?<!no )artefacts?|(?<!no )artifacts?|artifacting",
        @"no display (out|output|signal)|no signal|no video (out|output|signal)",
        @"\bdead\b|\bdied\b",
        @"overheat|over heat|thermal (issue|throttl)|shut(s|ting)? ?(itself )?down|randomly (shut|restart)|\bbsod\b|driver (crash|timeout)|\bcrash(es|ing)?\b",
        @"fans? (not working|dead|broken|missing|issues?|problems?|fail)|no fans?\b|fan fail",
        @"missing (fan|fans|heatsink)",
        @"bios (mod|flashed|modded)|modded bios|flashed bios|vbios mod",
        @"reball|reflow|\bbaked\b",
        @"\bcore only\b|bare (die|core)|\bpcb only\b|board only|no (vram|memory|gpu core)|\bstripped\b",
        @"bracket only|backplate (for|only)|copper backplate|replacement backplate|bracket[ &+]{0,3}(and|with|plus)[ &+]{0,3}backplate|backplate[ &+]{0,3}(and|with|plus)[ &+]{0,3}bracket",
        @"box only|empty box|no card\b|card not included|gpu not included|graphics card not included|no gpu\b|no dgpu\b",
        @"shroud only|cooler only|heatsink (for|only)|fans? only|fan assembly|fan shroud|replacement fans?|fans? replacement|fan kit",
        @"i/?o\s*(shield|plate)|\bio shield\b|\bio plate\b",
        @"case badge|driver (cd|disk|dvd)|manual only|\bsticker\b|key ?chain|key ?ring|keycap|lanyard|mouse ?-?pad|desk ?mat|poster|art print|canvas|t-?shirt|\bmug\b|phone case|\bdecal\b|\bskins?\b|stands? for",
        @"water ?-?block (for|only)|for [a-z0-9' -]{0,24}water ?-?block",
        @"\briser\b|extension cable|adapter cable|power cable|power adapter|12vhpwr|8-?pin (cable|adapter|extension)|6-?pin (cable|adapter|extension)|screw set|screws for|thermal pads?|thermal paste|pad set",
        @"anti[- ]?sag|support (bracket|stand)|gpu (stand|mount)|vertical mount|gpu bracket|replacement (shroud|cover)",
        @"3d printed",
        @"\bdummy\b|\breplica\b|\bfake\b|paperweight|display (model|unit)|store display|test (card|er)\b",
        @"\bdigital\b|e-?delivery|instant delivery|activation code|code only|voucher|coupon|gift card|promo code|\bnft\b|crypto ?currency|mining contract|cloud mining",
        @"repair(ing)? service|reballing service|reflow service|we repair|gpu repair\b",
        @"\blaptop\b|\bnotebook\b|\bmxm\b|\bmobile\b|gaming (laptop|notebook)",
        @"p10[246]",
        @"\bcmp\b|\b(30|40|50|90)hx\b|cmp ?170",
        @"(?<!no )(?<!zero )(?<!without )\bissues?\b",
        @"(?<!no )(?<!zero )(?<!without )\bproblems?\b",
    };

    /// <summary>The v1.2.x default exclusion list (before this build's gutted-card rules).</summary>
    public static readonly string[] V12Defaults = new[]
    {
        @"broken|bricked",
        @"\bfor parts\b|\bparts only\b|for spares?|spares? or repair|spare parts|for repair|needs? repair|\brepairable\b|repair kit",
        @"not working|non[- ]?working|doesn'?t work|does not work|won'?t (power|post|boot|turn on)|no power[- ]?on|fails? to (boot|post)|no post",
        @"faulty|defective|\bdefects?\b|\bsalvage\b|\bscrap\b",
        @"damaged\b(?!\s*(box|packaging|carton))",
        @"\bcracked\b|\bbent\b",
        @"(?<!no )artefacts?|(?<!no )artifacts?|artifacting",
        @"no display (out|output|signal)|no signal|no video (out|output|signal)",
        @"\bdead\b|\bdied\b",
        @"overheat|over heat|thermal (issue|throttl)|shut(s|ting)? ?(itself )?down|randomly (shut|restart)|\bbsod\b|driver (crash|timeout)|\bcrash(es|ing)?\b",
        @"fans? (not working|dead|broken|missing|issues?|problems?|fail|wobble|wobbles|noisy|noise)|no fans?\b|fan fail",
        @"bios (mod|flashed|modded)|modded bios|flashed bios|vbios mod",
        @"reball|reflow|\bbaked\b",
        @"\bcore only\b|bare (die|core)|\bpcb only\b|board only|no (vram|memory|gpu core)|\bstripped\b|no gpu and no|not included",
        @"\bheatsinks?\b|\bheat\s?-?sinks?\b|\bheat\s?pipes?\b|\bradiators?\b(?!\s*(for|cover))",
        @"\bcooling\b|\bcoolers?\s+(for|kit)\b|cooling\s+fan",
        @"(cooling|card|gpu|graphic|graphics|vga|video|case)\s+fans?\b|fans?\s+for\b|^fans?\b|(?<!dual )(?<!single )(?<!triple )(?<!twin )fan\s*$|\bfans?\s+(kit|set|pair|only|assembly)\b|replacement fans?|fans? replacement",
        @"\bfan\s+and\s+heatsink\b|\bheatsink\s*(\+|and|&)?\s*fan\b|\bheatsink\s*\+?\s*pcb\b",
        @"shroud only|fan shroud|fan kit|blower fan|\bturbine fan\b|shell only",
        @"bracket only|copper backplate|replacement backplate|back ?plate (tag|rear|cover)|brackets?\s*(and|&|\+|,)\s*(back ?plates?|shrouds?)|back ?plates?\s*(and|&|\+|,)\s*brackets?",
        @"vga\s+(holder|stand|bracket)|\bcase for\b|case holder",
        @"box only|empty box|no card\b|card not included|gpu not included|graphics card not included|no gpu\b|no dgpu\b|solo caja|shipping box|retail (box|packaging).*no (gpu|card)",
        @"i/?o\s*(shield|plate)|\bio shield\b|\bio plate\b",
        @"case badge|driver (cd|disk|dvd)|drivers?\s*(?:&|and)?\s*(?:utilities\s*)?(?:cd|disc|disk|dvd)|manual only|\bsticker\b|key ?chain|key ?ring|keycap|lanyard|mouse ?-?pad|desk ?mat|poster|art print|canvas|t-?shirt|\bmug\b|phone case|\bdecal\b|\bskins?\b|stands? for|trading cards?",
        @"ek[- ]?(vector|quantum|fe)\b|heatkiller|eisblock|alphacool|bykski|\bbarrow\b|water\s?-?blocks?\s+(for|only)|distro plate",
        @"\briser\b|extension cable|adapter cable|power cable|cable for|\bcables?\s+for\b|y-?splitter|molex|pcie\s?-?cable|power adapter|\bcharger\b|ac adapter|power supply|12vhpwr|8-?pin (cable|adapter|extension)|6-?pin (cable|adapter|extension)|screw set|screws for|thermal pads?|thermal paste|pad set|\bbaffle\b|iron strip|programming cable",
        @"\b\d{1,2}(\.\d+)?\s*v\b|\b\d{2,4}\s*w\b|\b\d+\.\d+\s*a\b|\bmm\s+pin\b|\bpin\s+\d+(\.\d)?\s*mm\b",
        @"anti[- ]?sag|support (bracket|stand)|gpu (stand|mount|holder)|vertical mount|gpu bracket|replacement (shroud|cover)|holder bracket|bracket for|graphics card holder",
        @"\bnvlink\b|sli bridge|bridge for|\begpu\b|dock station|\bdocking\b|\benclosure\b|breakaway puck|thunderbolt",
        @"3d printed|\bdummy\b|\breplica\b|\bfake\b|paperweight|display (model|unit)|store display|test (card|er)\b|diagnosis|no item|service only|repair service",
        @"\blaptop\b|\bnotebook\b|\bmxm|\bmobile\b|gaming (laptop|notebook)|max-?q|graphics module|gpu module|gpu board|\bbga\b|\bchipset\b|gpu chip|die only|\bn1[678][ep]-\w|\bgn\d{2}\b|\bms-1\d{3}\b|\btu10[246]\b|\bga10[24]\b|\bclevo\b|\b(?:gtx|rtx|rx)[\s-]*\d{3,4}\s?m\b|\bmotherboards?\b",
        @"area.?51m|alienware (m1[57]|x1[57])|\bblade 1[4567]\b|\blegion\b|\by540\b|\by7000\b|\bgs66\b|\bgl6[35]\b|\bge76\b|zephyrus|vivobook|\baspire\b|inspiron|\bvostro\b|\blatitude\b|\bprecision 7[57]\d\b|zbook|elitebook|probook|\bzbook\b|conceptd|\bvictus\b|\bkatana\b|\braider ge\b|\bgs66\b|cyborg 15|tuf gaming f1[57]|\bxps\b|\brazer\b|palmrest|touchpad|bottom base|base cover|top cover|lcd\b|screens?\s+(only|assembly|replacement|panel|for)|touch screens?|\bpanel\b|\bwebcam\b|hd cam|camera cable|speakers?\b|usb ports?|io circuit|io board|\bbattery\b",
        @"all[- ]?in[- ]?one(?!\s*(liquid|water|cool|hybrid))|\baio\b(?!\s*(liquid|water|cooler|hybrid))|pavilion (gaming )?(laptop|15|17|aio)",
        @"\bcmp\b|\b(30|40|50|90)hx\b|cmp ?170|\binstinct\b",
        @"\bp10[246]\b",
        @"\bryzen\b|\bxeon\b|\bcpu\b|\bi[3579][\s-]*\d{3,5}[a-z]{0,2}\b",
        @"\bxbox\b|playstation|trade for|will trade|trade only|for trade\b|up for trade",
        @"be ?suitable|\bsuitable for\b|besuitable",
        @"\bagp\b|\bddr[123]\b|\bsdram\b|\bpparts\b",
        @"\blego\b|gundam|g-?shock|\bwatch\b|diecast|hot wheels|maisto|scale model|\bnissan\b|\btundra\b",
        @"\bdigital\b|e-?delivery|instant delivery|activation code|code only|voucher|coupon|gift card|promo code|\bnft\b|crypto ?currency|mining contract|cloud mining",
        @"repair(ing)? service|reballing service|reflow service|we repair|gpu repair\b",
        @"\bmining\s+(rig|farm)\b",
        @"(?<!no )(?<!zero )(?<!without )\bissues?\b",
        @"(?<!no )(?<!zero )(?<!without )\bproblems?\b",
    };

    /// <summary>(pattern, label) pairs whose match flags a listing for review instead of rejecting.</summary>
    private static readonly (Regex rx, string label)[] FlagPatterns =
    {
        (new Regex(@"\buntested\b", RxOpts), "untested"),
        (new Regex(@"\bas[- ]?is\b", RxOpts), "sold as-is"),
        (new Regex(@"\bscrews?\b", RxOpts), "mentions screws"),
        // (v1.7: the "mentions backplate" flag is gone - a card described with or
        // without its backplate is just a card; only backplates sold AS the product
        // are rejected by the accessory rule below.)
        (new Regex(@"\bcooler\b(?!\s*(pre)?installed)", RxOpts), "mentions cooler"),
        (new Regex(@"\bheatsink\b|missing .*shroud|\bio bracket\b|missing (bracket|io)", RxOpts), "cooler part mention"),
        (new Regex(@"\bbrackets?\b", RxOpts), "bracket mention"),
        (new Regex(@"water ?-?block", RxOpts), "waterblock (maybe block-only)"), // "for X" form is rejected below
        (new Regex(@"water ?cooled|custom loop|ekwb|bykski|barrow|distro plate|waterblocked|waterforce|hydro ?copper|hydrocopper", RxOpts), "watercooled build"),
        (new Regex(@"fan\s+(repaired|replaced|reseated)|repaired fan", RxOpts), "repaired fan"),
        (new Regex(@"loose shroud|shroud\s+(loose|damaged|broken|missing)|missing shroud", RxOpts), "shroud damage wording"),
        (new Regex(@"renewed|refurbished", RxOpts), "refurbished/renewed wording"),
        (new Regex(@"\bfor parts\b", RxOpts), "parts wording"),
        (new Regex(@"quality assurance", RxOpts), "mass-listed clone wording"),
        (new Regex(@"(?<!no )(?<!never )\bmining\b|\bmined\b", RxOpts), "mining history wording"),
        (new Regex(@"\bmac pro\b|metal 3", RxOpts), "Mac-flashed card"),
        (new Regex(@"\bgrade [bc]\b|\bheavy use\b|\bwell used\b", RxOpts), "cosmetic grade wording"),
    };

    /// <summary>Strong whole-PC / system-bundle phrases. Checked with pull/negation guards below.</summary>
    private static readonly Regex[] PcBundleRx =
    {
        new Regex(@"gaming (pc|desktop|computer|rig|system)\b", RxOpts),
        new Regex(@"desktop pc|custom pc|pc build|gaming bundle|pc bundle|desktop bundle|computer bundle|pc combo|pc\s*\+", RxOpts),
        new Regex(@"pre[- ]?built|pre[- ]?assembled|\bworkstation\b", RxOpts),
        new Regex(@"\bfull (build|system)\b|\bcomplete (build|system)\b|\bwhole (build|system)\b", RxOpts),
        new Regex(@"bundl\w+ with [a-z0-9' -]{0,28}\b(pc|desktop|computer|system|motherboard|cpu|psu|power supply|monitor|keyboard|case)\b", RxOpts),
        new Regex(@"includes? (pc|desktop|computer|motherboard|cpu|psu|power supply|monitor|keyboard)\b", RxOpts),
        new Regex(@"with (motherboard|psu|power supply)\b|with (i[3579][- ]?\d{3,4}|ryzen\s+\d)", RxOpts),
    };

    /// <summary>A pull/market phrase right before a PC mention means the card was merely inside
    /// that machine, or the mention is marketing speak. Guards the strong phrases (reject rules).</summary>
    private static readonly Regex PcGuardBeforeRx = new(
        @"\b(?:(?:pulled|removed|taken)\s+(?:of\s+|from\s+)?|out\s+of\s+|from\s+)(?:\S+\s+){0,3}$" +
        @"|\b(?:no|not|without|never)\s+(?:a\s+|an\s+|the\s+|gaming\s+|whole\s+|full\s+|complete\s+)*$" +
        @"|\bfor\s+(?:a\s+|an\s+|your\s+|any\s+|the\s+|my\s+)?(?:new\s+|next\s+|first\s+|budget\s+|gaming\s+|dream\s+|office\s+|pc\s+|desktop\s+|rig\s+)*$", RxOpts);

    private static readonly Regex PcNounRx = new(@"\b(?:pc|desktop|computer|system|rig|build|tower|workstation)s?\b", RxOpts);

    /// <summary>"desktop version/model/GPU" and "works in any system" are not PC references.</summary>
    private static readonly Regex PcNounNeutralAfterRx = new(@"^\s+(?:version|model|card|class|gpu|chip|variant|edition|replacement)\b", RxOpts);
    private static readonly Regex PcNounNeutralBeforeRx = new(@"\b(?:in|for|into|on|with|upgrade|fits?)\s+(?:any|most|every|your)\s*$", RxOpts);
    private static readonly Regex CoolingSystemRx = new(@"(?:water|cooling|loop)s?\s+systems?$", RxOpts);

    /// <summary>eBay categories that (almost) never contain a working graphics card.
    /// Matched as substrings against every category in the item's category path
    /// (the search response includes them). Unknown/odd-but-plausible computer
    /// categories are deliberately NOT listed - a real card in a weird category
    /// must never be lost ("Other Components & Parts", "Video Capture & TV Tuner
    /// Cards" and "Other Consumer Electronics" all contain real cards).</summary>
    private static readonly string[] JunkCategoryMarkers =
    {
        // cooling / fans
        "fan", "heat sink", "heatsink", "cooling", "thermal management",
        // laptop world
        "laptop", "notebook",
        // non-GPU computer parts
        "memory (ram)", "motherboard", "power suppl", "processor", "cpu",
        "computer case", "case parts", "case & accessor", "keyboard", "battery",
        "cable", "chipset", "docking",
        // consumer electronics that collide with GPU model names (Yamaha RX-570!)
        "receiver", "amplifier", "home audio", "tv, video & home audio", "antenna",
        "satellite", "manual", "printer", "ink", "projector", "vintage",
        "consumer electronics parts", "electronic components", "electrical equipment",
        "business & industrial", "automation", "semiconductor", "total station",
        "data logging", "instrument",
        // whole systems
        "desktops & all-in-one", "monitors",
        // collectibles / toys / merch
        "lego", "toy", "diecast", "gaming merchandise", "memorabilia", "sticker",
        "decal", "clothing", "shoes", "jewelry", "watch", "book", "dvd", "vinyl",
        "sports mem", "health & beauty", "pet supplies", "craft", "camera",
        "pottery", "dolls", "video games", "cell phones", "collectibles",
        // localized "other/misc" buckets the junk lands in (deliberately narrow:
        // generic German/Italian "other" buckets can also hold real cards)
        "sonstiges automations", "unspecified, unknown",
    };

    /// <summary>Category names that must never be treated as junk even though a
    /// marker above might substring-match them (none needed so far - markers are
    /// specific enough; the GPU-category fast-path below handles the rest).</summary>
    private static bool IsJunkCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return false;
        var c = category.ToLowerInvariant();
        // Fast-path: any GPU-card category level is never junk - even when a cooling/
        // laptop marker also appears in the path ("Video Card/GPU Cooling" contains "gpu",
        // but it is a cooling category, not a card category, so only the exact card
        // category names unlock the fast path).
        if (c.Contains("graphics/video cards") || c.Contains("grafik-/videokarten") ||
            c.Contains("cartes graphiques"))
            return false;
        return JunkCategoryMarkers.Any(k => c.Contains(k));
    }

    private static bool IsJunkCategoryPath(IEnumerable<string?> categories)
    {
        // The category string from the eBay client is the FULL path (all levels joined
        // with " | "), so a single pass over each provided string covers every level.
        foreach (var cat in categories)
            if (IsJunkCategory(cat)) return true;
        return false;
    }

    /// <summary>
    /// Deep verification of a listing using its own single-item details (category path +
    /// item specifics). Catches junk that survives the title filter because the seller
    /// listed it under Graphics/Video Cards with a card-like title - a laptop-only part
    /// still says "Compatible Product: Laptop" in its own specifics, and parts listed
    /// in cooling/laptop/motherboard categories expose themselves by category path.
    /// NOTE: "Cooling Component Included" is deliberately NOT checked - live data shows
    /// real cards and heatsink kits share the value "Fan with Heatsink", so it can never
    /// separate them (v1.1.0-beta rejected real cards on it).
    /// Returns a reject reason, or null when the details look consistent with a card
    /// (or are missing - a verification hiccup must never hide a real deal).
    /// </summary>
    public static string? VerifyItemDetails(string categoryPath, IReadOnlyDictionary<string, string> aspects)
    {
        if (IsJunkCategory(categoryPath))
        {
            var leaf = categoryPath.Split('|').Last().Trim();
            return $"verified category: {leaf}";
        }
        foreach (var (name, value) in aspects)
        {
            var n = name.ToLowerInvariant();
            var v = value.ToLowerInvariant();
            if ((n.Contains("compatible product") || n.Contains("compatible gpu")) &&
                (v.Contains("laptop") || v.Contains("notebook")))
                return $"item specifics: laptop product ({value})";
            if (n == "type" && !v.Contains("card") &&
                (v.Contains("fan") || v.Contains("cooler") || v.Contains("heatsink") || v.Contains("water block")))
                return $"item specifics: type = {value}";
        }
        return null;
    }

    // ---------------- accessory word guards ----------------

    /// <summary>Words immediately before "backplate"/"bracket" that mean the card
    /// INCLUDES the part ("w/ Backplate", "+ Half Backplate", "with Bracket") or
    /// merely LACKS it ("no backplate", "missing bracket", "without screws" - still
    /// a working card, the seller is just honest; v1.7 per user feedback).</summary>
    private static readonly Regex PartWordGuardRx = new(
        @"(?:\bwith\b|\bw/|\bincl(?:udes?)?\b|\bhas\b|\bfeaturing\b|\bplus\b|\+|&|\bhalf\b|\brgb\b|\bargb\b|\bstock\b|\boriginal\b|\band\b|\bcomes\b|\bno\b|\bwithout\b|\bmissing\b|\blacks?\b)\s*$",
        RxOpts);

    /// <summary>True when the title mentions a part word (backplate...) without any
    /// include-guard before it - i.e. the part is the product, not an accessory of the card.</summary>
    private static bool HasUnguardedPartWord(string title, string partPattern)
    {
        var rx = new Regex(partPattern, RxOpts);
        foreach (Match m in rx.Matches(title))
        {
            var start = Math.Max(0, m.Index - 16);
            if (!PartWordGuardRx.IsMatch(title[start..m.Index])) return true;
        }
        return false;
    }

    /// <summary>Words right before another model's name that make the mention harmless
    /// (upgrade/negation context - "upgraded from my 3070", "not a 3070").</summary>
    private static readonly Regex SkipTransitionRx =
        new(@"\b(?:not|no|from|instead of|replac\w*|upgrad\w*)\s+(?:\S+\s+){0,2}(?:a\s+|an\s+|the\s+|my\s+|your\s+|his\s+|her\s+|our\s+|their\s+|to\s+)?$", RxOpts);

    /// <summary>Comparison context ("vs 3070", "faster than a 3070") - never rejects, but flags.</summary>
    private static readonly Regex CompareTransitionRx =
        new(@"\b(?:vs\.?|versus|compar\w*|better|worse|faster|slower|cheaper|newer|older|than)\s+(?:a\s+|an\s+|the\s+|my\s+|your\s+)?$", RxOpts);

    private readonly List<Regex> _generic;
    private readonly GpuCatalog _catalog;
    // Lazily built cross-model mention finder (used by the first-model rule).
    private List<(GpuModel model, Regex rx)>? _mentionMatchers;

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

    /// <summary>conditionIds that eBay's Used-tier listings carry. The display string
    /// is localized ("Used", "D'occasion", "Gebraucht") and must never be trusted -
    /// the id is the truth (3000 Used, 4000 Very Good, 5000 Good, 6000 Acceptable).</summary>
    private static readonly HashSet<string> UsedTierConditionIds = new() { "1500", "3000", "4000", "5000", "6000" };

    /// <summary>VRAM sizes stated in a GPU title: "12GB", "8G" (GALAX style),
    /// "8GB GDDR6X". Two different sizes = 0 (conflict, no single value).</summary>
    private static readonly Regex TitleVramRx = new(@"\b(\d{1,2})\s*g[bb]?(?:ddr\d*)?\b", RxOpts);

    private static int TitleVramGb(string title)
    {
        var values = new HashSet<int>();
        foreach (Match m in TitleVramRx.Matches(title))
        {
            if (int.TryParse(m.Groups[1].Value, out var v) && v is >= 1 and <= 48)
                values.Add(v);
        }
        return values.Count == 1 ? values.First() : 0;
    }

    /// <summary>
    /// Full evaluation. Returns a reject reason when the listing is certainly junk for this
    /// model. When null, the listing is either clean or flagged: check <see cref="ListingCandidate.FlagReason"/>
    /// (empty = clean). Flagged listings must NOT enter price statistics but stay visible.
    /// </summary>
    public string? Evaluate(GpuModel model, ListingCandidate l, decimal? marketMedianUsd = null)
    {
        if (string.IsNullOrWhiteSpace(l.Title)) return "no title";
        if (!string.IsNullOrEmpty(l.Currency) && !l.Currency.Equals("USD", StringComparison.OrdinalIgnoreCase))
            return $"currency {l.Currency}";

        // 1. Title must actually refer to this exact model (not Ti/Super/VRAM siblings),
        //    with GPU-context required for collision-prone tokens (Yamaha RX-570, PC2-6400 RAM...).
        if (!_catalog.TitleMatches(model, l.Title)) return "different model";

        // 1b. VRAM mismatch (v1.7): a title stating a different VRAM size than the
        //     model's actual VRAM is a different card - usually the mobile (laptop)
        //     variant of the same name (RTX 3080 Ti desktop = 12GB, laptop = 16GB;
        //     RX 580 desktop 4/8GB pairs are separate models in the catalog). Real
        //     sibling VRAMs (GTX 1050 Ti 2GB vs 4GB) are exempted by AltVramGb.
        var titleVram = TitleVramGb(l.Title);
        if (titleVram > 0 && model.VramGb > 0 && titleVram != model.VramGb &&
            !(model.AltVramGb is { Length: > 0 } && model.AltVramGb.Contains(titleVram)))
            return $"VRAM mismatch: {titleVram}GB vs {model.VramGb}GB (mobile/other variant)";

        // 2. Condition, judged by conditionId when eBay exposes one (localized display
        //    strings like "D'occasion" are Used, not a reason to flag). French junk
        //    words are caught by the title exclusions and the fallback string check.
        var cond = (l.Condition ?? "").ToLowerInvariant();
        var condId = l.ConditionId ?? "";
        if (condId.Length > 0)
        {
            if (!UsedTierConditionIds.Contains(condId)) return $"conditionId {condId} ({l.Condition}) - not a Used-tier listing";
        }
        else
        {
            if (cond.Contains("parts") || cond.Contains("not working") || cond.Contains("pièces")) return $"condition: {l.Condition}";
            if (Regex.IsMatch(cond, @"(?<!like )\bnew\b|neuf")) return $"condition: {l.Condition}"; // not a Used listing
        }

        // 3. eBay category gate: fans/heatsinks/laptop parts/receivers/LEGO live in their
        //    own categories and can never be a working card. Unknown categories pass -
        //    real cards do show up in odd places ("Other Components & Parts").
        if (IsJunkCategoryPath(new[] { l.PrimaryCategory }))
        {
            var leaf = (l.PrimaryCategory ?? "").Split('|').FirstOrDefault()?.Trim() ?? "";
            return $"listed under '{leaf}'";
        }

        // 4. Generic junk / broken / accessory exclusions on the title.
        foreach (var rx in _generic)
            if (rx.IsMatch(l.Title))
                return "title filter (broken/parts/accessory)";

        // 5. Backplate sold as the product ("... TRIO GPU Backplate") vs included with
        //    the card ("w/ Backplate", "+ Half Backplate") - the latter is a normal card.
        if (HasUnguardedPartWord(l.Title, @"\bback\s?-?plates?\b")) return "backplate accessory";

        // 5b. Water block sold as the product ("Corsair XG7 RTX 4090 GPU Water Block",
        //     "Optimus RTX4090 TUF/STRIX water block") vs a card with a block installed
        //     ("RTX 3090 with water block", "... Waterblock (card included)",
        //     "Titan X Pascal EK Waterblocked" - the one-word form never matches here).
        if (HasUnguardedWaterBlock(l.Title)) return "waterblock accessory";

        // 6. Whole PCs / system bundles - strong phrases, but matches inside a
        //    "pulled from (my) PC" guard context are forgiven (real card listings).
        if (HasUnguardedPcMatch(l.Title)) return "whole PC / system bundle";

        // 7. Cross-model title analysis: which GPU models does the title mention, in what order?
        var (rejectModel, flagModel) = AnalyzeModelMentions(model, l.Title);
        if (rejectModel != null) return rejectModel;

        // 8. Multi-card lots.
        if (l.CardCount > 1 && !Options.IncludeMultiCardLots) return $"{l.CardCount}x lot";

        // 9. Sanity: price must be positive.
        if (l.Price <= 0) return "invalid price";

        // ---- Everything below only FLAGS (review queue), never rejects ----
        var flags = new List<string>();

        // 8. Suspicious wording that can still be a real card.
        foreach (var (rx, label) in FlagPatterns)
            if (rx.IsMatch(l.Title)) { flags.Add(label); break; }

        // 9. Not exactly a Used-tier condition: only worth a flag when eBay exposed no
        //    conditionId (localized "D'occasion" strings with a Used-tier id are fine).
        if (condId.Length == 0 && cond.Length > 0 && !cond.StartsWith("used") && !cond.Contains("occasion"))
            flags.Add($"condition: {l.Condition}");

        // 10. Accessory phrasing: "for ... RTX 3080" right before the model token.
        if (LooksLikeAccessoryForModel(model, l.Title)) flags.Add("'for <model>' accessory phrasing");

        // 11. Bare PC/system nouns without a pull-guard.
        if (HasUnguardedPcNoun(l.Title)) flags.Add("mentions PC/system");

        // 12. Another model mentioned later in the title in a neutral context (comparison leftovers).
        if (flagModel != null) flags.Add($"mentions {flagModel}");

        // 13. Seller reputation (v1.7): ONLY the positive-feedback percentage matters.
        //     The feedback SCORE is not a quality signal - a personal seller with 1-2
        //     sales is perfectly fine (eBay buyer protection refunds misrepresented
        //     items), and new-seller flags were hiding real deals.
        if (l.SellerFeedbackScore > 0 &&
            l.SellerFeedbackPct is double pct && pct > 0 && pct < Options.MinSellerFeedbackPct)
            flags.Add($"seller feedback {pct:0.#}% positive");

        // 14. Price sanity - flagged for review, never hidden (deals must stay visible).
        var floor = Options.MinTotalFloorUsd;
        var msrpFloor = Options.MsrpFloorFraction > 0 ? (decimal)(model.MsrpUsd * Options.MsrpFloorFraction) : 0m;
        if (msrpFloor > floor) floor = msrpFloor;
        if (l.PerCardTotal < floor) flags.Add($"${l.PerCardTotal:F0} below ${floor:F0} scam floor");
        if (marketMedianUsd is > 0 && l.PerCardTotal < (decimal)(Options.SuspiciousMarketFraction * (double)marketMedianUsd))
            flags.Add($"${l.PerCardTotal:F0} = {(int)(100 * (double)l.PerCardTotal / (double)marketMedianUsd)}% of market median");

        // 15. Shipping transparency: a listing whose shipping cost eBay's API does not
        //     expose (calculated shipping, pickup-only, some flat-rate setups) must not
        //     enter price statistics as if shipping were free - that silently understates
        //     the total and skews the market average downward. It stays visible in the
        //     review queue; the deep-verification pass patches the real cost from the
        //     single-item endpoint when eBay exposes one there, which promotes the
        //     listing back to clean.
        // v3.0 shipping transparency: a listing whose shipping cost eBay's search
        // endpoint does not expose is NOT suspicious - many are local-pickup-and-ship
        // listings the owner confirmed are good (4,397 were parked in the review queue
        // in the owner's database). It stays a clean, visible listing with a "+?ship"
        // marker; only the price statistics require a known shipping cost.

        l.FlagReason = string.Join("; ", flags);
        return null;
    }

    // ---------------- helper rules ----------------

    /// <summary>True when a strong PC/bundle phrase hits outside any guard context.</summary>
    private static bool HasUnguardedPcMatch(string title)
    {
        foreach (var rx in PcBundleRx)
            foreach (Match m in rx.Matches(title))
            {
                var start = Math.Max(0, m.Index - 48);
                if (!PcGuardBeforeRx.IsMatch(title[start..m.Index])) return true;
            }
        return false;
    }

    /// <summary>"... water block (installed|included|on card)" - words right after the
    /// match that mean the card comes WITH the block.</summary>
    private static readonly Regex WaterBlockPostGuardRx = new(
        @"^\s*[\(,;:-]*(installed|included|pre[- ]?installed|fitted|on (the )?card|card included)",
        RxOpts);

    private static readonly Regex WaterBlockRx = new(@"\bwater[\s-]?blocks?\b", RxOpts);

    /// <summary>Two-word "water block" without an include-guard before or after it is
    /// the product itself (a block for the card), not a card described as watercooled.</summary>
    private static bool HasUnguardedWaterBlock(string title)
    {
        foreach (Match m in WaterBlockRx.Matches(title))
        {
            var start = Math.Max(0, m.Index - 16);
            if (PartWordGuardRx.IsMatch(title[start..m.Index])) continue;
            var after = title[(m.Index + m.Length)..];
            var tail = after.Length > 34 ? after[..34] : after;
            if (WaterBlockPostGuardRx.IsMatch(tail)) continue;
            return true;
        }
        return false;
    }

    /// <summary>True when any bare PC noun occurs outside a guard ("my son's PC" without 'pulled from').</summary>
    private static bool HasUnguardedPcNoun(string title)
    {
        foreach (Match m in PcNounRx.Matches(title))
        {
            var start = Math.Max(0, m.Index - 48);
            var before = title[start..m.Index];
            var after = title[(m.Index + m.Length)..];
            if (CoolingSystemRx.IsMatch(before + m.Value)) continue;                 // "water cooling system"
            if (PcNounNeutralAfterRx.IsMatch(after)) continue;                      // "desktop version"
            if (PcNounNeutralBeforeRx.IsMatch(before)) continue;                    // "works in any system"
            if (PcGuardBeforeRx.IsMatch(before)) continue;                          // "pulled from my ..."
            return true;
        }
        return false;
    }

    /// <summary>Variant tokens stripped from a model id to get its family
    /// (gtx-1060-6gb and gtx-1060-3gb are both "gtx-1060").</summary>
    private static readonly HashSet<string> VariantSuffixTokens = new(StringComparer.OrdinalIgnoreCase)
    { "ti", "super", "xt", "xtx", "gre", "s", "2gb", "3gb", "4gb", "6gb", "8gb", "10gb", "12gb", "16gb", "pascal", "4g", "6g", "8g" };

    private static string ModelFamily(GpuModel m)
    {
        var parts = m.Id.Split('-').ToList();
        while (parts.Count > 1 && VariantSuffixTokens.Contains(parts[^1]))
            parts.RemoveAt(parts.Count - 1);
        return string.Join('-', parts);
    }

    /// <summary>
    /// Cross-model analysis. Returns (rejectReason, flagModelName):
    ///  - reject when a DIFFERENT model is mentioned before ours without a negation/transition
    ///    word in front of it (the title then describes that other card, e.g. comparison spam),
    ///    when two models are joined like a bundle ("3080 + 3090"), or when 2+ different other
    ///    model FAMILIES are mentioned anywhere - that is a pick-list / keyword-spam listing
    ///    ("RTX 3060 3070 3080 3090 Diagnosis ONLY", "Mac Pro ... 6600 6800") whose price
    ///    can never be attributed to one model.
    ///  - flag when another model appears later in a neutral context.
    /// "Selling my 3080, upgraded from 3070" passes because "3070" follows a transition word.
    /// Mentions that physically overlap the target's match ("3080 Ti" mentions both the plain
    /// 3080 and the Ti variant at the same spot) are treated as one reference and ignored.
    /// </summary>
    private (string? reject, string? flagModel) AnalyzeModelMentions(GpuModel target, string title)
    {
        _mentionMatchers ??= _catalog.Models
            .Select(m => (m, rxs: GpuCatalog.MentionMatchers(m)))
            .Where(t => t.rxs.Length > 0)
            .SelectMany(t => t.rxs.Select(rx => (t.m, rx)))
            .ToList();

        var mentions = new List<(int pos, int len, GpuModel model)>();
        foreach (var (m, rx) in _mentionMatchers)
        {
            var match = rx.Match(title);
            if (match.Success) mentions.Add((match.Index, match.Length, m));
        }
        if (mentions.Count == 0) return (null, null);

        var targetMentions = mentions.Where(t => t.model.Id == target.Id).OrderBy(t => t.pos).ToList();
        if (targetMentions.Count == 0) return (null, null);
        var first = targetMentions[0];
        var others = mentions.Where(t => t.model.Id != target.Id).OrderBy(t => t.pos).ToList();
        if (others.Count == 0) return (null, null);

        // One mention per model: keep only each model's FIRST match, then drop
        // mentions that physically overlap the target's ("3080 Ti" mentions the
        // plain 3080 too - same reference, and part numbers like "AXRX 570" make
        // sibling variants match the same spot).
        var distinctOthers = new List<(int pos, int len, GpuModel model)>();
        foreach (var g in others.GroupBy(o => o.model.Id).Select(gr => gr.OrderBy(o => o.pos).First()))
        {
            // v2.1 fix (pick-list leak): STRICT text overlap - the old +/-2 slop merged
            // "RTX 3060 3080 3070" into one big blob because the mentions sit 1 space
            // apart, so every other model was dropped as an "overlapping sibling" and
            // the pick-list never fired. Mentions must share actual characters to count
            // as one reference ("3080" inside "3080 Ti"); a space between them is TWO
            // references, which is the whole point of this gate.
            if (g.pos < first.pos + first.len && g.pos + g.len > first.pos)
                continue;                                   // overlaps the target's match
            if (ModelFamily(g.model) == ModelFamily(target))
                continue;                                   // sibling variant of the same card (RX 570 vs RX 570 8GB)
            distinctOthers.Add(g);
        }

        // 2+ DIFFERENT model FAMILIES = pick-list / keyword spam ("3060 3070 3080 3090",
        // "Mac Pro ... 6600 6800"). Sibling variants of one number ("GTX 1060 3GB")
        // are one family and never count as spam.
        var otherFamilies = distinctOthers.Select(o => ModelFamily(o.model)).Distinct().ToList();
        if (otherFamilies.Count >= 2)
            return ($"pick-list of {otherFamilies.Count + 1} models", null);

        string? flagModel = null;
        foreach (var other in distinctOthers)
        {
            if (other.pos < first.pos)
            {
                // Different model mentioned first. Allowed when a skip/compare transition precedes it
                // ("not 3070", "vs 3070", "upgraded from 3070", "better than a 3070").
                var start = Math.Max(0, other.pos - 32);
                var before = title[start..other.pos];
                if (SkipTransitionRx.IsMatch(before) || CompareTransitionRx.IsMatch(before)) continue;
                return ($"title leads with {other.model.Name}", null);
            }

            // Other model mentioned AFTER ours: bundle when joined, ignored after a skip
            // transition ("upgraded from my 3070"), flagged after a compare transition
            // ("vs 1660 Super") or in a neutral context (comparison leftovers).
            var startBefore = Math.Max(0, other.pos - 32);
            var beforeOther = title[startBefore..other.pos];
            if (SkipTransitionRx.IsMatch(beforeOther)) continue;
            var isCompare = CompareTransitionRx.IsMatch(beforeOther);
            var between = title[(first.pos + first.len)..other.pos].ToLowerInvariant();
            if (!isCompare &&
                Regex.IsMatch(between, @"(\+|&|,|/|\band\b|\bwith\b|\bplus\b|\bbundle\b|\bcombo\b|\blot\b|\bpair\b|\bchoose\b|\bor\b)"))
                return ($"bundle with {other.model.Name}", null);
            flagModel ??= other.model.Name;
        }
        return (null, flagModel);
    }

    /// <summary>"for ... RTX 3080" immediately before the model token = almost always an accessory.</summary>
    private static bool LooksLikeAccessoryForModel(GpuModel model, string title)
    {
        var rx = model.IncludeRegex?.FirstOrDefault();
        if (rx == null) return false;
        var m = rx.Match(title);
        if (!m.Success) return false;
        var start = Math.Max(0, m.Index - 34);
        var before = title[start..m.Index];
        return Regex.IsMatch(before, @"\bfor\s+((?!sale\b|trade\b|cheap\b|free\b|shipping\b|auction\b|parts\b|repair\b)\w+[ ,-]*){0,3}$", RxOpts);
    }
}
