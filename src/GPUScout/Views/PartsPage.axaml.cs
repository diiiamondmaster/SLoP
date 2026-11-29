using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using GPUScout.Core;

namespace GPUScout.Views;

/// <summary>One row per tracked series (RAM speed / drive bucket) in the searchable list:
/// the LOWEST clean listing, like the GPU Deal List, plus the avg-low-3 for the chart.</summary>
public sealed class PartsRow
{
    public required PartSeries Series { get; init; }
    public required PricePoint? Point { get; init; }
    public required PricePoint? WeekAgo { get; init; }
    public required ListingSnapshotRow? Low1 { get; init; }

    public string Name => Series.Name;
    public string TypeCaption => Series.IsRam ? Series.TypeName : Series.TypeName;
    public bool IsRam => Series.Kind == PartKind.Ram;
    public double BestTotal => Point?.Low1Total ?? double.MaxValue;
    public string BestTotalText => Point == null ? "-" : $"${Point.Low1Total:F2}";
    public string ShipInlineText => Point == null ? "" : (Point.Low1Ship <= 0 ? "+free " : $"+${Point.Low1Ship:F2} ");

    /// <summary>Best listing's $/GB (internal), converted to $/TB for display.</summary>
    public double PerTb => (Point?.Low1PerGb ?? Low1?.PerGb ?? double.MaxValue) is { } v && v < double.MaxValue
        ? Core.PartsCatalog.PerTb(v) : double.MaxValue;
    public string PerTbText => PerTb is double.MaxValue ? "-" : $"${PerTb:N0}";

    /// <summary>Speed-weighted $/TB (RAM only; drives return the raw $/TB).</summary>
    public double AdjPerTb
    {
        get
        {
            if (PerTb is double.MaxValue) return double.MaxValue;
            if (!IsRam) return PerTb;
            var t = Core.PartsCatalog.RamType(Series.TypeId);
            if (t == null) return PerTb;
            var adjPerGb = Core.PartsCatalog.AdjustedPerGb(t, Series.SpeedMt, PerTb / 1000.0);
            return Core.PartsCatalog.PerTb(adjPerGb);
        }
    }
    public string AdjPerTbText => AdjPerTb is double.MaxValue ? "-" : $"${AdjPerTb:N0}";

    /// <summary>RAM: total kit capacity of the best listing (GB); drives: actual capacity.</summary>
    public double KitGb => Low1?.CapacityGb ?? (IsRam ? 0 : Series.CapacityGb);
    public string SticksText => !IsRam ? "-" : Low1?.Sticks is { } s ? (s == 1 ? "1" : $"{s}x") : "-";
    public string CapText => Low1?.CapacityGb is { } gb && gb > 0
        ? FormatCap(gb)
        : (IsRam ? "-" : FormatCap(Series.CapacityGb));

    private static string FormatCap(double gb) => gb >= 1000 ? $"{gb / 1000.0:0.#} TB" : $"{gb:0} GB";

    /// <summary>Trend average, shown in the same unit as the chart ($/TB for RAM, $ for drives).</summary>
    public double AvgLow3 => Point?.AvgLow3 ?? double.MaxValue;
    public string AvgText => Point == null
        ? "-"
        : IsRam ? $"${Core.PartsCatalog.PerTb(Point.AvgLow3):N0}" : $"${Point.AvgLow3:F2}";

    public double Change7d => Point != null && WeekAgo != null && WeekAgo.AvgLow3 > 0
        ? (Point.AvgLow3 / WeekAgo.AvgLow3 - 1) * 100 : double.NaN;
    public string Change7dText => double.IsNaN(Change7d) ? "-" : $"{Change7d:+0.0;-0.0}%";
    public IBrush ChangeBrush => double.IsNaN(Change7d) ? DimBrush
        : (Change7d <= 0 ? GoodBrush : BadBrush);

    public double AgeHours => Point == null ? 99999 : (DateTime.UtcNow - Point.Ts).TotalHours;
    public string LastText => Point == null ? "never" : MainWindow.TimeAgo(Point.Ts);
    public IBrush AgeBrush => Point == null || AgeHours > 26 ? WarnBrush : DimBrush;
    public double Listings => Point?.ListingsValid ?? 0;
    public string ListingsText => Point == null ? "0" : Point.ListingsValid.ToString();

    public string Url => Point?.Low1Url ?? "";

    private static readonly IBrush DimBrush = new SolidColorBrush(Color.Parse("#FFA3A7B3"));
    private static readonly IBrush GoodBrush = new SolidColorBrush(Color.Parse("#FF4ADE80"));
    private static readonly IBrush BadBrush = new SolidColorBrush(Color.Parse("#FFF87171"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#FFFBBF24"));
}

public sealed class PartListingDisplay
{
    public string RankText { get; set; } = "";
    public string Title { get; set; } = "";
    public string PriceText { get; set; } = "";
    public string ValueText { get; set; } = "";
    public string Url { get; set; } = "";
    public bool IsFlagged { get; set; }
    public string FlagText { get; set; } = "";
    public IBrush RankBrush => IsFlagged ? FlagBrushValue : DimBrushValue;
    private static readonly IBrush FlagBrushValue = new SolidColorBrush(Color.Parse("#FFFBBF24"));
    private static readonly IBrush DimBrushValue = new SolidColorBrush(Color.Parse("#FF70747F"));
}

/// <summary>RAM tracker and Drives tracker page: one control, configured per kind.
/// Chart = average of lowest 3 clean listings per series (RAM: $/TB, drives: $),
/// grid = the lowest clean listing per series, details = that series' cheapest listings.</summary>
public partial class PartsPage : UserControl
{
    private PartKind _kind = PartKind.Ram;
    private bool _ready;
    private List<PartsRow> _all = new();
    private List<PartsRow> _visible = new();
    private PartsRow? _selected;
    private readonly Dictionary<string, ChartSeries> _chartSeries = new();
    private readonly List<LegendItem> _legend = new();
    private readonly Dictionary<string, IBrush> _palette = new();
    private int _days = 30;

    public PartsPage()
    {
        InitializeComponent();
        ComboType.SelectionChanged += (_, _) => { RebuildSubFilter(); Rebuild(); };
        ComboSub.SelectionChanged += (_, _) => Rebuild();
        ComboKitCap.SelectionChanged += (_, _) => Rebuild();
        SearchBox.TextChanged += (_, _) => Rebuild();
        MaxPerTb.TextChanged += (_, _) => Rebuild();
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
        KitCapPanel.IsVisible = ram;
        Column("Adj $/TB").IsVisible = ram;
        Column("Sticks").IsVisible = ram;
        SearchBox.Watermark = ram ? "Search DDR4, 3200, Samsung..." : "Search NVMe, 1TB, Samsung...";
        ChartTitle.Text = ram
            ? "Trend price ($/TB)"
            : "Trend price ($ total)";

        ComboType.Items.Clear();
        foreach (var t in ram ? Core.PartsCatalog.RamTypes.Cast<object>() : Core.PartsCatalog.DriveTypes.Cast<object>())
            ComboType.Items.Add(new ComboBoxItem { Content = ram ? ((RamTypeDef)t).Name : ((DriveTypeDef)t).Name, Tag = ram ? ((RamTypeDef)t).Id : ((DriveTypeDef)t).Id });
        ComboType.SelectedIndex = ram ? Array.FindIndex(Core.PartsCatalog.RamTypes, t => t.Id == "ddr4")
                                      : Array.FindIndex(Core.PartsCatalog.DriveTypes, t => t.Id == "nvme4");
        Chk4Stick.IsChecked = AppServices.Settings.RamInclude4StickKits;
        _ready = true;
        RebuildSubFilter();
    }

    private string? SelectedTypeId => (ComboType.SelectedItem as ComboBoxItem)?.Tag?.ToString();
    private string? SelectedSub => (ComboSub.SelectedItem as ComboBoxItem)?.Content?.ToString();

    private DataGridColumn Column(string header) =>
        Grid.Columns.First(c => (c.Header is TextBlock tb ? tb.Text : c.Header as string) == header);

    private void RebuildSubFilter()
    {
        var id = SelectedTypeId;
        ComboSub.Items.Clear();
        ComboSub.Items.Add(new ComboBoxItem { Content = "All" });
        if (_kind == PartKind.Ram)
        {
            var t = Core.PartsCatalog.RamType(id ?? "");
            if (t != null)
                foreach (var s in t.Speeds)
                    ComboSub.Items.Add(new ComboBoxItem { Content = s.ToString() });
        }
        else
        {
            var t = Core.PartsCatalog.DriveType(id ?? "");
            if (t != null)
                foreach (var c in t.CapacityLabels)
                    ComboSub.Items.Add(new ComboBoxItem { Content = c });
        }
        ComboSub.SelectedIndex = 0;
    }

    private IEnumerable<PartSeries> SeriesOfKind => _kind == PartKind.Ram ? Core.PartsCatalog.RamSeries : Core.PartsCatalog.DriveSeries;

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

    /// <summary>One-line summary for the window subtitle.</summary>
    public string SummaryText()
    {
        var withData = _all.Count(r => r.Point != null);
        var kindName = _kind == PartKind.Ram ? "RAM series" : "drive buckets";
        return $"{_all.Count} {kindName} tracked | {withData} with data | value in $/TB" +
               (_kind == PartKind.Ram ? ", speed-weighted" : "");
    }

    private bool SeriesMatches(PartsRow r)
    {
        var s = r.Series;
        var typeId = SelectedTypeId;
        if (typeId == null || s.TypeId != typeId) return false;
        var sub = SelectedSub;
        if (!string.IsNullOrEmpty(sub) && sub != "All")
        {
            if (_kind == PartKind.Ram && s.SpeedMt.ToString() != sub) return false;
            if (_kind == PartKind.Drive && s.CapacityLabel != sub) return false;
        }
        // free-text search: series name or the best listing's title (brand, model...)
        var q = (SearchBox.Text ?? "").Trim().ToLowerInvariant();
        if (q.Length > 0)
        {
            var hay = (s.Name + " " + s.TypeName + " " + (r.Low1?.Title ?? "")).ToLowerInvariant();
            if (!hay.Contains(q)) return false;
        }
        // RAM kit-size filter: only rows whose best listing meets the minimum kit size
        if (_kind == PartKind.Ram && ComboKitCap.SelectedIndex > 0)
        {
            var minGb = ComboKitCap.SelectedIndex switch { 1 => 8, 2 => 16, 3 => 32, 4 => 64, 5 => 128, _ => 0 };
            if (r.Low1?.CapacityGb is not { } gb || gb < minGb) return false;
        }
        // max $/TB filter on the value metric (RAM: speed-weighted, drives: raw)
        var text = (MaxPerTb.Text ?? "").Trim().TrimStart('$');
        if (text.Length > 0 && double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var maxTb))
        {
            var v = r.IsRam ? r.AdjPerTb : r.PerTb;
            if (v > maxTb) return false;
        }
        return true;
    }

    private void Rebuild()
    {
        if (!_ready) return;
        var list = _all.Where(SeriesMatches).ToList();
        // Best value first: RAM by speed-weighted $/TB, drives by raw $/TB; unpriced rows last.
        list.Sort((a, b) =>
        {
            var av = a.IsRam ? a.AdjPerTb : a.PerTb;
            var bv = b.IsRam ? b.AdjPerTb : b.PerTb;
            return av.CompareTo(bv);
        });
        _visible = list;
        Grid.ItemsSource = list;
        UpdateSummary();
        if (_selected != null)
        {
            var again = list.FirstOrDefault(r => r.Series.Id == _selected.Series.Id);
            if (again != null) Grid.SelectedItem = again;
        }
        ReloadChart();
    }

    private void UpdateSummary()
    {
        CountText.Text = $"{_visible.Count} of {_all.Count} series";
        var priced = _visible.Where(r => r.PerTb < double.MaxValue).ToList();
        var best = priced.OrderBy(r => r.IsRam ? r.AdjPerTb : r.PerTb).FirstOrDefault();
        BestValueText.Text = best == null
            ? "no live listings match"
            : $"best value: {best.Series.Name} - {(best.IsRam ? $"${best.AdjPerTb:N0}/TB (adj)" : $"${best.PerTb:N0}/TB")}";
    }

    private void ReloadChart()
    {
        _chartSeries.Clear();
        _legend.Clear();
        var since = DateTime.UtcNow.AddDays(-_days);
        var visible = _visible.Select(r => r.Series.Id).ToList();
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
                // RAM history is stored as $/GB - chart shows $/TB (x1000). Drives: $ total.
                foreach (var p in pts)
                    cs.Points.Add((p.Ts.ToLocalTime(), _kind == PartKind.Ram ? Core.PartsCatalog.PerTb(p.AvgLow3) : p.AvgLow3));
                _chartSeries[id] = cs;
                _legend.Add(new LegendItem
                {
                    Label = _kind == PartKind.Ram
                        ? $"{s.Name}  \u00B7  ${cs.Latest:N0}/TB"
                        : $"{s.Name}  \u00B7  ${cs.Latest:F2}",
                    Brush = brush,
                    TextBrush = new SolidColorBrush(Color.Parse("#FFC9CCD6")),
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
            li.TextBrush = new SolidColorBrush(s.Visible ? Color.Parse("#FFC9CCD6") : Color.Parse("#FF4A4E58"));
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
                ? $"Best: {TruncTitle(point.Low1Title, 80)} | trend avg ${Core.PartsCatalog.PerTb(point.AvgLow3):N0}/TB | {point.ListingsValid} clean listings"
                : $"Best: {TruncTitle(point.Low1Title, 80)} | trend avg ${point.AvgLow3:F2} | {point.ListingsValid} clean listings";
        BtnOpenLowest.IsEnabled = point != null;
        RebuildListings(s.Id);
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
                var perTb = s.PerGb is { } v
                    ? (s.AdjPerGb is { } a && Math.Abs(a - v) > 0.0005
                        ? $"${Core.PartsCatalog.PerTb(v):N0}/TB (adj ${Core.PartsCatalog.PerTb(a):N0}/TB)"
                        : $"${Core.PartsCatalog.PerTb(v):N0}/TB")
                    : "";
                return new PartListingDisplay
                {
                    RankText = s.IsFlagged ? "\u26A0" : $"#{s.Rank}",
                    Title = s.Title + (cap.Length > 0 ? $"  [{cap}{sticks}]" : ""),
                    PriceText = s.Ship < 0
                        ? $"${s.Price:F2} + ?ship"
                        : $"${s.Price:F2} + {(s.Ship <= 0 ? "free" : $"${s.Ship:F2}")} = ${s.Total:F2}",
                    ValueText = perTb,
                    Url = s.Url,
                    IsFlagged = s.IsFlagged,
                    FlagText = s.IsFlagged ? "Review: " + s.Flag : "",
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
