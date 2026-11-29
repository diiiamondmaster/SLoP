using System;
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

    public MainWindow()
    {
        InitializeComponent();
        var version = UpdaterService.CurrentVersion;
        VersionText.Text = $"v{version.Major}.{version.Minor}.{version.Build}";
        Title = AppServices.DemoMode ? "GPUScout - DEMO MODE" : "GPUScout - eBay Deal Hunter";
        DemoBadge.IsVisible = AppServices.DemoMode;
        var icon = App.LoadIcon();
        if (icon != null) Icon = icon;

        RamPage.Init(Core.PartKind.Ram);
        DrivesPage.Init(Core.PartKind.Drive);

        // ---- navigation ----
        NavDeals.Click += (_, _) => { DealsPage.RefreshData(); ShowPage(DealsPage, NavDeals); };
        NavHistory.Click += (_, _) => { HistoryPage.RefreshData(); ShowPage(HistoryPage, NavHistory); };
        NavRam.Click += (_, _) => { RamPage.RefreshData(); ShowPage(RamPage, NavRam); };
        NavDrives.Click += (_, _) => { DrivesPage.RefreshData(); ShowPage(DrivesPage, NavDrives); };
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
            DealsPage.RefreshData();
            HistoryPage.RefreshData();
            RamPage.RefreshData();
            DrivesPage.RefreshData();
            ScanPage.RefreshState();
            UpdateRailStatus();
            UpdateFooter();
            UpdatePageSubtitle();
        });

        _statusTimer.Elapsed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateRailStatus);
        _statusTimer.Start();
        UpdateRailStatus();
        UpdateFooter();
        DealsPage.RefreshData();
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

    /// <summary>Refreshes every page's data (used after destructive actions like a history reset).</summary>
    public void RefreshPages()
    {
        DealsPage.RefreshData();
        HistoryPage.RefreshData();
        RamPage.RefreshData();
        DrivesPage.RefreshData();
        ScanPage.RefreshState();
        UpdateRailStatus();
        UpdateFooter();
        UpdatePageSubtitle();
    }

    // ---------------- page switching ----------------

    private Button? _activeNav;
    private Control? _activePage;

    private void ShowPage(Control page, Button nav)
    {
        DealsPage.IsVisible = page == DealsPage;
        HistoryPage.IsVisible = page == HistoryPage;
        RamPage.IsVisible = page == RamPage;
        DrivesPage.IsVisible = page == DrivesPage;
        ScanPage.IsVisible = page == ScanPage;
        SettingsPage.IsVisible = page == SettingsPage;

        if (_activeNav != null) _activeNav.Classes.Remove("active");
        _activeNav = nav;
        nav.Classes.Add("active");
        _activePage = page;

        if (ReferenceEquals(page, DealsPage)) PageTitle.Text = "GPU deal list";
        else if (ReferenceEquals(page, HistoryPage)) PageTitle.Text = "GPU price history";
        else if (ReferenceEquals(page, RamPage)) PageTitle.Text = "RAM price tracker";
        else if (ReferenceEquals(page, DrivesPage)) PageTitle.Text = "Drive price tracker";
        else if (ReferenceEquals(page, ScanPage)) PageTitle.Text = "Scan & activity";
        else if (ReferenceEquals(page, SettingsPage)) PageTitle.Text = "Settings";
        UpdatePageSubtitle();
    }

    private void UpdatePageSubtitle()
    {
        if (ReferenceEquals(_activePage, DealsPage))
            PageSubtitle.Text = DealsPage.SummaryText();
        else if (ReferenceEquals(_activePage, HistoryPage))
            PageSubtitle.Text = "Average of the 3 lowest clean listings per model, shipping included";
        else if (ReferenceEquals(_activePage, RamPage))
            PageSubtitle.Text = RamPage.SummaryText();
        else if (ReferenceEquals(_activePage, DrivesPage))
            PageSubtitle.Text = DrivesPage.SummaryText();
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

    /// <summary>Dev automation (--shots DIR): walks the pages; an external watcher grabs the framebuffer.</summary>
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

            DealsPage.RefreshData();
            ShowPage(DealsPage, NavDeals);
            await Dwell("01-gpu-deals");

            DealsPage.SelectFirstRow();
            await Dwell("02-gpu-deals-details");

            HistoryPage.RefreshData();
            ShowPage(HistoryPage, NavHistory);
            await System.Threading.Tasks.Task.Delay(900);
            await Dwell("03-gpu-history");

            RamPage.RefreshData();
            ShowPage(RamPage, NavRam);
            await Dwell("04-ram");

            RamPage.SelectFirstRow();
            await Dwell("05-ram-details");

            DrivesPage.RefreshData();
            ShowPage(DrivesPage, NavDrives);
            await Dwell("06-drives");

            ShowPage(ScanPage, NavScan);
            await Dwell("07-scan");

            ShowPage(SettingsPage, NavSettings);
            await Dwell("08-settings");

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
