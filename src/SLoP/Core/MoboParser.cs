using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SLoP.Core;

/// <summary>Motherboard attributes parsed from a listing title (v2.0).</summary>
public sealed class MoboParse
{
    /// <summary>Socket confirmed by a chipset or socket token ("Z690", "AM4", "X99").</summary>
    public string Socket = "";
    public bool SocketAmbiguous;
    /// <summary>ATX / MicroATX / MiniITX / EATX, "" = unstated.</summary>
    public string FormFactor = "";
    /// <summary>Title explicitly says the I/O shield is missing.</summary>
    public bool ShieldMissing;
    /// <summary>OEM proprietary board (Dell/HP/Lenovo machine board, laptop/AIO).</summary>
    public bool OemOrLaptop;
    /// <summary>CPU/RAM/GPU combo bundles - price can't be attributed to the board.</summary>
    public bool ComboBundle;
    /// <summary>v7.9: the title names a CPU after "replacement for" ("Replacement
    /// for E5 2660v2") - the board may be sold as a board + CPU set. The title does
    /// not prove a bundle, so this is a review flag, not a reject.</summary>
    public bool ComboSuspect;
    /// <summary>v7.9: a server blade / appliance board ("Cisco UCS B200 M5 Blade").</summary>
    public bool ServerBlade;
    /// <summary>Accessory products (shield only, brackets, cables, CMOS battery).</summary>
    public bool AccessoryProduct;
    /// <summary>v6.3: number of DIMM slots when the title states it ("4x DDR4",
    /// "4 DIMM", "dual channel"). 0 = unstated. The wizard uses it to keep a
    /// 4-stick kit off a 2-slot board.</summary>
    public int RamSlots;
}

public static partial class MoboParser
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    /// <summary>Socket identity tokens per tracked socket: chipsets are unique to a
    /// socket, so a "Z690" or "B550" token pins the socket without any LGA wording.
    /// v4.0: LGA 1151 splits into its two generations - 100/200-series chipsets
    /// (H110/B150/H170/Z170/B250/H270/Z270, Xeon C232/C236) are v1 (6th/7th gen),
    /// 300-series (H310/B360/B365/H370/Z370/Z390, Xeon C242/C246) are v2 (8th/9th
    /// gen). The bare "1151" token is deliberately in NEITHER set: a title that
    /// names no chipset cannot have its generation attributed, so it is rejected
    /// rather than guessed onto either series' price history (filter doctrine:
    /// ambiguity routes to rejection, never to a wrong series). Note the C246
    /// correction: C246 is a Coffee Lake Xeon E chipset (LGA 1151 v2) - it was
    /// previously (wrongly) listed under LGA 3647. The same sweep added digit
    /// boundaries to the short 1155/1150 tokens (h61/h67/h77/h81/b85): they
    /// were matching INSIDE longer 1700/1851/AM5 chipset names (H610M, H670,
    /// H770, H810, B850), making every such board "ambiguous" and rejected.</summary>
    public static readonly (string socket, string tokens)[] SocketTokens =
    {
        ("LGA 1155",  @"h61(?!\d)|h67(?!\d)|p67|z68|b75|h77(?!\d)|z77|q67|\b1155\b|c202|c204"),
        ("LGA 1150",  @"h81(?!\d)|b85(?!\d)|h87|z87|h97|z97|\b1150\b"),
        ("LGA 1151 v1", @"h110|b150|h170|z170|q170|q150|b250|h270|z270|q270|q250|c232|c236|e3-?12\d0\s*v[56]"),
        ("LGA 1151 v2", @"h310c?|b360|b365|h370|z370|z390|q370|c242|c246"),
        ("LGA 1200",  @"h410|b460|h470|z490|b560|h510|z590|w480|(?<![Ee]3-)\b1200\b"),
        ("LGA 1700",  @"h610|b660|h670|z690|b760|h770|z790|w680|w790|\b1700\b"),
        ("LGA 1851",  @"z890|b860|h810|w880|q870|\b1851\b"),
        ("LGA 2011",  @"x79(?!-?3)|\b2011\b(?!-?\s?3)"),
        ("LGA 2011-3", @"x99|c612|2011-?3|2011\s+v[34]"),
        ("LGA 3647",  @"c621|c622|c422|\b3647\b"),
        ("AM4",       @"\bam4\b|a320|b350|x370|b450|x470|a520|b550|x570(?![^a-z])"),
        ("AM5",       @"\bam5\b|a620|b650|x670|b850|x870"),
        ("sTR4",      @"x399|\btr4\b"),
    };

    private static readonly Regex AtxRx = new(@"(?<![\w-])(?:m[\s-]?atx|micro[\s-]?atx|atx)(?![\w-])", O);
    private static readonly Regex ItxRx = new(@"(?:mini[\s-]?)?itx|[\s-]itx\b", O);
    private static readonly Regex EatxRx = new(@"e[\s-]?atx|extended[\s-]?atx", O);
    private static readonly Regex ShieldMissingRx = new(
        @"\bno\s+i\s*[/]?\s*o\s*[/]?\s*shield\b|\bio\s+shield\b[^.]{0,20}(?:missing|not included|excluded)|\bmissing\s+io|shield\s+not\s+included|\bno\s+shield\b|\bno\s+back\s?plate\b", O);
    private static readonly Regex ShieldIncludedRx = new(
        @"\bio\s+shield\b[^.]{0,24}(?<!not\s)(?:included|yes)|with\s+io\s+shield|\bio\s+shield\s+(?<!not\s)included", O);
    /// <summary>v2.1 (database replay): OEM/proprietary board tokens - ThinkServer system
    /// pulls, Shuttle XPC barebones boards, Oracle server system boards.</summary>
    private static readonly Regex OemRx = new(
        @"\bdell\b|\bhp\b|\bhpe\b|proliant|poweredge|\blenovo\b|\bacer\b|\bemachines\b|optiplex|prodesk|elitedesk|thinkcentre|thinkstation|thinkserver|thinksystem|precision\s+(?:t|3[0-9]|5[0-9]|7[0-9])|pavilion|inspiron|vostro|ideacentre|\blaptop\b|\bnotebook\b|chrome ?book|all[- ]in[- ]?one|\baio\b|mac ?book|imac|mac ?mini|proprietary|\bsff\b|\busff\b|micro[\s-]?(?:pc|form)|\bxpc\b|\bshuttle\b|oracle\s+x\d", O);
    /// <summary>v2.1: combos joined by component NAME as well as the literal words -
    /// "+ Celeron G1820", "with Intel Xeon E5-2687V2", "w/ CPU i3-2100" all reached
    /// the clean list because the old pattern only knew the words cpu/ram/psu.
    /// "supports/compatible ..." phrasing after the CPU name is compatibility talk,
    /// not a bundle, and stays allowed.</summary>
    private static readonly Regex ComboRx = new(
        @"motherboard\s*(?:\+|and|with|w/|&)\s*(?:cpu|ram|memory|gpu|psu|cooler|intel|amd|xeon|ryzen|celeron|pentium|i[3579][- ]?\d)" +
        @"|(?:cpu|ram|memory|gpu|psu)\s*(?:\+|and|with)\s*(?:motherboard|board)" +
        @"|\b(?:with|w/|\+)\s+(?:intel\s+|amd\s+)?(?:xeon|ryzen|celeron|pentium|epyc)\b(?!\s+(?:support|compatib|readiness))" +
        @"|\b(?:with|w/|\+)\s+(?:intel\s+|amd\s+)?i[3579][- ]\d{3,4}[a-z]?\b" +
        @"|\bbundle\b|\bcombo\b|\btested bundle\b|complete\s+build|ready\s+to\s+go\s+build" +
        // v7.9: the store "sets" and pick-lists ("Motherboard Set With LGA2011 Combos
        // Xeon E5 2689 CPU", "Optional Xeon E5 2650 V2 CPU", "Kit Set") and the
        // "With For LGA2011 E5 2670V2 CPU" shape. "supports / compatible with <CPU>"
        // stays compatibility talk - only the words that say what is SOLD match.
        @"|\bcombos?\b|\bkit\s*sets?\b|\bsets?\s+with\b|\boptional\s+(?:xeon|intel|amd|e[35]-?\d|i[3579]-?\d|ryzen)" +
        @"|\b(?:with|w/|\+|&|includes?|comes\s+with)\s+(?:for\s+)?(?:(?:lga|socket)\s*-?\s*\d{3,4}\s+)?(?:an?\s+)?(?:intel\s+|amd\s+)?(?:xeon\s+|core\s+)?(?:e[35]-?\s?\d{3,4}(?:\s*v[1-5])?|i[3579]-?\d{3,4}[a-z]?|ryzen\s+\d\s?\d{4}[a-z]{0,2})\b", O);
    /// <summary>v7.9: "Replacement for &lt;CPU model&gt;" names a CPU next to the board -
    /// a possible board + CPU set. Flagged, never rejected.</summary>
    private static readonly Regex ComboSuspectRx = new(@"\breplacement\s+for\s+(?:xeon\s+|intel\s+|amd\s+)?e[35]-?\s?\d{3,4}", O);
    /// <summary>v7.9: server blades and appliance boards ("Cisco UCS B200 M5 Blade",
    /// "BladeSystem", "PowerEdge M620") - the price is a blade, not a tower board.</summary>
    private static readonly Regex ServerBladeRx = new(@"\bblade\b|\bucs\b|\bappliance\b|bladesystem|bladecenter|poweredge\s+m\d|proliant\s+bl", O);
    private static readonly Regex AccessoryRx = new(
        @"\bio\s+shield\s+only\b|shield\s+only|replacement\s+(?:io\s+)?shield|back\s?plate\s+only|\bcables?\b|standoffs?|mounting\s+kit|screw\s+kit|heat ?sink\s+kit|\bbattery\b|cmos\s+battery|brace|front\s+panel|q-?connector|replacement\s+(?:bracket|plate)", O);
    /// <summary>v6.3: DIMM-slot counts - "4x DDR4", "4 DIMM", "4 memory slots",
    /// "dual channel" (2), "quad channel" (4). The digit is anchored to a
    /// memory word so "4x SATA" or "4 USB" can never read as RAM slots.</summary>
    private static readonly Regex[] RamSlotsRx =
    {
        new(@"(?<!\d)([2468])\s*(?:x\s*)?(?:dimm|ddr[2345]\b|memory\s+slots?|ram\s+slots?)", O),
        new(@"(?<!\d)([2468])\s*(?:memory|ram)\s+slots?", O),
        // v7.2: the reverse order ("DDR4 4 x DIMM", "DDR4 4x", "memory slots: 4")
        // and the hyphenated "4-DIMM" form the owner's board titles used. The
        // digit stays anchored to a memory word, so "4x PCIe" can never read as RAM.
        new(@"ddr[2345]\s*[x×*]?\s*([2468])\s*(?:dimm|slot|x\b)", O),
        new(@"ddr[2345]\s+(?:dimm\s*)?[x×*]\s*([2468])\b", O),
        new(@"memory\s+slots?\s*[:x×]?\s*([2468])\b", O),
        new(@"(?<!\d)([2468])\s*[-\s]?dimm\b", O),
        new(@"\bdual\s+channel\b", O),
        new(@"\b(?:triple|quad)\s+channel\b", O),
    };

    public static MoboParse Parse(string title)
    {
        var p = new MoboParse();
        var t = (title ?? "").Trim();

        var sockets = new HashSet<string>();
        foreach (var (socket, tokens) in SocketTokens)
            if (Regex.IsMatch(t, tokens, O)) sockets.Add(socket);
        // Socket tokens can legitimately co-occur (a Z690 board listing "supports
        // LGA 1700" and mentions AM4 nowhere) - but 2011 vs 2011-3 overlap by the
        // bare "2011" token, so prefer the more specific 2011-3 there.
        if (sockets.Contains("LGA 2011") && sockets.Contains("LGA 2011-3"))
            sockets.Remove("LGA 2011");
        if (sockets.Count == 1) p.Socket = sockets.First();
        else if (sockets.Count > 1) p.SocketAmbiguous = true;

        // Form factor (ITX first - "mini-ITX" contains "ITX"; EATX before ATX).
        if (EatxRx.IsMatch(t)) p.FormFactor = "EATX";
        else if (ItxRx.IsMatch(t)) p.FormFactor = "MiniITX";
        else if (AtxRx.IsMatch(t)) p.FormFactor = AtxRx.Match(t).Value.ToLowerInvariant().Contains("m") ? "MicroATX" : "ATX";

        p.ShieldMissing = ShieldMissingRx.IsMatch(t) && !ShieldIncludedRx.IsMatch(t);
        p.OemOrLaptop = OemRx.IsMatch(t);
        p.ComboBundle = ComboRx.IsMatch(t);
        p.ComboSuspect = ComboSuspectRx.IsMatch(t);
        p.ServerBlade = ServerBladeRx.IsMatch(t);
        p.AccessoryProduct = AccessoryRx.IsMatch(t);
        // v6.3: DIMM slot count. Explicit count first; channel wording is the
        // fallback (dual = 2, triple/quad = 3/4). Never guess from "4x PCIe".
        // v7.2: every digit form is tried before the channel fallback, so a
        // "4-DIMM" or "DDR4 4x" board is not misread as "dual channel" just
        // because the older patterns missed it.
        Match? slotMatch = null;
        for (var i = 0; i < RamSlotsRx.Length - 2 && slotMatch == null; i++)
        {
            var m = RamSlotsRx[i].Match(t);
            if (m.Success) slotMatch = m;
        }
        if (slotMatch != null && int.TryParse(slotMatch.Groups[1].Value, out var slots) && slots is >= 2 and <= 8)
            p.RamSlots = slots;
        else if (RamSlotsRx[6].IsMatch(t)) p.RamSlots = 2;
        else if (RamSlotsRx[7].IsMatch(t)) p.RamSlots = t.Contains("triple", StringComparison.OrdinalIgnoreCase) ? 3 : 4;
        return p;
    }
}
