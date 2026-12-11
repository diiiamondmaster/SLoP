using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using SLoP.Core;
using SLoP.Views;

namespace SLoP;

public partial class MainWindow : Window
{
    private bool _forceClose;
    private readonly System.Timers.Timer _statusTimer = new(15000);

    // Lazy page refresh (v1.6 freeze fix): after a scan finishes, only the page the
    // user is looking at rebuilds immediately; the others rebuild the moment they
    // are opened. Refreshing all six pages back-to-back on the UI thread is what
    // made the app lock up "when trying to look at things" after every scan.
    private readonly HashSet<Control> _dirtyPages = new();

    /// <summary>Every navigable page with its nav button and header title (v2.0.1:
    /// ONE registry drives page switching - visibility, active nav state and the
    /// header title - so a page can never again ship while missing from the
    /// visibility flip).</summary>
    private (Control page, Button nav, string title)[] _navPages = Array.Empty<(Control page, Button nav, string title)>();

    /// <summary>Category navigation (v2.2): every part category owns a (nav button,
    /// list page, history page) triple - the nav shows the list, the header's
    /// List/Chart segment flips between them.</summary>
    private (Button nav, Control list, Control chart)[] _categories = Array.Empty<(Button, Control, Control)>();
    /// <summary>The category whose list or chart page was last shown. It is NOT
    /// cleared on Scan/Settings/Wizard - the List/Chart switch decides whether it
    /// belongs there from the page on screen (v7.9, UI-08: CategorySwitch.Shown).</summary>
    private (Control list, Control chart)? _activePair;
    /// <summary>v2.3 (user report: "make sure that the chart toggle stays on when you
    /// switch categories"): the List/Chart choice is a VIEW MODE, not per-category
    /// state - once the user is on Chart, clicking another category lands on that
    /// category's chart directly instead of snapping back to the list.</summary>
    private bool _chartViewActive;

    public MainWindow()
    {
        InitializeComponent();
        var version = UpdaterService.CurrentVersion;
        VersionText.Text = $"v{version.Major}.{version.Minor}.{version.Build}";
        // v7.9 (UI-44): one product name - the XAML title, the title bar and the
        // About text all say "SLoP - Scraped List of Parts".
        Title = ProductName.WindowTitle(AppServices.DemoMode);
        DemoBadge.IsVisible = AppServices.DemoMode;
        var icon = App.LoadIcon();
        if (icon != null) Icon = icon;

        RamListPage.Init(Core.PartKind.Ram);
        RamHistoryPage.Init(Core.PartKind.Ram);
        DrivesListPage.Init(Core.PartKind.Drive);
        DrivesHistoryPage.Init(Core.PartKind.Drive);
        PsuListPage.Init(Core.PartKind.Psu);
        PsuHistoryPage.Init(Core.PartKind.Psu);
        CpuHistoryPage.CpuMode = true;
        MoboListPage.Init(Core.PartKind.Motherboard);
        MoboHistoryPage.Init(Core.PartKind.Motherboard);
        CoolerListPage.Init(Core.PartKind.Cooler);
        CoolerHistoryPage.Init(Core.PartKind.Cooler);
        CaseListPage.Init(Core.PartKind.Case);
        CaseHistoryPage.Init(Core.PartKind.Case);
        MonitorListPage.Init(Core.PartKind.Monitor);
        MonitorHistoryPage.Init(Core.PartKind.Monitor);
        LaptopListPage.Init(Core.PartKind.Laptop);
        LaptopHistoryPage.Init(Core.PartKind.Laptop);
        ChargerListPage.Init(Core.PartKind.Charger);
        ChargerHistoryPage.Init(Core.PartKind.Charger);
        AccessoryListPage.Init(Core.PartKind.Accessory);

        _navPages = new (Control page, Button nav, string title)[]
        {
            (DealsPage, NavGpu, "GPUs"),
            (HistoryPage, NavGpu, "GPU price history"),
            (RamListPage, NavMemory, "Memory (RAM)"),
            (RamHistoryPage, NavMemory, "RAM price history"),
            (DrivesListPage, NavStorage, "Storage"),
            (DrivesHistoryPage, NavStorage, "Drive price history"),
            (PsuListPage, NavPower, "Power"),
            (PsuHistoryPage, NavPower, "PSU price history"),
            (CpuListPage, NavCpu, "CPUs"),
            (CpuHistoryPage, NavCpu, "CPU price history"),
            (MoboListPage, NavBoards, "Motherboards"),
            (MoboHistoryPage, NavBoards, "Board price history"),
            (CoolerListPage, NavCoolers, "CPU coolers"),
            (CoolerHistoryPage, NavCoolers, "Cooler price history"),
            (CaseListPage, NavCases, "Cases"),
            (CaseHistoryPage, NavCases, "Case price history"),
            (MonitorListPage, NavMonitors, "Monitors"),
            (MonitorHistoryPage, NavMonitors, "Monitor price history"),
            (LaptopListPage, NavLaptops, "Gaming laptops"),
            (LaptopHistoryPage, NavLaptops, "Laptop price history"),
            (ChargerListPage, NavChargers, "Laptop chargers"),
            (ChargerHistoryPage, NavChargers, "Charger price history"),
            (AccessoryListPage, NavAccessories, "Small parts & accessories"),
            (ScanPage, NavScan, "Scan & activity"),
            (WizardPage, NavWizard, "Build wizard"),
            (SettingsPage, NavSettings, "Settings"),
        };

        // ---- navigation: ONE nav entry per category; the List/Chart toggle in the
        // header switches between the category's list page and its history chart ----
        _categories = new (Button nav, Control list, Control chart)[]
        {
            (NavGpu, DealsPage, HistoryPage),
            (NavMemory, RamListPage, RamHistoryPage),
            (NavStorage, DrivesListPage, DrivesHistoryPage),
            (NavPower, PsuListPage, PsuHistoryPage),
            (NavCpu, CpuListPage, CpuHistoryPage),
            (NavBoards, MoboListPage, MoboHistoryPage),
            (NavCoolers, CoolerListPage, CoolerHistoryPage),
            (NavCases, CaseListPage, CaseHistoryPage),
            (NavMonitors, MonitorListPage, MonitorHistoryPage),
            (NavLaptops, LaptopListPage, LaptopHistoryPage),
            (NavChargers, ChargerListPage, ChargerHistoryPage),
            (NavAccessories, AccessoryListPage, AccessoryListPage),
        };
        NavGpu.Click += (_, _) => ShowCategory(NavGpu);
        NavMemory.Click += (_, _) => ShowCategory(NavMemory);
        NavStorage.Click += (_, _) => ShowCategory(NavStorage);
        NavPower.Click += (_, _) => ShowCategory(NavPower);
        NavCpu.Click += (_, _) => ShowCategory(NavCpu);
        NavBoards.Click += (_, _) => ShowCategory(NavBoards);
        NavCoolers.Click += (_, _) => ShowCategory(NavCoolers);
        NavCases.Click += (_, _) => ShowCategory(NavCases);
        NavMonitors.Click += (_, _) => ShowCategory(NavMonitors);
        NavLaptops.Click += (_, _) => ShowCategory(NavLaptops);
        NavChargers.Click += (_, _) => ShowCategory(NavChargers);
        NavAccessories.Click += (_, _) => ShowCategory(NavAccessories);
        NavScan.Click += (_, _) => ShowPage(ScanPage, NavScan);
        NavWizard.Click += (_, _) => { WizardPage.StartFresh(); ShowPage(WizardPage, NavWizard); };
        NavSettings.Click += (_, _) => ShowPage(SettingsPage, NavSettings);

        // Subtitles re-read once the async page loads complete (the row counts the
        // summary shows arrive after the page switch, not before it).
        DealsPage.DataLoaded += UpdatePageSubtitle;
        RamListPage.DataLoaded += UpdatePageSubtitle;
        DrivesListPage.DataLoaded += UpdatePageSubtitle;
        PsuListPage.DataLoaded += UpdatePageSubtitle;
        CpuListPage.DataLoaded += UpdatePageSubtitle;
        MoboListPage.DataLoaded += UpdatePageSubtitle;
        CoolerListPage.DataLoaded += UpdatePageSubtitle;
        CaseListPage.DataLoaded += UpdatePageSubtitle;
        MonitorListPage.DataLoaded += UpdatePageSubtitle;
        LaptopListPage.DataLoaded += UpdatePageSubtitle;
        ChargerListPage.DataLoaded += UpdatePageSubtitle;

        void Segment(ToggleButton b, ToggleButton other, Action<bool> apply)
        {
            b.IsCheckedChanged += (_, _) =>
            {
                if (b.IsChecked != true) return;
                other.IsChecked = false;
                apply(true);
            };
        }
        Segment(SegList, SegChart, _ => ShowView(list: true));
        Segment(SegChart, SegList, _ => ShowView(list: false));

        BtnScanNowTop.Click += (_, _) =>
        {
            ShowPage(ScanPage, NavScan);
            RunScan();
        };
        BtnCheckUpdate.Click += (_, _) => new UpdateDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog(this);

        AppServices.Scanner.Progress += p =>
        {
            if (p.IsFinished) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                ScanProgressBar.IsVisible = true;
                ScanProgressBar.Value = p.Total == 0 ? 0 : p.Done * 100.0 / p.Total;
                StatusText.Text = p.Total > 0 ? $"Scanning {p.Done}/{p.Total} - {p.CurrentModel}" : StatusText.Text;
                StatusDot.Fill = new SolidColorBrush(Color.Parse("#FFFBBF24"));
            });
        };
        AppServices.Scanner.ScanFinished += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ScanProgressBar.IsVisible = false;
            StatusText.Text = AppServices.DemoMode ? "Demo scan complete" : "Scan complete";
            StatusDot.Fill = new SolidColorBrush(Color.Parse("#FF4ADE80"));
            // mark everything stale, then refresh only what is on screen
            foreach (var page in AllDataPages()) _dirtyPages.Add(page);
            RefreshIfShown(_activePage);
            ScanPage.RefreshState();
            UpdateRailStatus();
            UpdateFooter();
            UpdatePageSubtitle();
        });

        _statusTimer.Elapsed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateRailStatus);
        // v6.4: deal-watcher badge - click to jump to the alerts on the Scan page.
        BtnDealAlerts.Click += (_, _) => ShowPage(ScanPage, NavScan);
        _statusTimer.Start();
        UpdateRailStatus();
        UpdateFooter();
        // every data page starts stale: the first ShowPage(DealsPage) below refreshes
        // the deal list, and any other page loads the first time it is opened.
        foreach (var page in AllDataPages()) _dirtyPages.Add(page);
        ShowCategory(NavGpu);

        if (StartupOptions.ScreenshotDir != null)
        {
            _ = RunAutomationShotsAsync(StartupOptions.ScreenshotDir);
        }

        Closing += (_, e) =>
        {
            if (_forceClose) return;
            if (AppServices.Settings.KeepRunningInTray && AutoStart.IsSupported)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    private void RunScan()
    {
        if (!AppServices.Scanner.RunIfIdle("manual"))
            StatusText.Text = "A scan is already running";
    }

    private Control[] AllDataPages() => new Control[]
    { DealsPage, HistoryPage, RamListPage, RamHistoryPage, DrivesListPage, DrivesHistoryPage,
      PsuListPage, PsuHistoryPage, CpuListPage, CpuHistoryPage, MoboListPage, MoboHistoryPage,
      CoolerListPage, CoolerHistoryPage, CaseListPage, CaseHistoryPage,
      MonitorListPage, MonitorHistoryPage, LaptopListPage, LaptopHistoryPage,
      ChargerListPage, ChargerHistoryPage, AccessoryListPage, WizardPage };

    /// <summary>Refreshes every page's data (used after destructive actions like a history reset).</summary>
    public void RefreshPages()
    {
        foreach (var page in AllDataPages()) _dirtyPages.Add(page);
        RefreshIfShown(_activePage);
        ScanPage.RefreshState();
        UpdateRailStatus();
        UpdateFooter();
        UpdatePageSubtitle();
    }

    // ---------------- page switching ----------------

    private Button? _activeNav;
    private Control? _activePage;

    private void RefreshIfShown(Control? page)
    {
        if (page == null) return;
        if (!_dirtyPages.Remove(page)) return;
        // v6.1.2 fix (owner report: coolers/cases/monitors/laptops "completely not
        // showing up in the actual listing browser, or the graph"): the eight v6.x
        // pages were added to the dirty set but never to this chain, so opening
        // them after a scan consumed the dirty flag and showed NOTHING - while
        // the wizard (one line below) refreshed fine and happily picked parts.
        if (ReferenceEquals(page, DealsPage)) DealsPage.RefreshData();
        else if (ReferenceEquals(page, HistoryPage)) HistoryPage.RefreshData();
        else if (ReferenceEquals(page, RamListPage)) RamListPage.RefreshData();
        else if (ReferenceEquals(page, RamHistoryPage)) RamHistoryPage.RefreshData();
        else if (ReferenceEquals(page, DrivesListPage)) DrivesListPage.RefreshData();
        else if (ReferenceEquals(page, DrivesHistoryPage)) DrivesHistoryPage.RefreshData();
        else if (ReferenceEquals(page, PsuListPage)) PsuListPage.RefreshData();
        else if (ReferenceEquals(page, PsuHistoryPage)) PsuHistoryPage.RefreshData();
        else if (ReferenceEquals(page, CpuListPage)) CpuListPage.RefreshData();
        else if (ReferenceEquals(page, CpuHistoryPage)) CpuHistoryPage.RefreshData();
        else if (ReferenceEquals(page, MoboListPage)) MoboListPage.RefreshData();
        else if (ReferenceEquals(page, MoboHistoryPage)) MoboHistoryPage.RefreshData();
        else if (ReferenceEquals(page, CoolerListPage)) CoolerListPage.RefreshData();
        else if (ReferenceEquals(page, CoolerHistoryPage)) CoolerHistoryPage.RefreshData();
        else if (ReferenceEquals(page, CaseListPage)) CaseListPage.RefreshData();
        else if (ReferenceEquals(page, CaseHistoryPage)) CaseHistoryPage.RefreshData();
        else if (ReferenceEquals(page, MonitorListPage)) MonitorListPage.RefreshData();
        else if (ReferenceEquals(page, MonitorHistoryPage)) MonitorHistoryPage.RefreshData();
        else if (ReferenceEquals(page, LaptopListPage)) LaptopListPage.RefreshData();
        else if (ReferenceEquals(page, LaptopHistoryPage)) LaptopHistoryPage.RefreshData();
        else if (ReferenceEquals(page, ChargerListPage)) ChargerListPage.RefreshData();
        else if (ReferenceEquals(page, ChargerHistoryPage)) ChargerHistoryPage.RefreshData();
        else if (ReferenceEquals(page, AccessoryListPage)) AccessoryListPage.RefreshData();
        else if (ReferenceEquals(page, WizardPage)) WizardPage.RefreshData();
    }

    /// <summary>v6.4: refreshes the header's deal-alert badge from the database
    /// (called by the Scan page whenever the alert list changes).</summary>
    public void RefreshDealAlertBadge()
    {
        var count = AppServices.Database.RecentDealAlerts(30).Count;
        BtnDealAlerts.IsVisible = count > 0;
        DealAlertBadgeText.Text = count == 1 ? "1 deal" : $"{count} deals";
    }

    /// <summary>Navigates to a category: nav highlight, the category's page for the
    /// CURRENT view mode visible (v2.3: chart view stays chart view across category
    /// switches), the header toggle reflecting it.</summary>
    private void ShowCategory(Button nav)
    {
        var pair = _categories.First(c => ReferenceEquals(c.nav, nav));
        _activePair = (pair.list, pair.chart);
        ShowPage(_chartViewActive ? pair.chart : pair.list, nav);
        UpdateViewToggle();
    }

    /// <summary>Flips the active category between its list and chart pages - and
    /// remembers the choice for the next category switch (v2.3).</summary>
    private void ShowView(bool list)
    {
        if (_activePair is not { } pair) return;
        _chartViewActive = !list;
        var nav = _categories.First(c => ReferenceEquals(c.list, pair.list)).nav;
        ShowPage(list ? pair.list : pair.chart, nav);
    }

    /// <summary>Sets the header List/Chart segment for the active page (hidden on
    /// Scan/Settings, which have no chart counterpart).</summary>
    private bool _updatingViewToggle;

    private void UpdateViewToggle()
    {
        // Re-entrancy guard: setting IsChecked raises the segment handlers, which
        // call ShowView -> ShowPage -> UpdateViewToggle again. For a category with
        // no separate chart page (Wi-Fi & fans) list and chart are the same
        // control, so both segments would be "on" and the handlers would recurse.
        if (_updatingViewToggle) return;
        _updatingViewToggle = true;
        try
        {
            if (_activePair is { } same && ReferenceEquals(same.list, same.chart))
            {
                ViewToggle.IsVisible = false;
                SegList.IsChecked = false;
                SegChart.IsChecked = false;
                return;
            }
            var isList = _activePage != null && _activePair is { } pair && ReferenceEquals(_activePage, pair.list);
            var isChart = _activePage != null && _activePair is { } pair2 && ReferenceEquals(_activePage, pair2.chart);
            // v7.9 (UI-08): the switch belongs to the page on screen. It used to be
            // shown whenever a category had ever been opened (_activePair is never
            // cleared), so it sat on Scan, Wizard and Settings too - and clicking
            // "Chart" there jumped back to the last category without meaning to.
            ViewToggle.IsVisible = CategorySwitch.Shown(isList, isChart);
            SegList.IsChecked = isList;
            SegChart.IsChecked = isChart;
        }
        finally { _updatingViewToggle = false; }
    }

    private void ShowPage(Control page, Button nav)
    {
        // v2.0.1 fix: this used to flip IsVisible for the six v1.6-era pages only, so
        // every page added later (PSU/CPU/board lists + charts) never became visible:
        // clicking their nav entries hid the current page and showed NOTHING. The full
        // registry below is the single source of truth for visibility AND titles, so a
        // page added to it can no longer be forgotten here.
        foreach (var (p, _, _) in _navPages)
            p.IsVisible = ReferenceEquals(p, page);

        if (_activeNav != null) _activeNav.Classes.Remove("active");
        _activeNav = nav;
        nav.Classes.Add("active");
        _activePage = page;

        foreach (var (p, _, title) in _navPages)
            if (ReferenceEquals(p, page)) PageTitle.Text = title;
        UpdatePageSubtitle();
        UpdateViewToggle();

        // pull fresh data only if this page went stale (see _dirtyPages)
        RefreshIfShown(page);
    }

    private void UpdatePageSubtitle()
    {
        if (ReferenceEquals(_activePage, DealsPage))
            PageSubtitle.Text = DealsPage.SummaryText();
        else if (ReferenceEquals(_activePage, HistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean listings per model, shipping included";
        else if (ReferenceEquals(_activePage, RamListPage))
            PageSubtitle.Text = RamListPage.SummaryText();
        else if (ReferenceEquals(_activePage, RamHistoryPage))
            PageSubtitle.Text = "One series per total capacity (DDR4 32GB is one line whether the kit is 2x16GB or 4x8GB) - average of its 3 best clean listings, shipping included";
        else if (ReferenceEquals(_activePage, DrivesListPage))
            PageSubtitle.Text = DrivesListPage.SummaryText();
        else if (ReferenceEquals(_activePage, DrivesHistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean listings per capacity bucket, shipping included";
        else if (ReferenceEquals(_activePage, PsuListPage))
            PageSubtitle.Text = PsuListPage.SummaryText();
        else if (ReferenceEquals(_activePage, PsuHistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean name-brand listings per wattage, shipping included";
        else if (ReferenceEquals(_activePage, CpuListPage))
            PageSubtitle.Text = CpuListPage.SummaryText();
        else if (ReferenceEquals(_activePage, CpuHistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean listings per CPU, shipping included - PassMark-scored";
        else if (ReferenceEquals(_activePage, MoboListPage))
            PageSubtitle.Text = MoboListPage.SummaryText();
        else if (ReferenceEquals(_activePage, MoboHistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean working boards per socket, shipping included";
        else if (ReferenceEquals(_activePage, CoolerListPage))
            PageSubtitle.Text = CoolerListPage.SummaryText();
        else if (ReferenceEquals(_activePage, CoolerHistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean coolers per class, shipping included";
        else if (ReferenceEquals(_activePage, CaseListPage))
            PageSubtitle.Text = CaseListPage.SummaryText();
        else if (ReferenceEquals(_activePage, CaseHistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean cases per form factor, shipping included";
        else if (ReferenceEquals(_activePage, MonitorListPage))
            PageSubtitle.Text = MonitorListPage.SummaryText();
        else if (ReferenceEquals(_activePage, MonitorHistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean panels per size/resolution, shipping included";
        else if (ReferenceEquals(_activePage, LaptopListPage))
            PageSubtitle.Text = LaptopListPage.SummaryText();
        else if (ReferenceEquals(_activePage, LaptopHistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean gaming laptops per GPU family, shipping included";
        // v7.9 (UI-46): the charger chart alone had no subtitle - every other chart says what it plots.
        else if (ReferenceEquals(_activePage, ChargerHistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean listings per wattage, shipping included";
        else if (ReferenceEquals(_activePage, AccessoryListPage))
            PageSubtitle.Text = "Wi-Fi adapters, case fans, thermal paste, zip ties, cable extensions, RAM heatsinks and ARGB controllers";
        else if (ReferenceEquals(_activePage, ScanPage))
            PageSubtitle.Text = "Manual runs, the automatic schedule and the activity log";
        else if (ReferenceEquals(_activePage, WizardPage))
            PageSubtitle.Text = "Run the wizard: goal, owned parts, requirements - builds priced from your live listings";
        else if (ReferenceEquals(_activePage, SettingsPage))
            PageSubtitle.Text = "eBay connection, scanning behavior, filters and data";
        else
            PageSubtitle.Text = "";
    }

    private void UpdateRailStatus()
    {
        try
        {
            var last = AppServices.Database.LastSuccessfulScanUtc();
            var next = AppServices.Schedule.NextRunLocal();
            RailLastScan.Text = $"Last scan: {(last == null ? "never" : TimeAgo(last.Value))}";
            RailNextScan.Text = next == null
                ? "Next scan: not scheduled"
                : $"Next scan: {next.Value:ddd MMM d, HH:mm}";
        }
        catch { }
    }

    private void UpdateFooter()
    {
        try
        {
            // v7.9 (UI-45): the real folder, not "%APPDATA%\SLoP" (Windows-only path).
            FooterDataPath.Text = $"All data stays local in {DataFolders.Root}";
            var stats = AppServices.Database.Stats();
            FooterInfo.Text =
                $"{stats.points:N0} price points | {stats.runs:N0} {(stats.runs == 1 ? "scan" : "scans")} | {stats.sizeBytes / 1024.0 / 1024.0:F1} MB database | {AppServices.Catalog.Models.Count} GPU models | {Core.PartsCatalog.RamSeries.Count()} RAM capacities | {Core.PartsCatalog.DriveSeries.Count()} drive buckets";
        }
        catch { }
    }

    internal static string TimeAgo(DateTime utc)
    {
        var span = DateTime.UtcNow - utc;
        if (span.TotalMinutes < 2) return "just now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes}m ago";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours}h ago";
        return $"{(int)span.TotalDays}d ago";
    }

    internal static void OpenFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
            else if (OperatingSystem.IsLinux())
                Process.Start("xdg-open", path);
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", path);
        }
        catch (Exception ex) { Log.Error("Could not open folder", ex); }
    }

    internal static void OpenUrl(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else if (OperatingSystem.IsLinux())
                Process.Start("xdg-open", url);
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", url);
        }
        catch (Exception ex) { Log.Error($"Could not open {url}", ex); }
    }

    public void ForceExit()
    {
        _forceClose = true;
        Close();
    }

    /// <summary>Dev automation (--shots DIR): walks the pages; an external watcher grabs the framebuffer.
    /// Also writes report.json next to the marker: every list page's visible/total/priced
    /// row counts after a full refresh - an end-to-end check of the UI read path against
    /// whatever database the app is pointed at (v2.0.1: added after the Board list came
    /// up empty on a real scanned database - a UI-only bug the logic tests could not see).</summary>
    private async System.Threading.Tasks.Task RunAutomationShotsAsync(string dir)
    {
        try
        {
            System.IO.Directory.CreateDirectory(dir);
            var marker = System.IO.Path.Combine(dir, "current.txt");
            async System.Threading.Tasks.Task Dwell(string name, int ms = 2600)
            {
                await System.IO.File.WriteAllTextAsync(marker, name);
                await System.Threading.Tasks.Task.Delay(ms);
            }
            Width = 1380; Height = 880;
            Position = new Avalonia.PixelPoint(0, 0);
            await System.Threading.Tasks.Task.Delay(1800);

            // v2.0.1: the walk relies on the PRODUCTION refresh path (ShowPage ->
            // RefreshIfShown via the dirty-page set), never explicit RefreshData calls,
            // so an empty page cannot hide from the report the way it hid in v2.0.0:
            // the PSU/CPU/board pages were never flipped to IsVisible and never marked
            // dirty, so they showed NOTHING even with a fully scanned database.
            var shown = new Dictionary<string, bool>();

            // v2.2: the walk uses the PRODUCTION paths a user takes - ShowCategory
            // (one nav entry per category) and the header List/Chart toggle for the
            // history pages.
            ShowCategory(NavGpu);
            shown["gpu-deals"] = DealsPage.IsVisible;
            await Dwell("01-gpu-deals");

            DealsPage.SelectFirstRow();
            await Dwell("02-gpu-deals-details");

            ShowView(list: false);
            await Dwell("03-gpu-history");
            ShowView(list: true);

            ShowCategory(NavMemory);
            shown["ram-list"] = RamListPage.IsVisible;
            await Dwell("04-ram-list");

            RamListPage.SelectFirstRow();
            await Dwell("05-ram-list-details");

            ShowView(list: false);
            await Dwell("06-ram-history");
            ShowView(list: true);

            ShowCategory(NavStorage);
            shown["drives-list"] = DrivesListPage.IsVisible;
            await Dwell("07-drives-list");

            ShowView(list: false);
            await Dwell("08-drives-history");
            ShowView(list: true);

            // v2.0.1: PSU/CPU/board pages - the pages that shipped broken in v2.0.0.
            ShowCategory(NavPower);
            shown["psu-list"] = PsuListPage.IsVisible;
            await Dwell("09-psu-list");

            ShowView(list: false);
            await Dwell("10-psu-history");
            ShowView(list: true);

            ShowCategory(NavCpu);
            shown["cpu-list"] = CpuListPage.IsVisible;
            await Dwell("11-cpu-list");

            ShowView(list: false);
            await Dwell("12-cpu-history");
            ShowView(list: true);

            ShowCategory(NavBoards);
            shown["mobo-list"] = MoboListPage.IsVisible;
            await Dwell("13-mobo-list");

            ShowView(list: false);
            await Dwell("14-mobo-history");
            ShowView(list: true);

            // v6.1.2: the four v6.x categories are in the walk AND the report -
            // their pages silently skipped refreshes in v6.0-v6.1.1 (empty browser
            // + empty graph while the wizard still picked parts), and the report
            // never noticed because it did not look at them.
            ShowCategory(NavCoolers);
            shown["cooler-list"] = CoolerListPage.IsVisible;
            await Dwell("24-cooler-list");

            ShowView(list: false);
            await Dwell("25-cooler-history");
            ShowView(list: true);

            ShowCategory(NavCases);
            shown["case-list"] = CaseListPage.IsVisible;
            await Dwell("26-case-list");

            ShowView(list: false);
            await Dwell("27-case-history");
            ShowView(list: true);

            ShowCategory(NavMonitors);
            shown["monitor-list"] = MonitorListPage.IsVisible;
            await Dwell("28-monitor-list");

            ShowView(list: false);
            await Dwell("29-monitor-history");
            ShowView(list: true);

            ShowCategory(NavLaptops);
            shown["laptop-list"] = LaptopListPage.IsVisible;
            await Dwell("30-laptop-list");

            ShowView(list: false);
            await Dwell("31-laptop-history");
            ShowView(list: true);

            ShowCategory(NavChargers);
            shown["charger-list"] = ChargerListPage.IsVisible;
            await Dwell("32-charger-list");

            ShowView(list: false);
            await Dwell("33-charger-history");
            ShowView(list: true);

            ShowCategory(NavAccessories);
            shown["accessory-list"] = AccessoryListPage.IsVisible;
            await Dwell("35-accessory-list");

            ShowPage(ScanPage, NavScan);
            await Dwell("15-scan");

            // v4.1: the build wizard - the step flow, the requirements screen,
            // the results page, a build detail and a part peek.
            ShowPage(WizardPage, NavWizard);
            shown["wizard"] = WizardPage.IsVisible;
            await Dwell("17-wizard-step1");

            WizardPage.ShowOwnedStepForShots();
            await Dwell("18-wizard-owned");

            WizardPage.OpenOwnedFlyoutForShots(WizardSlot.Motherboard);
            await Dwell("23-wizard-owned-flyout");

            WizardPage.ShowFullPcStepForShots(3);
            await Dwell("19-wizard-requirements");

            await WizardPage.SolveForShots();
            await Dwell("20-wizard-results");

            WizardPage.OpenFirstBuildForShots();
            await Dwell("21-wizard-build-detail");

            WizardPage.OpenFirstPeekForShots();
            await Dwell("22-wizard-part-peek");

            await WizardPage.SolveProForShots();
            await Dwell("34-wizard-pro-results");

            ShowPage(SettingsPage, NavSettings);
            await Dwell("16-settings");
            SettingsPage.ScrollToScrapingForShots();
            await Dwell("36-settings-scraping");

            // Page report: shown-state (was the page actually displayed?) plus each
            // list page's visible/total/priced row counts after a full refresh - the
            // exact symptoms of the v2.0.1 bug, impossible to miss from the CLI.
            var report = string.Join("\n", new (string page, (int visible, int all, int priced) c)[]
            {
                ("gpu-deals", DealsPage.RowCounts),
                ("ram-list", RamListPage.RowCounts),
                ("drives-list", DrivesListPage.RowCounts),
                ("psu-list", PsuListPage.RowCounts),
                ("cpu-list", CpuListPage.RowCounts),
                ("mobo-list", MoboListPage.RowCounts),
                ("cooler-list", CoolerListPage.RowCounts),
                ("case-list", CaseListPage.RowCounts),
                ("monitor-list", MonitorListPage.RowCounts),
                ("laptop-list", LaptopListPage.RowCounts),
                ("charger-list", ChargerListPage.RowCounts),
                ("accessory-list", AccessoryListPage.RowCounts),
            }.Select(x => $"{x.page}: shown={shown.GetValueOrDefault(x.page)} " +
                          $"rows={x.c.visible} of {x.c.all}, priced={x.c.priced}"));
            await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(dir, "report.txt"),
                report + System.Environment.NewLine);
            await System.IO.File.WriteAllTextAsync(marker, "done");
        }
        catch (Exception ex)
        {
            Core.Log.Error("Automation walk failed", ex);
        }
        finally
        {
            await System.Threading.Tasks.Task.Delay(1200);
            _forceClose = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Close());
        }
    }
}
