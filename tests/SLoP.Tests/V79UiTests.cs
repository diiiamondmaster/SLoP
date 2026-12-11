using System;
using System.Globalization;
using System.IO;
using System.Linq;
using SLoP.Core;
using SLoP.Views;
using Xunit;

namespace SLoP.Tests;

/// <summary>v7.9 UI package: the behaviour of the views that can be tested without
/// rendering anything - pure helpers the pages delegate to, and source-level wiring
/// claims (read from the XAML / code-behind as text, the way UiWiringTests does).
/// Nothing here proves how a control looks; the status file lists every change as
/// "[unverified rendering]".</summary>
public class V79UiTests
{
    /// <summary>Locates a file of the source tree from the test binary (walks up from
    /// the output folder); null when the sources are not next to the build output.</summary>
    private static string? FindRepoFile(params string[] rel)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 9 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(rel.Prepend(dir.FullName).ToArray());
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? Source(params string[] rel)
    {
        var path = FindRepoFile(rel);
        return path == null ? null : File.ReadAllText(path);
    }

    // ------------------------------------------------------------ UI-07 (D3)

    [Fact]
    public void Every2hDay_Preset_Writes_0800_To_2200()
    {
        // The button is labelled "Every 2h (8-22)": the old code wrote
        // 14:00 .. 28:00, so the three times past midnight were dropped and the
        // schedule never ran before 14:00.
        Assert.Equal(
            new[] { "08:00", "10:00", "12:00", "14:00", "16:00", "18:00", "20:00", "22:00" },
            ScanPresets.Every2hDay());
    }

    [Theory]
    [InlineData("Every3h", 8)]
    [InlineData("Every2hDay", 8)]
    [InlineData("FourDaily", 4)]
    [InlineData("Hourly", 24)]
    public void Every_Preset_Writes_Real_Times_Of_Day(string preset, int count)
    {
        var times = preset switch
        {
            "Every3h" => ScanPresets.Every3h(),
            "Every2hDay" => ScanPresets.Every2hDay(),
            "FourDaily" => ScanPresets.FourDaily(),
            _ => ScanPresets.Hourly(),
        };
        Assert.Equal(count, times.Length);
        Assert.All(times, t => Assert.True(ScanPresets.IsTimeOfDay(t), $"{preset} wrote {t}"));
        Assert.Equal(times, AppSettings.SanitizeTimes(times));
    }

    [Fact]
    public void Presets_Do_Not_Depend_On_The_System_Culture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "fr-FR", "tr-TR", "de-DE" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Assert.StartsWith("08:00", ScanPresets.Every2hDay()[0]);
                Assert.Equal("22:00", ScanPresets.Every2hDay()[^1]);
                Assert.True(ScanPresets.IsTimeOfDay("22:00"));
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory]
    [InlineData("24:00")]
    [InlineData("28:00")]
    [InlineData("8:00")]
    [InlineData("99:99")]
    [InlineData("")]
    [InlineData(null)]
    public void IsTimeOfDay_Refuses_Anything_That_Is_Not_HHmm_On_The_Clock(string? text) =>
        Assert.False(ScanPresets.IsTimeOfDay(text));

    [Fact]
    public void ScanPage_Saves_Presets_Through_The_Tested_Gate()
    {
        var code = Source("src", "SLoP", "Views", "ScanPage.axaml.cs");
        if (code == null) return;
        Assert.Contains("SetTimes(ScanPresets.Every2hDay())", code);
        Assert.Contains("times.Any(t => !ScanPresets.IsTimeOfDay(t))", code);
        // the formula that produced 28:00 must not come back
        Assert.DoesNotContain("8 + i * 2 - 2", code);
    }

    // ------------------------------------------------------------ UI-08 (D3)

    [Theory]
    [InlineData(true, false, true)]    // the category's list page
    [InlineData(false, true, true)]    // the category's chart page
    [InlineData(false, false, false)]  // Scan, Build wizard, Settings
    public void ViewSwitch_Is_Shown_Only_On_The_Category_Pages(bool onList, bool onChart, bool shown) =>
        Assert.Equal(shown, CategorySwitch.Shown(onList, onChart));

    [Fact]
    public void MainWindow_Hides_The_Switch_When_The_Page_Has_No_Chart()
    {
        var code = Source("src", "SLoP", "MainWindow.axaml.cs");
        if (code == null) return;
        // v7.9: visibility follows the page on screen. "ViewToggle.IsVisible =
        // _activePair != null" kept the switch on Scan, Wizard and Settings, where
        // it jumped back to the last category.
        Assert.Contains("ViewToggle.IsVisible = CategorySwitch.Shown(isList, isChart);", code);
        Assert.DoesNotContain("ViewToggle.IsVisible = _activePair != null;", code);
        // the segment handlers stay the only way to switch, and they still refuse
        // to navigate when no category is active
        Assert.Matches(@"private void ShowView\(bool list\)\s*\{\s*if \(_activePair is not \{ \} pair\) return;", code);
    }

    // ------------------------------------------------------------ UI-44 (D3)

    [Fact]
    public void The_Run_Time_Window_Title_Is_The_XAML_Title()
    {
        var axaml = Source("src", "SLoP", "MainWindow.axaml");
        if (axaml == null) return;
        // The XAML title is what shows before any code runs; the run-time title used
        // to replace it with a second name ("SLoP - eBay Deal Hunter").
        var xamlTitle = System.Text.RegularExpressions.Regex.Match(axaml, @"Title=""([^""]+)""").Groups[1].Value;
        Assert.Equal("SLoP - Scraped List of Parts", xamlTitle);
        Assert.Equal(ProductName.Title, xamlTitle);
        Assert.Equal(xamlTitle, ProductName.WindowTitle(false));
        Assert.StartsWith(xamlTitle + " (", ProductName.WindowTitle(true));
    }

    [Fact]
    public void About_Text_Uses_The_One_Product_Name()
    {
        var main = Source("src", "SLoP", "MainWindow.axaml.cs");
        var settings = Source("src", "SLoP", "Views", "SettingsPage.axaml.cs");
        if (main == null || settings == null) return;
        Assert.Contains("Title = ProductName.WindowTitle(AppServices.DemoMode);", main);
        Assert.Contains("ProductName.About(v)", settings);

        var about = ProductName.About(new Version(7, 9, 0));
        Assert.StartsWith("SLoP v7.9.0 - Scraped List of Parts. ", about);
        Assert.Contains(ProductName.Description, about);
        // no second name is left in the code of either file
        Assert.DoesNotContain("eBay deal hunter", CodeOnly(main), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("eBay deal hunter", CodeOnly(settings), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Roadmap_Box_Lists_Only_What_Is_Still_Planned()
    {
        var axaml = Source("src", "SLoP", "MainWindow.axaml");
        if (axaml == null) return;
        var start = axaml.IndexOf("Text=\"ON THE ROADMAP\"", StringComparison.Ordinal);
        Assert.True(start > 0);
        var box = axaml[start..axaml.IndexOf("</Border>", start, StringComparison.Ordinal)];
        var items = System.Text.RegularExpressions.Regex.Matches(box, @"<TextBlock Text=""([^""]+)""")
            .Select(m => m.Groups[1].Value)
            .Where(t => t != "ON THE ROADMAP")
            .ToList();
        // coolers, cases, monitors and small parts have shipped and must not be
        // announced as "on the roadmap"
        Assert.Equal(new[] { "Laptop mini-wizard on the build engine", "Linux build and a hosted web version" }, items);
    }

    // ------------------------------------------------------------ UI-45 (D3)

    [Fact]
    public void Data_Folder_Texts_Print_The_Real_Path()
    {
        Assert.Equal(Core.AppSettings.SettingsDir, DataFolders.Root);
        Assert.Equal(Path.Combine(Core.AppSettings.SettingsDir, "backups"), DataFolders.Backups);
        Assert.Equal(Path.Combine(Core.AppSettings.SettingsDir, "logs", "update.log"), DataFolders.UpdateLog);

        var main = Source("src", "SLoP", "MainWindow.axaml.cs");
        var settings = Source("src", "SLoP", "Views", "SettingsPage.axaml.cs");
        var update = Source("src", "SLoP", "Views", "UpdateDialog.axaml.cs");
        if (main == null || settings == null || update == null) return;
        Assert.Contains("FooterDataPath.Text = $\"All data stays local in {DataFolders.Root}\";", main);
        Assert.Contains("Backups go to {DataFolders.Backups}.", settings);
        Assert.Contains("Update progress is written to {DataFolders.UpdateLog}.", update);

        // the Windows-only literal is gone from every text the owner reads
        foreach (var file in new[]
                 {
                     "src/SLoP/MainWindow.axaml", "src/SLoP/Views/SettingsPage.axaml",
                     "src/SLoP/MainWindow.axaml.cs", "src/SLoP/Views/SettingsPage.axaml.cs",
                     "src/SLoP/Views/UpdateDialog.axaml.cs",
                 })
            Assert.DoesNotContain("%APPDATA%", CodeOnly(Source(file) ?? ""));
    }

    /// <summary>The file without its `//` comment lines, so a comment that quotes
    /// an old wording does not count as that wording still being shown.</summary>
    private static string CodeOnly(string text) =>
        string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    // ------------------------------------------------------------ UI-46 (D3)

    [Fact]
    public void Charger_History_Page_Gets_A_Subtitle()
    {
        var code = Source("src", "SLoP", "MainWindow.axaml.cs");
        if (code == null) return;
        // every history page names what it plots; the charger chart fell through to ""
        var branch = System.Text.RegularExpressions.Regex.Match(code,
            @"ReferenceEquals\(_activePage, ChargerHistoryPage\)\)\s*(?://[^\n]*\n\s*)?PageSubtitle\.Text = ""([^""]+)"";");
        Assert.True(branch.Success, "UpdatePageSubtitle needs a ChargerHistoryPage branch");
        Assert.Contains("shipping included", branch.Groups[1].Value);
    }

    [Fact]
    public void MainWindow_Keeps_The_Minimum_Window_Size() =>
        // the limit for every v7.9 UI change: the minimum stays 1100 x 700
        Assert.Contains("MinWidth=\"1100\" MinHeight=\"700\"", Source("src", "SLoP", "MainWindow.axaml") ?? "");
}
