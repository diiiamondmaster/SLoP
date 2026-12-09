using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SLoP.Core.Scraping;
using System;
using System.IO;

namespace SLoP.Views;

/// <summary>
/// v7.5: the live preview of the scraper browser. The browser itself runs
/// off-screen and never gets a taskbar button; what it is reading is shown
/// instead - as a small thumbnail on the Scan page and, optionally, in a
/// floating window ("Pop out") that stays next to the app.
///
/// v7.6: the pop-out has a taskbar button of its own, so it can be minimized
/// like any window and brought back from the taskbar. It is switched on and
/// off from the Scan page button, the tray menu or its own close button, and
/// it can also be minimized out of the way. None of it touches the scraper:
/// this class only displays frames the scraper hands out.
///
/// This class is the one subscriber of <see cref="ScrapeBrowser.PreviewFrame"/>
/// and hands the decoded frame to whichever views are open. The scraper is
/// rebuilt when the browser path setting changes, so <see cref="Bind"/> is
/// called before each use instead of subscribing once.
/// </summary>
public static class ScrapePreview
{
    private const int FrameWidth = 960;

    private static ScrapeBrowser? _browser;
    private static Image? _inline;
    private static TextBlock? _inlinePlaceholder;
    private static ScrapePreviewWindow? _window;
    private static Bitmap? _bitmap;
    private static byte[]? _lastFrame;
    private static string _activity = "";
    private static PixelPoint? _lastPosition;
    private static Size? _lastSize;

    /// <summary>The thumbnail on the Scan page.</summary>
    public static void AttachInline(Image image, TextBlock placeholder)
    {
        _inline = image;
        _inlinePlaceholder = placeholder;
        if (_lastFrame != null) Decode(_lastFrame);
        ApplyActivity();
    }

    /// <summary>Subscribes to the current scraper's browser (idempotent).</summary>
    public static void Bind()
    {
        ScrapeBrowser? browser = null;
        try { browser = AppServices.LocalScraper?.Browser; } catch { browser = null; }
        if (ReferenceEquals(browser, _browser)) return;
        if (_browser != null)
        {
            _browser.PreviewFrame -= OnFrame;
            _browser.ActivityChanged -= OnActivity;
        }
        _browser = browser;
        if (_browser != null)
        {
            _browser.PreviewFrame += OnFrame;
            _browser.ActivityChanged += OnActivity;
            _activity = _browser.Activity ?? "";
        }
        else _activity = "";
        ApplyActivity();
    }

    public static bool IsRunning
    {
        get { Bind(); return _browser?.IsRunning == true; }
    }

    public static string Activity => _activity;

    private static void OnFrame(byte[] bytes) => Dispatcher.UIThread.Post(() => Decode(bytes));

    private static void OnActivity(string activity) => Dispatcher.UIThread.Post(() =>
    {
        _activity = activity ?? "";
        ApplyActivity();
    });

    private static void Decode(byte[] bytes)
    {
        _lastFrame = bytes;
        // A minimized pop-out shows nothing, so a frame is only decoded when
        // some view can display it. This is the whole extent to which the
        // preview matters to the scraper: nothing else waits on it.
        if (_inline == null && (_window == null || _window.IsMinimized)) return;
        try
        {
            using var ms = new MemoryStream(bytes);
            var fresh = Bitmap.DecodeToWidth(ms, FrameWidth);
            var old = _bitmap;
            _bitmap = fresh;
            old?.Dispose();
        }
        catch { return; }   // a half-written frame is skipped; the next one follows in a second
        if (_inline != null) _inline.Source = _bitmap;
        if (_window != null) _window.SetFrame(_bitmap);
    }

    /// <summary>Applies the newest frame to the pop-out again (after it was
    /// restored from the taskbar).</summary>
    public static void RefreshPopupFrame()
    {
        if (_window != null && _bitmap != null) _window.SetFrame(_bitmap);
        else if (_lastFrame != null) Decode(_lastFrame);
    }

    private static void ApplyActivity()
    {
        var running = _browser?.IsRunning == true;
        if (_inlinePlaceholder != null) _inlinePlaceholder.IsVisible = _bitmap == null;
        if (_inline != null) _inline.IsVisible = true;
        _window?.SetActivity(running, _activity);
        ActivityChanged?.Invoke();
    }

    /// <summary>Raised on the UI thread when the running state or the activity
    /// line changed.</summary>
    public static event Action? ActivityChanged;

    /// <summary>True while the floating preview is open.</summary>
    public static bool IsPopupOpen => _window != null;

    /// <summary>Opens or closes the floating preview. Closing it, minimizing it
    /// or leaving it open makes no difference to the scraper.</summary>
    public static void TogglePopup(Window? owner)
    {
        if (_window != null)
        {
            _window.Close();
            return;
        }
        if (owner == null) return;
        var w = new ScrapePreviewWindow();
        _window = w;
        w.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_window, w)) return;
            _lastPosition = w.Position;
            _lastSize = new Size(w.Bounds.Width, w.Bounds.Height);
            _window = null;
            PopupChanged?.Invoke();
        };
        if (_lastSize is { } size) { w.Width = Math.Max(360, size.Width); w.Height = Math.Max(280, size.Height); }
        w.Position = _lastPosition ?? owner.Position + new PixelPoint(80, 80);
        // Show(owner) ties the preview to the main window: it travels with the
        // app and stays above it. Its taskbar button is what makes minimizing
        // it work; it only exists while the preview is open.
        try { w.Show(owner); }
        catch { w.Show(); }
        if (_bitmap != null) w.SetFrame(_bitmap);
        else if (_lastFrame != null) Decode(_lastFrame);
        w.SetActivity(_browser?.IsRunning == true, _activity);
        PopupChanged?.Invoke();
    }

    /// <summary>Brings the preview up when a pass starts, if the owner left the
    /// pop-out switched on. Skipped while the main window is hidden in the tray.</summary>
    public static void ShowPopupIfWanted(Window? owner)
    {
        if (_window != null || owner == null) return;
        try
        {
            if (!AppServices.Settings.ScrapePreviewPopup || !owner.IsVisible || owner.WindowState == WindowState.Minimized) return;
            TogglePopup(owner);
        }
        catch { /* the preview is a convenience - nothing depends on it */ }
    }

    /// <summary>Remembers the pop-out choice: closing the floating window turns
    /// the automatic pop-out off, opening it turns it back on.</summary>
    public static void SetPopupWanted(bool wanted)
    {
        try
        {
            if (AppServices.Settings.ScrapePreviewPopup == wanted) return;
            AppServices.Settings.ScrapePreviewPopup = wanted;
            AppServices.Settings.Save();
        }
        catch { }
    }

    /// <summary>The label of the Scan page's pop-out button.</summary>
    public static string PopupButtonText => _window != null ? "Close preview window" : "Pop out preview";

    /// <summary>The label of the tray menu's preview item.</summary>
    public static string TrayPopupText => _window != null ? "Hide scraper preview" : "Show scraper preview";

    /// <summary>Raised when the floating preview opened or closed.</summary>
    public static event Action? PopupChanged;
}
