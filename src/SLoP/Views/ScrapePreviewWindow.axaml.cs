using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace SLoP.Views;

/// <summary>
/// v7.5: the floating live preview of the scraper. It is owned by the main
/// window (it travels with the app and stays above it) and has no taskbar
/// button of its own (<see cref="Window.ShowInTaskbar"/> is false), which is
/// the owner's complaint about the v7.4 browser window. The scraper's frames
/// arrive through <see cref="ScrapePreview"/>.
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

    internal void SetFrame(Bitmap? frame)
    {
        Preview.Source = frame;
        Placeholder.IsVisible = frame == null;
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
