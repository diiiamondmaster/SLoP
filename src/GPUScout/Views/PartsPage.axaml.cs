using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using GPUScout.Core;

namespace GPUScout.Views;

/// <summary>One row per tracked series (RAM speed / drive bucket) in the mega list:
/// the LOWEST clean listing, like the GPU Deal List, plus the avg-low-3 for the chart.</summary>
public sealed class PartsRow
{
    public required PartSeries Series { get; init; }
    public required PricePoint? Point { get; init; }
    public required PricePoint? WeekAgo { get; init; }
    public required ListingSnapshotRow? Low1 { get; init; }

    public string Name => Series.Name;
    public bool IsRam => Series.Kind == PartKind.Ram;
    public double BestTotal => Point?.Low1Total ?? double.MaxValue;
    public string BestTotalText => Point == null ? "-" : $"${Point.Low1Total:F2}";
    public string ShipInlineText => Point == null ? "" : (Point.Low1Ship <= 0 ? "  +free" : $"  +${Point.Low1Ship:F2}");

    public double PerGb => Point?.Low1PerGb ?? Low1?.PerGb ?? double.MaxValue;
    public string PerGbText => PerGb is double.MaxValue ? "-" : (IsRam ? $"${PerGb:F2}" : $"${PerGb:F3}");

    public double AdjPerGb
    {
        get
        {
            if (PerGb is double.MaxValue) return double.MaxValue;
            if (!IsRam) return PerGb;
            var t = PartsCatalog.RamType(Series.TypeId);
            return t == null ? PerGb : PartsCatalog.AdjustedPerGb(t, Series.SpeedMt, PerGb);
        }
    }
    public string AdjPerGbText => AdjPerGb is double.MaxValue ? "-" : $"${AdjPerGb:F2}";

    public string SticksText => !IsRam ? "-" : Low1?.Sticks is { } s ? (s == 1 ? "1" : $"{s}x") : "-";
    public string CapText => Low1?.CapacityGb is { } gb ? (gb >= 1000 ? $"{gb / 1000.0:0.#}TB" : $"{gb:0}GB") : (IsRam ? "-" : Series.CapacityLabel);

    public double AvgLow3 => Point?.AvgLow3 ?? double.MaxValue;
    public string AvgText => Point == null
        ? "-"
        : IsRam ? $"${Point.AvgLow3:F2}/GB" : $"${Point.AvgLow3:F2}";

    public double Change7d => Point != null && WeekAgo != null && WeekAgo.AvgLow3 > 0
        ? (Point.AvgLow3 / WeekAgo.AvgLow3 - 1) * 100 : double.NaN;
    public string Change7dText => double.IsNaN(Change7d) ? "-" : $"{Change7d:+0.0;-0.0}%";

    public double AgeHours => Point == null ? 99999 : (DateTime.UtcNow - Point.Ts).TotalHours;
    public string LastText => Point == null ? "never" : MainWindow.TimeAgo(Point.Ts);
    public string ListingsText => Point == null ? "0" : Point.ListingsValid.ToString();

    public string Url => Point?.Low1Url ?? "";
}

public sealed class PartListingDisplay
{
    public string RankText { get; set; } = "";
    public string Title { get; set; } = "";
    public string PriceText { get; set; } = "";
    public string ValueText { get; set; } = "";
    public string Url { get; set; } = "";
    public bool IsFlagged { get; set; }
    public string Flag => "";
    public string FlagText { get; set; } = "";
    public IBrush RankBrush => IsFlagged ? FlagBrushValue : DimBrushValue;
    private static readonly IBrush FlagBrushValue = new SolidColorBrush(Color.Parse("#FFFFB454"));
    private static readonly IBrush DimBrushValue = new SolidColorBrush(Color.Parse("#FF9A9AA6"));
}

/// <summary>RAM tracker and Drives tracker page: one control, configured per kind.
/// Chart = average of lowest 3 clean listings per series (RAM: $/GB, drives: $),
/// grid = the lowest clean listing per series, details = that series' cheapest listings.</summary>
public partial class PartsPage : UserControl
{
    private PartKind _kind = PartKind.Ram;
    private bool _ready;
    private List<PartsRow> _all = new();
    private PartsRow? _selected;
    private readonly Dictionary<string, ChartSeries> _chartSeries = new();
    private readonly List<LegendItem> _legend = new();
    private readonly Dictionary<string, IBrush> _palette = new();

    public PartsPage()
    {
        InitializeComponent();
        ComboType.SelectionChanged += (_, _) => { RebuildSubFilter(); Rebuild(); };
        ComboSub.SelectionChanged += (_, _) => Rebuild();
        RangeBox.SelectionChanged += (_, _) => ReloadChart();
        Chk4Stick.IsCheckedChanged += (_, _) =>
        {
            AppServices.Settings.RamInclude4StickKits = Chk4Stick.IsChecked == true;
            AppServices.Settings.Save();
        };
        ChkShowFlagged.IsCheckedChanged += (_, _) =>
        {
            if (_selected != null) RebuildListings(_selected.Series.Id);
        };
        BtnResetZoom.Click += (_, _) => Chart.ResetView();
        BtnOpenLowest.Click += (_, _) => OpenSelected();
        Grid.SelectionChanged += OnSelectionChanged;
        foreach (var c in PriceChart.Palette)
            _palette[c] = new SolidColorBrush(Color.Parse(c));
    }

    /// <summary>Configures the page for RAM or drives; call once before showing.</summary>
    public void Init(PartKind kind)
    {
        _kind = kind;
        var ram = kind == PartKind.Ram;
        TypeLabel.Text = ram ? "RAM type" : "Category";
        SubLabel.Text = ram ? "Speed" : "Capacity";
        Chk4Stick.IsVisible = ram;
        SetColumnVisible("Sticks", ram);
        SetColumnVisible("Adj $/GB", ram);
        ValueHint.Text = ram
            ? "Value = $/GB, speed-weighted (DDR3 +2.5% / DDR4 +5% / DDR5 +7.5%)"
            : "Value = $/GB within each capacity bucket";
        ChartTitle.Text = ram
            ? "RAM price history - average of lowest 3 clean listings, $/GB (price + shipping)"
            : "Drive price history - average of lowest 3 clean listings, $ total (price + shipping)";

        ComboType.Items.Clear();
        foreach (var t in ram ? PartsCatalog.RamTypes.Cast<object>() : PartsCatalog.DriveTypes.Cast<object>())
            ComboType.Items.Add(new ComboBoxItem { Content = ram ? ((RamTypeDef)t).Name : ((DriveTypeDef)t).Name, Tag = ram ? ((RamTypeDef)t).Id : ((DriveTypeDef)t).Id });
        ComboType.SelectedIndex = ram ? Array.FindIndex(PartsCatalog.RamTypes, t => t.Id == "ddr4")
                                      : Array.FindIndex(PartsCatalog.DriveTypes, t => t.Id == "nvme4");
        Chk4Stick.IsChecked = AppServices.Settings.RamInclude4StickKits;
        _ready = true;
        RebuildSubFilter();
    }

    private string? SelectedTypeId => (ComboType.SelectedItem as ComboBoxItem)?.Tag?.ToString();
    private string? SelectedSub => (ComboSub.SelectedItem as ComboBoxItem)?.Content?.ToString();

    private void SetColumnVisible(string header, bool visible)
    {
        var col = Grid.Columns.OfType<DataGridTextColumn>().FirstOrDefault(c => c.Header as string == header);
        if (col != null) col.IsVisible = visible;
    }

    private void RebuildSubFilter()
    {
        var id = SelectedTypeId;
        ComboSub.Items.Clear();
        ComboSub.Items.Add(new ComboBoxItem { Content = "All" });
        if (_kind == PartKind.Ram)
        {
            var t = PartsCatalog.RamType(id ?? "");
            if (t != null)
                foreach (var s in t.Speeds)
                    ComboSub.Items.Add(new ComboBoxItem { Content = s.ToString() });
        }
        else
        {
            var t = PartsCatalog.DriveType(id ?? "");
            if (t != null)
                foreach (var c in t.CapacityLabels)
                    ComboSub.Items.Add(new ComboBoxItem { Content = c });
        }
        ComboSub.SelectedIndex = 0;
    }

    private IEnumerable<PartSeries> SeriesOfKind => _kind == PartKind.Ram ? PartsCatalog.RamSeries : PartsCatalog.DriveSeries;

    public void RefreshData()
    {
        if (!_ready) return;
        var seriesIds = SeriesOfKind.Select(s => s.Id).ToList();
        var points = AppServices.Database.LatestPoints();
        var byId = points.Where(p => seriesIds.Contains(p.ModelId)).ToDictionary(p => p.ModelId, p => p);
        var weekAgo = AppServices.Database.PointsAtOrBefore(seriesIds, DateTime.UtcNow.AddDays(-7));
        _all = SeriesOfKind
            .Select(s => new PartsRow
            {
                Series = s,
                Point = byId.TryGetValue(s.Id, out var p) ? p : null,
                WeekAgo = weekAgo.TryGetValue(s.Id, out var w) ? w : null,
                Low1 = AppServices.Database.LatestSnapshots(s.Id, 1).FirstOrDefault(),
            })
            .ToList();
        Rebuild();
    }

    private bool SeriesMatches(PartSeries s)
    {
        var typeId = SelectedTypeId;
        if (typeId == null || s.TypeId != typeId) return false;
        var sub = SelectedSub;
        if (string.IsNullOrEmpty(sub) || sub == "All") return true;
        return _kind == PartKind.Ram ? s.SpeedMt.ToString() == sub : s.CapacityLabel == sub;
    }

    private void Rebuild()
    {
        if (!_ready) return;
        var list = _all.Where(r => SeriesMatches(r.Series)).ToList();
        // Best value first: RAM by speed-weighted $/GB, drives by lowest total.
        list.Sort((a, b) => a.IsRam ? a.AdjPerGb.CompareTo(b.AdjPerGb) : a.BestTotal.CompareTo(b.BestTotal));
        Grid.ItemsSource = list;
        if (_selected != null)
        {
            var again = list.FirstOrDefault(r => r.Series.Id == _selected.Series.Id);
            if (again != null) Grid.SelectedItem = again;
        }
        ReloadChart();
    }

    private void ReloadChart()
    {
        _chartSeries.Clear();
        _legend.Clear();
        var days = RangeBox.SelectedIndex switch { 0 => 7, 2 => 90, 3 => 3650, _ => 30 };
        var since = DateTime.UtcNow.AddDays(-days);
        var visible = _all.Where(r => SeriesMatches(r.Series)).Select(r => r.Series.Id).ToList();
        if (visible.Count > 0)
        {
            var history = AppServices.Database.History(visible, since);
            foreach (var id in visible)
            {
                var s = SeriesOfKind.FirstOrDefault(x => x.Id == id);
                if (s == null) continue;
                var pts = history.Where(p => p.ModelId == id).OrderBy(p => p.Ts).ToList();
                if (pts.Count == 0) continue;
                var brush = _palette[PriceChart.Palette[_chartSeries.Count % PriceChart.Palette.Length]];
                var cs = new ChartSeries { Name = s.Name, Brush = brush };
                foreach (var p in pts) cs.Points.Add((p.Ts.ToLocalTime(), p.AvgLow3));
                _chartSeries[id] = cs;
                _legend.Add(new LegendItem
                {
                    Label = _kind == PartKind.Ram ? $"{s.Name}  \u00B7  ${cs.Latest:F2}/GB" : $"{s.Name}  \u00B7  ${cs.Latest:F2}",
                    Brush = brush,
                    TextBrush = new SolidColorBrush(Color.Parse("#FFC9C9D2")),
                    ModelId = id,
                });
            }
        }
        Chart.SetSeries(_chartSeries.Values);
        Legend.ItemsSource = _legend;
    }

    private void OnLegendClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LegendItem li } && _chartSeries.TryGetValue(li.ModelId, out var s))
        {
            s.Visible = !s.Visible;
            li.TextBrush = new SolidColorBrush(s.Visible ? Color.Parse("#FFC9C9D2") : Color.Parse("#FF5B5B66"));
            Chart.SeriesChanged();
            Legend.ItemsSource = null;
            Legend.ItemsSource = _legend;
        }
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Grid.SelectedItem is PartsRow row)
        {
            _selected = row;
            LoadDetails(row);
        }
    }

    private void LoadDetails(PartsRow row)
    {
        var s = row.Series;
        _selected = row;
        DetailsName.Text = s.Name;
        var point = row.Point;
        DetailsSpecs.Text = point == null
            ? "No clean listing in the last scan - check flagged entries."
            : _kind == PartKind.Ram
                ? $"Best: {TruncTitle(point.Low1Title, 90)} | avg(lowest 3) ${point.AvgLow3:F2}/GB | {point.ListingsValid} clean listings"
                : $"Best: {TruncTitle(point.Low1Title, 90)} | avg(lowest 3) ${point.AvgLow3:F2} | {point.ListingsValid} clean listings";
        BtnOpenLowest.IsEnabled = point != null;
        RebuildListings(s.Id);
        var flagged = _currentListings.Count(x => x.IsFlagged);
        DetailsHint.Text = point == null
            ? "Nothing recorded yet - run a scan."
            : flagged > 0 ? $"{flagged} flagged listing(s) - amber, excluded from averages." : "";
    }

    private static string TruncTitle(string t, int max) => t.Length <= max ? t : t[..(max - 1)] + "...";

    private List<ListingSnapshotRow> _currentListings = new();

    private void RebuildListings(string seriesId)
    {
        var snaps = AppServices.Database.LatestSnapshots(seriesId, 10);
        bool showFlagged = ChkShowFlagged.IsChecked == true;
        _currentListings = snaps;
        ListingsList.ItemsSource = snaps
            .Where(s => showFlagged || !s.IsFlagged)
            .Select(s =>
            {
                var cap = s.CapacityGb is { } gb ? (gb >= 1000 ? $"{gb / 1000.0:0.#}TB" : $"{gb:0}GB") : "";
                var sticks = s.Sticks is { } n && n > 1 ? $" {n}x sticks" : (s.Sticks == 1 ? " 1 stick" : "");
                var perGb = s.PerGb is { } v
                    ? (s.AdjPerGb is { } a && Math.Abs(a - v) > 0.005 ? $"${v:F2}/GB (adj ${a:F2}/GB)" : $"${v:F2}/GB")
                    : "";
                return new PartListingDisplay
                {
                    RankText = s.IsFlagged ? "\u26A0" : $"#{s.Rank}",
                    Title = s.Title + (cap.Length > 0 ? $"  [{cap}{sticks}]" : ""),
                    PriceText = s.Ship < 0
                        ? $"${s.Price:F2} + ?ship"
                        : $"${s.Price:F2} + {(s.Ship <= 0 ? "free" : $"${s.Ship:F2}")} = ${s.Total:F2}",
                    ValueText = perGb,
                    Url = s.Url,
                    IsFlagged = s.IsFlagged,
                    FlagText = s.IsFlagged ? "\u26A0 review: " + s.Flag : "",
                };
            }).ToList();
    }

    private void OpenSelected()
    {
        if (_selected?.Url is { Length: > 0 } url) MainWindow.OpenUrl(url);
    }

    private void OnOpenListing(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PartListingDisplay ld } && !string.IsNullOrEmpty(ld.Url))
            MainWindow.OpenUrl(ld.Url);
    }

    private void OnGridDoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e) => OpenSelected();

    /// <summary>For the screenshot automation: selects the first row.</summary>
    public void SelectFirstRow()
    {
        Rebuild();
        if (Grid.ItemsSource is System.Collections.IEnumerable en)
        {
            foreach (var item in en)
            {
                Grid.SelectedItem = item;
                break;
            }
        }
    }
}
