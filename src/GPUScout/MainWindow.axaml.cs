using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using GPUScout.Core;
using GPUScout.Views;

namespace GPUScout;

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
    private (Control page, Button nav, string title)[] _navPages = Array.Empty<(Control, Button, string)>();

    public MainWindow()
    {
        InitializeComponent();
        var version = UpdaterService.CurrentVersion;
        VersionText.Text = $"v{version.Major}.{version.Minor}.{version.Build}";
        Title = AppServices.DemoMode ? "GPUScout - DEMO MODE" : "GPUScout - eBay Deal Hunter";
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

        _navPages = new (Control page, Button nav, string title)[]
        {
            (DealsPage, NavDeals, "GPU deal list"),
            (HistoryPage, NavHistory, "GPU price history"),
            (RamListPage, NavRamList, "RAM list"),
            (RamHistoryPage, NavRamHistory, "RAM price history"),
            (DrivesListPage, NavDrivesList, "Drive list"),
            (DrivesHistoryPage, NavDrivesHistory, "Drive price history"),
            (PsuListPage, NavPsuList, "PSU list"),
            (PsuHistoryPage, NavPsuHistory, "PSU price history"),
            (CpuListPage, NavCpuList, "CPU list"),
            (CpuHistoryPage, NavCpuHistory, "CPU price history"),
            (MoboListPage, NavMoboList, "Board list"),
            (MoboHistoryPage, NavMoboHistory, "Board price history"),
            (ScanPage, NavScan, "Scan & activity"),
            (SettingsPage, NavSettings, "Settings"),
        };

        // ---- navigation ----
        NavDeals.Click += (_, _) => ShowPage(DealsPage, NavDeals);
        NavHistory.Click += (_, _) => ShowPage(HistoryPage, NavHistory);
        NavRamList.Click += (_, _) => ShowPage(RamListPage, NavRamList);
        NavRamHistory.Click += (_, _) => ShowPage(RamHistoryPage, NavRamHistory);
        NavDrivesList.Click += (_, _) => ShowPage(DrivesListPage, NavDrivesList);
        NavDrivesHistory.Click += (_, _) => ShowPage(DrivesHistoryPage, NavDrivesHistory);
        NavPsuList.Click += (_, _) => ShowPage(PsuListPage, NavPsuList);
        NavPsuHistory.Click += (_, _) => ShowPage(PsuHistoryPage, NavPsuHistory);
        NavCpuList.Click += (_, _) => ShowPage(CpuListPage, NavCpuList);
        NavCpuHistory.Click += (_, _) => ShowPage(CpuHistoryPage, NavCpuHistory);
        NavMoboList.Click += (_, _) => ShowPage(MoboListPage, NavMoboList);
        NavMoboHistory.Click += (_, _) => ShowPage(MoboHistoryPage, NavMoboHistory);
        NavScan.Click += (_, _) => ShowPage(ScanPage, NavScan);
        NavSettings.Click += (_, _) => ShowPage(SettingsPage, NavSettings);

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
        _statusTimer.Start();
        UpdateRailStatus();
        UpdateFooter();
        // every data page starts stale: the first ShowPage(DealsPage) below refreshes
        // the deal list, and any other page loads the first time it is opened.
        foreach (var page in AllDataPages()) _dirtyPages.Add(page);
        ShowPage(DealsPage, NavDeals);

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
      PsuListPage, PsuHistoryPage, CpuListPage, CpuHistoryPage, MoboListPage, MoboHistoryPage };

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
            PageSubtitle.Text = "Average price of the 3 best clean kits per capacity series, shipping included";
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
        else if (ReferenceEquals(_activePage, ScanPage))
            PageSubtitle.Text = "Manual runs, the automatic schedule and the activity log";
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
            var stats = AppServices.Database.Stats();
            FooterInfo.Text =
                $"{stats.points:N0} price points | {stats.runs:N0} scans | {stats.sizeBytes / 1024.0 / 1024.0:F1} MB database | {AppServices.Catalog.Models.Count} GPU models | {Core.PartsCatalog.RamSeries.Count()} RAM series | {Core.PartsCatalog.DriveSeries.Count()} drive buckets";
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

            ShowPage(DealsPage, NavDeals);
            shown["gpu-deals"] = DealsPage.IsVisible;
            await Dwell("01-gpu-deals");

            DealsPage.SelectFirstRow();
            await Dwell("02-gpu-deals-details");

            ShowPage(HistoryPage, NavHistory);
            await Dwell("03-gpu-history");

            ShowPage(RamListPage, NavRamList);
            shown["ram-list"] = RamListPage.IsVisible;
            await Dwell("04-ram-list");

            RamListPage.SelectFirstRow();
            await Dwell("05-ram-list-details");

            ShowPage(RamHistoryPage, NavRamHistory);
            await Dwell("06-ram-history");

            ShowPage(DrivesListPage, NavDrivesList);
            shown["drives-list"] = DrivesListPage.IsVisible;
            await Dwell("07-drives-list");

            ShowPage(DrivesHistoryPage, NavDrivesHistory);
            await Dwell("08-drives-history");

            // v2.0.1: PSU/CPU/board pages - the pages that shipped broken in v2.0.0.
            ShowPage(PsuListPage, NavPsuList);
            shown["psu-list"] = PsuListPage.IsVisible;
            await Dwell("09-psu-list");

            ShowPage(PsuHistoryPage, NavPsuHistory);
            await Dwell("10-psu-history");

            ShowPage(CpuListPage, NavCpuList);
            shown["cpu-list"] = CpuListPage.IsVisible;
            await Dwell("11-cpu-list");

            ShowPage(CpuHistoryPage, NavCpuHistory);
            await Dwell("12-cpu-history");

            ShowPage(MoboListPage, NavMoboList);
            shown["mobo-list"] = MoboListPage.IsVisible;
            await Dwell("13-mobo-list");

            ShowPage(MoboHistoryPage, NavMoboHistory);
            await Dwell("14-mobo-history");

            ShowPage(ScanPage, NavScan);
            await Dwell("15-scan");

            ShowPage(SettingsPage, NavSettings);
            await Dwell("16-settings");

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
