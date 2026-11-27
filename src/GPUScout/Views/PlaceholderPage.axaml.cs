using Avalonia.Controls;

namespace GPUScout.Views;

public partial class PlaceholderPage : UserControl
{
    public PlaceholderPage()
    {
        InitializeComponent();
    }

    public void Configure(string title, string subtitle, string body)
    {
        Title.Text = title;
        Subtitle.Text = subtitle;
        Body.Text = body;
    }
}
