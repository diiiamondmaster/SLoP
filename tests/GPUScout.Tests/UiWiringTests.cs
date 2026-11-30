using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace GPUScout.Tests;

/// <summary>Source-level wiring tests for the navigation registry (v2.0.1).
///
/// v2.0.0 shipped with three UI wiring bugs that no logic test could see, because the
/// logic was fine - the pages were simply never displayed:
///  1. ShowPage flipped IsVisible for the six v1.6-era pages only, so every page added
///     later (PSU/CPU/board lists + charts) never became visible: clicking their nav
///     entries blanked the content area - "nothing is showing up under the new
///     categories" on a fully scanned database.
///  2. AllDataPages() (the dirty-page set that drives first-load and post-scan
///     refreshes) also missed the six new pages, so they would have stayed empty
///     even if visible.
///  3. PartsListPage.Init(Motherboard) filled the Category combo with DRIVE families,
///     so the board list filtered itself down to zero rows.
///
/// These tests parse MainWindow.axaml / MainWindow.axaml.cs and PartsListPage.axaml.cs
/// so a page (or combo branch) can never again be forgotten: every page declared in
/// the XAML must be in the navigation registry (visibility + title) and - unless it is
/// Scan/Settings - in AllDataPages(). They run against the source tree; if the sources
/// cannot be located (published test layout) they are skipped.</summary>
public class UiWiringTests
{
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

    private static (string axaml, string code)? LoadMainWindow()
    {
        var axaml = FindRepoFile("src", "GPUScout", "MainWindow.axaml");
        var code = FindRepoFile("src", "GPUScout", "MainWindow.axaml.cs");
        Assert.False(axaml != null && code == null, $"found {axaml} but not MainWindow.axaml.cs - parser drifted?");
        return axaml == null || code == null ? null
            : (File.ReadAllText(axaml), File.ReadAllText(code));
    }

    /// <summary>Every page control declared in the window XAML (takes the file CONTENT).</summary>
    private static HashSet<string> XamlPages(string axaml) =>
        Regex.Matches(axaml, @"<v:\w+\s+x:Name=""(\w+Page)""")
             .Select(m => m.Groups[1].Value)
             .ToHashSet();

    /// <summary>Page names in the _navPages registry initializer (drives visibility + titles).</summary>
    private static HashSet<string> RegistryPages(string code)
    {
        var m = Regex.Match(code, @"_navPages = new \(Control page, Button nav, string title\)\[\]\s*\{(.*?)\};",
                            RegexOptions.Singleline);
        Assert.True(m.Success, "MainWindow must define the _navPages registry (v2.0.1 pattern).");
        return Regex.Matches(m.Groups[1].Value, @"\((\w+), \w+, ""[^""]*""\)")
                    .Select(x => x.Groups[1].Value)
                    .ToHashSet();
    }

    /// <summary>Page names listed in AllDataPages() (the dirty-page set).</summary>
    private static HashSet<string> AllDataPagesSource(string code)
    {
        var m = Regex.Match(code, @"AllDataPages\(\) => new Control\[\]\s*\{(.*?)\};", RegexOptions.Singleline);
        Assert.True(m.Success, "MainWindow must define AllDataPages().");
        return Regex.Matches(m.Groups[1].Value, @"\b(\w+Page)\b")
                    .Select(x => x.Groups[1].Value)
                    .ToHashSet();
    }

    [Fact]
    public void Every_Xaml_Page_Is_In_The_Navigation_Registry()
    {
        var files = LoadMainWindow();
        if (files == null) return; // source tree not reachable - skip
        var xaml = XamlPages(files.Value.axaml);
        var registry = RegistryPages(files.Value.code);
        Assert.True(xaml.Count > 0, "no pages found in MainWindow.axaml - parser drifted?");
        var missing = xaml.Except(registry).ToList();
        var extra = registry.Except(xaml).ToList();
        Assert.True(missing.Count == 0,
            $"pages declared in XAML but MISSING from the _navPages registry (they would never become visible): {string.Join(", ", missing)}");
        Assert.True(extra.Count == 0,
            $"pages in the registry but not declared in XAML: {string.Join(", ", extra)}");
    }

    [Fact]
    public void Every_Nav_Button_Pages_Through_The_Registry()
    {
        var files = LoadMainWindow();
        if (files == null) return;
        var code = files.Value.code;
        var registry = RegistryPages(code);
        foreach (Match m in Regex.Matches(code, @"ShowPage\((\w+), (\w+)\);"))
        {
            var page = m.Groups[1].Value;
            Assert.True(registry.Contains(page),
                $"ShowPage({page}, ...) is called from a nav button but {page} is not in the _navPages registry - clicking that nav would show nothing (the v2.0.0 bug).");
        }
    }

    [Fact]
    public void AllDataPages_Covers_Every_Data_Page()
    {
        var files = LoadMainWindow();
        if (files == null) return;
        var code = files.Value.code;
        var registry = RegistryPages(code);
        var dataPages = AllDataPagesSource(code);
        // Scan and Settings have no data to refresh; every other page must be dirty-tracked,
        // or it stays empty on first open and stale after scans.
        var expected = registry.Except(new[] { "ScanPage", "SettingsPage" }).ToHashSet();
        var missing = expected.Except(dataPages).ToList();
        Assert.True(missing.Count == 0,
            $"pages MISSING from AllDataPages() (they would never load on first open / never refresh after a scan): {string.Join(", ", missing)}");
    }

    [Fact]
    public void PartsListPage_Has_A_ComboType_Branch_For_Every_Part_Kind()
    {
        // v2.0.0 bug #3: PartKind.Motherboard fell into the drive branch of Init(),
        // so the Category combo filled with DRIVE families and the board list
        // filtered itself down to zero rows.
        var code = FindRepoFile("src", "GPUScout", "Views", "PartsListPage.axaml.cs");
        if (code == null) return;
        var src = File.ReadAllText(code);
        var m = Regex.Match(src, @"ComboType\.Items\.Clear\(\);(.*?)private string\? SelectedTypeId",
                            RegexOptions.Singleline);
        Assert.True(m.Success, "PartsListPage.Init combo-population block not found - parser drifted?");
        var block = m.Groups[1].Value;
        Assert.Contains("kind == PartKind.Psu", block);
        Assert.Contains("kind == PartKind.Motherboard", block);
    }
}
