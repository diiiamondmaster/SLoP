using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace GPUScout.Tests;

/// <summary>v6.1.2 - the source-level pin for the owner report "coolers, cases,
/// monitors and laptops do not show up in the actual listing browser or the
/// graph": every page registered in AllDataPages() must also appear in the
/// RefreshIfShown chain. In v6.0-v6.1.1 the eight v6.x pages were marked dirty
/// but never refreshed, so they showed NOTHING after a scan while the wizard
/// (which was in the chain) happily picked parts.</summary>
public class V612UiWiringTests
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

    private static (string allDataPages, string refreshChain)? LoadMainWindow()
    {
        var file = FindRepoFile("src", "GPUScout", "MainWindow.axaml.cs");
        if (file == null) return null;
        var src = File.ReadAllText(file);
        var allPages = Regex.Match(src,
            @"private Control\[\] AllDataPages\(\) => new Control\[\]\s*\{(.*?)\};",
            RegexOptions.Singleline);
        var refresh = Regex.Match(src,
            @"private void RefreshIfShown\(Control\? page\)(.*?)\n    \}",
            RegexOptions.Singleline);
        if (!allPages.Success || !refresh.Success) return null;
        return (allPages.Groups[1].Value, refresh.Groups[1].Value);
    }

    [Fact]
    public void Every_Data_Page_Is_In_The_Refresh_Chain()
    {
        var files = LoadMainWindow();
        Assert.True(files != null, "MainWindow.axaml.cs or its blocks not found - parser drifted?");
        var (allPages, refresh) = files!.Value;
        var pageNames = allPages.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim().TrimEnd(';'))
            .Where(p => p.Length > 0 && char.IsLetterOrDigit(p[0]))
            .ToList();
        Assert.True(pageNames.Count >= 21, $"expected the full page set, found {pageNames.Count}");
        foreach (var page in pageNames)
        {
            Assert.True(refresh.Contains($"ReferenceEquals(page, {page})"),
                $"{page} is registered in AllDataPages() but NEVER refreshed - its data pages would show stale/empty content (the v6.1.2 owner report).");
        }
        // The report-caught categories specifically.
        foreach (var must in new[] { "CoolerListPage", "CoolerHistoryPage", "CaseListPage", "CaseHistoryPage",
                                     "MonitorListPage", "MonitorHistoryPage", "LaptopListPage", "LaptopHistoryPage" })
            Assert.Contains($"ReferenceEquals(page, {must})", refresh);
    }

    [Fact]
    public void Automation_Report_Covers_Every_Category()
    {
        var file = FindRepoFile("src", "GPUScout", "MainWindow.axaml.cs");
        if (file == null) return; // source tree not reachable - skip
        var src = File.ReadAllText(file);
        // v6.1.2: the --shots report must include the four v6.x category lists,
        // so an empty page cannot hide from the CLI again.
        foreach (var must in new[] { "(\"cooler-list\"", "(\"case-list\"", "(\"monitor-list\"", "(\"laptop-list\"" })
            Assert.Contains(must, src);
    }

    [Fact]
    public void WhatIf_Drawer_Renders_Every_Pivot()
    {
        var file = FindRepoFile("src", "GPUScout", "Views", "WizardPage.axaml.cs");
        if (file == null) return;
        var src = File.ReadAllText(file);
        // Every pivot string the solver produced must reach the drawer.
        var render = Regex.Match(src, @"foreach \(var pivot in result\.Pivots\)(.*?)WhatIfDrawer\.IsVisible",
            RegexOptions.Singleline);
        Assert.True(render.Success, "RenderResults pivot loop not found - parser drifted?");
        Assert.Contains("WhatIfList.Children.Add", render.Groups[1].Value);
    }
}
