using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SLoP.Core.Scraping;

/// <summary>
/// v7.5: maps one scraped web-store listing onto the tracked <see cref="PartSeries"/>
/// it belongs to, or rejects it.
///
/// The mapper is CATEGORY-DRIVEN. A search already fixes the product family
/// ("fan", "thermal-paste", "case"), so a listing only has to prove that it IS
/// the product and name its variant: a fan's size and lighting, a paste's
/// conductivity in W/mK, a case's side panel and board size. That is more
/// reliable than guessing the family from the title, which is what v7.4 did.
///
/// The eBay pipeline's <see cref="PartListingFilter"/> is deliberately not used
/// here: its gates (used-condition ids, eBay category names, seller feedback,
/// market-median suspicion) describe eBay listings, not a store's new-goods
/// shelf. The same title parsers do the attribute work, and the specification
/// scraped from the product page (Newegg) or the card's variant chips
/// (AliExpress) decides what a title leaves unsaid - which is what keeps glass
/// cases and sheet-metal cases apart.
/// </summary>
public static class SeriesMapper
{
    /// <summary>Tracked categories a search can be filed under.</summary>
    public const string Case = "case";
    public const string Monitor = "monitor";
    public const string Motherboard = "motherboard";
    public const string Cooler = "cooler";
    public const string Fan = "fan";
    public const string Wifi = "wifi";
    public const string ArgbController = "argb-controller";
    public const string ThermalPaste = "thermal-paste";
    public const string ZipTies = "zip-ties";
    public const string CableExtension = "cable-ext";
    public const string RamHeatsink = "ram-heatsink";
    /// <summary>v7.6: the catalog kinds the stores are searched for per series.</summary>
    public const string Psu = "psu";
    public const string Charger = "charger";
    public const string Drive = "drive";
    public const string Ram = "ram";
    /// <summary>GPUs are never read from a web store: the owner's rule is that
    /// AliExpress must not be scanned for GPUs or storage.</summary>
    public const string Gpu = "gpu";

    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    // ---- lighting ----
    private static readonly Regex ArgbRx = new(@"\bargb\b|\bar-?gb\b|\ba[-\s]?rgb\b|\baddressable\b|\bdigital\s*rgb\b|\bdrgb\b", O);
    private static readonly Regex RgbRx = new(@"(?<![\w-])rgb\b|\bled\b", O);
    private static readonly Regex NonLitRx = new(
        @"\bno\s+rgb\b|\bnon[-\s]?rgb\b|\bwithout\s+(?:rgb|ar-?gb|argb|lighting|lights|led)\b" +
        @"|\bno\s+light(?:s|ing)?\b|\bno\s+led\b|\bfixed\s+color\b|\bnon[-\s]?illuminated\b|\bunlit\b", O);
    private static readonly Regex DrgbPinsRx = new(
        @"\b5\s*v\b[^.;|]{0,14}\b3\s*-?\s*pin\b|\b3\s*-?\s*pin\b[^.;|]{0,14}\b5\s*v\b", O);

    // ---- shared reject / review wording ----
    private static readonly Regex AsIsRx = new(
        @"\bfor\s+parts\b|\bparts\s+only\b|\bbroken\b|\bnot\s+working\b|\bdoesn'?t\s+work\b|\bno\s+power\b|\bcracked\s+(?:screen|glass)\b", O);
    private static readonly Regex ReviewRx = new(@"\bas[-\s]?is\b|\buntested\b|\bsalvage\b|\bfor\s+repair\b", O);

    // ---- thermal paste ----
    private static readonly Regex LiquidMetalRx = new(@"\bliquid\s+metal\b|\bconductonaut\b", O);
    private static readonly Regex WmkRx = new(@"(?<![\d.])(\d{1,3}(?:[.,]\d{1,2})?)\s*w(?:att)?s?\s*(?:/|per)\s*m[^\w]{0,3}k", O);
    private static readonly Regex WmkLooseRx = new(@"(?<![\d.])(\d{1,3}(?:[.,]\d{1,2})?)\s*w(?:att)?s?\s+(?:of\s+)?thermal\s+conductivity", O);
    private static readonly Regex PasteWordRx = new(
        @"\bthermal\s+(?:paste|grease|compound|silicone|putty|gel)\b|\bheat\s*sink\s+paste\b" +
        @"|\bconductive\s+(?:paste|grease)\b|\bsilicone\s+(?:grease|paste|compound)\b|\bptm\s?7950\b|\bphase[-\s]change\b", O);
    private static readonly Regex PasteCoreRx = new(@"\bpaste\b|\bgrease\b|\bcompound\b|\bptm\s?7950\b|\bphase[-\s]change\b", O);
    private static readonly Regex PastePadRx = new(@"\bthermal\s+(?:pads?|tape|film|sheets?|stickers?)\b", O);
    private static readonly Regex PasteToolOnlyRx = new(@"\btools?\s+only\b|\bkit\s+of\s+tools\b|\bthermal\s+glue\b(?![^|]*\b(?:paste|grease|compound)\b)", O);
    private static readonly Regex PasteSizeRx = new(@"(?<![\w.])(?:\d+(?:\.\d+)?\s*[/,]\s*){0,6}(\d+(?:\.\d+)?)\s*(?:g|gram|grams|ml|cc)\b", O);

    // ---- pack counts, sizes ----
    private static readonly Regex CountWordRx = new(@"(?<![\d.])(\d+)\s*-?\s*(?:pack\b|pcs\b|pieces?\b)", O);
    private static readonly Regex TimesCountRx = new(@"(?<![\w.])(\d+)\s*(?:x|×)\s*(?:fans?|pcs?|pack)\b", O);
    // Case-sensitive on purpose: "3x" is a count, the "X" of "X79" is a chipset.
    private static readonly Regex XCountRx = new(@"(?<![\w.])x\s*(\d{1,2})\b(?![.\d]|\s*(?:mm|cm|pin|v\b|pack|pcs|in\b))");
    private static readonly Regex InOneRx = new(@"(?<![\d.])(\d+)\s*-?\s*in\s*-?\s*1\b", O);
    private static readonly Regex FanSizeRx = new(
        @"(?<![\d.])(140|120)\s*mm\b|(?<![\d.])(14|12)\s*cm\b|(?<![\d.])(140|120)\s*[x×]\s*(?:120|140)\s*[x×]\s*\d{1,2}(?:\.\d+)?\s*mm\b", O);
    private static readonly Regex LengthRx = new(@"(?<![\d.])(\d+(?:\.\d+)?)\s*(mm|cm|inch|in\b)", O);

    // ---- fans ----
    private static readonly Regex FanWordRx = new(@"\bfans?\b", O);
    private static readonly Regex FanIsCaseRx = new(
        @"\b(?:pc\s+)?cases?\b(?![^,.;|]{0,30}\bfans?\b)|\btowers?\b(?![^,.;|]{0,20}\bfans?\b)|\bchassis\b(?![^,.;|]{0,20}\bfans?\b)" +
        @"|\bcases?\b[^,.;|]{0,20}\bwith\b\s*(?:\d+\s+)?fans?\b|\b(?:pre-?installed|included)\s+fans?\b", O);
    private static readonly Regex FanIsCoolerRx = new(
        @"\bcpu\s+(?:air\s+)?coolers?\b|\bair\s+coolers?\b|\btower\s+coolers?\b|\bheat\s?pipes?\b|\bheatsinks?\b" +
        @"|\bfor\s+(?:intel|amd)\b|\blga\s*[- ]?\d{3,4}\b|\bsocket\s+(?:am|fm|g|lga)\b|\bclosed\s+loop\b", O);
    private static readonly Regex FanIsCaseFanRx = new(@"\bcase\s+fans?\b|\bchassis\s+fans?\b|\bcomputer\s+case\b|\bradiator\s+fans?\b", O);
    /// "CPU Air Cooler ... Radiator Fan": a cooler that calls its own fan a fan.
    private static readonly Regex CpuCoolerRx = new(@"\bcpu\s+(?:air\s+)?coolers?\b(?!\s+fans?\b)|\btower\s+coolers?\b", O);
    private static readonly Regex FanAccessoryRx = new(
        @"\bgrill[es]?\b|\bgrille\b|\bfilters?\b|\bbrackets?\b|\bscrews?\b|\bclips?\b|\bcables?\b|\badapters?\b|\bhubs?\b" +
        @"|\bsplitters?\b|\bcontrollers?\b|\bstands?\b|\bmounts?\b|\bgaskets?\b|\bshrouds?\b|\bpads?\b|\bframes?\b|\bextenders?\b", O);
    private static readonly Regex FanKitRx = new(@"\d+\s*-?\s*(?:pack\b|pcs\b|pieces?\b)|\d+\s*(?:x|×)\s*fans?\b|\bfan\s+(?:kit|pack)s?\b", O);
    private static readonly Regex FanJunkRx = new(
        @"\baio\b|all[-\s]in[-\s]one|\bliquid\s+cooler\b|\blaptops?\b|\bnotebooks?\b|\bblowers?\b|\bserver\b|\bthermal\b" +
        @"|\bgpus?\b|\bgraphics\s+cards?\b|\bvideo\s+cards?\b|\bpower\s+suppl(?:y|ies)\b|\bhard\s+drives?\b|\bhdds?\b|\bssds?\b" +
        @"|\bram\b|\bmemory\b|\bconsole\b|\bps[45]\b|\bxbox\b|\bbtc\b|\bmining\b|\bindustrial\b|\bworkstation\b|\bcabinet\b" +
        @"|\b(?:110|120|220|230|240)\s*v\b|\bac\s+volt|\busb\b|\blight\s+panels?\b|\bair\s+panels?\b|\bpcie\b|\bpci-e\b", O);
    private static readonly Regex PwmRx = new(@"\bpwm\b|\b4\s*-?\s*pin\b", O);

    // ---- wi-fi ----
    private static readonly Regex WifiWordRx = new(@"\bwi-?fi\b|\bwifi\b|\bwireless\b|\b802\.11\b|\bwlan\b", O);
    private static readonly Regex WifiJunkRx = new(
        @"\brouters?\b|\brepeaters?\b|\brange\s+extenders?\b|\bmesh\b|\bhotspots?\b|\baccess\s+points?\b|\brj45\b" +
        @"|\bethernet\b|\blan\s+card\b|\bsim\s+card\b|\b4g\s+lte\b|\bmodule\s+for\s+raspberry\b|\bantennas?\b(?![^|]*\b(?:adapter|card|dongle|receiver)\b)", O);
    private static readonly Regex PcieRx = new(@"\bpci-?e\b|\bpcie\b|\bpci\s+express\b", O);
    private static readonly Regex ModuleRx = new(
        @"\bm\.2\b|\bngff\b|\bmini\s*pci-?e\b|\bhalf\s*mini\b|\bhmw\b|\ba/e\s*key\b|\bkey\s+[ae]\b|\bcnvio\b|\bcnvi\b", O);
    private static readonly Regex LaptopRx = new(@"\blaptops?\b|\bnotebooks?\b", O);
    private static readonly Regex UsbRx = new(@"\busb\s*\d?(?:\.\d)?\b|\busb\s*type-?c\b", O);
    private static readonly Regex WifiStandardRx = new(@"\bwi-?fi\s*(7|6e|6|5)\b|\b802\.11\s*(be|ax|ac|n)\b", O);
    private static readonly Regex MbpsRx = new(@"(?<![\d.])(\d{2,5})\s*mbps\b", O);

    // ---- ARGB controllers with a remote ----
    private static readonly Regex ControllerRx = new(
        @"\bcontrollers?\b|\bcontrol\s*hubs?\b|\bcontrol\s*box\b|\b(?:argb|rgb|fan|light(?:ing)?)\s*hubs?\b", O);
    /// A case or a cooler that only mentions somebody's "remote control".
    private static readonly Regex CaseOrCoolerRx = new(@"\b(?:pc\s+)?cases?\b|\bcoolers?\b", O);
    private static readonly Regex ControllerWordRx = new(@"\bcontrollers?\b", O);
    private static readonly Regex RemoteRx = new(@"\bremotes?\b", O);
    private static readonly Regex ControllerJunkRx = new(
        @"\bstrips?\b|\btape\b|\blight\s*bars?\b|\bbulbs?\b|\blamps?\b|\bmotherboards?\b" +
        @"|\bneon\b|\brope\b|\bxbox\b|\bplaystation\b|\bdrone\b|\b(?:110|220)\s*v\b|\bzigbee\b|\bz-?wave\b|\btuya\b|\balexa\b" +
        @"|\bgoogle\s+home\b|\bwifi\s+led\b|\bws281\d\b|\bpixels?\b|\bfan\s+(?:pack|kit)s?\b|\bfans?\b[^|]*\b\d+\s*(?:pack|pcs)\b" +
        @"|\b(?:includes?|with)\s+(?:\d+\s+)?fans?\b", O);
    private static readonly Regex PortsRx = new(@"\b(\d{1,2})\s*-?\s*ports?\b|\b1\s*to\s*(\d{1,2})\b", O);

    // ---- zip ties ----
    private static readonly Regex ZipTieRx = new(
        @"\bzip\s*-?\s*ties?\b|\bcable\s*-?\s*ties?\b|\bnylon\s+(?:cable\s+)?ties?\b|\btie\s+wraps?\b|\bcable\s+(?:zip\s+)?wraps?\b", O);
    private static readonly Regex ZipTieJunkRx = new(
        @"\bclips?\b|\bpush\s*mount\b|\bmount(?:ing|ed)?\b|\bbases?\b|\bbuckles?\b|\bholders?\b|\bguns?\b|\btensioners?\b" +
        @"|\bcutters?\b|\btools?\b|\badhesive\b|\blabels?\b|\btags?\b|\bmarkers?\b|\bhook\s*(?:&|and)?\s*loop\b|\bvelcro\b" +
        @"|\bnon[-\s]?slip\b|\bwire\s+harness\b|\bcar\s+interior\b|\bcable\s+(?:clips|clamps?|organizers?)\b", O);

    // ---- PSU cable extensions ----
    private static readonly Regex ExtensionRx = new(@"\bextensions?\b", O);
    private static readonly Regex CablePsuRx = new(
        @"\b24\s*-?\s*pin\b|\beps\b|\bpci-?e\b|\b6\s*\+\s*2|\b4\s*\+\s*4|\b8\s*-?\s*pin\b|\b12vhpwr\b|\b12v-?2x6\b" +
        @"|\b16\s*-?\s*pin\b|\b12\s*\+\s*4|\batx\b|\bpsu\b|\bpower\s+suppl(?:y|ies)\b|\bmotherboard\s+(?:power|cable)" +
        @"|\bcpu\s+(?:8|4)|\bsleeved\b|\bbraided\b|\b18\s*awg\b|\b16\s*awg\b", O);
    private static readonly Regex CableJunkRx = new(
        @"\busb\b|\bhdmi\b|\bdisplayport\b|\bsata\b|\brj45\b|\bethernet\b|\btype-?c\b|\blightning\b|\baudio\b|\bspeaker\b" +
        @"|\bextension\s+cords?\b|\bpower\s+strips?\b|\bdata\s+lines?\b|\bcharg(?:er|ing)\b|\bhifi\b", O);
    private static readonly Regex CableStripRx = new(@"\bstrips?\b|\blight\s*bars?\b|\bled\s*tape\b|\brope\b", O);
    private static readonly Regex ExtensionCableRx = new(@"extensions?\s+cables?|cable\s+extensions?|extension\s+kits?", O);
    private static readonly Regex CablePinsRx = new(@"\b(?:24|16|12|8|6|4)\s*-?\s*pin\b|\b12vhpwr\b|\b6\s*\+\s*2\b|\b4\s*\+\s*4\b|\b12\s*\+\s*4\b", O);

    // ---- RAM heatsinks ----
    private static readonly Regex RamWordRx = new(@"\bram\b|\bmemory\b|\bdimm\b|\bddr[2-5]\b", O);
    private static readonly Regex SinkWordRx = new(
        @"\bheat\s?sinks?\b|\bheatsinks?\b|\bcoolers?\b|\bradiators?\b|\bvests?\b|\barmor\b|\bspreaders?\b|\bheat\s*spreaders?\b", O);
    private static readonly Regex RamSinkJunkRx = new(
        @"\bm\.2\b|\bssd\b|\bnvme\b|\bgpus?\b|\bvram\b|\bcpu\s+coolers?\b|\bcpu\s+fans?\b|\blaptops?\b|\bnotebooks?\b" +
        @"|\bps5\b|\bxbox\b|\bplaystation\b|\braspe?berry\b|\bmos\b|\bic\b|\bpcb\b|\bchips?\b|\bwater\s*blocks?\b" +
        @"|\bwater\s*cool(?:ing|er)\b|\blight\s*strips?\b|\bcontrollers?\b|\bcase\s+fans?\b|\bpc\s+fans?\b|\bgraphics\b", O);
    private static readonly Regex SinkFanCountRx = new(@"\bdual\s+fans?\b|\b2\s* fans\b|\b(\d)\s* fans\b|\btriple\s+fans?\b|\b3\s* fans\b", O);

    // ---- cases ----
    private static readonly Regex CaseWordRx = new(@"\b(?:computer\s+|pc\s+|gaming\s+)?cases?\b|\bchassis\b|\btowers?\b", O);
    private static readonly Regex CaseSpecRx = new(
        @"side\s*panel|motherboard\s+compatib|compatib.*motherboard|drive\s*bay|expansion|radiator|gpu|form\s*factor" +
        @"|cpu\s+cooler|power\s+supply|fans?\b|psu|water\s*cool|max\s+(?:gpu|cpu)", O);
    private static readonly Regex CasePsuRx = new(
        @"\bincludes?\s+(?:a\s+)?(?:\d{3,4}w\s+)?psu\b|\bwith\s+(?:a\s+)?(?:\d{3,4}w\s+)?psu\b|\bpower\s+supply\s+(?:included|pre-?installed)\b" +
        @"|\bbarebones?\b|\bbare\s+bones?\b", O);
    private static readonly Regex EatxRx = new(@"\be[-\s]?atx\b|extended\s+atx|\beeb\b|\bceb\b|\bxl-?atx\b", O);
    private static readonly Regex SmallBoardRx = new(@"micro[-\s]?atx|\bmatx\b|\bμatx\b|mini[-\s]?itx|\bitx\b|\bhtpc\b", O);
    private static readonly Regex MatxRx = new(@"micro[-\s]?atx|\bmatx\b|\bμatx\b", O);
    private static readonly Regex ItxRx = new(@"mini[-\s]?itx|\bitx\b|\bhtpc\b", O);
    private static readonly Regex AtxRx = new(@"\batx\b", O);
    private static readonly Regex ThreeDigitMmRx = new(@"(?<![\d.])(\d{3})\s*mm\b", O);
    private static readonly Regex PanelSolidPhraseRx = new(@"^\s*(?:no|none)\b|\bno\s+(?:side\s+)?window\b|\bwithout\s+(?:a\s+)?(?:side\s+)?window\b|\bwindowless\b", O);
    private static readonly Regex PanelGlassRx = new(@"\byes\b|glass|acrylic|window|transparent|clear", O);
    private static readonly Regex PanelSolidRx = new(@"\bno\b|none|solid|steel|aluminum|aluminium|mesh|plastic", O);

    /// <summary>
    /// Maps a listing to a tracked series. <paramref name="category"/> is the
    /// tracked category its search was filed under (one of the constants above).
    /// <paramref name="reason"/> says why a listing was rejected.
    /// </summary>
    public static bool TryMap(ScrapedListing l, string category, out PartListing? part, out string reason)
    {
        part = null;
        reason = "";
        var title = l.Title?.Trim() ?? "";
        if (title.Length < 4) { reason = "no title"; return false; }
        if (l.Price <= 0) { reason = "no price"; return false; }
        if (!string.IsNullOrEmpty(l.Currency) && !l.Currency.Equals("USD", StringComparison.OrdinalIgnoreCase))
        { reason = "not USD"; return false; }
        var chips = l.Specs.TryGetValue("chips", out var c) ? c : "";
        PartListing? p;
        try
        {
            p = category switch
            {
                Case => MapCase(l, title, out reason),
                Monitor => MapMonitor(l, title, out reason),
                Motherboard => MapMobo(l, title, out reason),
                Cooler => MapCooler(l, title, out reason),
                Fan => MapFan(l, title, chips, out reason),
                Wifi => MapWifi(l, title, out reason),
                ArgbController => MapArgbController(l, title, chips, out reason),
                ThermalPaste => MapPaste(l, title, out reason),
                ZipTies => MapZipTies(l, title, out reason),
                CableExtension => MapCableExtension(l, title, chips, out reason),
                RamHeatsink => MapRamHeatsink(l, title, chips, out reason),
                Psu => MapPsu(l, title, out reason),
                Charger => MapCharger(l, title, out reason),
                Drive => MapDrive(l, title, out reason),
                Ram => MapRam(l, title, out reason),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            // One odd title must not end a whole store pass.
            reason = "mapper error on this title: " + ex.Message;
            return false;
        }
        if (p == null) return false;
        if (!Finish(p, l, title, out reason)) return false;
        part = p;
        return true;
    }

    /// <summary>Maps a listing to a tracked series, or null.</summary>
    public static PartListing? Map(ScrapedListing l, string category) =>
        TryMap(l, category, out var p, out _) ? p : null;

    // ------------------------------------------------------------------ cases

    /// <summary>
    /// A case belongs to a series by board size (ATX / mATX) and side panel
    /// (glass / no window). The product specification decides both when the
    /// title is silent - most store titles never say "tempered glass", so a
    /// title-only rule filed every case into the glass series and left the
    /// sheet-metal series empty (the owner's report).
    /// </summary>
    private static PartListing? MapCase(ScrapedListing l, string title, out string why)
    {
        why = "";
        var specs = l.Specs;
        var p = PartListingParser.ParseCase(title);
        if (p.NotCase) { why = "not a computer case (" + p.NotCaseMatch + ")"; return null; }
        if (p.Accessory) { why = "case accessory or not a case (" + p.AccessoryMatch + ")"; return null; }
        if (!CaseWordRx.IsMatch(title) && !specs.Keys.Any(k => CaseSpecRx.IsMatch(k)))
        { why = "not a computer case"; return null; }

        var side = ClassifySidePanel(title, specs);
        var form = CaseFormFactor(title, specs);
        // v7.6: a search is about one board size ("micro ATX case"). When the
        // listing itself says nothing, the search is what is known - the listing
        // is filed there and says so, instead of drifting into the ATX series.
        var formFromSearch = false;
        if (form.Length == 0 && l.Specs.TryGetValue("search_form", out var searchForm) && searchForm.Length > 0)
        {
            form = searchForm;
            formFromSearch = true;
        }
        if (form == "E-ATX") form = "ATX";           // tracked as a full-size ATX case
        var typeId = form switch { "mATX" => "matx", "ITX" => "itx", _ => "atx" };
        var series = PartsCatalog.Find(side == "solid" ? $"case-{typeId}-solid" : $"case-{typeId}");
        if (series == null) { why = "no case series"; return null; }

        var part = new PartListing
        {
            Candidate = ToCandidate(l), Series = series,
            BoardForm = form, Bays35 = p.Bays35, Bays25 = p.Bays25,
            Glass = side == "glass" || (side.Length == 0 && p.Glass), SidePanel = side,
            RadiatorMm = p.RadiatorMm, GpuLengthMm = p.GpuLengthMm, CpuCoolerHeightMm = p.CpuCoolerHeightMm,
            Fans = p.Fans, FanArgb = p.FanArgb,
        };

        // Specification values fill in what the title left out (v7.5).
        if (part.Bays35 < 0) part.Bays35 = SpecCount(specs, "3.5", 0, 20);
        if (part.Bays25 < 0) part.Bays25 = SpecCount(specs, "2.5", 0, 20);
        if (part.RadiatorMm == 0) part.RadiatorMm = SpecMm(specs, "radiator", 120, 480);
        if (part.GpuLengthMm == 0) part.GpuLengthMm = SpecMm(specs, "gpu", 150, 600);
        if (part.CpuCoolerHeightMm == 0) part.CpuCoolerHeightMm = SpecMm(specs, "cpu cooler", 80, 250);
        if (part.Fans < 0) part.Fans = SpecFanCount(specs);
        if (!part.FanArgb && part.Fans > 0) part.FanArgb = SpecFanLit(specs);
        if (form.Length == 0)
            part.FlagReason = "board size not stated - verify it fits your motherboard";
        else if (formFromSearch)
            part.FlagReason = "board size taken from the search - the listing does not state it";
        if (CasePsuRx.IsMatch(title) || specs.Any(kv => kv.Key.Contains("power supply", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(kv.Value, @"\bincluded\b|\byes\b|\d{3,4}\s*w\b", O)))
            part.FlagReason = Join(part.FlagReason, "includes a power supply (the build avoids a duplicate)");
        if (side.Length > 0) l.Specs["side_panel"] = side == "glass" ? "window" : "no window";
        if (form.Length > 0) l.Specs["board_fit"] = form;
        if (part.Fans >= 0) l.Specs["fans_included"] = part.Fans.ToString(CultureInfo.InvariantCulture);
        Put(l.Specs, "color", SpecContains(specs, "color") != "" ? SpecContains(specs, "color") : SpecContains(specs, "colour"));
        return part;
    }

    /// <summary>The side-panel class of a case: "glass" (a window), "solid"
    /// (sheet metal / no window) or "" (unstated - it then stays in the base
    /// series, as on the eBay side).</summary>
    public static string ClassifySidePanel(string title, IReadOnlyDictionary<string, string> specs)
    {
        var candidates = new[]
        {
            SpecContains(specs, "panel window", "side window"),
            SpecExact(specs, "side panel"),
            SpecContains(specs, "side panel"),
        };
        foreach (var v in candidates)
        {
            if (v.Length == 0) continue;
            if (PanelSolidPhraseRx.IsMatch(v)) return "solid";
            if (PanelGlassRx.IsMatch(v)) return "glass";
            if (PanelSolidRx.IsMatch(v)) return "solid";
        }
        return PartListingParser.ParseCase(title).SidePanel;
    }

    /// <summary>
    /// Which boards a case takes - E-ATX | ATX | mATX | ITX - from the
    /// specification ("Motherboard Compatibility: ATX, Micro-ATX, Mini-ITX" is
    /// an ATX case: the largest board wins) or the title. "" when unstated.
    /// </summary>
    public static string CaseFormFactor(string title, IReadOnlyDictionary<string, string> specs)
    {
        var ff = FormFactorOfBoards(SpecContains(specs, "motherboard compatib", "motherboard support", "compatible motherboard", "mb compatib", "board compatib"));
        if (ff.Length == 0) ff = FormFactorOfWords(SpecContains(specs, "form factor", "type", "tower"));
        return ff.Length > 0 ? ff : PartListingParser.ParseCase(title).FormFactor;
    }

    /// <summary>A board list ("Micro-ATX / ATX / Mini-ITX") to its largest board.</summary>
    public static string FormFactorOfBoards(string boards)
    {
        if (string.IsNullOrEmpty(boards)) return "";
        if (EatxRx.IsMatch(boards)) return "E-ATX";
        if (AtxRx.IsMatch(SmallBoardRx.Replace(boards, " "))) return "ATX";
        if (MatxRx.IsMatch(boards)) return "mATX";
        if (ItxRx.IsMatch(boards)) return "ITX";
        return "";
    }

    /// <summary>"Mid Tower" / "Mini Tower" / "Small Form Factor" wording.</summary>
    public static string FormFactorOfWords(string words)
    {
        if (string.IsNullOrEmpty(words)) return "";
        var ff = FormFactorOfBoards(words);
        if (ff.Length > 0) return ff;
        if (Regex.IsMatch(words, @"\b(?:full|mid)[- ]?tower\b", O)) return "ATX";
        if (Regex.IsMatch(words, @"\bmini[- ]?tower\b|\bsmall\s+form\b|\bsff\b|\bmicro[- ]?tower\b|\bdesktop\b|\bconsole\b", O)) return "mATX";
        return "";
    }

    private static int SpecMm(IReadOnlyDictionary<string, string> specs, string needle, int min, int max)
    {
        var best = 0;
        foreach (var (k, v) in specs)
        {
            if (!k.Contains(needle, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(v)) continue;
            foreach (Match m in ThreeDigitMmRx.Matches(v))
                if (int.TryParse(m.Groups[1].Value, out var mm) && mm >= min && mm <= max && mm > best) best = mm;
        }
        return best;
    }

    private static int SpecCount(IReadOnlyDictionary<string, string> specs, string needle, int min, int max)
    {
        foreach (var (k, v) in specs)
        {
            if (!k.Contains(needle, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(v)) continue;
            var m = Regex.Match(v, @"(?<![\d.])(\d+)\b");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var n) && n >= min && n <= max) return n;
        }
        return -1;
    }

    /// <summary>Included fans from "Number of Fans: 3" / "Fans: 2 x 140mm + 1 x 120mm".</summary>
    private static int SpecFanCount(IReadOnlyDictionary<string, string> specs)
    {
        foreach (var (k, v) in specs)
        {
            if (!k.Contains("fan", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(k, @"support|size|slot|controller|hub|light|speed|rpm|max", O) || string.IsNullOrEmpty(v)) continue;
            var x = Regex.Matches(v, @"(?<![\d.])(\d+)\s*(?:x|×)\s*\d", O);
            if (x.Count > 1)
            {
                var sum = 0;
                foreach (Match m in x) sum += int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (sum is > 0 and <= 16) return sum;
            }
            var first = Regex.Match(v, @"(?<![\d.])(\d+)\b");
            if (first.Success && int.TryParse(first.Groups[1].Value, out var n) && n is >= 0 and <= 16) return n;
        }
        return -1;
    }

    private static bool SpecFanLit(IReadOnlyDictionary<string, string> specs)
    {
        foreach (var (k, v) in specs)
            if (k.Contains("fan", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(v, @"argb|\brgb\b|\bled\b|light", O)) return true;
        return false;
    }

    // ---------------------------------------------------------------- monitors

    /// <summary>
    /// What a store search for a monitor returns that is not a desktop PC
    /// monitor (live AliExpress and Newegg results, v7.6): televisions, the
    /// small camera / field / director screens sold as "4K monitor", bare LCD
    /// panels for repair, industrial open-frame and touch panels, Android
    /// tablets and signage, drawing tablet screens, portable monitors.
    /// </summary>
    private static readonly Regex MonitorNotMonitorRx = new(
        @"\btvs?\b|\btelevision\b|\bdvd\b|\bportable\b|\bhandheld\b" +
        @"|\btouch\s*-?\s*screen\b|\btouch\s*monitor\b|\bcapacitive\s+(?:touch|panel)|\bresistive\s+touch|\bpcap\b|\b10[-\s]?point\s+touch\b" +
        @"|\bindustrial\b|\bopen\s*-?\s*frame\b|\bpanel\s+mount\b|\bembedded\s+(?:panel|mount|installation)|\bmetal\s+shell\b" +
        @"|\bandroid\b|\btablet\b|\ball[-\s]in[-\s]one\b|\brk\d{4}\b|\bsmart\s*(?:screen|display)\b|\bwindows\b" +
        @"|\bcctv\b|\bsecurity\s+(?:monitor|display|camera)|\bbaby\s+monitor\b|\bcar\s+(?:monitor|display)\b|\bbackup\s+camera\b" +
        @"|\braspberry\s*pi\b|\bmicroscope\b|\bendoscope\b|\belectronic\s+whiteboard\b|\bwhiteboard\b|\binteractive\b" +
        @"|\bsignage\b|\badvertising\s+(?:machine|display|screen|player)\b|\bkiosk\b|\bdigital\s+(?:calendar|signage|photo\s*frame|picture\s*frame)\b" +
        @"|\bphoto\s+frame\b|\bfield\s+monitor\b|\bcamera\s+(?:field\s+)?monitor\b|\bdirector\s+monitor\b|\bbroadcast\b|\bsdi\b" +
        @"|\bdrawing\s+tablet\b|\bpen\s+display\b|\bgraphics\s+tablet\b|\bdigitizer\b|\bhuion\b|\bxp[\s-]?pen\b|\bwacom\b|\bkamvas\b" +
        @"|\blcd\s+screen\s+model\b|\blcd\s+panel\b|\breplacement\s+(?:screen|panel|display)\b|\bfor\s+repair\b|\breplacement\s+part" +
        @"|\bbare\s+panel\b|\bdriver\s+board\b|\blogic\s+board\b|\bpcb\b|\bcontroller\s+board\b|\bmedical\b|\bnursing\b|\bendoscopy\b" +
        @"|\blive\s*stream(?:ing)?\s+monitor\b|\bsmart\s*board\b|\bclock\b|\bmirror\b" +
        @"|\bmonitor\s+(?:arm|stand|mount|bracket|base)\b|\btv\s+(?:stand|bracket)\b|\bvesa\s+(?:mount|bracket|adapter|plate)\b" +
        @"|\b(?:hdmi|dp|displayport|dvi|vga|type-c|usb-c)\s+cable\b|\bmounting\s+bracket\b|\bscreen\s+protector\b|\bremote\s+control\b", O);
    /// <summary>Several monitors in one offer ("2 pack", "set of 2"): the price
    /// covers more than one screen.</summary>
    private static readonly Regex MonitorMultiPackRx = new(
        @"\b\d+\s*-?\s*pack\b|\bpack\s+of\s+\d|\bset\s+of\s+\d|\bpair\s+of\s+monitors?|\b\d+\s*(?:pcs|pieces|units)\b|\blot\s+of\b|\btwo\s+monitors?\b|\b\d+\s+monitors\b", O);
    /// <summary>Sold as refurbished or used, as the title says.</summary>
    private static readonly Regex MonitorRefurbRx = new(@"\brefurbished\b|\bopen\s*-?\s*box\b|\bused\b|\bsecond[-\s]hand\b|\bex-display\b", O);

    private static PartListing? MapMonitor(ScrapedListing l, string title, out string why)
    {
        why = "";
        var p = PartListingParser.ParseMonitor(title);
        if (p.BarePanel) { why = "bare LCD panel, not a monitor"; return null; }
        if (p.AmbiguousSize) { why = "multi-size listing - the price is only the smallest size"; return null; }
        if (p.Accessory) { why = "monitor accessory"; return null; }
        if (MonitorNotMonitorRx.IsMatch(title)) { why = "not a desktop PC monitor (TV, panel, touch or industrial screen, accessory)"; return null; }
        if (MonitorMultiPackRx.IsMatch(title)) { why = "multi-pack of monitors"; return null; }
        if (p.AmbiguousResolution) { why = "multi-resolution pick-list (price is only the cheapest option)"; return null; }
        if (p.Resolution.Length == 0 && p.UntrackedResolution.Length > 0)
        { why = $"resolution {p.UntrackedResolution} is not one of the tracked ones (1080p, 1440p, 4K)"; return null; }
        var specs = l.Specs;
        var inches = p.Inches;
        var sizeFromSearch = false;
        var resFromSearch = false;
        if (inches == 0)
        {
            var size = SpecContains(specs, "screen size", "display size", "viewable", "panel size");
            var m = Regex.Match(size, @"(?<![\d.])(\d{2}(?:\.\d)?)\s*(?:\x22|″|inch|in\b)");
            if (m.Success && decimal.TryParse(Regex.Match(m.Value, @"\d+(?:\.\d+)?").Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
                inches = (int)Math.Round(d, MidpointRounding.AwayFromZero);
        }
        // v7.6: the search fixes size and resolution ("24 inch 1080p monitor");
        // they stand in when the listing states neither, and the listing says so.
        if (inches == 0 && int.TryParse(specs.GetValueOrDefault("search_size", ""), out var searchInches))
        {
            inches = searchInches;
            sizeFromSearch = true;
        }
        if (inches is < 20 or > 45) { why = "not a tracked monitor size"; return null; }
        var band = PartListingFilter.MonitorBandOf(inches);
        if (band == 0) { why = "size outside the tracked bands"; return null; }

        var res = p.Resolution;
        if (res.Length == 0) res = ResolutionOf(SpecContains(specs, "resolution"));
        if (res.Length == 0 && specs.TryGetValue("search_res", out var searchRes) && searchRes.Length > 0)
        {
            res = searchRes;
            resFromSearch = true;
        }
        if (res.Length == 0) { why = "resolution not stated"; return null; }
        var panel = p.Panel.Length > 0 ? p.Panel : PanelOf(SpecContains(specs, "panel type", "panel") + " " + SpecExact(specs, "panel"));
        var hz = p.RefreshHz > 0 ? p.RefreshHz : FirstInt(SpecContains(specs, "refresh rate", "refresh"), 24, 500);
        var series = PartsCatalog.Find($"mon-{band}-{res.ToLowerInvariant()}" + (panel == "OLED" ? "-oled" : ""));
        if (series == null) { why = $"no series for {inches}\x22 {res} {panel}".TrimEnd(); return null; }

        if (p.DeadPixel || p.CosmeticDamage) { why = "monitor with a stated screen defect"; return null; }

        if (panel.Length > 0) l.Specs["panel_type"] = panel;
        if (hz > 0) l.Specs["refresh_hz"] = hz.ToString(CultureInfo.InvariantCulture);
        l.Specs["screen_size"] = inches.ToString(CultureInfo.InvariantCulture) + "\x22";
        Put(l.Specs, "response_time", SpecContains(specs, "response time"));
        Put(l.Specs, "inputs", SpecContains(specs, "hdmi", "displayport", "video input", "connectors"));
        Put(l.Specs, "stand", SpecContains(specs, "stand"));
        var part = new PartListing
        {
            Candidate = ToCandidate(l), Series = series, Inches = inches, Resolution = res,
            RefreshHz = hz, Panel = panel, NoStand = p.NoStand,
        };
        if (p.NoStand) part.FlagReason = "sold without the stand";
        if (MonitorRefurbRx.IsMatch(title)) part.FlagReason = Join(part.FlagReason, "listed as refurbished or used");
        if (sizeFromSearch) part.FlagReason = Join(part.FlagReason, "screen size taken from the search - the listing does not state it");
        if (resFromSearch) part.FlagReason = Join(part.FlagReason, "resolution taken from the search - the listing does not state it");
        return part;
    }

    /// <summary>"2560 x 1440" / "1920x1080" / "3840 x 2160" to a tracked resolution.</summary>
    public static string ResolutionOf(string text)
    {
        var m = Regex.Match(text ?? "", @"(?<![\d.])(\d{3,5})\s*[xX×*]\s*(\d{3,5})(?![\d])");
        if (!m.Success) return "";
        var h = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var w = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        if (h >= 2000 || w >= 3800) return "4K";
        if (h >= 1400 || w >= 2500) return "1440p";
        if (h >= 1000 || w >= 1900) return "1080p";
        return "";
    }

    private static string PanelOf(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        foreach (var p in new[] { "OLED", "IPS", "VA", "TN", "Mini-LED" })
            if (Regex.IsMatch(text, $@"\b{Regex.Escape(p)}\b", O)) return p == "Mini-LED" ? "IPS" : p;
        return "";
    }

    private static int FirstInt(string text, int min, int max)
    {
        var m = Regex.Match(text ?? "", @"(?<![\d.])(\d+)\b");
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) && n >= min && n <= max ? n : 0;
    }

    // ------------------------------------------------------------- motherboards

    private static PartListing? MapMobo(ScrapedListing l, string title, out string why)
    {
        why = "";
        var socketSpec = SpecContains(l.Specs, "cpu socket", "socket type", "processor socket", "socket");
        var p = MoboParser.Parse(title);
        if (p.Socket.Length == 0 && socketSpec.Length > 0)
        {
            var q = MoboParser.Parse(socketSpec);
            if (!q.SocketAmbiguous) p.Socket = q.Socket;
        }
        if (p.Socket.Length == 0 || p.SocketAmbiguous) { why = "socket not identified"; return null; }
        if (p.ServerBlade) { why = "server blade board"; return null; }
        // v7.9: the store search gets the eBay combo rule (MoboParser.ComboRx).
        if (p.ComboBundle) { why = "board + CPU/RAM bundle - the price is not for the board alone"; return null; }
        if (p.OemOrLaptop || p.AccessoryProduct) { why = "OEM / laptop board or accessory"; return null; }
        if (!Regex.IsMatch(title + " " + socketSpec, @"\bmotherboard\b|\bmainboard\b|\bmain\s+board\b|\bmobo\b", O))
        { why = "not a motherboard"; return null; }
        var series = PartsCatalog.MotherboardSeries.FirstOrDefault(s => s.CapacityLabel == p.Socket);
        if (series == null) { why = $"no series for socket {p.Socket}"; return null; }
        if (socketSpec.Length > 0) l.Specs["socket"] = socketSpec;
        Put(l.Specs, "form_factor", p.FormFactor);
        var slotsText = SpecContains(l.Specs, "memory slots", "dimm slots", "number of memory slots");
        Put(l.Specs, "memory_slots", slotsText);
        Put(l.Specs, "chipset", SpecContains(l.Specs, "chipset", "north bridge"));
        var slots = FirstInt(slotsText, 1, 16);
        var part = new PartListing { Candidate = ToCandidate(l), Series = series, FormFactor = p.FormFactor, RamSlots = slots };
        if (p.ComboSuspect) part.FlagReason = "may be sold as a board + CPU set - verify the price is for the board alone";
        return part;
    }

    // ------------------------------------------------------------------ coolers

    private static PartListing? MapCooler(ScrapedListing l, string title, out string why)
    {
        why = "";
        var p = PartListingParser.ParseCooler(title);
        if (p.Accessory) { why = "cooler accessory (bracket, fan, paste, laptop heatsink)"; return null; }
        var saysAio = Regex.IsMatch(title, @"\baio\b|all[-\s]?in[-\s]?one|liquid\s+(?:cpu\s+)?cooler|water\s+cooler|closed\s+loop", O);
        var namesCooler = Regex.IsMatch(title, @"\bcpu\s+cooler\b|\bair\s+cooler\b|\btower\s+cooler\b|\bcpu\s+air\s+cooled\b", O)
            || (Regex.IsMatch(title, @"\bcooler\b|\bheatsink\b|heat\s*sink", O) &&
                Regex.IsMatch(title, @"\bcpu\b|\bprocessor\b|\bsockets?\b|\blga\s*[- ]?\d|\bam[45]\b|\bheat\s?pipes?\b|\btdp\b", O));
        if (!saysAio && (!namesCooler || p.Laptop)) { why = "not a desktop CPU cooler"; return null; }
        if (Regex.IsMatch(title, @"\breservoir\b|\bwater\s+tank\b|\bfitting\b|\btub(?:e|ing)\b|\bcoolant\b|\bwater\s?block\b|\bcustom\s+loop\b", O))
        { why = "custom-loop component"; return null; }
        if (Regex.IsMatch(title, @"\bheatsink\s+only\b|\bno\s+fans?\b|\bradiator\s+only\b|\bpump\s+only\b", O))
        { why = "incomplete unit"; return null; }

        PartSeries? series;
        if (saysAio)
        {
            var m = Regex.Match(title + " " + SpecContains(l.Specs, "radiator size", "radiator"), @"\b(240|280|360)\s*mm\b", O);
            if (!m.Success) { why = "AIO radiator size not stated"; return null; }
            series = PartsCatalog.Find($"cooler-aio-{m.Groups[1].Value}");
        }
        else series = PartsCatalog.Find("cooler-air");
        if (series == null) { why = "no cooler series"; return null; }
        if (p.Sockets.Count > 0) l.Specs.TryAdd("sockets", string.Join(",", p.Sockets));
        if (p.TdpW > 0) l.Specs.TryAdd("tdp", p.TdpW.ToString(CultureInfo.InvariantCulture));
        Put(l.Specs, "fan_size", SpecContains(l.Specs, "fan size", "fan diameter"));
        Put(l.Specs, "radiator", SpecContains(l.Specs, "radiator size"));
        return new PartListing
        {
            Candidate = ToCandidate(l), Series = series,
            Sockets = string.Join(",", p.Sockets), TdpW = p.TdpW, HasArgb = IsArgb(title, l.Specs.TryGetValue("chips", out var ch) ? ch : ""),
        };
    }

    // --------------------------------------------------------------------- fans

    /// <summary>
    /// A 120 mm or 140 mm case fan, with its lighting as a series dimension:
    /// ARGB (addressable, 5 V 3-pin) and non-ARGB are different series and
    /// different searches, as the owner asked. Packs carry their piece count.
    /// </summary>
    private static PartListing? MapFan(ScrapedListing l, string title, string chips, out string why)
    {
        why = "";
        var text = l.TitleAndChips;
        if (!FanWordRx.IsMatch(text)) { why = "no fan"; return null; }
        if (FanIsCaseRx.IsMatch(title)) { why = "a case sold with fans, not a fan"; return null; }
        if ((FanIsCoolerRx.IsMatch(title) && !FanIsCaseFanRx.IsMatch(title)) || CpuCoolerRx.IsMatch(title))
        { why = "a CPU cooler, not a case fan"; return null; }
        if (FanJunkRx.IsMatch(title)) { why = "not a desktop case fan (laptop, AC, server, GPU, accessory)"; return null; }
        var kit = FanKitRx.IsMatch(title);
        if (!kit && FanAccessoryRx.IsMatch(title)) { why = "fan accessory (grill, hub, bracket, screws)"; return null; }

        var size = FanSizeMm(text);
        if (size == 0) { why = "not a 120 mm or 140 mm fan"; return null; }
        var argb = IsArgb(title, chips);
        var series = PartsCatalog.Find(size == 140 ? (argb ? "fan-140-argb" : "fan-140") : (argb ? "fan-120-argb" : "fan-120"));
        if (series == null) { why = "no fan series"; return null; }

        var units = PackCount(title);
        l.Units = units;
        l.Specs["fan_size"] = size + " mm";
        l.Specs["lighting"] = argb ? "ARGB" : HasLighting(title, chips) ? "RGB" : "none";
        if (units > 1) l.Specs["pack"] = units.ToString(CultureInfo.InvariantCulture) + " pcs";
        var rpm = Regex.Match(text, @"(\d{2,5})\s*(?:-|to|~)?\s*(\d{3,5})?\s*rpm\b", O);
        if (rpm.Success) l.Specs.TryAdd("rpm", rpm.Value);
        var cfm = Regex.Match(text, @"(\d{1,3}(?:\.\d)?)\s*cfm\b", O);
        if (cfm.Success) l.Specs.TryAdd("airflow", cfm.Value);

        var part = new PartListing { Candidate = ToCandidate(l), Series = series, HasArgb = argb };
        part.Attr("fansize", size.ToString(CultureInfo.InvariantCulture));
        if (units > 1) part.Attr("units", units.ToString(CultureInfo.InvariantCulture));
        if (PwmRx.IsMatch(text)) part.Attr("pwm", "1");
        if (!argb && HasLighting(title, chips)) part.Attr("rgb", "1");
        return part;
    }

    // ------------------------------------------------------------------- wi-fi

    /// <summary>USB dongles and desktop PCIe cards are separate series; laptop
    /// modules (Mini PCI-E, M.2, CNVi) fit neither.</summary>
    private static PartListing? MapWifi(ScrapedListing l, string title, out string why)
    {
        why = "";
        var text = l.TitleAndChips;
        if (!WifiWordRx.IsMatch(title)) { why = "no Wi-Fi in the title"; return null; }
        if (WifiJunkRx.IsMatch(title)) { why = "router, extender or wired network card"; return null; }
        if (ModuleRx.IsMatch(title)) { why = "laptop / M.2 module"; return null; }
        var bus = "";
        if (PcieRx.IsMatch(title)) bus = "PCIe";
        else if (UsbRx.IsMatch(title)) bus = "USB";
        if (bus.Length == 0) { why = "neither a PCIe card nor a USB adapter"; return null; }
        // A USB dongle "for laptop and desktop" is still a USB dongle; laptop
        // wording only disqualifies a card, where it names a built-in module.
        if (bus == "PCIe" && LaptopRx.IsMatch(title)) { why = "laptop / M.2 module"; return null; }
        var series = PartsCatalog.Find(bus == "PCIe" ? "wifi-pcie" : "wifi-usb");
        if (series == null) { why = "no Wi-Fi series"; return null; }
        var part = new PartListing { Candidate = ToCandidate(l), Series = series };
        part.Attr("bus", bus);
        WifiAttrs(l, part, text);
        return part;
    }

    private static void WifiAttrs(ScrapedListing l, PartListing part, string text)
    {
        var std = WifiStandardRx.Match(text);
        if (std.Success)
        {
            var v = std.Groups[1].Success ? std.Groups[1].Value : std.Groups[2].Value.ToLowerInvariant() switch { "be" => "7", "ax" => "6", "ac" => "5", "n" => "4", _ => "" };
            if (v.Length > 0) { l.Specs["wifi_standard"] = "Wi-Fi " + v; part.Attr("wifi", v); }
        }
        var mbps = MbpsRx.Match(text);
        if (mbps.Success) { l.Specs["speed"] = mbps.Value.Trim(); part.Attr("mbps", mbps.Groups[1].Value); }
        var bt = Regex.Match(text, @"\bbluetooth\s*(\d(?:\.\d)?)", O);
        if (bt.Success) { l.Specs["bluetooth"] = "Bluetooth " + bt.Groups[1].Value; part.Attr("bt", bt.Groups[1].Value); }
    }

    // --------------------------------------------------------- ARGB controllers

    /// <summary>The controllers the owner asked for: addressable-RGB hubs that
    /// come with a hand-held remote. Fan hubs without a remote, 12 V / 220 V LED
    /// strip remotes and Z-Wave-style smart-home controllers are left out.</summary>
    private static PartListing? MapArgbController(ScrapedListing l, string title, string chips, out string why)
    {
        why = "";
        // What the product IS sits before the first "for" clause ("... with Remote
        // Control for PC Case Fan" is a controller, not a fan).
        var head = Regex.Split(title, @"\s+for\s+", O)[0];
        if (!ControllerRx.IsMatch(head)) { why = "not a controller"; return null; }
        // The remote and the lighting may be named after a "for" clause.
        if (!RemoteRx.IsMatch(title)) { why = "no remote"; return null; }
        if (!IsArgb(title, chips)) { why = "not addressable RGB"; return null; }
        if (ControllerJunkRx.IsMatch(head) || (CaseOrCoolerRx.IsMatch(head) && !ControllerWordRx.IsMatch(head)))
        { why = "a case, cooler, LED strip or smart-home controller"; return null; }
        var series = PartsCatalog.Find("argb-controller");
        if (series == null) { why = "no controller series"; return null; }
        var part = new PartListing { Candidate = ToCandidate(l), Series = series, HasArgb = true };
        var ports = PortsRx.Match(head);
        if (ports.Success) l.Specs["ports"] = (ports.Groups[1].Success ? ports.Groups[1].Value : ports.Groups[2].Value) + " ports";
        var powered = Regex.Match(head, @"\bsata\b|\b(?:big|small)?\s*molex\b|\b(?<![\w.])5\s*v(?![\w.])", O);
        Put(l.Specs, "power", powered.Success ? powered.Value.Trim().ToUpperInvariant() : "");
        part.Attr("remote", "1");
        return part;
    }

    // ------------------------------------------------------------- thermal paste

    /// <summary>Paste is sorted by syringe size in grams (the main metric,
    /// the owner's v7.5.0 follow-up) and by thermal conductivity tier as the
    /// second dimension. Both are series dimensions, so both are filterable
    /// and directly searched; the tier keeps the "m/mk" reading and covers
    /// the owner's ~2 W/mK daily driver via the basic row. A paste that
    /// states no size lands in a "size not stated" row, and one that states
    /// no conductivity lands in an "unrated" row rather than a guess.</summary>
    private static PartListing? MapPaste(ScrapedListing l, string title, out string why)
    {
        why = "";
        if (!PasteWordRx.IsMatch(title)) { why = "not thermal paste (pad, tape or tool)"; return null; }
        if (PastePadRx.IsMatch(title) && !PasteCoreRx.IsMatch(title)) { why = "thermal pad, not paste"; return null; }
        if (PasteToolOnlyRx.IsMatch(title)) { why = "tools or adhesive, not paste"; return null; }

        // v7.9: a cleaner / remover kit is not paste ("ArctiClean 60ml Kit Thermal
        // Grease Remover & Purifier"). Only a title that states no gram size and
        // no conductivity: "MX-7 (4g) with 6pcs MX Cleaner" is paste with a cleaner.
        if (PasteCleanerRx.IsMatch(title) && !Regex.IsMatch(title, @"\d\s*(?:g|gram|grams)\b", O) && !ParseWmk(title).HasValue)
        { why = "paste cleaner/remover"; return null; }

        var wmk = ParseWmk(title);
        var sizes = ParsePasteSizes(title);
        // v7.9: a title naming several sizes is a pick-list whose search price is
        // only the cheapest option - rejected like every other pick-list. A single
        // size must sit within 15% of a tracked size, otherwise it is not tracked.
        if (sizes.Count > 1)
        {
            why = "multi-size listing - the shown price is for " + sizes.Min().ToString("0.##", CultureInfo.InvariantCulture)
                + " g, the smallest size (price is only the cheapest option)";
            return null;
        }
        var size = sizes.Count > 0 ? sizes.Min() : (decimal?)null;
        if (size.HasValue && PasteGramBucket(size) == 0)
        { why = $"paste size is not tracked ({size.Value.ToString("0.##", CultureInfo.InvariantCulture)}g)"; return null; }
        // A conductivity the seller states wins; without one the product table
        // classifies the well-known pastes instead of leaving them "unrated".
        var seriesWmk = wmk;
        var tier = "";
        if (!wmk.HasValue)
            foreach (var (rx, productWmk, productTier) in PasteProducts)
                if (rx.IsMatch(title)) { seriesWmk = productWmk; tier = productTier; break; }
        var series = PartsCatalog.Find(PasteSeries(seriesWmk, title, size, tier));
        if (series == null) { why = "no paste series"; return null; }
        var units = PackCount(title);
        l.Units = units;
        if (wmk.HasValue) l.Specs["conductivity"] = wmk.Value.ToString("0.##", CultureInfo.InvariantCulture) + " W/mK";
        if (size.HasValue) l.Specs["size"] = size.Value.ToString("0.##", CultureInfo.InvariantCulture) + " g";
        if (sizes.Count > 1) Put(l.Specs, "sizes", string.Join(", ", sizes.OrderBy(v => v).Select(v => v.ToString("0.##", CultureInfo.InvariantCulture) + " g")) + " - smallest is the listed price");
        if (units > 1) l.Specs["pack"] = units.ToString(CultureInfo.InvariantCulture) + " pcs";
        var part = new PartListing { Candidate = ToCandidate(l), Series = series };
        if (wmk.HasValue) part.Attr("wmk", wmk.Value.ToString("0.##", CultureInfo.InvariantCulture));
        if (size.HasValue) part.Attr("size", size.Value.ToString("0.##", CultureInfo.InvariantCulture) + "g");
        if (LiquidMetalRx.IsMatch(title)) part.Attr("type", "liquid metal");
        // v7.9: paste sold together with a cleaner is not comparable with paste alone
        // ("MX-7 (4g) with 6pcs MX Cleaner"). Cleaning wipes in the retail box are not.
        if (Regex.IsMatch(title, @"\bcleaners?\b", O))
            part.FlagReason = Join(part.FlagReason, "includes a cleaner (bundle) - the price is not for paste alone");
        return part;
    }

    /// <summary>All sizes (grams, ml read as grams - sellers use both for the
    /// same syringes) named in a paste title. "1/4/8/15/30g" lists five; a
    /// single "4 g" lists one. Repeats from variants are de-duplicated.</summary>
    public static List<decimal> ParsePasteSizes(string text)
    {
        var values = new List<decimal>();
        foreach (Match m in PasteSizeRx.Matches(text))
            foreach (Match n in Regex.Matches(m.Value, @"\d+(?:\.\d+)?"))
                if (decimal.TryParse(n.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v > 0 && v < 5000 && !values.Contains(v))
                    values.Add(v);
        return values;
    }

    /// <summary>v7.9: cleaner / remover kits ("ArctiClean ... Remover &amp; Purifier").</summary>
    private static readonly Regex PasteCleanerRx = new(
        @"\barcticlean\b|\bpurifier\b|\bremover\b|\bcleanser\b", O);

    /// <summary>
    /// v7.9: the conductivity of well-known pastes for a title that states no
    /// W/mK itself (a value the seller states always wins). The numbers are the
    /// makers' published figures (ARCTIC, Thermal Grizzly, Thermalright); Noctua
    /// publishes no figure for NT-H1 / NT-H2, so those are classed by product
    /// type as mainstream paste instead of by a number.
    /// </summary>
    public static readonly (Regex rx, decimal wmk, string tier)[] PasteProducts =
    {
        (new Regex(@"\bmx\s*-?\s*6\b", O), 12.8m, ""),
        (new Regex(@"\bmx\s*-?\s*5\b", O), 10.1m, ""),
        (new Regex(@"\bmx\s*-?\s*4\b", O), 8.5m, ""),
        (new Regex(@"\bmx\s*-?\s*2\b", O), 5.6m, ""),
        (new Regex(@"\bkryonaut\s+extreme\b", O), 14.2m, ""),
        (new Regex(@"\bkryonaut\b", O), 12.5m, ""),
        (new Regex(@"\bhydronaut\b", O), 11.8m, ""),
        (new Regex(@"\btf\s*-?\s*7\b", O), 12.8m, ""),
        (new Regex(@"\bnt-?h[12]\b", O), 0m, "standard"),
    };

    /// <summary>
    /// The grams bucket a size belongs to (PartsCatalog.PasteGrams).
    /// v7.9: a stated size snaps to a tracked size only within 15% of it (3.5 g
    /// is a 4 g row - Noctua's standard NT-H1 syringe sits 12.5% under it - and
    /// 1.8 g a 2 g row); anything else returns 0. The owner's data
    /// showed 20 g, 50 g and 150 g tubes anchoring the 15 g and 60 g rows, so a
    /// size outside the tolerance is now rejected by the mapper instead of being
    /// rounded into the nearest row.
    /// </summary>
    public static int PasteGramBucket(decimal? grams)
    {
        if (grams is null or <= 0) return 0;
        foreach (var g in PartsCatalog.PasteGrams)
            if (Math.Abs(grams.Value - g) <= g * 0.15m) return g;
        return 0;
    }

    // ----------------------------------------------------------------- zip ties

    private static PartListing? MapZipTies(ScrapedListing l, string title, out string why)
    {
        why = "";
        if (!ZipTieRx.IsMatch(title)) { why = "not a zip tie"; return null; }
        if (ZipTieJunkRx.IsMatch(title)) { why = "tie accessory (mount, clip, gun) or hook-and-loop strap"; return null; }
        var series = PartsCatalog.Find("zip-ties");
        var units = PackCount(title);
        l.Units = units;
        var length = LengthOf(title);
        if (length.Length > 0) l.Specs["length"] = length;
        if (units > 1) l.Specs["pack"] = units.ToString(CultureInfo.InvariantCulture) + " pcs";
        var width = Regex.Match(title, @"(?<![\d.])(\d(?:\.\d)?)\s*mm\b", O);
        if (width.Success) l.Specs["width"] = width.Value;
        var color = Regex.Match(title, @"\b(black|white|red|blue|green|yellow|orange|grey|gray|clear|natural|colou?rful|multi-?colou?r)\b", O);
        if (color.Success) l.Specs["color"] = color.Value.ToLowerInvariant();
        var part = new PartListing { Candidate = ToCandidate(l), Series = series! };
        if (units > 1) part.Attr("units", units.ToString(CultureInfo.InvariantCulture));
        if (length.Length > 0) part.Attr("length", length);
        return part;
    }

    /// <summary>The tie's length: the longest mm / cm / inch measure in the
    /// title ("4*150mm" - 150mm; "8 Inch" - 8in).</summary>
    public static string LengthOf(string text)
    {
        var best = 0m;
        var unit = "";
        foreach (Match m in LengthRx.Matches(text))
        {
            if (!decimal.TryParse(m.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) continue;
            var mm = m.Groups[2].Value.ToLowerInvariant() is "cm" ? v * 10 : m.Groups[2].Value.ToLowerInvariant() is "inch" or "in" ? v * 25.4m : v;
            if (mm is < 20 or > 2000) continue;
            if (mm > best) { best = mm; unit = m.Groups[2].Value.ToLowerInvariant(); }
        }
        if (best == 0) return "";
        return best.ToString("0.#", CultureInfo.InvariantCulture) + " mm";
    }

    // ---------------------------------------------------------- cable extensions

    private static PartListing? MapCableExtension(ScrapedListing l, string title, string chips, out string why)
    {
        why = "";
        var head = Regex.Split(title, @"\s+for\s+", O)[0];
        // v7.9: a fan splitter / hub calls itself an extension cable too - it is a
        // different product ("1 to 2/3/4 ways", "fan hub"). Asked FIRST: the
        // owner's data stored a "2/3/4 Way PWM Fan Splitter Cable" as a clean
        // extension cable, and such a title need not say "extension" at all, so
        // the log must name the product instead of "not an extension cable".
        if (Regex.IsMatch(head, @"\bsplitters?\b|\bfan\s+hubs?\b|\b1\s*to\s*[234]\b|\b[234]\s*-?\s*ways?\b", O))
        { why = "fan splitter/hub, not an extension cable"; return null; }
        if (!ExtensionRx.IsMatch(head)) { why = "not an extension cable"; return null; }
        if (!CablePsuRx.IsMatch(head)) { why = "not a PSU cable"; return null; }
        if (CableJunkRx.IsMatch(title)) { why = "USB / video / SATA / wall cable"; return null; }
        if (CableStripRx.IsMatch(head) && !ExtensionCableRx.IsMatch(head)) { why = "a light strip, not an extension cable"; return null; }

        var argb = IsArgb(title, chips);
        var series = PartsCatalog.Find(argb ? "cable-ext-argb" : "cable-ext");
        if (series == null) { why = "no cable series"; return null; }
        var pins = new List<string>();
        foreach (Match m in CablePinsRx.Matches(head))
        {
            var v = Regex.Replace(m.Value.ToLowerInvariant(), @"\s+", "");
            if (!pins.Contains(v)) pins.Add(v);
        }
        if (pins.Count > 0) l.Specs["connectors"] = string.Join(", ", pins);
        l.Specs["lighting"] = argb ? "ARGB" : HasLighting(title, chips) ? "RGB" : "none";
        var len = Regex.Match(head, @"(\d{2,4})\s*mm\b", O);
        if (len.Success) l.Specs["length"] = len.Value;
        var awg = Regex.Match(head, @"\b(16|18)\s*awg\b", O);
        if (awg.Success) l.Specs["gauge"] = awg.Value.ToUpperInvariant();
        var part = new PartListing { Candidate = ToCandidate(l), Series = series, HasArgb = argb };
        if (!argb && HasLighting(title, chips)) part.Attr("rgb", "1");
        return part;
    }

    // -------------------------------------------------------------- RAM heatsink

    private static PartListing? MapRamHeatsink(ScrapedListing l, string title, string chips, out string why)
    {
        why = "";
        if (!RamWordRx.IsMatch(title) || !SinkWordRx.IsMatch(title)) { why = "not a RAM heatsink"; return null; }
        if (RamSinkJunkRx.IsMatch(title)) { why = "not a desktop RAM heatsink (SSD / chip / water block / laptop)"; return null; }
        var argb = IsArgb(title, chips);
        var series = PartsCatalog.Find(argb ? "ram-heatsink-argb" : "ram-heatsink");
        if (series == null) { why = "no RAM heatsink series"; return null; }
        l.Specs["lighting"] = argb ? "ARGB" : HasLighting(title, chips) ? "RGB" : "none";
        var gens = Regex.Matches(title, @"\b(ddr[2-5])\b", O).Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().ToList();
        if (gens.Count > 0) l.Specs["memory"] = string.Join("/", gens);
        var fans = SinkFanCountRx.Match(title);
        if (fans.Success) l.Specs["fans"] = Regex.Replace(fans.Value.ToLowerInvariant().Trim(), "^dual$", "2");
        var units = PackCount(title);
        if (units > 1) { l.Units = units; l.Specs["pack"] = units + " pcs"; }
        var part = new PartListing { Candidate = ToCandidate(l), Series = series, HasArgb = argb };
        if (units > 1) part.Attr("units", units.ToString(CultureInfo.InvariantCulture));
        return part;
    }

    // ------------------------------------------------------------ power supplies

    private static readonly Regex PsuWordRx = new(@"\bpower\s+suppl(?:y|ies)\b|\bpsu\b", O);
    /// <summary>
    /// A search for a wattage also returns what is not a desktop PC power supply:
    /// LED drivers and other industrial 12 V supplies, the proprietary bricks of
    /// brand-name desktops and servers, pulled units, and the bits sold beside a
    /// power supply. A 10-pin or 14-pin main connector is one of those proprietary
    /// shapes (Lenovo / HP / Dell small-form-factor boards); a real ATX supply
    /// has 24 pins, and the only other pin counts a desktop title names belong to
    /// the CPU and PCIe cables.
    /// </summary>
    private static readonly Regex PsuNotDesktopRx = new(
        @"\bled\s+driver\b|\bindustrial\b|\bswitch(?:ing|ed)?\s+power\s+supply\b|\bcctv\b|\bmonitor\s+power\s+supply\b" +
        @"|\bfor\s+(?:lenovo|hp|hewlett|dell|ibm|gateway|acer|toshiba|fujitsu|siemens|compaq|apple|imac|mac)\b" +
        @"|\b(?:thinkcentre|thinkstation|optiplex|latitude|elitebook|prodesk|zbook|precision|poweredge|proliant|edgeserver)\b" +
        @"|\bnuc\b|\blaptops?\b|\bnotebooks?\b|\bmini\s+pc\b|\bproprietary\b|\bredundant\b|\bhot-?swap\b" +
        @"|\bserver\b|\brackmount\b|\bminer\b|\bmining\b|\bused\b|\bpulled\b|\btested\b|(?<!self\s)\btester\b" +
        @"|(?<![+\d])\b(?:10|14)\s*-?\s*pin\b", O);
    private static readonly Regex PsuEfficiencyRx = new(
        @"\b80\s*plus\s*(?:platinum|titanium|gold|silver|bronze|white)?\b|\b(?:platinum|titanium|gold|silver|bronze)\s+certified\b", O);

    /// <summary>
    /// A desktop PC power supply, one series per wattage. The rules are the eBay
    /// filter's: the wattage must be stated once (a pick-list's price is only its
    /// cheapest option), an SFX / TFX / Flex or redundant unit is not an ATX
    /// supply, a unit sold without its cables is not usable, and the price per
    /// watt has to be plausible. The eBay brand allow-list is a FLAG here rather
    /// than a reject: a store shelf has no no-name used pool, and a known brand
    /// is still the one to buy, so it ranks first.
    /// </summary>
    private static PartListing? MapPsu(ScrapedListing l, string title, out string why)
    {
        why = "";
        if (!PsuWordRx.IsMatch(title)) { why = "not a power supply"; return null; }
        // The title first; a store card's feature list answers only when the
        // title names no single wattage ("ASUS TUF GAMING 450B PSU" + "450 W").
        var p = PartListingParser.ParsePsu(title, ListingFacts(l));
        if (PsuNotDesktopRx.IsMatch(title)) { why = "not a desktop PC power supply (OEM, server, industrial or pulled)"; return null; }
        if (p.NonStandard) { why = "not a standard ATX power supply (pico / DC-DC / external unit)"; return null; }
        if (p.NonAtxFormFactor) { why = "SFX / TFX / Flex or server-redundant unit"; return null; }
        if (p.CablesAreTheProduct) { why = "modular cable kit, not the unit"; return null; }
        if (p.CablesMissing || p.UnitOnly) { why = "unit sold without its cables"; return null; }
        if (p.MultiPack) { why = "multi-pack of power supplies"; return null; }
        if (p.WattageAmbiguous) { why = "multi-wattage pick-list (price is only the cheapest option)"; return null; }
        if (p.WattageW == 0) { why = "wattage not stated"; return null; }
        var series = PartsCatalog.PsuSeries.FirstOrDefault(s => Math.Abs(p.WattageW - s.WattageW) <= Math.Max(15, s.WattageW * 0.03));
        if (series == null) { why = $"no PSU series near {p.WattageW}W"; return null; }
        var perWatt = (double)l.Total / series.WattageW;
        if (perWatt < 0.02 || perWatt > 1.20)
        { why = $"${perWatt:F2} per watt outside the sanity range $0.02-$1.20"; return null; }

        l.Specs["wattage"] = series.WattageW + " W";
        var modularity = p.SemiModular ? "semi" : p.FullyModular ? "full" : "";
        if (modularity.Length > 0) l.Specs["modular"] = modularity == "full" ? "fully modular" : "semi-modular";
        var efficiency = PsuEfficiencyRx.Match(title);
        if (efficiency.Success) l.Specs["efficiency"] = Regex.Replace(efficiency.Value.Trim().ToLowerInvariant(), @"\s+", " ");
        var brand = p.Brand.Length > 0 ? p.Brand : CardBrand(l);
        if (brand.Length > 0) l.Specs["brand"] = brand;
        var part = new PartListing { Candidate = ToCandidate(l), Series = series, CapacityGb = 0, ModularType = modularity };
        // The card states a brand the title leaves out (Newegg lists "Brand:").
        var known = p.NameBrand || PartListingParser.PsuBrands.Any(b => brand.Length > 0 && b.rx.IsMatch(brand));
        if (!known) part.FlagReason = "brand not on the reliability list - see the eBay list for the makes to prefer";
        return part;
    }

    private static string CardBrand(ScrapedListing l) =>
        l.Specs.TryGetValue("brand", out var b) ? b.Trim() : "";

    // ---------------------------------------------------------------- chargers

    /// The machine itself, not its brick: a laptop title that mentions the
    /// charger it comes with.
    private static readonly Regex LaptopNotChargerRx = new(
        @"\b(?:intel\s+core|core\s+i\d|amd\s+ryzen|ryzen\s+\d|nvidia|geforce|radeon|rtx|gtx|windows\s*\d+)\b" +
        @"|\b\d{2}(?:\.\d)?\s*(?:inch|in\b|″)\b|\bfhd\b|\bips\b|\bbacklit\s+keyboard\b|\bwebcam\b", O);

    /// <summary>
    /// A laptop charger, one series per wattage - the market is organized by
    /// watts, and the connector and the brand are listing attributes (the eBay
    /// rule). The wattage must be stated once; a 65 W brick is filed under 65 W
    /// even when it also powers a 45 W machine.
    /// </summary>
    private static PartListing? MapCharger(ScrapedListing l, string title, out string why)
    {
        why = "";
        if (!PartListingParser.IsChargerTitle(title)) { why = "not a charger or AC adapter"; return null; }
        var p = PartListingParser.ParseCharger(title);
        if (p.Accessory) { why = "charger accessory (cable, tip, car charger, power bank)"; return null; }
        if (p.PhoneCharger) { why = "phone charger"; return null; }
        if (LaptopNotChargerRx.IsMatch(title)) { why = "the laptop itself, not its charger"; return null; }
        if (p.WattageAmbiguous) { why = "multi-wattage pick-list (price is only the cheapest option)"; return null; }
        if (p.WattageW == 0) { why = "wattage not stated"; return null; }
        var series = PartsCatalog.ChargerSeries.FirstOrDefault(s => Math.Abs(p.WattageW - s.WattageW) <= Math.Max(5, s.WattageW * 0.03));
        if (series == null) { why = $"no charger series near {p.WattageW}W"; return null; }

        l.Specs["wattage"] = series.WattageW + " W";
        if (p.Connector.Length > 0) l.Specs["connector"] = p.Connector;
        if (p.Universal) l.Specs["made_for"] = "universal / multi-brand";
        else if (p.Brand.Length > 0) l.Specs["made_for"] = char.ToUpperInvariant(p.Brand[0]) + p.Brand.ToLowerInvariant()[1..];
        var part = new PartListing
        {
            Candidate = ToCandidate(l), Series = series, CapacityGb = 0,
            ChargerBrand = p.Brand, ChargerConnector = p.Connector, ChargerUniversal = p.Universal,
        };
        if (p.Universal) part.FlagReason = "universal/multi-brand charger - verify the tip fits your model";
        if (p.Brand.Length == 0) part.FlagReason = Join(part.FlagReason, "brand not stated - verify connector compatibility");
        if (p.MultiPort) part.FlagReason = Join(part.FlagReason, "multi-port USB charger - check the wattage on one port");
        return part;
    }

    // ------------------------------------------------------------------ drives

    /// <summary>
    /// v7.9: drive brands the owner's reliability list leaves out (the no-name
    /// labels that fill the cheap end of Newegg: Fanxiang, KingSpec, OSCOO,
    /// Bestoss, Timetec, GUDGA, Hajaan, and the ones the stored titles showed:
    /// Dogfish, Kingshark, Kingdata, ZTC). Only a NAMED off-list brand is flagged -
    /// a title that names no brand is not flagged, because an unknown word may be
    /// a model number rather than a maker.
    /// </summary>
    private static readonly Regex DriveOffListBrandRx = new(
        @"\bfanxiang\b|\bkingspec\b|\boscoo\b|\bbestoss\b|\btimetec\b|\bgudga\b|\bhajaan\b|\bdogfish\b|\bkingshark\b|\bkingdata\b|\bztc\b", O);
    /// <summary>An M.2 2230 / 2242 stick: most desktop M.2 slots take a 2280 card,
    /// so these need an adapter. 2280 is the normal size and is not flagged.</summary>
    private static readonly Regex ShortStickRx = new(@"\b(?:2230|2242)\b", O);

    /// Drive accessories, the drives that are not one internal drive (external,
    /// portable, USB), and multi-packs whose price covers several drives.
    private static readonly Regex DriveNotInternalRx = new(
        @"\benclosures?\b|\bcaddy\b|\bcases?\s+(?:only|for)\b|\bhousing\b|\badapters?\b|\bcables?\b|\bbrackets?\b" +
        @"|\bduplicator\b|\bcloner?\b|\bexternal\b|\bportable\b|\busb\s*(?:2\.0|3|c)\b|\bthunderbolt\b|\bkeychains?\b", O);
    private static readonly Regex DriveMultiPackRx = new(
        @"(?<![0-9a-z.])[2-9]\s*x\s*(?:\d+(?:\.\d+)?\s*(?:gb|tb)\b|ssd|hdd|nvme|drives?\b)", O);
    private static readonly Regex NvmeWordRx = new(@"\bnvme\b", O);

    /// <summary>
    /// One internal drive, filed under its type, capacity and - for NVMe - PCIe
    /// generation, with the eBay filter's shape checks: a multi-capacity
    /// pick-list is not a data point, SAS / Apple / hybrid drives fit no series,
    /// an HDD must state 7200 rpm or more when it states a speed, and an SSD
    /// must name its interface.
    /// </summary>
    private static PartListing? MapDrive(ScrapedListing l, string title, out string why)
    {
        why = "";
        var p = PartListingParser.ParseDrive(title);
        if (!p.IsSsd && !p.IsHdd) { why = "not a drive"; return null; }
        if (DriveNotInternalRx.IsMatch(title) || DriveMultiPackRx.IsMatch(title))
        { why = "drive accessory, external drive or multi-pack"; return null; }
        if (p.IsSas || p.AppleProprietary || Regex.IsMatch(title, @"\bsshd\b", O))
        { why = "enterprise SAS, Apple or hybrid drive"; return null; }
        if (p.CapacityGb <= 0)
        { why = p.CapacityAmbiguous ? "multi-capacity pick-list (price is only the cheapest option)" : "capacity not stated"; return null; }

        string typeId;
        string interfaceName;
        var gen = 0;
        if (p.IsM2Sata) { typeId = "m2-sata"; interfaceName = "M.2 SATA"; }
        else if (p.IsNvme && !p.IsHdd && NvmeWordRx.IsMatch(title))
        {
            typeId = "nvme";
            // Explicit generation in the title, else the known-model table, else
            // Gen3 - the generation an NVMe drive without a token almost always is.
            gen = p.GenConflict || p.ModelGenConflict ? 0 : p.PcieGen > 0 ? p.PcieGen : p.ModelGen > 0 ? p.ModelGen : 3;
            if (gen == 0) { why = "conflicting PCIe generations in the title"; return null; }
            interfaceName = "NVMe PCIe Gen" + gen;
        }
        else if (p.IsSsd && !p.IsHdd && p.IsSata) { typeId = "sata-ssd"; interfaceName = "SATA"; }
        else if (p.IsHdd && !p.IsSsd)
        {
            typeId = "hdd";
            interfaceName = "SATA";
            if (p.Rpm > 0 && p.Rpm < 7000) { why = $"{p.Rpm} rpm drive - below the 7200 rpm floor"; return null; }
            if (p.SataGbps > 0 && p.SataGbps < 6) { why = $"SATA {p.SataGbps} Gbps drive - below the 6 Gbps floor"; return null; }
        }
        else { why = "the drive's interface is not stated"; return null; }

        var series = PartsCatalog.DriveSeries.FirstOrDefault(s => s.TypeId == typeId && (typeId != "nvme" || s.Gen == gen)
            && PartsCatalog.CapacityMatches(s.CapacityGb, p.CapacityGb));
        if (series == null) { why = $"no {typeId} series for {p.CapacityGb:0} GB"; return null; }
        var perGb = (double)l.Total / p.CapacityGb;
        var type = PartsCatalog.DriveType(typeId)!;
        if (perGb < type.MinPerGb || perGb > type.MaxPerGb)
        { why = $"${perGb:F3}/GB outside the sanity range ${type.MinPerGb:F3}-${type.MaxPerGb:F2}"; return null; }

        l.Specs["capacity"] = series.CapacityLabel;
        l.Specs["interface"] = interfaceName;
        if (p.Rpm > 0) l.Specs["rpm"] = p.Rpm.ToString(CultureInfo.InvariantCulture);
        if (p.Is25Inch || typeId == "sata-ssd") l.Specs["form_factor"] = "2.5-inch";
        var part = new PartListing
        {
            Candidate = ToCandidate(l), Series = series, CapacityGb = p.CapacityGb, PcieGen = gen,
        };
        if (typeId == "hdd" && p.Is25Inch) part.FlagReason = "2.5-inch laptop-size HDD - 3.5-inch series";
        if (typeId == "nvme" && ShortStickRx.IsMatch(title))
            part.FlagReason = Join(part.FlagReason, "short 2230/2242 stick - needs an adapter in most desktops");
        if (DriveOffListBrandRx.IsMatch(title))
            part.FlagReason = Join(part.FlagReason, "drive brand not on the reliability list - verify the capacity");
        return part;
    }

    // --------------------------------------------------------------------- RAM

    /// RAM accessories and the modules that are no RAM kit: heat spreaders,
    /// Optane persistent memory, CAMM modules.
    private static readonly Regex RamNotMemoryRx = new(
        @"\bram\s+coolers?\b|\bmemory\s+coolers?\b|\bheatsinks?\b|\bheat\s?spreaders?\b|\bthermal\s+pad\b" +
        @"|\boptane\b|\bdcpmm\b|persistent\s+memory|\bpmem\b|3d\s*xpoint|\bcamm2?\b|\bmotherboard\b|\bgpu\b", O);
    /// Several single sticks in one offer ("5x 8GB"): the price covers several
    /// modules that are not a kit, so it belongs to no one capacity.
    private static readonly Regex RamMultiPackRx = new(
        @"(?<![0-9a-z])([5-9]|[1-9]\d)\s*x\s*(?:\d+(?:\.\d+)?\s*(?:gb|tb)\b|sticks?\b|modules?\b)", O);

    /// <summary>
    /// A RAM kit filed by generation, form factor (desktop / laptop) and ECC
    /// registration into its family, and by its TOTAL capacity into a series -
    /// the eBay rule ("DDR4 32GB" is the series; two 16 GB sticks or four 8 GB
    /// ones is a listing attribute).
    /// </summary>
    private static PartListing? MapRam(ScrapedListing l, string title, out string why)
    {
        why = "";
        var p = PartListingParser.ParseRam(title, ListingFacts(l));
        if (RamNotMemoryRx.IsMatch(title) || RamMultiPackRx.IsMatch(title)) { why = "RAM accessory or a multi-pack of single sticks"; return null; }
        if (p.DdrGeneration == 0 || p.WrongGeneration) { why = "DDR generation not identified"; return null; }
        if (p.UnbufferedEcc) { why = "unbuffered ECC (neither consumer nor registered)"; return null; }
        var typeId = "ddr" + p.DdrGeneration;
        if (p.LaptopDimm) typeId += "-sodimm";
        else if (p.RegisteredMention || p.EccMention) typeId += "-reg";
        var type = PartsCatalog.RamType(typeId);
        if (type == null) { why = $"no RAM family for {typeId}"; return null; }
        // Registered ECC series take only ECC-worded listings; consumer series
        // stay free of ECC and server wording.
        if (type.RegisteredEcc && !(p.RegisteredMention || p.EccMention)) { why = "not ECC memory"; return null; }
        if (!type.RegisteredEcc && p.EccOrServer) { why = "ECC / server memory in a consumer family"; return null; }
        if (p.SticksUnsupported || p.Sticks < 1 || p.Sticks > 8) { why = "unsupported stick count"; return null; }
        if (p.TotalGb <= 0)
        { why = "capacity not stated or multi-capacity pick-list (price is only the cheapest option)"; return null; }
        var series = PartsCatalog.RamSeries.FirstOrDefault(s => s.TypeId == typeId && PartsCatalog.RamCapacityMatches(s.CapacityGb, p.TotalGb));
        if (series == null) { why = $"{type.Name} {p.TotalGb:0} GB is not a tracked capacity"; return null; }
        var perGb = (double)l.Total / p.TotalGb;
        if (perGb < type.MinPerGb || perGb > type.MaxPerGb)
        { why = $"${perGb:F2}/GB outside the sanity range ${type.MinPerGb:F2}-${type.MaxPerGb:F2}"; return null; }

        l.Specs["capacity"] = $"{p.TotalGb:0} GB";
        l.Specs["memory"] = "DDR" + p.DdrGeneration + (p.LaptopDimm ? " SO-DIMM" : "");
        if (p.Sticks > 1) l.Specs["sticks"] = p.Sticks + " x " + (p.TotalGb / p.Sticks).ToString("0.#", CultureInfo.InvariantCulture) + " GB";
        if (p.SpeedMt > 0) l.Specs["speed"] = p.SpeedMt + " MT/s";
        return new PartListing
        {
            Candidate = ToCandidate(l), Series = series, CapacityGb = p.TotalGb, Sticks = p.Sticks, SpeedMt = p.SpeedMt,
        };
    }

    // ------------------------------------------------------------------ shared

    /// <summary>
    /// The facts a listing carries besides its title: a store card's feature
    /// list ("850 W | Full Modular", Newegg) or its attribute chips (eBay's
    /// variant selection, AliExpress's "Black | 120 MM"). Read only where a
    /// title leaves something out.
    /// </summary>
    private static string ListingFacts(ScrapedListing l) =>
        l.Specs.TryGetValue("features", out var f) && f.Length > 0 ? f
        : l.Specs.TryGetValue("chips", out var c) ? c : "";

    /// <summary>
    /// The tail every mapped listing goes through: the store's own "for parts"
    /// wording, the price sanity band, and the review flags that still mean
    /// something for a store listing (open box, refurbished, as-is).
    /// </summary>
    private static bool Finish(PartListing p, ScrapedListing l, string title, out string reason)
    {
        reason = "";
        if (AsIsRx.IsMatch(title)) { reason = "for parts / not working"; return false; }

        var (minUsd, maxUsd) = LocalBounds(p.Series.Kind);
        var total = (double)l.Total;
        if (total < minUsd || total > maxUsd)
        { reason = $"${total:F2} outside the sanity range ${minUsd:F0}-${maxUsd:F0}"; return false; }

        var flags = new List<string>();
        var m = ReviewRx.Match(title);
        if (m.Success)
            flags.Add(Regex.IsMatch(m.Value, @"\bas[-\s]?is\b", O) ? "sold as-is" : $"{m.Value.ToLowerInvariant().Trim()} wording");
        var cond = (l.Condition ?? "").Trim();
        if (cond.Length > 0 && !cond.Equals("New", StringComparison.OrdinalIgnoreCase))
            flags.Add($"store condition: {cond.ToLowerInvariant()}");
        if (p.FlagReason.Length > 0)
            flags.AddRange(p.FlagReason.Split(';').Select(f => f.Trim()).Where(f => f.Length > 0));
        // A store quote without a readable shipping cost must never become a
        // series' best price: it is visible, but it belongs in the review queue
        // behind every listing with a known total.
        if (!l.Shipping.HasValue && !flags.Contains("shipping cost unknown"))
            flags.Add("shipping cost unknown");
        if (flags.Count > 0) p.FlagReason = string.Join("; ", flags.Distinct());
        return true;
    }

    /// <summary>
    /// Price sanity bands for store listings. A store has no $0.99 scam floor,
    /// so the lower bounds sit lower than the eBay ones; the upper bounds still
    /// stop a bundle or a mis-read price from anchoring a series.
    /// </summary>
    public static (double min, double max) LocalBounds(PartKind kind) => kind switch
    {
        PartKind.Cooler => (5.0, 600.0),
        PartKind.Case => (10.0, 900.0),
        PartKind.Monitor => (50.0, 3500.0),
        PartKind.Motherboard => (10.0, 2000.0),
        PartKind.Psu => (10.0, 2000.0),
        PartKind.Charger => (5.0, 400.0),
        PartKind.Accessory => (0.5, 600.0),
        _ => (1.0, 4000.0),
    };

    /// <summary>
    /// Addressable-RGB detection. The title is authoritative; the card's variant
    /// chips (AliExpress: "5 V-3 PIN ARGB", "No RGB") decide only when the title
    /// is silent. A fan that says only "RGB" is a 12 V lamp ring, not
    /// addressable, so it stays out of the ARGB series (it carries rgb=1 instead).
    /// </summary>
    public static bool IsArgb(string text, string chips = "")
    {
        if (ArgbRx.IsMatch(text)) return true;
        if (NonLitRx.IsMatch(text)) return false;
        if (RgbRx.IsMatch(text)) return DrgbPinsRx.IsMatch(text);
        return ArgbRx.IsMatch(chips);
    }

    /// <summary>True when the text names any lighting at all (plain RGB, LED).</summary>
    public static bool HasLighting(string text, string chips = "") => RgbRx.IsMatch(text) || RgbRx.IsMatch(chips);

    /// <summary>
    /// Thermal conductivity in W/mK ("12.5 W/mK", "8.5W/mk", "6.0 W/M-K",
    /// "100W/Mk", "12 W thermal conductivity"). Several values in one title
    /// are a multi-variant listing; the largest is taken.
    /// </summary>
    public static decimal? ParseWmk(string text)
    {
        decimal? best = null;
        foreach (Match m in WmkRx.Matches(text))
            if (Num(m.Groups[1].Value) is var v && v > 0 && v < 500)
                best = best is null ? v : Math.Max(best.Value, v);
        if (best.HasValue) return best;
        foreach (Match m in WmkLooseRx.Matches(text))
            if (Num(m.Groups[1].Value) is var v && v > 0 && v < 500)
                best = best is null ? v : Math.Max(best.Value, v);
        return best;
    }

    private static decimal Num(string s) =>
        decimal.TryParse(s.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0m;

    /// <summary>The paste row id a listing belongs to: the grams bucket
    /// (main metric) x the W/mK tier (second dimension), both from
    /// PartsCatalog. "paste-4g-standard" is a 4 g syringe at 8 to 12 W/mK;
    /// grams 0 is the "size not stated" row.</summary>
    public static string PasteSeries(decimal? wmk, string text, decimal? grams, string? tier = null) => wmk switch
    {
        // v7.9: a product classed by the table (its maker publishes no figure).
        _ when tier is { Length: > 0 } => $"paste-{PasteGramBucket(grams)}g-{tier}",
        null when LiquidMetalRx.IsMatch(text) => $"paste-{PasteGramBucket(grams)}g-liquid-metal",
        null => $"paste-{PasteGramBucket(grams)}g-unrated",
        _ when wmk >= 30 => $"paste-{PasteGramBucket(grams)}g-liquid-metal",
        _ when wmk >= 12 => $"paste-{PasteGramBucket(grams)}g-high",
        _ when wmk >= 8 => $"paste-{PasteGramBucket(grams)}g-standard",
        _ when wmk >= 3 => $"paste-{PasteGramBucket(grams)}g-low",
        _ => $"paste-{PasteGramBucket(grams)}g-basic",
    };

    /// <summary>
    /// Pieces in the offer: 3 for a "3 Pack" of fans, 100 for "100pcs" of ties.
    /// AliExpress shows the price of the cheapest variant, so when a title
    /// names several counts ("500/200/100Pcs") the smallest is the one the
    /// price belongs to. 1 when no count is stated.
    /// </summary>
    public static int PackCount(string text)
    {
        int? n = null;
        foreach (Match m in CountWordRx.Matches(text))
            if (int.TryParse(m.Groups[1].Value, out var v) && v is >= 1 and <= 2000)
                n = n is null ? v : Math.Min(n.Value, v);
        if (n.HasValue) return Math.Max(1, n.Value);
        foreach (Match m in TimesCountRx.Matches(text))
            if (int.TryParse(m.Groups[1].Value, out var v) && v is >= 2 and <= 1000)
                n = n is null ? v : Math.Min(n.Value, v);
        if (n.HasValue) return n.Value;
        foreach (Match m in XCountRx.Matches(text))
            if (int.TryParse(m.Groups[1].Value, out var v) && v is >= 2 and <= 200)
                n = n is null ? v : Math.Min(n.Value, v);
        if (n.HasValue) return n.Value;
        var in1 = InOneRx.Match(text);
        if (in1.Success && int.TryParse(in1.Groups[1].Value, out var k) && k is >= 2 and <= 64) return k;
        return 1;
    }

    /// <summary>120 or 140 for a case-fan text ("140mm", "12CM", "120x120x25mm");
    /// 0 when neither is named.</summary>
    public static int FanSizeMm(string text)
    {
        var m = FanSizeRx.Match(text);
        if (!m.Success) return 0;
        if (m.Groups[2].Success) return int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 10;
        return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // ---- small spec helpers ----

    private static string SpecExact(IReadOnlyDictionary<string, string> specs, string key)
    {
        foreach (var (k, v) in specs)
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
        return "";
    }

    /// <summary>The value of the most specific specification whose NAME contains
    /// one of the needles ("side panel" matches "Side Panel Window: Yes").</summary>
    private static string SpecContains(IReadOnlyDictionary<string, string> specs, params string[] needles)
    {
        string? bestKey = null;
        var bestVal = "";
        foreach (var (k, v) in specs)
        {
            if (string.IsNullOrWhiteSpace(v)) continue;
            foreach (var n in needles)
            {
                if (!k.Contains(n, StringComparison.OrdinalIgnoreCase)) continue;
                if (bestKey == null || k.Length < bestKey.Length) { bestKey = k; bestVal = v.Trim(); }
                break;
            }
        }
        return bestVal;
    }

    private static string Join(string a, string b) =>
        string.IsNullOrEmpty(a) ? b : string.IsNullOrEmpty(b) ? a : a + "; " + b;

    /// <summary>Writes a spec value for the listings drawer; an empty value
    /// removes the key instead of leaving a blank line.</summary>
    private static void Put(Dictionary<string, string> specs, string key, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) specs.Remove(key);
        else specs[key] = value.Trim();
    }

    public static ListingCandidate ToCandidate(ScrapedListing l) => new()
    {
        ItemId = l.ItemId,
        Title = l.Title,
        Url = l.Url,
        Price = l.Price,
        Shipping = l.Shipping,
        Currency = l.Currency,
        Condition = l.Condition,
        ConditionId = l.Condition.Equals("New", StringComparison.OrdinalIgnoreCase) ? "1000"
            : l.Condition.Equals("Open Box", StringComparison.OrdinalIgnoreCase) ? "1500" : "3000",
        Seller = l.Seller,
        PrimaryCategory = l.Category,
        ImageUrl = l.ImageUrl,
    };
}
