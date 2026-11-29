using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using GPUScout.Core;

namespace GPUScout.Views;

/// <summary>One row per tracked series (RAM speed / drive bucket) in the mega list.
/// Shows the LOWEST clean listing only - the best-of-3 average lives on the price
/// history pages (v1.6: it no longer gets a column here).</summary>
public sealed class PartsRow
{
    public required PartSeries Series { get; init; }
    public required PricePoint? Point { get; init; }
    public required PricePoint? WeekAgo { get; init; }
    public required ListingSnapshotRow? Low1 { get; init; }

    public string Name => Series.Name;
    public string TypeCaption => Series.TypeName;
    public bool IsRam => Series.Kind == PartKind.Ram;
    public double BestTotal => Point?.Low1Total ?? double.MaxValue;
    public string BestTotalText => Point == null ? "-" : $"${Point.Low1Total:F2}";
    public string ShipInlineText => Point == null ? "" : (Point.Low1Ship <= 0 ? "+free " : $"+${Point.Low1Ship:F2} ");

    /// <summary>Drives only: best listing's $/TB. RAM rows never surface this (v1.6).</summary>
    public double PerTb => !IsRam && (Point?.Low1PerGb ?? Low1?.PerGb) is { } v
        ? Core.PartsCatalog.PerTb(v) : double.MaxValue;
    public string PerTbText => PerTb is double.MaxValue ? "-" : $"${PerTb:N0}";

    /// <summary>RAM: total kit capacity of the best listing (GB); drives: bucket capacity.</summary>
    public double KitGb => Low1?.CapacityGb ?? (IsRam ? 0 : Series.CapacityGb);
    public string SticksText => !IsRam ? "-" : Low1?.Sticks is { } s ? (s == 1 ? "1" : $"{s}x") : "-";
    public string CapText => Low1?.CapacityGb is { } gb && gb > 0
        ? FormatCap(gb)
        : (IsRam ? "-" : FormatCap(Series.CapacityGb));

    private static string FormatCap(double gb) => gb >= 1000 ? $"{gb / 1000.0:0.#} TB" : $"{gb:0} GB";

    /// <summary>Trend change of the last 7 days, as a percentage of the best-of-3
    /// average (unit-agnostic: $/GB for RAM, $ for drives).</summary>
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

/// <summary>RAM list / Drive list: the clean filterable mega list for one part kind.
/// Chart duties moved to <see cref="PartsHistoryPage"/> (v1.6) - this page is only
/// the searchable grid plus the listings drawer behind each best price.</summary>
public partial class PartsListPage : UserControl
{
    private PartKind _kind = PartKind.Ram;
    private bool _ready;
    private List<PartsRow> _all = new();
    private List<PartsRow> _visible = new();
    private PartsRow? _selected;
    private int _refreshGen;

    private readonly Avalonia.Threading.DispatcherTimer _searchDebounce =
        new() { Interval = TimeSpan.FromMilliseconds(240), IsEnabled = false };

    public PartsListPage()
    {
        InitializeComponent();
        ComboType.SelectionChanged += (_, _) => { RebuildSubFilter(); Rebuild(); };
        ComboSub.SelectionChanged += (_, _) => Rebuild();
        ComboKitCap.SelectionChanged += (_, _) => Rebuild();
        MaxPerTb.TextChanged += (_, _) => { _searchDebounce.Start(); };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); Rebuild(); };
        SearchBox.TextChanged += (_, _) => { _searchDebounce.Start(); };
        Chk4Stick.IsCheckedChanged += (_, _) =>
        {
            AppServices.Settings.RamInclude4StickKits = Chk4Stick.IsChecked == true;
            AppServices.Settings.Save();
        };
        ChkShowFlagged.IsCheckedChanged += (_, _) =>
        {
            if (_selected != null) RebuildListings(_selected.Series.Id);
        };
        BtnOpenLowest.Click += (_, _) => OpenSelected();
        Grid.SelectionChanged += OnSelectionChanged;
        BtnToggleDetails.IsCheckedChanged += (_, _) =>
        {
            var hidden = BtnToggleDetails.IsChecked == true;
            ListingsScroll.IsVisible = !hidden;
            ChkShowFlagged.IsVisible = !hidden;
            BtnToggleDetails.Content = hidden ? "Show" : "Hide";
        };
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
        PerTbPanel.IsVisible = !ram;
        Column("$/TB").IsVisible = !ram;
        Column("Sticks").IsVisible = ram;
        Column("Kit size").IsVisible = ram;
        SearchBox.Watermark = ram ? "Search DDR4, 3200, Samsung..." : "Search NVMe, 1TB, Samsung...";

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

    private IEnumerable<PartSeries> SeriesOfKind =>
        _kind == PartKind.Ram ? Core.PartsCatalog.RamSeries : Core.PartsCatalog.DriveSeries;

    /// <summary>Loads rows OFF the UI thread (v1.6 freeze fix: this used to open a
    /// SQLite connection per series on the UI thread - 31+ round trips per refresh,
    /// repeated for every keystroke). One batched snapshot query, one latest-points
    /// query, one week-ago query, then a single marshal back to the UI.</summary>
    public void RefreshData()
    {
        if (!_ready) return;
        var ids = SeriesOfKind.Select(s => s.Id).ToList();
        var gen = ++_refreshGen;
        _ = LoadAsync();
        async Task LoadAsync()
        {
            var rows = await Task.Run(() =>
            {
                var byId = AppServices.Database.LatestPoints()
                    .Where(p => ids.Contains(p.ModelId))
                    .ToDictionary(p => p.ModelId, p => p);
                var weekAgo = AppServices.Database.PointsAtOrBefore(ids, DateTime.UtcNow.AddDays(-7));
                var lowSnaps = AppServices.Database.LatestSnapshotsBatch(ids, 1);
                return SeriesOfKind.Select(s => new PartsRow
                {
                    Series = s,
                    Point = byId.TryGetValue(s.Id, out var p) ? p : null,
                    WeekAgo = weekAgo.TryGetValue(s.Id, out var w) ? w : null,
                    Low1 = lowSnaps.TryGetValue(s.Id, out var list) ? list.FirstOrDefault() : null,
                }).ToList();
            }).ConfigureAwait(true);
            if (gen != _refreshGen) return;
            _all = rows;
            Rebuild();
        }
    }

    /// <summary>One-line summary for the window subtitle.</summary>
    public string SummaryText()
    {
        var withData = _all.Count(r => r.Point != null);
        var kindName = _kind == PartKind.Ram ? "RAM series" : "drive buckets";
        return $"{_all.Count} {kindName} tracked | {withData} with a live listing";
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
        // drives only: max $/TB filter (RAM is not rated per TB - v1.6)
        if (_kind == PartKind.Drive)
        {
            var text = (MaxPerTb.Text ?? "").Trim().TrimStart('$');
            if (text.Length > 0 && double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var maxTb))
            {
                if (r.PerTb > maxTb) return false;
            }
        }
        return true;
    }

    private void Rebuild()
    {
        if (!_ready) return;
        var list = _all.Where(SeriesMatches).ToList();
        // Lowest price first (v1.6): the list shows the lowest clean listing, so that
        // is also its default order; unpriced rows sink to the bottom.
        list.Sort((a, b) => a.BestTotal.CompareTo(b.BestTotal));
        _visible = list;
        Grid.ItemsSource = list;
        UpdateSummary();
        if (_selected != null)
        {
            var again = list.FirstOrDefault(r => r.Series.Id == _selected.Series.Id);
            if (again != null) Grid.SelectedItem = again;
        }
    }

    private void UpdateSummary()
    {
        CountText.Text = $"{_visible.Count} of {_all.Count} series";
        var best = _visible.Where(r => r.Point != null).OrderBy(r => r.BestTotal).FirstOrDefault();
        BestValueText.Text = best == null
            ? "no live listings match"
            : _kind == PartKind.Ram
                ? $"cheapest: {best.Series.Name} - ${best.BestTotal:F2}"
                : $"best value: {best.Series.Name} - ${best.PerTb:N0}/TB";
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
            : $"Best: {TruncTitle(point.Low1Title, 80)} | {point.ListingsValid} clean listings";
        BtnOpenLowest.IsEnabled = point != null;
        RebuildListings(s.Id);
    }

    private static string TruncTitle(string t, int max) => t.Length <= max ? t : t[..(max - 1)] + "...";

    private void RebuildListings(string seriesId)
    {
        var snaps = AppServices.Database.LatestSnapshots(seriesId, 10);
        bool showFlagged = ChkShowFlagged.IsChecked == true;
        ListingsList.ItemsSource = snaps
            .Where(s => showFlagged || !s.IsFlagged)
            .Select(s =>
            {
                var cap = s.CapacityGb is { } gb ? (gb >= 1000 ? $"{gb / 1000.0:0.#}TB" : $"{gb:0}GB") : "";
                var sticks = s.Sticks is { } n && n > 1 ? $" {n}x sticks" : (s.Sticks == 1 ? " 1 stick" : "");
                var perTb = _kind == PartKind.Drive && s.PerGb is { } v
                    ? $"${Core.PartsCatalog.PerTb(v):N0}/TB"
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
