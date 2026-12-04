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

/// <summary>v4.0 - source-level wiring tests for the build wizard UI
/// (Views/WizardPage.axaml + .axaml.cs, the owner implementation sheet's
/// wizard flow): the three steps, the branching inputs, the four archetype
/// cards with Exclude buttons and the compare tray. These pin the sheet's
/// UI structure so a page control cannot silently disappear.</summary>
public class WizardUiWiringTests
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

    private static (string axaml, string code)? LoadWizardPage()
    {
        var axaml = FindRepoFile("src", "GPUScout", "Views", "WizardPage.axaml");
        var code = FindRepoFile("src", "GPUScout", "Views", "WizardPage.axaml.cs");
        return axaml == null || code == null ? null : (File.ReadAllText(axaml), File.ReadAllText(code));
    }

    private static string? LoadCoreFile(string name) =>
        FindRepoFile("src", "GPUScout", "Core", name);

    [Fact]
    public void Wizard_Page_Step_Structure_Is_Complete()
    {
        var files = LoadWizardPage();
        if (files == null) return; // source tree not reachable - skip
        var axaml = files.Value.axaml;
        // Step 1: presets + advanced slot overrides.
        Assert.Contains("PresetPanel", axaml);
        Assert.Contains("ChkAdvanced", axaml);
        Assert.Contains("SlotGrid", axaml);
        // Step 2: owned hardware selector.
        Assert.Contains("OwnedPickers", axaml);
        // Step 3: branching requirements (v4.1 chips + popups).
        Assert.Contains("BudgetBox", axaml);
        Assert.Contains("WorkloadPanel", axaml);
        Assert.Contains("SettingsSlider", axaml);
        Assert.Contains("RamChipsPanel", axaml);
        Assert.Contains("ChkAio", axaml);
        Assert.Contains("ResolutionPanel", axaml);
        Assert.Contains("RefreshPanel", axaml);
        Assert.Contains("ChkDefect", axaml);
        Assert.Contains("BtnMonitorConfig", axaml);
        Assert.Contains("StorageCombo", axaml);
        // Results: build cards + what-if drawer + compare tray.
        Assert.Contains("BuildCards", axaml);
        Assert.Contains("WhatIfDrawer", axaml);
        Assert.Contains("CompareTray", axaml);
        Assert.Contains("CompareList", axaml);
    }

    [Fact]
    public void Wizard_Page_Branching_Visibility_Rules_Follow_The_Sheet()
    {
        var files = LoadWizardPage();
        if (files == null) return;
        var code = files.Value.code;
        var m = System.Text.RegularExpressions.Regex.Match(code,
            @"private void RebuildStep3\(\)(.*?)\n    \}", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(m.Success, "RebuildStep3() not found - parser drifted?");
        var body = m.Groups[1].Value;
        // Target display (resolution/refresh) is required whenever a GPU or CPU
        // is active, or when a monitor is being bought (v4.1: it is not a
        // monitor-only choice - it drives the CPU-GPU pairing).
        Assert.Contains("TargetPanel.IsVisible = gpuActive || cpuActive || monitorNeed", body);
        // RAM panel: shown when RAM OR CPU is active (the sheet: RAM capacity
        // matters the moment either is in play).
        Assert.Contains("RamPanel.IsVisible = ramActive || cpuActive", body);
        // Cooling: shown when CPU or Cooler is active.
        Assert.Contains("CoolingPanel.IsVisible = cpuActive || coolerActive", body);
        // Monitor purchase config: only when the Monitor slot is NEED (an owned
        // or ignored monitor needs no size/secondary setup).
        Assert.Contains("MonitorPanel.IsVisible = monitorNeed", body);
        // Storage: only when Storage is NEED (an owned drive needs no pick).
        Assert.Contains("StoragePanel.IsVisible = _slots[WizardSlot.Storage] == SlotState.Need", body);
    }

    [Fact]
    public void Wizard_Page_Has_The_Sheets_User_Facing_Copy()
    {
        var files = LoadWizardPage();
        if (files == null) return;
        var code = files.Value.code;
        // RAM capacity tooltips (the sheet's exact texts).
        Assert.Contains("unusable for modern gaming - half a game or 2 Chrome tabs", code);
        Assert.Contains("barely enough - games only, light titles, close background apps", code);
        Assert.Contains("big modern games + Discord, browser tabs, and everything open at once", code);
        Assert.Contains("specialty use cases - heavy video editing, VMs, modding", code);
        Assert.Contains("local AI enthusiasts - running local LLMs", code);
        // The settings slider's five labels.
        Assert.Contains("Max eye-candy / ultra 60 FPS", code);
        Assert.Contains("Visuals-first / high-ultra", code);
        Assert.Contains("Adaptive / mixed (default)", code);
        Assert.Contains("Smoothness-first / medium-high", code);
        Assert.Contains("Competitive / low settings max FPS", code);
        // The multi-monitor thrift-store tip banner (v4.1: built in code so the
        // monitor setup can live in a compact popup).
        Assert.Contains("local resale and thrift stores", code);
        // The cooler warning (the sheet's exact policy copy) comes from the
        // solver, but the slot's display copy is in the core file.
        var corePath = LoadCoreFile("BuildWizard.cs");
        if (corePath == null) return;
        var core = File.ReadAllText(corePath);
        Assert.Contains("No compatible cooler found in current listings - remember to source one separately.", core);
    }

    [Fact]
    public void Wizard_Exclude_Button_Exists_And_ReSolves()
    {
        var files = LoadWizardPage();
        if (files == null) return;
        var code = files.Value.code;
        // The exclude button adds the listing id to the session ban set and
        // re-solves instantly (v4.1: results and overlays refresh together).
        Assert.Contains("ExcludedItemIds.Add(l.ItemId)", code);
        Assert.Contains("ReSolveAndRefresh()", code);
        // The compare button pins to the static tray.
        Assert.Contains("Pinned.Add(new PinnedBuild", code);
    }

    [Fact]
    public void Wizard_Presets_Match_The_Sheet()
    {
        var corePath = LoadCoreFile("BuildWizard.cs");
        if (corePath == null) return;
        var src = File.ReadAllText(corePath);
        // The four quick presets.
        Assert.Contains("(FullPc, \"Full PC build\"", src);
        Assert.Contains("(Upgrade, \"Upgrade existing PC\"", src);
        Assert.Contains("(CpuCombo, \"CPU + mobo + RAM combo\"", src);
        Assert.Contains("(GpuPsu, \"GPU + PSU upgrade\"", src);
        // The sheet's slot states: full build = every slot NEED.
        Assert.Contains("[WizardSlot.Extras] = SlotState.Ignore", src);
    }

    [Fact]
    public void Wizard_Has_Separate_Steps_Results_And_A_Part_Peek()
    {
        var files = LoadWizardPage();
        if (files == null) return;
        var axaml = files.Value.axaml;
        var code = files.Value.code;
        // The run-through flow: three step panels plus a separate results page.
        Assert.Contains("Step1Panel", axaml);
        Assert.Contains("Step2Panel", axaml);
        Assert.Contains("Step3Panel", axaml);
        Assert.Contains("ResultsPanel", axaml);
        Assert.Contains("OverlayHost", axaml);
        Assert.Contains("OverlayContent", axaml);
        // Results are title cards; clicking opens the detail; each part has a
        // Peek mini parts list.
        Assert.Contains("OpenBuildDetail(", code);
        Assert.Contains("BuildPeek(", code);
        Assert.Contains("OpenPeek(", code);
        Assert.Contains("StartFresh()", code);
    }

    [Fact]
    public void Wizard_Starts_Fresh_Every_Time_It_Is_Opened()
    {
        var main = FindRepoFile("src", "GPUScout", "MainWindow.axaml.cs");
        if (main == null) return;
        var src = File.ReadAllText(main);
        Assert.Contains("WizardPage.StartFresh()", src);
    }
}
