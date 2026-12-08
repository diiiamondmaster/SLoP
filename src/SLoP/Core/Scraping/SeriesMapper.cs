using System;
using System.Linq;
using System.Text.RegularExpressions;
using SLoP.Core.Scraping;

namespace SLoP.Core.Scraping;

/// <summary>Maps a scraped listing onto one of the tracked <see cref="PartSeries"/>.
/// The same parsers the eBay pipeline uses do the work: a Newegg case title is
/// parsed by <see cref="PartListingParser.ParseCase"/>, a board by
/// <see cref="MoboParser"/>, etc. A listing that maps to no series is skipped -
/// never forced into the nearest one.</summary>
public static class SeriesMapper
{
    public static PartSeries? Map(ScrapedListing l)
    {
        if (l.SourceItemId.StartsWith("newegg:", StringComparison.Ordinal) ||
            l.Source.Equals("newegg", StringComparison.OrdinalIgnoreCase))
            return MapNewegg(l);
        return MapAliExpress(l);
    }

    private static PartSeries? MapNewegg(ScrapedListing l)
    {
        var title = l.Title;
        if (l.Category.IndexOf("monitor", StringComparison.OrdinalIgnoreCase) >= 0 ||
            Regex.IsMatch(title, @"\bmonitor\b", RegexOptions.IgnoreCase))
            return MapMonitor(title);
        if (Regex.IsMatch(title, @"\bcooler\b|\bAIO\b|liquid", RegexOptions.IgnoreCase))
            return MapCooler(title);
        if (Regex.IsMatch(title, @"\bmotherboard\b", RegexOptions.IgnoreCase))
            return MapMobo(title);
        if (Regex.IsMatch(title, @"\bfan\b", RegexOptions.IgnoreCase))
            return MapFan(title);
        if (Regex.IsMatch(title, @"\bwi-?fi\b|wireless", RegexOptions.IgnoreCase))
            return MapWifi(title);
        if (l.Category.IndexOf("case", StringComparison.OrdinalIgnoreCase) >= 0 ||
            Regex.IsMatch(title, @"\b(?:computer\s+)?case\b", RegexOptions.IgnoreCase))
            return MapCase(title);
        return null;
    }

    private static PartSeries? MapAliExpress(ScrapedListing l)
    {
        var title = l.Title;
        if (Regex.IsMatch(title, @"\bmotherboard\b", RegexOptions.IgnoreCase)) return MapMobo(title);
        if (Regex.IsMatch(title, @"\bcooler\b|\bAIO\b|liquid", RegexOptions.IgnoreCase)) return MapCooler(title);
        if (Regex.IsMatch(title, @"\bwi-?fi\b|wireless", RegexOptions.IgnoreCase)) return MapWifi(title);
        if (Regex.IsMatch(title, @"\bfan\b", RegexOptions.IgnoreCase)) return MapFan(title);
        return null;
    }

    public static PartSeries? MapCase(string title)
    {
        var p = PartListingParser.ParseCase(title);
        if (p.Accessory || p.FormFactor.Length == 0) return null;
        var matx = p.FormFactor is "mATX" or "ITX";
        var solid = p.SidePanel == "solid";
        return PartsCatalog.Find(matx ? (solid ? "case-matx-solid" : "case-matx")
                                      : (solid ? "case-atx-solid" : "case-atx"));
    }

    public static PartSeries? MapMonitor(string title)
    {
        var p = PartListingParser.ParseMonitor(title);
        if (p.Inches is < 20 or > 45 || p.Accessory) return null;
        var band = PartListingFilter.MonitorBandOf(p.Inches);
        if (band == 0) return null;
        var res = p.Resolution.Length > 0 ? p.Resolution.ToLowerInvariant() : "1080p";
        var id = $"mon-{band}-{res}" + (p.Panel == "OLED" ? "-oled" : "");
        return PartsCatalog.Find(id);
    }

    public static PartSeries? MapMobo(string title)
    {
        var p = MoboParser.Parse(title);
        if (p.Socket.Length == 0 || p.OemOrLaptop || p.ComboBundle) return null;
        return PartsCatalog.MotherboardSeries.FirstOrDefault(s => s.CapacityLabel == p.Socket);
    }

    public static PartSeries? MapCooler(string title)
    {
        var p = PartListingParser.ParseCooler(title);
        if (p.Accessory) return null;
        var m = Regex.Match(title, @"\b(240|280|360)\s*mm\b", RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var mm))
            return PartsCatalog.Find($"cooler-aio-{mm}");
        return PartsCatalog.Find("cooler-air");
    }

    public static PartSeries? MapWifi(string title)
    {
        if (Regex.IsMatch(title, @"\bpcie\b|pci-?e\b|\bm\.2\b", RegexOptions.IgnoreCase))
            return PartsCatalog.Find("wifi-pcie");
        return PartsCatalog.Find("wifi-usb");
    }

    public static PartSeries? MapFan(string title)
    {
        // A case sold "with 5 fans" is a case, not a fan. Require the fan to be
        // the product (case fan, fan hub, fan pack) rather than an included part.
        if (Regex.IsMatch(title, @"\b(?:pc\s+)?case\b|\btower\b|\bchassis\b", RegexOptions.IgnoreCase) &&
            !Regex.IsMatch(title, @"\bcase\s+fan\b", RegexOptions.IgnoreCase))
            return null;
        if (Regex.IsMatch(title, @"\b140\s*mm\b", RegexOptions.IgnoreCase)) return PartsCatalog.Find("fan-140");
        return PartsCatalog.Find("fan-120");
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
