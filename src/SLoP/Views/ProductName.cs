using System;

namespace SLoP.Views;

/// <summary>v7.9 (UI-44): the one name and the one description of the app. The
/// window used to carry three names - "SLoP - Scraped List of Parts" in the XAML,
/// "SLoP - eBay Deal Hunter" at run time and "eBay deal hunter for GPUs, RAM and
/// drives" in the About text - so the title bar, the taskbar and the About box
/// disagreed. Every run-time text now reads the name from here.</summary>
internal static class ProductName
{
    /// <summary>The window title. MainWindow.axaml carries the same literal (it is
    /// shown before any code runs); V79UiTests pins that the two agree.</summary>
    public const string Title = "SLoP - Scraped List of Parts";

    /// <summary>What the app is, in one line (the About box).</summary>
    public const string Description =
        "Finds used PC parts on eBay, Newegg and AliExpress, ranks them by shipping-included price, keeps their price history and builds the cheapest PC for a performance target.";

    /// <summary>The title bar and taskbar text. Demo data keeps its own marker so a
    /// screenshot of the demo can never be mistaken for the owner's real prices.</summary>
    public static string WindowTitle(bool demoMode) => demoMode ? Title + " (DEMO MODE)" : Title;

    /// <summary>First sentence of the About box.</summary>
    public static string About(Version version) =>
        $"SLoP v{version.Major}.{version.Minor}.{version.Build} - Scraped List of Parts. {Description}";
}
