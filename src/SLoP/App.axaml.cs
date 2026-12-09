using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;

namespace SLoP;

public class App : Application
{
    public static Window? MainWindowInstance { get; private set; }
    private MainWindow? _main;
    private TrayIcon? _tray;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                AppServices.Init(StartupOptions.Demo);
            }
            catch (Exception ex)
            {
                Core.Log.Error("Fatal init error", ex);
                throw;
            }

            _main = new MainWindow();
            MainWindowInstance = _main;
            desktop.MainWindow = _main;

            if (StartupOptions.StartToTray)
                _main.Hide();
            else if (StartupOptions.StartMinimized)
                _main.WindowState = WindowState.Minimized;

            desktop.ShutdownRequested += (_, _) => { AppServices.Shutdown(); _tray?.Dispose(); };
            desktop.Exit += (_, _) => { AppServices.Shutdown(); _tray?.Dispose(); };

            SetupTray();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTray()
    {
        try
        {
            var icon = LoadIcon();
            if (icon == null) return;
            var menu = new NativeMenu();
            var showItem = new NativeMenuItem { Header = "Open SLoP" };
            showItem.Click += (_, _) => ShowMainWindow();
            var scanItem = new NativeMenuItem { Header = "Run scan now" };
            scanItem.Click += (_, _) =>
            {
                ShowMainWindow();
                AppServices.Scanner.RunIfIdle("manual (tray)");
            };
            // v7.6: the scraper preview without opening the main window. It is
            // the same switch as the Scan page button: on, off, on.
            var previewItem = new NativeMenuItem { Header = Views.ScrapePreview.TrayPopupText };
            previewItem.Click += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                Views.ScrapePreview.TogglePopup(MainWindowInstance);
                previewItem.Header = Views.ScrapePreview.TrayPopupText;
            });
            Views.ScrapePreview.PopupChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                previewItem.Header = Views.ScrapePreview.TrayPopupText);
            var exitItem = new NativeMenuItem { Header = "Exit" };
            exitItem.Click += (_, _) =>
            {
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    desktop.Shutdown();
            };
            menu.Items.Add(showItem);
            menu.Items.Add(scanItem);
            menu.Items.Add(previewItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exitItem);

            _tray = new TrayIcon
            {
                Icon = icon,
                ToolTipText = AppServices.DemoMode ? "SLoP (demo)" : "SLoP",
                Menu = menu,
                IsVisible = true,
            };
            _tray.Clicked += (_, _) => ShowMainWindow();
        }
        catch (Exception ex)
        {
            Core.Log.Warn($"Tray icon unavailable: {ex.Message}");
        }
    }

    public static void ShowMainWindow()
    {
        var w = MainWindowInstance;
        if (w == null) return;
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    internal static WindowIcon? LoadIcon()
    {
        try
        {
            var asm = typeof(App).Assembly;
            var name = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("app-embed.png", StringComparison.OrdinalIgnoreCase));
            if (name == null) return null;
            using var s = asm.GetManifestResourceStream(name);
            if (s == null) return null;
            return new WindowIcon(s);
        }
        catch { }
        return null;
    }
}
