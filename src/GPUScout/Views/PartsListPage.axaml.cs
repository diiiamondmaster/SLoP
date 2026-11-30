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

/// <summary>One row per tracked series (RAM capacity / drive bucket) in the mega list.
/// Shows the LOWEST clean LIVE listing only - the best-of-3 average lives on the price
/// history pages. For RAM the best listing is recomputed against the max-sticks and
/// speed filters, so a 2-slot buyer sees the best 1-2 stick kit, not the cheapest
/// 4-stick monster (v1.7).</summary>
public sealed class PartsRow
{
    public required PartSeries Series { get; init; }
    public required PricePoint? Point { get; init; }
    public required PricePoint? WeekAgo { get; init; }
    /// <summary>Clean snapshots of the last scan (rank order), used to pick the best
    /// listing that matches the stick/speed filters.</summary>
    public required List<ListingSnapshotRow> Snapshots { get; init; }
    /// <summary>The snapshot currently displayed after the filters (null = none match).</summary>
    public ListingSnapshotRow? Best { get; set; }

    public string Name => Series.Name;
    public string TypeCaption => Series.TypeName;
    public bool IsRam => Series.Kind == PartKind.Ram;

    public double BestTotal => Best?.Total ?? (Point?.Low1Total ?? double.MaxValue);
    public string BestTotalText => Best switch
    {
        { } b => $"${b.Total:F2}",
        null => Point != null ? $"${Point.Low1Total:F2}*" : "-",
    };
    public string ShipInlineText => Best switch
    {
        { Ship: <= 0 } => "+free ",
        { Ship: > 0 and var s } => $"+${s:F2} ",
        _ => "",
    };

    /// <summary>Best listing's total capacity (RAM: kit total; drives: bucket).</summary>
    public double KitGb => Best?.CapacityGb ?? (IsRam ? 0 : Series.CapacityGb);
    public string SticksText => !IsRam ? "-" : Best?.Sticks is { } s ? (s == 1 ? "1" : $"{s}x") : "-";
    public string SpeedText => !IsRam ? "-" : Best?.SpeedMt is { } m and > 0 ? m.ToString() : "-";
    public string CapText => Best?.CapacityGb is { } gb and > 0
        ? FormatCap(gb)
        : (IsRam ? "-" : FormatCap(Series.CapacityGb));

    private static string FormatCap(double gb) => gb >= 1000 ? $"{gb / 1000.0:0.#} TB" : $"{gb:0} GB";

    /// <summary>Drives only: best listing's $/TB. RAM rows never surface this (v1.6+).</summary>
    public double PerTb => !IsRam && (Best?.PerGb ?? Point?.Low1PerGb) is { } v
        ? Core.PartsCatalog.PerTb(v) : double.MaxValue;
    public string PerTbText => PerTb is double.MaxValue ? "-" : $"${PerTb:N0}";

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

    public string Url => Best?.Url ?? Point?.Low1Url ?? "";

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
/// Chart duties live on <see cref="PartsHistoryPage"/> - this page is only the
/// searchable grid plus the listings drawer behind each best price.</summary>
public partial class PartsListPage : UserControl
{
    private PartKind _kind = PartKind.Ram;
    private bool _ready;
    private List<PartsRow> _all = new();
    private List<PartsRow> _visible = new();
    private PartsRow? _selected;
    private int _refreshGen;

    /// <summary>Visible/total/priced row counts - feeds the --shots page report so the
    /// UI read path is verifiable against a real database (v2.0.1).</summary>
    public (int visible, int all, int priced) RowCounts =>
        (_visible.Count, _all.Count, _all.Count(r => r.Point != null));

    private readonly Avalonia.Threading.DispatcherTimer _searchDebounce =
        new() { Interval = TimeSpan.FromMilliseconds(240), IsEnabled = false };

    public PartsListPage()
    {
        InitializeComponent();
        ComboType.SelectionChanged += (_, _) => { RebuildSubFilter(); Rebuild(); };
        ComboSub.SelectionChanged += (_, _) => Rebuild();
        ComboMaxSticks.SelectionChanged += (_, _) => Rebuild();
        MaxPerTb.TextChanged += (_, _) => { _searchDebounce.Start(); };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); Rebuild(); };
        SearchBox.TextChanged += (_, _) => { _searchDebounce.Start(); };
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

    /// <summary>Configures the page for RAM, drives or PSUs; call once before showing.</summary>
    public void Init(PartKind kind)
    {
        _kind = kind;
        var ram = kind == PartKind.Ram;
        var psu = kind == PartKind.Psu;
        var mobo = kind == PartKind.Motherboard;
        TypeLabel.Text = ram ? "RAM type" : psu ? "Form" : mobo ? "Category" : "Category";
        SubLabel.Text = ram ? "Speed" : psu ? "Wattage" : mobo ? "Form factor" : "Capacity";
        SticksPanel.IsVisible = ram;
        PerTbPanel.IsVisible = !ram && !psu && !mobo;
        Column("$/TB").IsVisible = !ram && !psu && !mobo;
        Column("Capacity").IsVisible = !psu && !mobo;
        Column("Sticks").IsVisible = ram;
        Column("Speed").IsVisible = ram;
        SearchBox.Watermark = ram ? "Search DDR4, 32GB, Samsung..."
            : psu ? "Search 650W, Corsair, EVGA..."
            : mobo ? "Search LGA 1700, Z690, ASUS..."
            : "Search NVMe, 1TB, Samsung...";

        ComboType.Items.Clear();
        if (kind == PartKind.Psu)
        {
            foreach (var t in Core.PartsCatalog.PsuTypes)
                ComboType.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
            ComboType.SelectedIndex = 0;
        }
        else if (kind == PartKind.Motherboard)
        {
            // v2.0.1 fix: motherboards used to fall into the drive branch here, so the
            // Category combo was filled with DRIVE families ("NVMe Gen4" selected) and
            // SeriesMatches filtered out every board series (their TypeId is
            // "motherboard") - the Board list came up empty even with scanned data.
            foreach (var t in Core.PartsCatalog.MoboTypes)
                ComboType.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
            ComboType.SelectedIndex = 0;
        }
        else
        {
            foreach (var t in ram ? Core.PartsCatalog.RamTypes.Cast<object>() : Core.PartsCatalog.DriveTypes.Cast<object>())
                ComboType.Items.Add(new ComboBoxItem { Content = ram ? ((RamTypeDef)t).Name : ((DriveTypeDef)t).Name, Tag = ram ? ((RamTypeDef)t).Id : ((DriveTypeDef)t).Id });
            ComboType.SelectedIndex = ram ? Array.FindIndex(Core.PartsCatalog.RamTypes, t => t.Id == "ddr4")
                                          : Array.FindIndex(Core.PartsCatalog.DriveTypes, t => t.Id == "nvme4");
        }
        _ready = true;
        RebuildSubFilter();
    }

    private string? SelectedTypeId => (ComboType.SelectedItem as ComboBoxItem)?.Tag?.ToString();
    private string? SelectedSub => (ComboSub.SelectedItem as ComboBoxItem)?.Content?.ToString();
    private int MaxSticks => ComboMaxSticks.SelectedIndex switch { 1 => 1, 2 => 2, 3 => 4, 4 => 8, _ => 0 };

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
        else if (_kind == PartKind.Psu)
        {
            var t = Core.PartsCatalog.PsuType(id ?? "");
            if (t != null)
                foreach (var w in t.Wattages)
                    ComboSub.Items.Add(new ComboBoxItem { Content = $"{w}W" });
        }
        else if (_kind == PartKind.Motherboard)
        {
            foreach (var f in new[] { "ATX", "mATX" })
                ComboSub.Items.Add(new ComboBoxItem { Content = f });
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

    private IEnumerable<PartSeries> SeriesOfKind => _kind switch
    {
        PartKind.Ram => Core.PartsCatalog.RamSeries,
        PartKind.Psu => Core.PartsCatalog.PsuSeries,
        PartKind.Motherboard => Core.PartsCatalog.MotherboardSeries,
        _ => Core.PartsCatalog.DriveSeries,
    };

    /// <summary>Loads rows OFF the UI thread: one batched snapshot query, one
    /// latest-points query, one week-ago query, then a single marshal back to the UI.</summary>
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
                var lowSnaps = AppServices.Database.LatestSnapshotsBatch(ids, 12);
                return SeriesOfKind.Select(s => new PartsRow
                {
                    Series = s,
                    Point = byId.TryGetValue(s.Id, out var p) ? p : null,
                    WeekAgo = weekAgo.TryGetValue(s.Id, out var w) ? w : null,
                    Snapshots = lowSnaps.TryGetValue(s.Id, out var list) ? list : new List<ListingSnapshotRow>(),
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
        var kindName = _kind switch
        {
            PartKind.Ram => "RAM series",
            PartKind.Psu => "PSU wattages",
            PartKind.Motherboard => "sockets",
            _ => "drive buckets",
        };
        return $"{_all.Count} {kindName} tracked | {withData} with a live listing";
    }

    /// <summary>Picks the best snapshot for a row against the RAM stick/speed filters
    /// (and the motherboard form-factor sub-filter - same idea, ITX/EATX later).</summary>
    private static ListingSnapshotRow? PickBest(PartsRow r, int maxSticks, int? speedMt, string? formFactor)
    {
        IEnumerable<ListingSnapshotRow> live = r.Snapshots.Where(s => !s.IsFlagged && IsLive(s));
        if (r.IsRam)
        {
            if (maxSticks > 0) live = live.Where(s => s.Sticks is null || s.Sticks <= maxSticks);
            if (speedMt is { } sm) live = live.Where(s => s.SpeedMt == sm);
        }
        else if (r.Series.Kind == PartKind.Motherboard && formFactor is { Length: > 0 } ff)
        {
            live = live.Where(s => s.FormFactor == ff);
        }
        return live.OrderBy(s => s.Total).FirstOrDefault()
               // no live listing: fall back to the cheapest clean snapshot at all
               ?? r.Snapshots.Where(s => !s.IsFlagged).OrderBy(s => s.Total).FirstOrDefault();
    }

    /// <summary>True when the snapshot's listing has not ended (Buy-It-Now listings
    /// roll their end date forward, so a past date means it is really gone).</summary>
    private static bool IsLive(ListingSnapshotRow s) =>
        !DateTime.TryParse(s.EndTime, null, System.Globalization.DateTimeStyles.RoundtripKind, out var end) ||
        end > DateTime.UtcNow.AddMinutes(5);

    private bool SeriesMatches(PartsRow r)
    {
        var s = r.Series;
        var typeId = SelectedTypeId;
        if (typeId == null || s.TypeId != typeId) return false;
        var sub = SelectedSub;
        // Drives/PSUs: the sub combo narrows the capacity/wattage buckets (the series
        // dimension). RAM: capacity is the series; the sub combo is the SPEED behind
        // it - the row stays visible and its best listing is recomputed instead.
        if (!string.IsNullOrEmpty(sub) && sub != "All" && _kind is PartKind.Drive or PartKind.Psu)
        {
            if (s.CapacityLabel != sub) return false;
        }
        // free-text search: series name or the best listing's title (brand, model...)
        var q = (SearchBox.Text ?? "").Trim().ToLowerInvariant();
        if (q.Length > 0)
        {
            var hay = (s.Name + " " + s.TypeName + " " + (r.Best?.Title ?? r.Point?.Low1Title ?? "")).ToLowerInvariant();
            if (!hay.Contains(q)) return false;
        }
        // drives only: max $/TB filter (RAM is not rated per TB - v1.6; PSUs too)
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
        int? speed = null;
        if (_kind == PartKind.Ram && int.TryParse(SelectedSub, out var sm) && SelectedSub != "All")
            speed = sm;
        string? form = _kind == PartKind.Motherboard && SelectedSub is "ATX" or "mATX" ? SelectedSub : null;
        foreach (var r in _all)
            r.Best = PickBest(r, MaxSticks, speed, form);

        var list = _all.Where(SeriesMatches).ToList();
        // Lowest price first: the list shows the lowest clean listing, so that is also
        // its default order; unpriced rows sink to the bottom.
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
        var best = _visible.Where(r => r.Best != null).OrderBy(r => r.BestTotal).FirstOrDefault();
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
        DetailsSpecs.Text = row.Best == null
            ? "No live clean listing in the last scan - check flagged entries or rescan."
            : $"Best: {TruncTitle(row.Best.Title, 80)} | {point?.ListingsValid ?? 0} clean listings";
        BtnOpenLowest.IsEnabled = row.Best != null;
        RebuildListings(s.Id);
    }

    private static string TruncTitle(string t, int max) => t.Length <= max ? t : t[..(max - 1)] + "...";

    private void RebuildListings(string seriesId)
    {
        // Live listings only: ended items are hidden until the next scan refreshes them.
        var snaps = AppServices.Database.LatestSnapshots(seriesId, 14)
            .Where(s => IsLive(s))
            .ToList();
        bool showFlagged = ChkShowFlagged.IsChecked == true;
        ListingsList.ItemsSource = snaps
            .Where(s => showFlagged || !s.IsFlagged)
            .Select(s =>
            {
                var cap = s.CapacityGb is { } gb ? (gb >= 1000 ? $"{gb / 1000.0:0.#}TB" : $"{gb:0}GB") : "";
                var sticks = _kind == PartKind.Ram && s.Sticks is { } n && n > 1 ? $" {n}x sticks" : (_kind == PartKind.Ram && s.Sticks == 1 ? " 1 stick" : "");
                var speed = _kind == PartKind.Ram && s.SpeedMt is { } m and > 0 ? $" {m}MT/s" : "";
                var form = _kind == PartKind.Motherboard && s.FormFactor is { Length: > 0 } f ? $" {f}" : "";
                var perTb = _kind == PartKind.Drive && s.PerGb is { } v
                    ? $"${Core.PartsCatalog.PerTb(v):N0}/TB"
                    : "";
                return new PartListingDisplay
                {
                    RankText = s.IsFlagged ? "\u26A0" : $"#{s.Rank}",
                    Title = s.Title + (cap.Length > 0 ? $"  [{cap}{sticks}{speed}{form}]" : ""),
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
