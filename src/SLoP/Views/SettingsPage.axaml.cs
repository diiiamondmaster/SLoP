using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SLoP.Core;
using SLoP.Core.Ai;

namespace SLoP.Views;

public sealed class ModelToggle
{
    public required string Id { get; init; }
    public string Name { get; set; } = "";
    public bool Checked { get; set; }
}

public partial class SettingsPage : UserControl
{
    private List<ModelToggle> _models = new();

    /// <summary>v7.1: one row of the built-in model pickers.</summary>
    private sealed class AiOptionItem
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        public required string Note { get; init; }
        public long Bytes { get; init; }
        public override string ToString() => Label;
    }

    private List<AiOptionItem> _textOptions = new();
    private List<AiOptionItem> _visionOptions = new();

    public SettingsPage()
    {
        InitializeComponent();
        LoadValues();
        BtnSaveKeys.Click += (_, _) => SaveKeys();
        BtnTestEbay.Click += async (_, _) => await TestEbay();
        BtnSaveScan.Click += (_, _) => SaveScan();
        BtnSaveWindows.Click += (_, _) => SaveWindows();
        BtnValidateFilters.Click += (_, _) => ValidateFilters();
        BtnRestoreFilters.Click += (_, _) => RestoreFilters();
        BtnSaveFilters.Click += (_, _) => SaveFilters();
        ModelSearch.TextChanged += (_, _) => RebuildModelList();
        BtnEnableAll.Click += (_, _) => { foreach (var m in _models) m.Checked = true; RebuildModelList(); UpdateModelsCount(); };
        BtnDisableAll.Click += (_, _) => { foreach (var m in _models) m.Checked = false; RebuildModelList(); UpdateModelsCount(); };
        BtnSaveModels.Click += (_, _) => SaveModels();
        BtnOpenFolder.Click += (_, _) => MainWindow.OpenFolder(AppSettings.SettingsDir);
        BtnOpenKickedFolder.Click += (_, _) => MainWindow.OpenFolder(System.IO.Path.GetDirectoryName(AppServices.KickedDbPath)!);
        BtnClearKicked.Click += (_, _) =>
        {
            AppServices.Kicked.Clear();
            Core.Log.Info("Kicked list cleared - those listings will be considered by future scans again.");
            LoadDataStats();
        };
        BtnBackup.Click += (_, _) => Backup();
        BtnVacuum.Click += (_, _) => { AppServices.Database.Vacuum(); LoadDataStats(); };
        BtnResetHistory.Click += (_, _) => ResetHistory();
        BtnRepo.Click += (_, _) => MainWindow.OpenUrl($"https://github.com/{UpdaterService.RepoOwner}/{UpdaterService.RepoName}");
        BtnReleases.Click += (_, _) => MainWindow.OpenUrl(UpdaterService.ReleasesUrl);
        BtnUpdateNow.Click += (_, _) => new UpdateDialog().ShowDialog(App.MainWindowInstance!);
        // v6.4/v7.0/v7.1: AI review + the kicked-listing digest.
        ChkAiBundled.IsCheckedChanged += (_, _) => UpdateAiModePanels();
        ChkAiImage.IsCheckedChanged += (_, _) => UpdateAiModelNotes();
        ChkAiBackground.IsCheckedChanged += (_, _) => UpdateAiBackgroundPanels();
        AiTextModelBox.SelectionChanged += (_, _) => UpdateAiModelNotes();
        AiVisionModelBox.SelectionChanged += (_, _) => UpdateAiModelNotes();
        BtnAiSave.Click += async (_, _) => await SaveAiAsync();
        BtnSaveScrape.Click += (_, _) => SaveScrapeSettings();
        BtnScrapeNow.Click += async (_, _) => await ScrapeNowAsync();
        BtnAiTest.Click += async (_, _) => await TestAi();
        BtnAiDownload.Click += async (_, _) => { SaveAiCore(); await DownloadAiAsync(); };
        BtnExportKicks.Click += (_, _) =>
        {
            var path = ListingKick.ExportDigest();
            KickedText.Text = $"Digest written to {path} - drop it into a prompt to turn your rejections into filter fixes.";
        };
    }

    /// <summary>Dev automation: scroll the scraping card into view for a screenshot.</summary>
    public void ScrollToScrapingForShots()
    {
        SettingsScroll.Offset = new Avalonia.Vector(0, 1200);
    }

    public void LoadValues()
    {
        var s = AppServices.Settings;
        EbayAppId.Text = s.EbayAppId;
        EbayCertId.Text = s.EbayCertId;
        ZipInput.Text = s.ZipCode;
        ChkScanOnStart.IsChecked = s.ScanOnStartIfStale;
        StaleHours.Text = s.StaleHours.ToString();
        ChkLots.IsChecked = s.IncludeMultiCardLots;
        ChkUsOnly.IsChecked = s.UsOnlyItems;
        ChkScanGpus.IsChecked = s.ScanGpus;
        ChkScanRam.IsChecked = s.ScanRam;
        ChkScanDrives.IsChecked = s.ScanDrives;
        ChkScanPsus.IsChecked = s.ScanPsus;
        ChkScanCpus.IsChecked = s.ScanCpus;
        ChkScanMobos.IsChecked = s.ScanMotherboards;
        ChkScanGpus.Content = $"GPUs ({AppServices.Catalog.Models.Count} models)";
        ChkScanRam.Content = $"RAM ({Core.PartsCatalog.RamSeries.Count()} series)";
        ChkScanDrives.Content = $"Drives ({Core.PartsCatalog.DriveSeries.Count()} buckets)";
        ChkScanPsus.Content = $"PSUs ({Core.PartsCatalog.PsuSeries.Count()} wattages)";
        ChkScanCpus.Content = $"CPUs ({Core.CpuCatalog.LoadDefault().Models.Count} models)";
        ChkScanMobos.Content = $"Boards ({Core.PartsCatalog.MotherboardSeries.Count()} sockets)";
        FloorInput.Text = s.MinTotalFloorUsd.ToString("0");
        MsrpPctInput.Text = (s.MsrpFloorFraction * 100).ToString("0");
        ChkStartWithWindows.IsChecked = s.StartWithWindows;
        StartModeBox.SelectedIndex = (int)s.StartMode;
        ChkKeepInTray.IsChecked = s.KeepRunningInTray;
        // v6.4/v7.0/v7.1: AI review settings.
        ChkAiEnabled.IsChecked = s.AiReviewEnabled;
        ChkAiBundled.IsChecked = s.AiUseBundled;
        _textOptions = AiModelManifest.TextModels.Select(m => new AiOptionItem
        {
            Id = m.Id,
            Label = $"{m.Name} ({NiceBytes(m.Bytes)})",
            Note = m.Note,
            Bytes = m.Bytes,
        }).ToList();
        AiTextModelBox.ItemsSource = _textOptions;
        var tid = string.IsNullOrWhiteSpace(s.AiTextModelId) ? AiModelManifest.DefaultTextModel.Id : s.AiTextModelId;
        AiTextModelBox.SelectedIndex = Math.Max(0, _textOptions.FindIndex(o => o.Id == tid));
        _visionOptions = AiModelManifest.VisionModels.Select(m => new AiOptionItem
        {
            Id = m.Id,
            Label = $"{m.Name} ({NiceBytes(m.Model.Bytes + m.Projector.Bytes)})",
            Note = m.Note,
            Bytes = m.Model.Bytes + m.Projector.Bytes,
        }).ToList();
        AiVisionModelBox.ItemsSource = _visionOptions;
        var vid = string.IsNullOrWhiteSpace(s.AiVisionModelId) ? AiModelManifest.DefaultVisionModel.Id : s.AiVisionModelId;
        AiVisionModelBox.SelectedIndex = Math.Max(0, _visionOptions.FindIndex(o => o.Id == vid));
        AiEndpointBox.Text = s.AiEndpoint;
        AiModelBox.Text = s.AiModel;
        AiVisionBox.Text = s.AiVisionModel;
        ChkAiImage.IsChecked = s.AiImageCheckEnabled;
        AiBudgetBox.Value = s.AiBudgetPerScan;
        ChkAiBackground.IsChecked = s.AiBackgroundRecheckEnabled;
        ChkScrapeNewegg.IsChecked = s.ScrapeNewegg;
        ChkScrapeAliexpress.IsChecked = s.ScrapeAliexpress;
        ChkWebScrapeSchedule.IsChecked = s.WebScrapeScheduleEnabled;
        LoadWebScrapeIntervals(s.WebScrapeIntervalMinutes);
        LoadChoice(WebScrapeBudgetBox, WebScrapeBudgets, s.WebScrapeTimeBudgetMinutes, m => $"{m} minutes");
        LoadChoice(WebScrapeHumanCheckBox, WebScrapeHumanChecks, s.WebScrapeHumanCheckMinutes, m => $"{m} minute{(m == 1 ? "" : "s")}");
        BrowserPathBox.Text = s.BrowserExecutablePath;
        ScrapeZipNote.Text = $"Store shipping is quoted for ZIP code {s.ZipCode} (the ZIP on the eBay connection card). Newegg listings show that shipping cost; an AliExpress card states free shipping or nothing, and a listing whose shipping is unknown is never ranked as the cheapest.";
        AiBackgroundBudgetBox.Value = s.AiBackgroundRecheckBudget;
        AiBackgroundMinutesBox.Value = s.AiBackgroundRecheckMinutes;
        UpdateAiModelNotes();
        UpdateAiModePanels();
        UpdateAiBackgroundPanels();
        UpdateAiStatus();
        WindowsNote.Text = AutoStart.IsSupported
            ? "Startup is registered per-user (no admin rights needed)."
            : "Startup with Windows is only available on Windows (this is a Linux/macOS test run).";
        var exclusions = s.GenericExclusions ?? ListingFilter.DefaultExclusions.ToList();
        ExclusionsBox.Text = string.Join(Environment.NewLine, exclusions);
        _models = AppServices.Catalog.Models.Select(m => new ModelToggle { Id = m.Id, Name = m.Name, Checked = !s.DisabledModels.Contains(m.Id) }).ToList();
        ModelsIntro.Text = $"Disabled models are skipped during scans (saves API quota). {AppServices.Catalog.Models.Count} models ship with the app: NVIDIA GT 1000 to RTX 5090, AMD RX 570 to RX 9070 XT, Intel Arc A380 to B580.";
        RebuildModelList();
        UpdateModelsCount();
        var v = UpdaterService.CurrentVersion;
        // v7.9 (UI-44, UI-45): one product name, and the real folders instead of "%APPDATA%\SLoP".
        AboutText.Text = ProductName.About(v) +
                         $" Data: {AppServices.Database.Path}\nMIT licensed. GPU specs and Time Spy scores are baked in; see docs/TIME_SPY.md for sources.";
        DataPathNote.Text = $"All data lives in {DataFolders.Root}, so app updates never touch it. Backups go to {DataFolders.Backups}.";
        LoadDataStats();
    }

    private void UpdateModelsCount()
    {
        ModelsCount.Text = $"{_models.Count(m => m.Checked)} of {_models.Count} enabled";
    }

    private void RebuildModelList()
    {
        var search = (ModelSearch.Text ?? "").Trim().ToLowerInvariant();
        ModelsList.ItemsSource = _models.Where(m => search.Length == 0 || m.Name.ToLowerInvariant().Contains(search)).ToList();
        UpdateModelsCount();
    }

    private void LoadDataStats()
    {
        var (points, runs, size) = AppServices.Database.Stats();
        DataStats.Text = $"{points:N0} price points across {runs:N0} scans. Database: {size / 1024.0 / 1024.0:F1} MB at {AppServices.Database.Path}";
        KickedText.Text = AppServices.Kicked.Count == 0
            ? "No listings kicked yet - use the Kick button next to any listing to remove it everywhere and record it in kicked.db."
            : $"{AppServices.Kicked.Count:N0} kicked listings recorded in kicked.db (never scanned, listed or counted again).";
    }

    /// <summary>v6.4/v7.0: AI review settings - engine mode, endpoint, model,
    /// budget and image toggle. In built-in mode the model fields are ignored.</summary>
    private void SaveAiCore()
    {
        var s = AppServices.Settings;
        s.AiReviewEnabled = ChkAiEnabled.IsChecked == true;
        s.AiUseBundled = ChkAiBundled.IsChecked == true;
        s.AiTextModelId = (AiTextModelBox.SelectedItem as AiOptionItem)?.Id ?? "";
        s.AiVisionModelId = (AiVisionModelBox.SelectedItem as AiOptionItem)?.Id ?? "";
        s.AiEndpoint = (AiEndpointBox.Text ?? "").Trim();
        if (s.AiEndpoint.Length == 0) s.AiEndpoint = "http://127.0.0.1:11434/v1";
        s.AiModel = (AiModelBox.Text ?? "").Trim();
        if (s.AiModel.Length == 0) s.AiModel = "qwen2.5:1.5b-instruct";
        s.AiVisionModel = (AiVisionBox.Text ?? "").Trim();
        s.AiImageCheckEnabled = ChkAiImage.IsChecked == true &&
                                (s.AiUseBundled || s.AiVisionModel.Length > 0);
        s.AiBudgetPerScan = (int)Math.Clamp(AiBudgetBox.Value ?? 40, 0, 400);
        // v7.2: background re-check toggle + budget.
        s.AiBackgroundRecheckEnabled = ChkAiBackground.IsChecked == true;
        s.AiBackgroundRecheckBudget = (int)Math.Clamp(AiBackgroundBudgetBox.Value ?? 25, 1, 200);
        s.AiBackgroundRecheckMinutes = (int)Math.Clamp(AiBackgroundMinutesBox.Value ?? 20, 5, 240);
        s.Save();
        // Re-arm the background timer for the new toggle/interval. Stopping is
        // safe when it was never started; starting is a no-op when disabled.
        try { AppServices.AiBackground?.Stop(); } catch { }
        if (s.AiReviewEnabled && s.AiBackgroundRecheckEnabled)
        {
            try { AppServices.AiBackground?.Start(); } catch { }
        }
        Log.Info($"AI review {(s.AiReviewEnabled
            ? $"enabled ({(s.AiUseBundled ? "built-in llama.cpp" : s.AiModel + " @ " + s.AiEndpoint)}, budget {s.AiBudgetPerScan}/scan, images {(s.AiImageCheckEnabled ? "on" : "off")})"
            : "disabled")}.");
    }

    /// <summary>v7.5: label and minutes of the web-store interval choices.</summary>
    public static readonly (int Minutes, string Label)[] WebScrapeIntervals =
    {
        (15, "Every 15 minutes"), (30, "Every 30 minutes"), (60, "Every hour"),
        (120, "Every 2 hours"), (240, "Every 4 hours"), (720, "Every 12 hours"),
    };

    private static string IntervalLabel(int minutes) =>
        minutes >= 60 ? (minutes % 60 == 0 ? $"Every {minutes / 60} hour{(minutes >= 120 ? "s" : "")}" : $"Every {minutes} minutes")
            : $"Every {minutes} minutes";

    private void LoadWebScrapeIntervals(int minutes)
    {
        var items = WebScrapeIntervals.Select(i => i.Label).ToList();
        if (!WebScrapeIntervals.Any(i => i.Minutes == minutes)) items.Insert(0, IntervalLabel(minutes));
        WebScrapeIntervalBox.ItemsSource = items;
        WebScrapeIntervalBox.SelectedIndex = items.IndexOf(IntervalLabel(minutes));
    }

    /// <summary>v7.6: the offered pass lengths and security-check waits (minutes).
    /// A saved value outside the list is added at the top so it still shows.</summary>
    public static readonly int[] WebScrapeBudgets = { 5, 10, 15, Core.Scraping.LocalScrapeService.DefaultBudgetMinutes, 30, 45, 60, 90, 120, 180, 240 };
    public static readonly int[] WebScrapeHumanChecks = { 1, 2, 3, Core.Scraping.LocalScrapeService.DefaultHumanCheckMinutes, 10, 15, 30 };

    private static void LoadChoice(ComboBox box, int[] choices, int value, Func<int, string> label)
    {
        var items = choices.Select(label).ToList();
        if (!choices.Contains(value)) items.Insert(0, label(value));
        box.ItemsSource = items;
        box.SelectedIndex = items.IndexOf(label(value));
    }

    private static int Pick(ComboBox box, int[] choices, Func<int, string> label, int fallback)
    {
        var picked = box.SelectedItem as string;
        var hit = choices.FirstOrDefault(c => label(c) == picked);
        return hit > 0 ? hit : fallback;
    }

    private void SaveScrapeSettings()
    {
        var s = AppServices.Settings;
        s.ScrapeNewegg = ChkScrapeNewegg.IsChecked == true;
        s.ScrapeAliexpress = ChkScrapeAliexpress.IsChecked == true;
        s.WebScrapeScheduleEnabled = ChkWebScrapeSchedule.IsChecked == true;
        var picked = WebScrapeIntervalBox.SelectedItem as string;
        var known = WebScrapeIntervals.FirstOrDefault(i => i.Label == picked);
        s.WebScrapeIntervalMinutes = known.Minutes > 0
            ? known.Minutes
            : Core.Scraping.LocalScrapeScheduler.Clamp(s.WebScrapeIntervalMinutes);
        s.WebScrapeTimeBudgetMinutes = Core.Scraping.LocalScrapeService.ClampBudget(
            Pick(WebScrapeBudgetBox, WebScrapeBudgets, m => $"{m} minutes", s.WebScrapeTimeBudgetMinutes));
        s.WebScrapeHumanCheckMinutes = Core.Scraping.LocalScrapeService.ClampHumanCheck(
            Pick(WebScrapeHumanCheckBox, WebScrapeHumanChecks, m => $"{m} minute{(m == 1 ? "" : "s")}", s.WebScrapeHumanCheckMinutes));
        s.BrowserExecutablePath = (BrowserPathBox.Text ?? "").Trim();
        s.Save();
        AppServices.RebuildLocalScraper();
        ScrapeStatus.Text = "Saved.";
    }

    private async Task ScrapeNowAsync()
    {
        SaveScrapeSettings();
        if (!AppServices.Settings.ScrapeNewegg && !AppServices.Settings.ScrapeAliexpress)
        {
            ScrapeStatus.Text = "Tick at least one store first.";
            return;
        }
        if (AppServices.LocalScraper.IsRunning)
        {
            ScrapeStatus.Text = "A web-store pass is already running.";
            return;
        }
        BtnScrapeNow.IsEnabled = false;
        ScrapeStatus.Text = "Scraping the web stores... (the Scan page shows the live preview)";
        try
        {
            await AppServices.WebScrapeSchedule.RunNowAsync();
            var summary = AppServices.WebStoresLastSummary;
            ScrapeStatus.Text = summary == null ? "No result." : Describe(summary);
        }
        catch (Exception ex)
        {
            ScrapeStatus.Text = "Scrape failed: " + ex.Message;
            Log.Error("Web-store scrape failed", ex);
        }
        finally { BtnScrapeNow.IsEnabled = true; }
    }

    /// <summary>One line on what the last web-store pass did, for the settings
    /// and scan pages.</summary>
    public static string Describe(Core.Scraping.LocalScrapeSummary summary)
    {
        if (summary.Listings == 0 && summary.Errors.Count > 0)
            return "Nothing was read - " + summary.Errors[0];
        var text = $"{summary.Mapped} listings filed onto {summary.SeriesTouched} series";
        if (summary.Rejected > 0) text += $" ({summary.Rejected} not a tracked product)";
        if (summary.Blocked) text += " - a store blocked the browser (see the log)";
        else if (summary.Errors.Count > 0) text += " - " + summary.Errors[0];
        return text;
    }

    private async Task SaveAiAsync()
    {
        SaveAiCore();
        var s = AppServices.Settings;
        var engine = AppServices.AiEngine;
        if (s.AiReviewEnabled && s.AiUseBundled && engine != null &&
            (!engine.ModelsDownloaded || (s.AiImageCheckEnabled && !engine.VisionDownloaded)))
        {
            AiTestNote.Text = "Downloading the built-in AI models...";
            await DownloadAiAsync();
            return;
        }
        if (s.AiReviewEnabled && s.AiUseBundled && engine != null && engine.ModelsDownloaded)
        {
            try
            {
                await engine.StartConfiguredAsync(CancellationToken.None);
                AiTestNote.Text = "Saved. The next scan will use the AI where the rules are unsure.";
            }
            catch (Exception ex) { AiTestNote.Text = "AI server: " + ex.Message; }
        }
        else
        {
            AiTestNote.Text = "Saved. The next scan will use the AI where the rules are unsure.";
        }
        UpdateAiStatus();
    }

    /// <summary>Downloads the pinned runtime + models with a progress bar, then
    /// starts the servers the current settings ask for.</summary>
    private async Task DownloadAiAsync()
    {
        var engine = AppServices.AiEngine;
        if (engine == null) return;
        var includeVision = ChkAiImage.IsChecked == true;
        BtnAiDownload.IsEnabled = false;
        AiDownloadProgress.IsVisible = true;
        AiDownloadProgress.Value = 0;
        AiDownloadLabel.Text = "Preparing...";
        var progress = new Progress<AiDownloadProgress>(p =>
        {
            AiDownloadLabel.Text = $"{p.Label}: {p.Received / 1048576.0:F0} / {p.Total / 1048576.0:F0} MB";
            if (p.Total > 0) AiDownloadProgress.Value = Math.Clamp(p.Fraction, 0, 1);
        });
        try
        {
            await engine.DownloadAsync(includeVision, progress, CancellationToken.None);
            AiDownloadLabel.Text = "Downloaded - starting the local server...";
            if (AppServices.Settings.AiReviewEnabled)
                await engine.StartConfiguredAsync(CancellationToken.None);
            AiTestNote.Text = includeVision
                ? "AI models ready - text + vision are running locally."
                : "AI text model ready. Tick the image check and download again for the vision model.";
        }
        catch (Exception ex)
        {
            AiTestNote.Text = "Download failed: " + ex.Message;
            Log.Error("AI model download failed", ex);
        }
        finally
        {
            BtnAiDownload.IsEnabled = true;
            AiDownloadProgress.IsVisible = false;
            UpdateAiStatus();
        }
    }

    private void UpdateAiModePanels()
    {
        var bundled = ChkAiBundled.IsChecked == true;
        AiBuiltinPanel.IsVisible = bundled;
        AiCustomPanel.IsVisible = !bundled;
        AiVisionRow.IsVisible = !bundled;
        AiBuiltinVisionRow.IsVisible = bundled;
    }

    /// <summary>v7.2: the background re-check budget/interval rows only matter
    /// when the toggle is on.</summary>
    private void UpdateAiBackgroundPanels()
    {
        var on = ChkAiBackground.IsChecked == true;
        AiBackgroundBudgetRow.IsVisible = on;
        AiBackgroundMinutesRow.IsVisible = on;
    }

    /// <summary>v7.1: refreshes the model-picker notes and the total download
    /// size for the current selection.</summary>
    private void UpdateAiModelNotes()
    {
        var text = AiTextModelBox.SelectedItem as AiOptionItem;
        var vision = AiVisionModelBox.SelectedItem as AiOptionItem;
        AiTextModelNote.Text = text?.Note ?? "";
        AiVisionModelNote.Text = vision?.Note ?? "";
        var withVision = ChkAiImage.IsChecked == true && vision != null;
        var bytes = (text?.Bytes ?? 0) + (withVision ? vision!.Bytes : 0);
        AiDownloadSize.Text = withVision
            ? $"download {NiceBytes(bytes)} (text + vision)"
            : $"download {NiceBytes(bytes)} (text only; tick the image check to add the vision model)";
    }

    private static string NiceBytes(long bytes) =>
        bytes >= 1024L * 1024 * 1024
            ? $"{bytes / 1024.0 / 1024 / 1024:F1} GB"
            : $"{bytes / 1024.0 / 1024:F0} MB";

    private void UpdateAiStatus()
    {
        AiEngineStatus.Text = AppServices.AiEngine?.StatusText
            ?? "The built-in AI engine is not initialized.";
    }

    private async Task TestAi()
    {
        SaveAiCore();
        AiTestNote.Text = "Testing connection...";
        var (ok, message) = await AppServices.Ai.TestConnectionAsync();
        AiTestNote.Text = message;
        Log.Info($"AI connection test: {(ok ? "ok" : "failed")} - {message}");
        UpdateAiStatus();
    }

    private void SaveKeys()
    {
        var s = AppServices.Settings;
        s.EbayAppId = (EbayAppId.Text ?? "").Trim();
        s.EbayCertId = (EbayCertId.Text ?? "").Trim();
        s.ZipCode = (ZipInput.Text ?? "").Trim();
        s.Save();
        EbayTestResult.Text = "Saved.";
        Log.Info("eBay credentials and zip code saved.");
    }

    private async Task TestEbay()
    {
        SaveKeys();
        EbayTestResult.Text = "Testing connection...";
        try
        {
            using var cts = new CancellationTokenSource(20000);
            using var client = new EbayClient(AppServices.Settings.EbayAppId, AppServices.Settings.EbayCertId, AppServices.Settings.ApiBaseUrl);
            client.ApiCallObserver = AppServices.Quota != null ? AppServices.Quota.CountCall : null;   // token requests count too
            await client.TestConnectionAsync(cts.Token);
            EbayTestResult.Text = "Connected successfully - credentials are valid.";
        }
        catch (Exception ex)
        {
            EbayTestResult.Text = $"Failed: {ex.Message}";
        }
    }

    private void SaveScan()
    {
        var s = AppServices.Settings;
        s.ScanOnStartIfStale = ChkScanOnStart.IsChecked == true;
        s.StaleHours = int.TryParse(StaleHours.Text?.Trim(), out var sh) && sh >= 1 && sh <= 48 ? sh : 4;
        s.IncludeMultiCardLots = ChkLots.IsChecked == true;
        s.UsOnlyItems = ChkUsOnly.IsChecked == true;
        s.ScanGpus = ChkScanGpus.IsChecked == true;
        s.ScanRam = ChkScanRam.IsChecked == true;
        s.ScanDrives = ChkScanDrives.IsChecked == true;
        s.ScanPsus = ChkScanPsus.IsChecked == true;
        s.ScanCpus = ChkScanCpus.IsChecked == true;
        s.ScanMotherboards = ChkScanMobos.IsChecked == true;
        if (decimal.TryParse(FloorInput.Text?.Trim().TrimStart('$'), out var floor) && floor >= 0) s.MinTotalFloorUsd = floor;
        if (double.TryParse(MsrpPctInput.Text?.Trim().TrimEnd('%', ' '), out var pct) && pct >= 0 && pct <= 90) s.MsrpFloorFraction = pct / 100.0;
        s.Save();
        Log.Info("Scanning options saved.");
        LoadValues();
        ScanSavedNote.Text = $"Saved {DateTime.Now:HH:mm}";
        DispatcherTimer.RunOnce(() => { if (ScanSavedNote is not null) ScanSavedNote.Text = ""; }, TimeSpan.FromSeconds(4));
    }

    private void SaveWindows()
    {
        var s = AppServices.Settings;
        s.StartWithWindows = ChkStartWithWindows.IsChecked == true;
        s.StartMode = (StartMode)Math.Clamp(StartModeBox.SelectedIndex, 0, 2);
        s.KeepRunningInTray = ChkKeepInTray.IsChecked == true;
        s.Save();
        if (AutoStart.IsSupported)
            AutoStart.SetEnabled(s.StartWithWindows, s.StartMode);
        Log.Info($"Windows integration saved: startWithWindows={s.StartWithWindows}, mode={s.StartMode}.");
        WindowsSavedNote.Text = $"Saved {DateTime.Now:HH:mm}";
        DispatcherTimer.RunOnce(() => { if (WindowsSavedNote is not null) WindowsSavedNote.Text = ""; }, TimeSpan.FromSeconds(4));
    }

    private void ValidateFilters()
    {
        var lines = (ExclusionsBox.Text ?? "").Split('\n')
            .Select(l => l.Trim().TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        var bad = new List<string>();
        foreach (var l in lines)
        {
            try { _ = new Regex(l, RegexOptions.IgnoreCase); }
            catch (ArgumentException) { bad.Add(l); }
        }
        FiltersValidation.Text = bad.Count == 0
            ? $"{lines.Count} patterns - all valid."
            : $"{bad.Count} INVALID pattern(s): {string.Join(" | ", bad.Take(5))}";
        FiltersValidation.Foreground = bad.Count == 0
            ? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FF4ADE80"))
            : new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FFF87171"));
    }

    private void RestoreFilters()
    {
        ExclusionsBox.Text = string.Join(Environment.NewLine, ListingFilter.DefaultExclusions);
    }

    private void SaveFilters()
    {
        ValidateFilters();
        var lines = (ExclusionsBox.Text ?? "").Split('\n')
            .Select(l => l.Trim().TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        if (lines.Any(l => !ValidRegex(l))) return;
        // Unedited defaults are stored as null so every future default-pattern update
        // applies automatically; a genuinely edited list is stamped with the current
        // defaults version and later upgraded in place by AppSettings.UpgradeSavedExclusions.
        var isUnedited = lines.Count == ListingFilter.DefaultExclusions.Length &&
                         lines.SequenceEqual(ListingFilter.DefaultExclusions);
        AppServices.Settings.GenericExclusions = isUnedited ? null : lines;
        AppServices.Settings.ExclusionsDefaultsVersion = ListingFilter.DefaultsVersion;
        AppServices.Settings.Save();
        Log.Info($"Title filters saved ({lines.Count} patterns{(isUnedited ? ", defaults" : ", custom")}).");
    }

    private static bool ValidRegex(string p)
    {
        try { _ = new Regex(p, RegexOptions.IgnoreCase); return true; }
        catch { return false; }
    }

    private void SaveModels()
    {
        AppServices.Settings.DisabledModels = _models.Where(m => !m.Checked).Select(m => m.Id).ToList();
        AppServices.Settings.Save();
        Log.Info($"Model tracking saved: {_models.Count(m => m.Checked)} enabled.");
        UpdateModelsCount();
    }

    private void Backup()
    {
        try
        {
            var src = AppServices.Database.Path;
            var dir = Path.Combine(AppSettings.SettingsDir, "backups");
            Directory.CreateDirectory(dir);
            var dst = Path.Combine(dir, $"slop-{DateTime.Now:yyyyMMdd-HHmmss}.db");
            File.Copy(src, dst, true);
            Log.Info($"Database backed up to {dst}");
            DataStats.Text += $"\nBackup written: {dst}";
        }
        catch (Exception ex) { Log.Error("Backup failed", ex); }
    }

    /// <summary>Two-click confirm: first click arms the button for 4 seconds, second click wipes.
    /// A backup is written first so the action is reversible.</summary>
    private bool _resetArmed;
    private void ResetHistory()
    {
        if (!_resetArmed)
        {
            _resetArmed = true;
            BtnResetHistory.Content = "Really reset? Click again";
            DispatcherTimer.RunOnce(() =>
            {
                _resetArmed = false;
                if (BtnResetHistory is not null) BtnResetHistory.Content = "Reset price history";
            }, TimeSpan.FromSeconds(4));
            return;
        }
        _resetArmed = false;
        BtnResetHistory.Content = "Reset price history";
        try
        {
            Backup();
            AppServices.Database.ClearPriceHistory();
            Log.Info("Price history reset (all points, snapshots and runs deleted; settings kept).");
            LoadDataStats();
            (App.MainWindowInstance as MainWindow)?.RefreshPages();
        }
        catch (Exception ex)
        {
            Log.Error("Price history reset failed", ex);
        }
    }
}
