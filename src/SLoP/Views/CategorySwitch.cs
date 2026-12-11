namespace SLoP.Views;

/// <summary>v7.9 (UI-08): whether the header's List/Chart switch belongs on the page
/// that is on screen. The switch used to be shown whenever a category had ever been
/// opened, so it sat on Scan, Build wizard and Settings as well - and clicking
/// "Chart" there jumped back to the last category's chart. Kept free of Avalonia
/// types so the rule is testable without a window.</summary>
internal static class CategorySwitch
{
    /// <summary>True only on the active category's own list or chart page.</summary>
    public static bool Shown(bool onListPage, bool onChartPage) => onListPage || onChartPage;
}
