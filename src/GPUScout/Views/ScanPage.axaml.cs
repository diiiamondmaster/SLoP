using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GPUScout.Core;

namespace GPUScout.Views;

public partial class ScanPage : UserControl
{
    public ScanPage()
    {
        InitializeComponent();
        BtnRun.Click += (_, _) => RunScan();
        BtnCancel.Click += (_, _) => AppServices.Scanner.Cancel();
        BtnSaveTimes.Click += (_, _) => SaveTimes();
        BtnEvery3h.Click += (_, _) => SetTimes(Every3h());
        BtnEvery2hDay.Click += (_, _) => SetTimes(Every2hDay());
        BtnFourDaily.Click += (_, _) => SetTimes(FourDaily());
        BtnHourly.Click += (_, _) => SetTimes(Hourly());
        Log.LineAdded += line => Avalonia.Threading.Dispatcher.UIThread.Post(() => AppendLog(line));
        AppServices.Scanner.Progress += p => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ScanProgress.IsVisible = !p.IsFinished;
            ScanProgress.Maximum = p.Total;
            ScanProgress.Value = p.Done;
            ScanProgressText.Text = p.Total > 0 ? $"{p.Done}/{p.Total} - {p.CurrentModel}" : "";
        });
        AppServices.Scanner.ScanFinished += () => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshState);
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
        UpdateNextScan();
    }

    /// <summary>Highlights the preset pill that matches the saved schedule, so the
    /// current schedule is visible at a glance instead of guessing.</summary>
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
            NextScanText.Text = "No scans scheduled.";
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
}
