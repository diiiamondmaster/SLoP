using System;
using System.Diagnostics;
using System.IO;
using System.Timers;
using Avalonia.Controls;
using Avalonia.Interactivity;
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
        Title = AppServices.DemoMode ? "GPUScout - DEMO MODE" : "GPUScout - eBay GPU Deal Hunter";
        DemoBadge.IsVisible = AppServices.DemoMode;
        var icon = App.LoadIcon();
        if (icon != null) Icon = icon;

        CpuPage.Configure("CPU Deals", "Coming soon",
            "CPU deal hunting is planned for a future release: PassMark / Cinebench scores baked in per CPU, " +
            "lowest-price tracking and price-per-thread value ranking, same meticulous junk filtering as GPUs.");
        RamPage.Configure("RAM Deals", "Coming soon",
            "RAM kit tracking is planned for a future release: DDR4/DDR5 kits, $-per-GB rankings, speed and " +
            "CAS-latency filters, and the same broken/parts listing filters used for GPUs.");

        // nav
        NavDeals.Click += (_, _) => ShowPage(DealsPage, NavDeals);
        NavHistory.Click += (_, _) => { HistoryPage.RefreshData(); ShowPage(HistoryPage, NavHistory); };
        NavScan.Click += (_, _) => ShowPage(ScanPage, NavScan);
        NavCpu.Click += (_, _) => ShowPage(CpuPage, NavCpu);
        NavRam.Click += (_, _) => ShowPage(RamPage, NavRam);
        NavSettings.Click += (_, _) => ShowPage(SettingsPage, NavSettings);
        BtnOpenData.Click += (_, _) => OpenFolder(AppSettings.SettingsDir);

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
                ScanProgressBar.IsVisible = !p.IsFinished;
                ScanProgressBar.Value = p.Total == 0 ? 0 : p.Done * 100.0 / p.Total;
                StatusText.Text = p.Total > 0 ? $"Scanning {p.Done}/{p.Total}: {p.CurrentModel}" : StatusText.Text;
            });
        };
        AppServices.Scanner.ScanFinished += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ScanProgressBar.IsVisible = false;
            StatusText.Text = AppServices.DemoMode ? "Demo scan complete" : "Scan complete";
            DealsPage.RefreshData();
            HistoryPage.RefreshData();
            ScanPage.RefreshState();
            UpdateFooter();
        });

        _statusTimer.Elapsed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateFooter);
        _statusTimer.Start();
        UpdateFooter();
        HistoryPage.RefreshData();
        DealsPage.RefreshData();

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
        ScanPage.RefreshState();
        UpdateFooter();
    }

    private Button? _activeNav;
    private void ShowPage(Control page, Button nav)
    {
        DealsPage.IsVisible = page == DealsPage;
        HistoryPage.IsVisible = page == HistoryPage;
        ScanPage.IsVisible = page == ScanPage;
        CpuPage.IsVisible = page == CpuPage;
        RamPage.IsVisible = page == RamPage;
        SettingsPage.IsVisible = page == SettingsPage;
        if (_activeNav != null) _activeNav.Classes.Remove("active");
        _activeNav = nav;
        nav.Classes.Add("active");
    }

    private void UpdateFooter()
    {
        try
        {
            var stats = AppServices.Database.Stats();
            var last = AppServices.Database.LastSuccessfulScanUtc();
            var next = AppServices.Schedule.NextRunLocal();
            var lastTxt = last == null ? "never" : TimeAgo(last.Value);
            var nextTxt = next == null ? "no schedule" : next.Value.ToString("MMM d HH:mm");
            FooterInfo.Text = $"{stats.points} price points | {stats.runs} scans | last scan: {lastTxt} | next scan: {nextTxt} | DB: {stats.sizeBytes / 1024.0 / 1024.0:F1} MB";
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
            ShowPage(DealsPage, NavDeals);
            await Dwell("01-deals");

            DealsPage.SelectFirstRow();
            await Dwell("02-deals-details");

            HistoryPage.RefreshData();
            ShowPage(HistoryPage, NavHistory);
            await System.Threading.Tasks.Task.Delay(900);
            await Dwell("03-history");

            ShowPage(ScanPage, NavScan);
            await Dwell("04-scan");

            ShowPage(SettingsPage, NavSettings);
            await Dwell("05-settings");

            ShowPage(CpuPage, NavCpu);
            await Dwell("06-cpu-placeholder");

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
