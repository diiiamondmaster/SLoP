using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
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
    /// <summary>GPU price history (default) or CPU price history (v1.9): the page is
    /// fully model-driven, so CPUs reuse it wholesale with their own catalog,
    /// selection setting and presets.</summary>
    public bool CpuMode { get; set; }
    private List<ModelCheckItem> _models = new();
    private readonly Dictionary<string, ChartSeries> _series = new();
    private readonly List<LegendItem> _legend = new();
    private readonly Dictionary<string, IBrush> _palette = new();
    private readonly Dictionary<string, CheckBox> _modelChecks = new();
    private int _reloadGen;

    public PriceHistoryPage()
    {
        InitializeComponent();
        void Range(ToggleButton b, int days)
        {
            b.IsCheckedChanged += (_, _) =>
            {
                if (b.IsChecked != true) return;
                foreach (var other in new[] { Range7, Range30, Range90, RangeAll })
                    if (!ReferenceEquals(other, b)) other.IsChecked = false;
                _days = days;
                ReloadChart();
            };
        }
        Range(Range7, 7);
        Range(Range30, 30);
        Range(Range90, 90);
        Range(RangeAll, 3650);

        ModelSearch.TextChanged += (_, _) => RebuildModelList();
        BtnResetZoom.Click += (_, _) => Chart.ResetView();
        // The preset pills are relabeled per mode (GPU mode: GPU generations; CPU mode:
        // sockets - the old static '30-series'/'RX 6000' labels on the CPU page were
        // nonsense). Wired here once; the label update happens in RefreshData/ApplyMode.
        PresetAll30.Click += (_, _) => Preset(CpuMode ? "LGA 1200" : "GeForce RTX 30");
        PresetAll40.Click += (_, _) => Preset(CpuMode ? "LGA 1700" : "GeForce RTX 40");
        PresetRx6000.Click += (_, _) => Preset(CpuMode ? "AM4" : "Radeon RX 6000");
        PresetRx7000.Click += (_, _) => Preset(CpuMode ? "AM5" : "Radeon RX 7000");
        BtnSelectAll.Click += (_, _) =>
        {
            foreach (var m in VisibleModels()) m.Checked = true;
            RefreshCheckStates();
            SaveSelection();
            ReloadChart();
        };
        BtnClearAll.Click += (_, _) => Preset(null);
        foreach (var c in PriceChart.Palette)
            _palette[c] = new SolidColorBrush(Color.Parse(c));
        ApplyMode();
    }

    private int _days = 30;

    private void Preset(string? series)
    {
        foreach (var m in _models)
            m.Checked = series != null && m.Series == series;
        RefreshCheckStates();
        SaveSelection();
        ReloadChart();
    }

    /// <summary>Mode-dependent texts: page caption, chart title, search watermark and
    /// the preset pill labels (the XAML ships with the GPU-mode defaults).</summary>
    private void ApplyMode()
    {
        // The pill buttons live in the XAML with GPU labels; CPU mode relabels them to
        // the sockets they actually select.
        if (CpuMode)
        {
            PresetAll30.Content = "LGA 1200";
            PresetAll40.Content = "LGA 1700";
            PresetRx6000.Content = "AM4";
            PresetRx7000.Content = "AM5";
            ModelSearch.Watermark = "Filter CPUs...";
        }
        else
        {
            PresetAll30.Content = "30-series";
            PresetAll40.Content = "40-series";
            PresetRx6000.Content = "RX 6000";
            PresetRx7000.Content = "RX 7000";
            ModelSearch.Watermark = "Filter models...";
        }
    }

    public void RefreshData()
    {
        ApplyMode();
        var selected = CpuMode ? AppServices.Settings.ChartCpuModels : AppServices.Settings.ChartModels;
        if (CpuMode)
        {
            var catalog = Core.CpuCatalog.LoadDefault();
            _models = catalog.Models
                .Select(m => new ModelCheckItem
                {
                    Id = m.Id,
                    Name = m.Name,
                    Series = m.Socket,
                    Checked = selected.Contains(m.Id) || selected.Count == 0 && DefaultSelection().Contains(m.Id),
                })
                .ToList();
        }
        else
        {
            _models = AppServices.Catalog.Models
                .Select(m => new ModelCheckItem
                {
                    Id = m.Id,
                    Name = m.Name,
                    Series = m.Series,
                    Checked = selected.Contains(m.Id) || selected.Count == 0 && DefaultSelection().Contains(m.Id),
                })
                .ToList();
        }
        RebuildModelList();
        ReloadChart();
    }

    private string[] DefaultSelection() => CpuMode
        ? new[] { "cpu-i5-12400f", "cpu-i7-12700k", "cpu-ryzen-5-5600", "cpu-ryzen-7-5800x3d", "cpu-ryzen-7-7800x3d", "cpu-ryzen-9-5900x" }
        : new[] { "rtx-3060-12gb", "rtx-3080-10gb", "rx-6700-xt", "rx-6800-xt", "rtx-4070", "rx-7900-xtx" };

    private IEnumerable<ModelCheckItem> VisibleModels()
    {
        var search = (ModelSearch.Text ?? "").Trim().ToLowerInvariant();
        return _models.Where(m => search.Length == 0 || m.Name.ToLowerInvariant().Contains(search));
    }

    /// <summary>Rebuilds the picker with one caption per series family, so 78 models
    /// stay scannable instead of a wall of identical checkboxes.</summary>
    private void RebuildModelList()
    {
        ModelList.Children.Clear();
        _modelChecks.Clear();
        string? lastSeries = null;
        foreach (var m in VisibleModels())
        {
            if (m.Series != lastSeries)
            {
                lastSeries = m.Series;
                ModelList.Children.Add(new Border { Height = 10 });
                ModelList.Children.Add(new TextBlock
                {
                    Text = m.Series,
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#FF70747F")),
                    Margin = new Avalonia.Thickness(6, 0, 0, 3),
                });
            }
            var cb = new CheckBox
            {
                Content = m.Name,
                IsChecked = m.Checked,
                FontSize = 12.5,
                Margin = new Avalonia.Thickness(8, 1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var model = m;
            cb.IsCheckedChanged += (_, _) =>
            {
                model.Checked = cb.IsChecked == true;
                SaveSelection();
                ReloadChart();
            };
            _modelChecks[m.Id] = cb;
            ModelList.Children.Add(cb);
        }
        UpdateSelectedCount();
    }

    private void RefreshCheckStates()
    {
        foreach (var (id, cb) in _modelChecks)
            cb.IsChecked = _models.First(m => m.Id == id).Checked;
        UpdateSelectedCount();
    }

    private void UpdateSelectedCount()
    {
        var n = _models.Count(m => m.Checked);
        SelectedCount.Text = $"{n}/{_models.Count} selected";
    }

    private void SaveSelection()
    {
        if (CpuMode)
            AppServices.Settings.ChartCpuModels = _models.Where(m => m.Checked).Select(m => m.Id).ToList();
        else
            AppServices.Settings.ChartModels = _models.Where(m => m.Checked).Select(m => m.Id).ToList();
        AppServices.Settings.Save();
        UpdateSelectedCount();
    }

    /// <summary>History query runs OFF the UI thread (v1.6 freeze fix); the newest
    /// request wins, stale results are dropped.</summary>
    private void ReloadChart()
    {
        var gen = ++_reloadGen;
        var checkedModels = _models.Where(m => m.Checked).Select(m => m.Id).ToList();
        var since = DateTime.UtcNow.AddDays(-_days);
        _ = LoadAsync();
        async System.Threading.Tasks.Task LoadAsync()
        {
            var history = await System.Threading.Tasks.Task.Run(
                () => AppServices.Database.History(checkedModels, since)).ConfigureAwait(true);
            if (gen != _reloadGen) return;
            _series.Clear();
            _legend.Clear();
            foreach (var id in checkedModels)
            {
                // v2.2 fix: CPU mode must resolve ids against the CPU catalog - the old
                // GPU-catalog lookup never matched, so the CPU price history chart
                // silently plotted nothing.
                string modelName;
                if (CpuMode)
                    modelName = Core.CpuCatalog.LoadDefault().Models.FirstOrDefault(m => m.Id == id)?.Name ?? "";
                else
                    modelName = AppServices.Catalog.Find(id)?.Name ?? "";
                if (modelName.Length == 0) continue;
                var pts = history.Where(p => p.ModelId == id).OrderBy(p => p.Ts).ToList();
                if (pts.Count == 0) continue;
                var colorIdx = _series.Count % PriceChart.Palette.Length;
                var brush = _palette[PriceChart.Palette[colorIdx]];
                var s = new ChartSeries { Name = modelName, Brush = brush };
                foreach (var p in pts) s.Points.Add((p.Ts.ToLocalTime(), p.AvgLow3));
                _series[id] = s;
                _legend.Add(new LegendItem
                {
                    Label = $"{modelName}  \u00B7  ${s.Latest:F2}",
                    Brush = brush,
                    TextBrush = new SolidColorBrush(Color.Parse("#FFC9CCD6")),
                    ModelId = id,
                });
            }
            Chart.SetSeries(_series.Values);
            Legend.ItemsSource = _legend;
            ChartInfoText.Text = _series.Count == 0
                ? "Nothing plotted - pick models on the left"
                : $"{_series.Count} model{(_series.Count == 1 ? "" : "s")} plotted";
        }
    }

    private void OnLegendClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LegendItem li } && _series.TryGetValue(li.ModelId, out var s))
        {
            s.Visible = !s.Visible;
            li.TextBrush = new SolidColorBrush(s.Visible ? Color.Parse("#FFC9CCD6") : Color.Parse("#FF4A4E58"));
            Chart.SeriesChanged();
            Legend.ItemsSource = null;
            Legend.ItemsSource = _legend;
        }
    }
}
