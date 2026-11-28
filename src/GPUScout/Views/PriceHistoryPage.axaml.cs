using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using GPUScout.Core;

namespace GPUScout.Views;

public sealed class ModelCheckItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Series { get; init; }
    public bool Checked { get; set; }
}

public sealed class LegendItem
{
    public string Label { get; set; } = "";
    public IBrush Brush { get; set; } = Brushes.White;
    public IBrush TextBrush { get; set; } = Brushes.Gray;
    public string ModelId { get; set; } = "";
}

public partial class PriceHistoryPage : UserControl
{
    private List<ModelCheckItem> _models = new();
    private readonly Dictionary<string, ChartSeries> _series = new();
    private readonly List<LegendItem> _legend = new();
    private readonly Dictionary<string, IBrush> _palette = new();

    public PriceHistoryPage()
    {
        InitializeComponent();
        RangeBox.SelectionChanged += (_, _) => ReloadChart();
        ModelSearch.TextChanged += (_, _) => RebuildModelList();
        BtnResetZoom.Click += (_, _) => Chart.ResetView();
        PresetAll30.Click += (_, _) => Preset("GeForce RTX 30");
        PresetAll40.Click += (_, _) => Preset("GeForce RTX 40");
        PresetRx6000.Click += (_, _) => Preset("Radeon RX 6000");
        PresetRx7000.Click += (_, _) => Preset("Radeon RX 7000");
        PresetClear.Click += (_, _) => Preset(null);
        foreach (var c in PriceChart.Palette)
            _palette[c] = new SolidColorBrush(Color.Parse(c));
    }

    private void Preset(string? series)
    {
        foreach (var m in _models)
            m.Checked = series != null && m.Series == series;
        RebuildModelList();
        ReloadChart();
    }

    public void RefreshData()
    {
        var selected = AppServices.Settings.ChartModels;
        _models = AppServices.Catalog.Models
            .Select(m => new ModelCheckItem
            {
                Id = m.Id,
                Name = m.Name,
                Series = m.Series,
                Checked = selected.Contains(m.Id) || selected.Count == 0 && DefaultSelection().Contains(m.Id),
            })
            .ToList();
        RebuildModelList();
        ReloadChart();
    }

    private static string[] DefaultSelection() => new[]
    { "rtx-3060-12gb", "rtx-3080-10gb", "rx-6700-xt", "rx-6800-xt", "rtx-4070", "rx-7900-xtx" };

    private void RebuildModelList()
    {
        var search = (ModelSearch.Text ?? "").Trim().ToLowerInvariant();
        ModelList.Children.Clear();
        foreach (var m in _models)
        {
            if (search.Length > 0 && !m.Name.ToLowerInvariant().Contains(search)) continue;
            var cb = new CheckBox
            {
                Content = m.Name,
                IsChecked = m.Checked,
                FontSize = 12,
                Margin = new Avalonia.Thickness(2, 1),
            };
            var model = m;
            cb.IsCheckedChanged += (_, _) =>
            {
                model.Checked = cb.IsChecked == true;
                SaveSelection();
                ReloadChart();
            };
            ModelList.Children.Add(cb);
        }
    }

    private void SaveSelection()
    {
        AppServices.Settings.ChartModels = _models.Where(m => m.Checked).Select(m => m.Id).ToList();
        AppServices.Settings.Save();
    }

    private void ReloadChart()
    {
        _series.Clear();
        _legend.Clear();
        var checkedModels = _models.Where(m => m.Checked).Select(m => m.Id).ToList();
        var days = (RangeBox.SelectedIndex switch
        {
            0 => 7, 2 => 90, 3 => 3650, _ => 30,
        });
        var since = DateTime.UtcNow.AddDays(-days);
        if (checkedModels.Count > 0)
        {
            var history = AppServices.Database.History(checkedModels, since);
            foreach (var id in checkedModels)
            {
                var model = AppServices.Catalog.Find(id);
                if (model == null) continue;
                var pts = history.Where(p => p.ModelId == id).OrderBy(p => p.Ts).ToList();
                if (pts.Count == 0) continue;
                var colorIdx = _series.Count % PriceChart.Palette.Length;
                var brush = _palette[PriceChart.Palette[colorIdx]];
                var s = new ChartSeries { Name = model.Name, Brush = brush };
                foreach (var p in pts) s.Points.Add((p.Ts.ToLocalTime(), p.AvgLow3));
                _series[id] = s;
                _legend.Add(new LegendItem
                {
                    Label = $"{model.Name}  \u00B7  ${s.Latest:F2}",
                    Brush = brush,
                    TextBrush = new SolidColorBrush(Color.Parse("#FFC9C9D2")),
                    ModelId = id,
                });
            }
        }
        Chart.SetSeries(_series.Values);
        Legend.ItemsSource = _legend;
    }

    private void OnLegendClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LegendItem li } && _series.TryGetValue(li.ModelId, out var s))
        {
            s.Visible = !s.Visible;
            li.TextBrush = new SolidColorBrush(s.Visible ? Color.Parse("#FFC9C9D2") : Color.Parse("#FF5B5B66"));
            Chart.SeriesChanged();
            Legend.ItemsSource = null;
            Legend.ItemsSource = _legend;
        }
    }
}
