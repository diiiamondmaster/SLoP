using Avalonia;
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SLoP.Core;

namespace SLoP.Views;

public partial class ScanPage : UserControl
{
    private bool _uiReady;
    /// <summary>True while RefreshState is writing control values programmatically -
    /// the toggle handlers must not log "resumed"/"quota-paced" again for every
    /// refresh (the log showed each mode change twice after every scan).</summary>
    private bool _syncingControls;

    public ScanPage()
    {
        InitializeComponent();
        BuildCoverageChips();
        BtnRun.Click += (_, _) => RunScan();
        BtnCancel.Click += (_, _) => AppServices.Scanner.Cancel();
        BtnSaveTimes.Click += (_, _) => SaveTimes();
        BtnEvery3h.Click += (_, _) => SetTimes(Every3h());
        BtnEvery2hDay.Click += (_, _) => SetTimes(Every2hDay());
        BtnFourDaily.Click += (_, _) => SetTimes(FourDaily());
        BtnHourly.Click += (_, _) => SetTimes(Hourly());

        // v2.1 quota controls
        AutoScanToggle.IsCheckedChanged += (_, _) =>
        {
            if (!_uiReady || _syncingControls) return;
            AppServices.Settings.ScheduledScansEnabled = AutoScanToggle.IsChecked == true;
            AppServices.Settings.Save();
            Log.Info(AppServices.Settings.ScheduledScansEnabled
                ? "Scheduled scans resumed - quota pacing active."
                : "Scheduled scans paused by user - the whole API quota stays available for manual scans.");
            RefreshState();
        };
        QuotaModeToggle.IsCheckedChanged += (_, _) =>
        {
            if (!_uiReady || _syncingControls) return;
            AppServices.Settings.ScheduleByQuota = QuotaModeToggle.IsChecked == true;
            AppServices.Settings.Save();
            Log.Info(AppServices.Settings.ScheduleByQuota
                ? "Schedule mode: quota-paced (spends the daily target evenly across the quota day)."
                : "Schedule mode: fixed times (legacy).");
            RefreshState();
        };
        TargetSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == "Value") TargetText.Text = $"{(int)TargetSlider.Value}%";
        };
        TargetSlider.LostFocus += (_, _) =>
        {
            if (!_uiReady || _syncingControls) return;
            AppServices.Settings.QuotaTargetFraction = TargetSlider.Value / 100.0;
            AppServices.Settings.Save();
            RefreshState();
        };
        LimitInput.LostFocus += (_, _) =>
        {
            if (!_uiReady || LimitInput.Value is not decimal v) return;
            var limit = (int)Math.Clamp(v, 500, 200000);
            AppServices.Settings.ApiDailyLimit = limit;
            AppServices.Settings.Save();
            if (AppServices.Quota != null) AppServices.Quota.DailyLimit = limit;
            RefreshState();
        };

        Log.LineAdded += line => Avalonia.Threading.Dispatcher.UIThread.Post(() => AppendLog(line));
        AppServices.Scanner.Progress += p => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ScanProgress.IsVisible = !p.IsFinished;
            ScanProgress.Maximum = p.Total;
            ScanProgress.Value = p.Done;
            ScanProgressText.Text = p.Total > 0 ? $"{p.Done}/{p.Total} - {p.CurrentModel}" : "";
        });
        AppServices.Scanner.ScanFinished += () => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshState);
        // v6.4: deal watcher alerts - refreshed with the page and after every scan.
        BtnClearAlerts.Click += (_, _) => { AppServices.Database.ClearDealAlerts(); RebuildAlerts(); };
        AppServices.Schedule.NextRunChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_uiReady) UpdateQuotaPanel();
        });
        _uiReady = true;
        RefreshState();
        AppendInitialLog();
    }

    private static string[] Every3h() => Enumerable.Range(0, 8).Select(i => $"{i * 3:D2}:00").ToArray();
    private static string[] Every2hDay() => Enumerable.Range(4, 8).Select(i => $"{8 + i * 2 - 2:D2}:00").ToArray();
    private static string[] FourDaily() => new[] { "09:00", "13:00", "17:00", "21:00" };
    private static string[] Hourly() => Enumerable.Range(0, 24).Select(i => $"{i:D2}:00").ToArray();

    private void RunScan()
    {
        if (!AppServices.Scanner.RunIfIdle("manual"))
            ScanStateText.Text = "A scan is already running";
        RefreshState();
    }

    // ---------------- v6.4: deal watcher alerts ----------------

    public sealed class AlertDisplay : System.ComponentModel.INotifyPropertyChanged
    {
        public string Title { get; set; } = "";
        public string Series { get; set; } = "";
        public string Price { get; set; } = "";
        public string Baseline { get; set; } = "";
        public string Pct { get; set; } = "";
        public string Url { get; set; } = "";
        public string ThumbUrl { get; set; } = "";
        public string ModelId { get; set; } = "";
        public string ItemId { get; set; } = "";
        public double Total { get; set; }
        private Avalonia.Media.IImage? _thumb;
        public Avalonia.Media.IImage? Thumb
        {
            get => _thumb;
            set { _thumb = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Thumb))); }
        }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    public void RebuildAlerts()
    {
        var alerts = AppServices.Database.RecentDealAlerts(30);
        if (alerts.Count == 0)
        {
            AlertsPane.IsVisible = false;
            return;
        }
        AlertsPane.IsVisible = true;
        AlertsList.ItemsSource = alerts.Select(a => new AlertDisplay
        {
            Title = a.title,
            Series = a.seriesName.Length > 0 ? a.seriesName : a.modelId,
            Price = $"${a.total:F2}",
            Baseline = $"was ${a.baseline:F2}",
            Pct = $"-{a.pctBelow:0}%",
            Url = a.url,
            ThumbUrl = a.thumbUrl,
            ModelId = a.modelId,
            ItemId = a.itemId,
            Total = a.total,
        }).ToList();
        _ = LoadAlertThumbsAsync(AlertsList.ItemsSource.OfType<AlertDisplay>());
        (App.MainWindowInstance as MainWindow)?.RefreshDealAlertBadge();
    }

    private async System.Threading.Tasks.Task LoadAlertThumbsAsync(IEnumerable<AlertDisplay> displays)
    {
        foreach (var d in displays.Where(d => d.ThumbUrl.Length > 0 && d.Thumb == null).ToList())
        {
            var bytes = await AppServices.Thumbs.GetBytesAsync(d.ThumbUrl);
            if (bytes == null) continue;
            try
            {
                using var ms = new System.IO.MemoryStream(bytes);
                d.Thumb = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(ms, 108);
            }
            catch { }
        }
    }

    private void OnOpenAlert(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AlertDisplay a } && a.Url.Length > 0)
            MainWindow.OpenUrl(a.Url);
    }

    private async void OnKickAlert(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AlertDisplay a })
        {
            // The alert row IS the snapshot we need (title, item id, url, total).
            var snap = new ListingSnapshotRow
            {
                ItemId = a.ItemId, Title = a.Title, Url = a.Url, Total = a.Total,
                Price = a.Total, Ship = 0, Condition = "Used", EndTime = "",
            };
            var dialog = new KickDialog();
            dialog.Load(snap, a.Series);
            var confirmed = await dialog.ShowDialog<bool>(App.MainWindowInstance!);
            if (!confirmed) return;
            // Alerts are one-per-listing: kicking it clears the alert list (they are
            // snapshots, not live data - the next scan rebuilds what is still real).
            ListingKick.Kick(snap, "Alert", a.ModelId, a.Series, dialog.Reason);
            AppServices.Database.ClearDealAlerts();
            RebuildAlerts();
        }
    }

    public void RefreshState()
    {
        var running = AppServices.Scanner.IsRunning;
        ScanStateText.Text = running ? "Running" : "Idle";
        ScanStateText.Foreground = running
            ? Avalonia.Media.Brush.Parse("#FFFBBF24")
            : Avalonia.Media.Brush.Parse("#FFA3A7B3");
        BtnRun.IsEnabled = !running;
        BtnCancel.IsEnabled = running;
        ScanProgress.IsVisible = running;
        TimesInput.Text = string.Join(", ", AppServices.Settings.ScanTimes);
        HighlightActivePreset();
        RebuildAlerts();   // v6.4: deal watcher alerts ride every state refresh

        // v2.1 quota panel state
        _syncingControls = true;
        AutoScanToggle.IsChecked = AppServices.Settings.ScheduledScansEnabled;
        QuotaModeToggle.IsChecked = AppServices.Settings.ScheduleByQuota;
        _syncingControls = false;
        TargetSlider.Value = AppServices.Settings.QuotaTargetFraction * 100;
        TargetText.Text = $"{(int)TargetSlider.Value}%";
        LimitInput.Value = AppServices.Settings.ApiDailyLimit;
        FixedTimesPanel.IsVisible = !AppServices.Settings.ScheduleByQuota;
        UpdateQuotaPanel();
        UpdateNextScan();
    }

    /// <summary>Live quota readout: calls used today, reset countdown and pacing state.
    /// v3.1: the line also breaks the day down by request kind (searches / item
    /// lookups / group calls / token calls) - the owner asked for a tracker that
    /// can be verified, not just one opaque number.</summary>
    private void UpdateQuotaPanel()
    {
        var quota = AppServices.Quota;
        if (quota == null)
        {
            QuotaText.Text = "quota tracking unavailable";
            QuotaBar.Value = 0;
            PacingText.Text = "";
            return;
        }
        quota.DailyLimit = AppServices.Settings.ApiDailyLimit;
        var used = quota.UsedToday;
        QuotaBar.Value = Math.Min(1.0, (double)used / quota.DailyLimit);
        var pct = 100.0 * used / quota.DailyLimit;
        var kinds = quota.KindTotalsToday();
        QuotaText.Text = $"{used:N0} / {quota.DailyLimit:N0} calls ({pct:0.#}%) - ~{quota.UsedLastHour} in the last hour" +
                         $" - {kinds.GetValueOrDefault("search"):N0} searches, {kinds.GetValueOrDefault("item"):N0} item lookups, {kinds.GetValueOrDefault("group"):N0} group, {kinds.GetValueOrDefault("token"):N0} token";
        var resetIn = quota.ResetUtc - DateTime.UtcNow;
        QuotaResetText.Text = $"resets in {resetIn.Hours}h {resetIn.Minutes:00}m";
        PacingText.Text = AppServices.Schedule.PacingDescription();
    }

    private void HighlightActivePreset()
    {
        var current = string.Join(",", AppServices.Settings.ScanTimes);
        (Avalonia.Controls.Button b, string key)[] presets =
        {
            (BtnEvery3h, string.Join(",", Every3h())),
            (BtnEvery2hDay, string.Join(",", Every2hDay())),
            (BtnFourDaily, string.Join(",", FourDaily())),
            (BtnHourly, string.Join(",", Hourly())),
        };
        foreach (var (b, key) in presets)
            b.Classes.Set("active", current == key);
    }

    private void UpdateNextScan()
    {
        var next = AppServices.Schedule.NextRunLocal();
        if (next == null)
        {
            NextScanText.Text = "Scheduled scans are paused - run scans yourself from here.";
        }
        else
        {
            var inHowLong = next.Value - DateTime.Now;
            var inTxt = inHowLong.TotalDays >= 1 ? $"{(int)inHowLong.TotalDays}d {inHowLong.Hours}h" : $"{inHowLong.Hours}h {inHowLong.Minutes:00}m";
            NextScanText.Text = $"Next: {next.Value:ddd, d MMM HH:mm}  (in {inTxt})";
        }
    }

    private void SetTimes(string[] times)
    {
        TimesInput.Text = string.Join(", ", times);
        SaveTimes();
    }

    private void SaveTimes()
    {
        var raw = (TimesInput.Text ?? "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
        var parsed = AppSettings.SanitizeTimes(raw);
        if (parsed.Count == 0)
        {
            TimesValidation.Text = "No valid times found. Use HH:mm (24h) separated by commas.";
            return;
        }
        var invalid = raw.Select(t => t.Trim()).Where(t => !TimeSpan.TryParse(t, out _)).ToList();
        TimesValidation.Text = invalid.Count > 0 ? $"Ignored invalid entries: {string.Join(", ", invalid)}" : "";
        AppServices.Settings.ScanTimes = parsed;
        AppServices.Settings.Save();
        HighlightActivePreset();
        UpdateNextScan();
        Log.Info($"Scan schedule updated: {string.Join(", ", parsed)}");
    }

    private void AppendInitialLog()
    {
        LogBox.Text = Log.GetTail();
        LogBox.CaretIndex = int.MaxValue;
    }

    private void AppendLog(string line)
    {
        LogBox.Text = LogBox.Text + line + Environment.NewLine;
        LogBox.CaretIndex = int.MaxValue;
    }

    private static Avalonia.Media.IBrush ResBrush(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var v) == true && v is Avalonia.Media.IBrush b
            ? b : Avalonia.Media.Brushes.White;

    /// <summary>One full scan's coverage, from the live catalogs (v5.0).</summary>
    private void BuildCoverageChips()
    {
        CoverageChips.Children.Clear();
        void Chip(string value, string label)
        {
            var border = new Border { Classes = { "stat" }, Margin = new Avalonia.Thickness(0, 0, 6, 4) };
            var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 5 };
            panel.Children.Add(new TextBlock
            {
                Text = value, FontSize = 12, FontWeight = Avalonia.Media.FontWeight.SemiBold,
                Foreground = ResBrush("App.Text"),
            });
            panel.Children.Add(new TextBlock
            {
                Text = label, FontSize = 11, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Foreground = ResBrush("App.Dim"),
            });
            border.Child = panel;
            CoverageChips.Children.Add(border);
        }
        Chip(GpuCatalog.LoadDefault().Models.Count.ToString(), "GPU models");
        Chip(PartsCatalog.RamGroups.Count.ToString(), "RAM groups");
        Chip(PartsCatalog.DriveGroups.Count.ToString(), "drive buckets");
        Chip(PartsCatalog.PsuSeries.Count().ToString(), "PSU wattages");
        Chip(PartsCatalog.MotherboardSeries.Count().ToString(), "board sockets");
        Chip(CpuCatalog.LoadDefault().Models.Count.ToString(), "CPUs");
    }
}
