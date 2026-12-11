using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SLoP.Core;

namespace SLoP.Views;

public partial class UpdateDialog : Window
{
    private UpdateInfo? _update;
    private string? _pkgDir;
    private CancellationTokenSource? _cts;

    public UpdateDialog()
    {
        InitializeComponent();
        BtnClose.Click += (_, _) => Close();
        BtnDownload.Click += async (_, _) => await DownloadAsync();
        BtnInstall.Click += (_, _) => Install();
        Loaded += (_, _) => _ = CheckAsync();
        Closing += (_, _) => _cts?.Cancel();
    }

    private async Task CheckAsync()
    {
        TitleText.Text = "Checking for updates...";
        try
        {
            _cts = new CancellationTokenSource(30000);
            var info = await UpdaterService.CheckAsync(_cts.Token);
            var current = UpdaterService.CurrentVersion;
            if (info == null)
            {
                TitleText.Text = "You are up to date";
                StatusText.Text = $"SLoP v{current.Major}.{current.Minor}.{current.Build} is the latest released version. (Checks https://github.com/{UpdaterService.RepoOwner}/{UpdaterService.RepoName}/releases)";
                return;
            }
            _update = info;
            TitleText.Text = $"Update available: v{info.Version.Major}.{info.Version.Minor}.{info.Version.Build}";
            // Pre-flight BEFORE the 45 MB download: refuse early when the app folder
            // cannot be rewritten (Program Files etc.) - that is what made updates
            // silently half-apply on one test machine.
            var blocker = UpdaterService.UpdateBlocker();
            if (blocker != null)
            {
                StatusText.Text = blocker;
                BtnDownload.IsEnabled = false;
                NotesText.Text = info.Notes;
                NotesBorder.IsVisible = !string.IsNullOrEmpty(info.Notes);
                return;
            }
            // v7.9 (UI-45): the real folders - "%APPDATA%\SLoP" does not exist on Linux/macOS.
            StatusText.Text = info.HasAsset
                ? $"Your settings, database and logs live in {DataFolders.Root} and are never touched by updates. A backup of the database is made automatically before installing.\nUpdate progress is written to {DataFolders.UpdateLog}."
                : "This release has no downloadable package. Get it from the Releases page manually.";
            NotesText.Text = info.Notes;
            NotesBorder.IsVisible = !string.IsNullOrEmpty(info.Notes);
            BtnDownload.IsVisible = info.HasAsset;
        }
        catch (Exception ex)
        {
            TitleText.Text = "Update check failed";
            StatusText.Text = ex.Message + "\n(GitHub allows 60 anonymous API requests per hour - wait a bit and try again.)";
        }
    }

    private async Task DownloadAsync()
    {
        if (_update == null) return;
        BtnDownload.IsEnabled = false;
        DownloadProgress.IsVisible = true;
        StatusText.Text = "Downloading update package...";
        try
        {
            _cts = new CancellationTokenSource();
            var progress = new Progress<(long received, long total)>(p =>
            {
                if (p.total > 0)
                {
                    DownloadProgress.Maximum = p.total;
                    DownloadProgress.Value = p.received;
                    ProgressText.Text = $"{p.received / 1024.0 / 1024.0:F1} / {p.total / 1024.0 / 1024.0:F1} MB";
                }
                else ProgressText.Text = $"{p.received / 1024.0 / 1024.0:F1} MB downloaded";
            });
            _pkgDir = await UpdaterService.DownloadAsync(_update, progress, _cts.Token);
            StatusText.Text = "Download complete. Click 'Install & restart' to apply the update. The app will restart automatically.";
            BtnInstall.IsVisible = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Download failed: {ex.Message}";
            BtnDownload.IsEnabled = true;
        }
    }

    private void Install()
    {
        if (_pkgDir == null || _update == null) return;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            StatusText.Text = "Automatic install is Windows-only (this is a Linux/macOS test run).";
            return;
        }
        try
        {
            UpdaterService.Install(_pkgDir, _update.Version);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Install failed: {ex.Message}";
        }
    }
}
