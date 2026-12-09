using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace SLoP.Views;

/// <summary>
/// v7.5: the floating live preview of the scraper. It is owned by the main
/// window (it travels with the app and stays above it); the scraper's frames
/// arrive through <see cref="ScrapePreview"/>.
///
/// v7.6: it has a taskbar button again. Without one a minimized owned window
/// shrinks to a stub in a screen corner that is hard to find, which is why the
/// preview could not be minimized usefully. With the button, minimizing is
/// the ordinary Windows kind and the window comes back from the taskbar. The
/// scraper never depends on this window: it is only a view of the frames.
/// </summary>
public partial class ScrapePreviewWindow : Window
{
    public ScrapePreviewWindow()
    {
        InitializeComponent();
        // Closing the preview is a choice, not an accident: the automatic pop-out
        // is switched off with it, and "Pop out preview" brings it back.
        Closed += (_, _) => ScrapePreview.SetPopupWanted(false);
        Opened += (_, _) => ScrapePreview.SetPopupWanted(true);
    }

    /// <summary>True while the window is minimized to the taskbar; frames are
    /// then not decoded for it (the scan is unaffected).</summary>
    public bool IsMinimized => WindowState == WindowState.Minimized;

    internal void SetFrame(Bitmap? frame)
    {
        // A minimized window shows nothing; the newest frame is applied when restored.
        if (IsMinimized) return;
        Preview.Source = frame;
        Placeholder.IsVisible = frame == null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Restored from the taskbar: show the newest frame right away.
        if (change.Property == WindowStateProperty && !IsMinimized) ScrapePreview.RefreshPopupFrame();
    }

    internal void SetActivity(bool running, string activity)
    {
        StateDot.Fill = Brush(running ? "App.Good" : "App.Faint");
        ActivityText.Text = running
            ? (activity.Length > 0 ? activity : "Starting the browser...")
            : "Idle - waiting for the next web-store pass";
    }

    private static IBrush Brush(string key) =>
        Avalonia.Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush ? brush : Brushes.Gray;
}
