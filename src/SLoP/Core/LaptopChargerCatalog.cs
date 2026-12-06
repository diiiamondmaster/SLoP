using System;

namespace SLoP.Core;

/// <summary>
/// v6.3: the charger a gaming laptop needs, by brand and GPU class. The owner
/// asked to know which charger a machine should have and to scan that market
/// separately - the laptop row shows "needs 180W barrel", and the charger page
/// is the wattage series that matches it. These are the common OEM bricks; a
/// specific model can differ, so the UI always says "verify the tip".
/// </summary>
public static class LaptopChargerCatalog
{
    /// <summary>The wattage series the scan tracks (must match PartsCatalog.ChargerTypes).</summary>
    public static readonly int[] TrackedWattages = { 65, 90, 120, 150, 170, 180, 230, 280, 330 };

    /// <summary>The charger requirement for a laptop: "180W barrel 7.4mm",
    /// "170W slim tip", "230W USB-C"...</summary>
    public static string Required(string brand, string gpu)
    {
        var watts = WattageFor(brand, gpu);
        var connector = ConnectorFor(brand, watts);
        return $"{watts}W {connector}";
    }

    /// <summary>The nearest tracked charger series id ("charger-180w").</summary>
    public static string SeriesIdFor(string brand, string gpu)
    {
        var watts = WattageFor(brand, gpu);
        var best = TrackedWattages[0];
        foreach (var w in TrackedWattages)
            if (Math.Abs(w - watts) < Math.Abs(best - watts)) best = w;
        return $"charger-{best}w";
    }

    /// <summary>Typical OEM brick wattage by GPU class. A machine can ship with a
    /// bigger brick than the GPU strictly needs (CPU + charging headroom), so
    /// these are the common sizes, not a power-draw calculation.</summary>
    public static int WattageFor(string gpu) => WattageFor("", gpu);

    /// <summary>Brand-aware wattage: Lenovo ships 170W bricks where other brands
    /// ship 180W, and Dell/Alienware sometimes 240W/330W.</summary>
    public static int WattageFor(string brand, string gpu)
    {
        var g = (gpu ?? "").ToUpperInvariant();
        var b = (brand ?? "").ToUpperInvariant();
        var watts = WattageForGpu(g);
        if (b.Contains("LENOVO") && watts == 180) return 170;
        if ((b.Contains("DELL") || b.Contains("ALIENWARE")) && watts >= 280) return 330;
        return watts;
    }

    private static int WattageForGpu(string g)
    {
        if (g.Contains("4080") || g.Contains("5080") || g.Contains("5090")) return 330;
        if (g.Contains("4070") || g.Contains("5070") || g.Contains("3080") ||
            g.Contains("3070 TI") || g.Contains("2080")) return 280;
        if (g.Contains("3070") || g.Contains("4060") || g.Contains("2070") ||
            g.Contains("5060")) return 230;
        if (g.Contains("3060") || g.Contains("4050") || g.Contains("2060") ||
            g.Contains("1660 TI")) return 180;
        if (g.Contains("3050") || g.Contains("1650")) return 150;
        return 150;
    }

    /// <summary>The connector family each brand commonly uses. "barrel 7.4mm" is
    /// the Dell/HP large barrel, "barrel 5.5mm" the MSI/Acer/Gigabyte small
    /// barrel, "slim tip" Lenovo's rectangular plug, "USB-C" the modern
    /// single-cable bricks.</summary>
    public static string ConnectorFor(string brand, int watts)
    {
        var b = (brand ?? "").ToUpperInvariant();
        if (b.Contains("LENOVO")) return "slim tip";
        if (b.Contains("DELL") || b.Contains("ALIENWARE")) return "barrel 7.4mm";
        if (b.Contains("HP") || b.Contains("HEWLETT")) return "barrel 7.4mm";
        if (b.Contains("ASUS")) return watts >= 280 ? "barrel 6.0mm" : "barrel 6.0mm";
        if (b.Contains("MSI")) return "barrel 5.5mm";
        if (b.Contains("ACER") || b.Contains("PREDATOR") || b.Contains("NITRO")) return "barrel 5.5mm";
        if (b.Contains("GIGABYTE") || b.Contains("AORUS")) return "barrel 5.5mm";
        if (b.Contains("RAZER")) return "USB-C";
        if (b.Contains("APPLE") || b.Contains("MACBOOK")) return "USB-C";
        if (b.Contains("MICROSOFT") || b.Contains("SURFACE")) return "USB-C";
        if (b.Contains("SAMSUNG")) return "USB-C";
        return "barrel 5.5mm";
    }
}
