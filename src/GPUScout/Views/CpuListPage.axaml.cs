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

public sealed class CpuRow
{
    public required CpuModel Model { get; init; }
    public required PricePoint? Point { get; init; }
    public required PricePoint? WeekAgo { get; init; }
    /// <summary>Cheapest clean LIVE snapshot (v1.9: like the GPU deal list).</summary>
    public ListingSnapshotRow? BestLive { get; set; }

    public string ModelName => Model.Name;
    public string Socket => Model.Socket;
    public string Brand => Model.Brand;

    public double BestTotal => BestLive?.Total
        ?? (Point != null && !Point.Low1IsLot ? Point.Low1Total : double.MaxValue);
    public string BestTotalText => BestLive is { } b ? $"${b.Total:F2}"
        : Point == null ? "-" : (Point.Low1IsLot ? "lot" : $"${Point.Low1Total:F2}");
    public string ShipInlineText => BestLive is { } s
        ? (s.Ship <= 0 ? "+free " : $"+${s.Ship:F2} ")
        : (Point == null || Point.Low1IsLot) ? "" : (Point.Low1Ship <= 0 ? "+free " : $"+${Point.Low1Ship:F2} ");

    /// <summary>Price-to-performance, multi-core: PassMark CPU Mark per dollar of trend avg.</summary>
    public double MultiPerDollar => Point != null && Point.AvgLow3 > 0 ? Model.PassmarkMulti / Point.AvgLow3 : double.MinValue;
    public string MultiPerDollarText => Point == null ? "-" : $"{MultiPerDollar:F1}";
    public IBrush MultiPerDollarBrush { get; set; } = Brushes.Transparent;

    /// <summary>Price-to-performance, single-core.</summary>
    public double SinglePerDollar => Point != null && Point.AvgLow3 > 0 ? Model.PassmarkSingle / Point.AvgLow3 : double.MinValue;
    public string SinglePerDollarText => Point == null ? "-" : $"{SinglePerDollar:F2}";
    public IBrush SinglePerDollarBrush { get; set; } = Brushes.Transparent;

    public int PassmarkMulti => Model.PassmarkMulti;
    public string MultiText => Model.PassmarkMulti.ToString("N0", CultureInfo.InvariantCulture);
    public int PassmarkSingle => Model.PassmarkSingle;
    public string SingleText => Model.PassmarkSingle.ToString("N0", CultureInfo.InvariantCulture);

    public double Change7d => (Point != null && WeekAgo != null && WeekAgo.AvgLow3 > 0)
        ? (Point.AvgLow3 / WeekAgo.AvgLow3 - 1) * 100 : double.NaN;
    public string Change7dText => double.IsNaN(Change7d) ? "-" : $"{Change7d:+0.0;-0.0}%";
    public IBrush ChangeBrush => double.IsNaN(Change7d) ? DimBrushValue : (Change7d <= 0 ? GoodBrushValue : BadBrushValue);

    public int Listings => Point?.ListingsValid ?? 0;
    public string ListingsText => Point == null ? "0" : Point.ListingsValid.ToString();
    public double AgeHours => Point == null ? 99999 : (DateTime.UtcNow - Point.Ts).TotalHours;
    public string LastText => Point == null ? "never" : MainWindow.TimeAgo(Point.Ts);
    public IBrush AgeBrush => Point == null || AgeHours > 26 ? WarnBrushValue : DimBrushValue;

    public string Url => BestLive?.Url ?? Point?.Low1Url ?? "";

    private static readonly IBrush DimBrushValue = new SolidColorBrush(Color.Parse("#FFA3A7B3"));
    private static readonly IBrush GoodBrushValue = new SolidColorBrush(Color.Parse("#FF4ADE80"));
    private static readonly IBrush BadBrushValue = new SolidColorBrush(Color.Parse("#FFF87171"));
    private static readonly IBrush WarnBrushValue = new SolidColorBrush(Color.Parse("#FFFBBF24"));
}

public partial class CpuListPage : UserControl
{

    /// <summary>Raised when an async RefreshData finishes rebinding the grid - the
    /// window re-reads the page subtitle then (row counts arrive AFTER the switch).</summary>
    public event Action? DataLoaded;
    private readonly IReadOnlyList<CpuModel> _catalog = Core.CpuCatalog.LoadDefault().Models;
    private List<CpuRow> _all = new();
    private List<CpuRow> _visible = new();
    private CpuRow? _selected;
    private int _refreshGen;

    /// <summary>Visible/total/priced row counts - feeds the --shots page report (v2.0.1).</summary>
    public (int visible, int all, int priced) RowCounts =>
        (_visible.Count, _all.Count, _all.Count(r => r.Point != null));

    private readonly Avalonia.Threading.DispatcherTimer _searchDebounce =
        new() { Interval = TimeSpan.FromMilliseconds(240), IsEnabled = false };

    public CpuListPage()
    {
        InitializeComponent();
        Grid.SelectionChanged += OnSelectionChanged;
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); Rebuild(); };

        ComboSocket.Items.Clear();
        ComboSocket.Items.Add(new ComboBoxItem { Content = "All sockets" });
        foreach (var s in _catalog.Select(m => m.Socket).Distinct().OrderBy(s => s, StringComparer.Ordinal))
            ComboSocket.Items.Add(new ComboBoxItem { Content = s });
        ComboSocket.SelectedIndex = 0;

        foreach (var name in new[] { nameof(MinMulti), nameof(MinSingle), nameof(MaxPrice), nameof(SearchBox) })
        {
            var tb = this.GetControl<TextBox>(name);
            tb.TextChanged += (_, _) => _searchDebounce.Start();
        }
        ComboSocket.SelectionChanged += (_, _) => Rebuild();
        ComboBrand.SelectionChanged += (_, _) => Rebuild();
        ChkLiveOnly.IsCheckedChanged += (_, _) => Rebuild();
        FilterReset.Click += (_, _) =>
        {
            SearchBox.Text = "";
            ComboSocket.SelectedIndex = 0;
            ComboBrand.SelectedIndex = 0;
            MinMulti.Text = MinSingle.Text = MaxPrice.Text = "";
            ChkLiveOnly.IsChecked = false;
            Rebuild();
        };
        ChkShowFlagged.IsCheckedChanged += (_, _) =>
        {
            if (_selected != null) RebuildListings(_selected.Model.Id);
        };
        BtnOpenLowest.Click += (_, _) => OpenSelected();
        BtnCopyLink.Click += async (_, _) =>
        {
            if (_selected?.Url is { Length: > 0 } url)
                await TopLevel.GetTopLevel(this)!.Clipboard!.SetTextAsync(url);
        };
    }

    /// <summary>One-line summary for the window subtitle.</summary>
    public string SummaryText()
    {
        var withListing = _all.Count(r => r.Point != null);
        return $"{_all.Count} CPUs across {_catalog.Select(m => m.Socket).Distinct().Count()} sockets | {withListing} with a live listing | sorted by multi-core pts/$";
    }

    /// <summary>Loads rows OFF the UI thread (v1.9: mirrors the GPU deal list).</summary>
    public void RefreshData()
    {
        var ids = _catalog.Select(m => m.Id).ToList();
        var gen = ++_refreshGen;
        _ = LoadAsync();
        async Task LoadAsync()
        {
            var rows = await Task.Run(() =>
            {
                var byModel = AppServices.Database.LatestPoints()
                    .Where(p => ids.Contains(p.ModelId))
                    .ToDictionary(p => p.ModelId, p => p);
                var weekAgo = AppServices.Database.PointsAtOrBefore(ids, DateTime.UtcNow.AddDays(-7));
                var snaps = AppServices.Database.LatestSnapshotsBatch(ids, 10);
                var soon = DateTime.UtcNow.AddMinutes(5);
                return _catalog.Select(m =>
                {
                    var r = new CpuRow
                    {
                        Model = m,
                        Point = byModel.TryGetValue(m.Id, out var p) ? p : null,
                        WeekAgo = weekAgo.TryGetValue(m.Id, out var w) ? w : null,
                    };
                    r.BestLive = snaps.TryGetValue(m.Id, out var list)
                        ? list.Where(s => !s.IsFlagged && s.LotCount <= 1 && IsLive(s, soon)).OrderBy(s => s.Total).FirstOrDefault()
                        : null;
                    return r;
                }).ToList();
            }).ConfigureAwait(true);
            if (gen != _refreshGen) return;
            _all = rows;
            Rebuild();
            DataLoaded?.Invoke();
        }
    }

    /// <summary>True when the snapshot's listing has not ended.</summary>
    private static bool IsLive(ListingSnapshotRow s, DateTime? now = null) =>
        !DateTime.TryParse(s.EndTime, null, System.Globalization.DateTimeStyles.RoundtripKind, out var end) ||
        end > (now ?? DateTime.UtcNow.AddMinutes(5));

    private static double? ParseNum(TextBox tb)
    {
        var t = tb.Text?.Trim().TrimStart('$');
        if (string.IsNullOrEmpty(t)) return null;
        return double.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private void Rebuild()
    {
        var search = (SearchBox.Text ?? "").Trim().ToLowerInvariant();
        var socket = (ComboSocket.SelectedItem as ComboBoxItem)?.Content?.ToString();
        var brand = ComboBrand.SelectedIndex switch { 1 => "Intel", 2 => "AMD", _ => null };
        var minMulti = ParseNum(MinMulti);
        var minSingle = ParseNum(MinSingle);
        var maxPrice = ParseNum(MaxPrice);
        bool liveOnly = ChkLiveOnly.IsChecked == true;

        IEnumerable<CpuRow> rows = _all;
        if (!string.IsNullOrEmpty(socket) && socket != "All sockets") rows = rows.Where(r => r.Socket == socket);
        if (brand != null) rows = rows.Where(r => r.Brand == brand);
        if (search.Length > 0) rows = rows.Where(r => r.ModelName.ToLowerInvariant().Contains(search));
        if (minMulti is { } mm) rows = rows.Where(r => r.Model.PassmarkMulti >= mm);
        if (minSingle is { } ms) rows = rows.Where(r => r.Model.PassmarkSingle >= ms);
        if (maxPrice is { } mp) rows = rows.Where(r => r.BestTotal <= mp);
        if (liveOnly) rows = rows.Where(r => r.Point != null);

        // Default order: price-to-performance (multi-core), like the GPU list's score/$.
        var list = rows.OrderByDescending(r => r.MultiPerDollar).ToList();

        // Color both perf columns: best = green, worst = amber.
        var priced = list.Where(r => r.Point != null).OrderByDescending(r => r.MultiPerDollar).ToList();
        if (priced.Count > 0)
        {
            foreach (var r in list)
            {
                var idx = priced.IndexOf(r);
                if (idx < 0) { r.MultiPerDollarBrush = DimTextBrush; r.SinglePerDollarBrush = DimTextBrush; continue; }
                var frac = (double)idx / Math.Max(1, priced.Count - 1);
                r.MultiPerDollarBrush = frac < 0.25 ? GoodBrush : frac > 0.75 ? WarnBrush : TextBrush;
                r.SinglePerDollarBrush = r.MultiPerDollarBrush;
            }
        }

        _visible = list;
        Grid.ItemsSource = list;
        CountText.Text = $"{_visible.Count} of {_all.Count} CPUs";
        var best = _visible.Where(r => r.Point != null).OrderByDescending(r => r.MultiPerDollar).FirstOrDefault();
        BestValueText.Text = best == null
            ? "no live listings match"
            : $"best value: {best.ModelName} - {best.MultiPerDollar:F1} multi pts/$";
        if (_selected != null)
        {
            var again = list.FirstOrDefault(r => r.Model.Id == _selected.Model.Id);
            if (again != null) Grid.SelectedItem = again;
        }
    }

    private static readonly IBrush GoodBrush = new SolidColorBrush(Color.Parse("#FF4ADE80"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#FFFBBF24"));
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#FFEDEEF2"));
    private static readonly IBrush DimTextBrush = new SolidColorBrush(Color.Parse("#FFA3A7B3"));

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Grid.SelectedItem is CpuRow row)
        {
            _selected = row;
            LoadDetails(row);
        }
    }

    private void LoadDetails(CpuRow row)
    {
        var m = row.Model;
        _selected = row;
        DetailsName.Text = m.Name;
        DetailsSpecs.Text =
            $"{m.Brand} | {m.Socket} | PassMark {m.PassmarkMulti:N0} (multi) / {m.PassmarkSingle:N0} (single) | " +
            $"trend ${row.Point?.AvgLow3 ?? 0:F0} = {m.MultiPerDollar(row.Point?.AvgLow3 ?? 0):F1} multi pts/$, " +
            $"{m.SinglePerDollar(row.Point?.AvgLow3 ?? 0):F2} single pts/$";
        BtnOpenLowest.IsEnabled = row.BestLive != null || row.Point != null;
        BtnCopyLink.IsEnabled = BtnOpenLowest.IsEnabled;
        RebuildListings(m.Id);
    }

    private void RebuildListings(string modelId)
    {
        // Live listings only: ended items are hidden until the next scan refreshes them.
        var snaps = AppServices.Database.LatestSnapshots(modelId, 10)
            .Where(s => IsLive(s))
            .ToList();
        bool showFlagged = ChkShowFlagged.IsChecked == true;
        ListingsList.ItemsSource = snaps
            .Where(s => showFlagged || !s.IsFlagged)
            .Select(s => new ListingDisplay
            {
                RankText = s.IsFlagged ? "\u26A0" : $"#{s.Rank}",
                Title = s.Title + (s.LotCount > 1 ? $"  [{s.LotCount}x lot]" : ""),
                PriceText = s.Ship < 0
                    ? $"${s.Price:F2} + ?ship"
                    : $"${s.Price:F2} + {(s.Ship <= 0 ? "free" : $"${s.Ship:F2}")} = ${s.Total:F2}",
                Url = s.Url,
                IsFlagged = s.IsFlagged,
                Flag = s.Flag,
                FeedbackText = string.IsNullOrEmpty(s.Seller) ? "" : $"{s.Seller}",
                Snapshot = s,
            }).ToList();
    }

    private void OpenSelected()
    {
        if (_selected?.Url is { Length: > 0 } url) MainWindow.OpenUrl(url);
    }

    private void OnOpenListing(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ListingDisplay ld } && !string.IsNullOrEmpty(ld.Url))
            MainWindow.OpenUrl(ld.Url);
    }

    private void OnGridDoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e) => OpenSelected();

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

    /// <summary>v2.3: manually kick one listing - gone from the list, the calculations
    /// and future scans, recorded in kicked.db for offline analysis.</summary>
    private void OnKickListing(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ListingDisplay { Snapshot: { } snap } })
        {
            ListingKick.Kick(snap, "CPU", _selected?.Model.Id ?? "", _selected?.Model.Name ?? "");
            RefreshData();
            if (_selected != null) RebuildListings(_selected.Model.Id);
        }
    }
}
