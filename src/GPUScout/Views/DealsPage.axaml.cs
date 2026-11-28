using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using GPUScout.Core;

namespace GPUScout.Views;

public sealed class DealsRow
{
    public required GpuModel Model { get; init; }
    public required PricePoint? Point { get; init; }
    public required PricePoint? WeekAgo { get; init; }

    public string ModelName => Model.Name;
    public string Brand => Model.Brand;
    public double LowestTotal => Point?.Low1Total ?? double.MaxValue;
    public double AvgLow3 => Point?.AvgLow3 ?? double.MaxValue;
    public string LowestText => Point == null ? "-" : $"${Point.Low1Total:F2}";
    public string ShipInlineText => Point == null ? "" : (Point.Low1Ship <= 0 ? "  +free" : $"  +${Point.Low1Ship:F2}");
    public string PriceText => Point == null ? "-" : $"${Point.Low1Price:F2}";
    public string ShipText => Point == null ? "-" : (Point.Low1Ship <= 0 ? "Free" : $"${Point.Low1Ship:F2}");
    public string AvgText => Point == null ? "-" : $"${Point.AvgLow3:F2}";
    public double PerfValue => Point == null || Model.TimeSpyGraphics == 0 || Point.AvgLow3 <= 0 ? double.MinValue : Model.TimeSpyGraphics / Point.AvgLow3;
    public string PerfText => Point == null ? "-" : $"{PerfValue:F1} pts/$";
    public IBrush PerfBrush { get; set; } = Brushes.Transparent;
    public IBrush LowestBrush => Point == null ? DimBrushValue : AppGoodBrushValue;
    public int TimeSpy => Model.TimeSpyGraphics;
    public string TimeSpyText => Model.TimeSpyGraphics.ToString("N0", CultureInfo.InvariantCulture);
    public double VramGb => Model.VramGb;
    public string VramText => $"{Model.VramGb} GB {Model.VramType}";
    public double VramSpeed => Model.VramSpeedGbps;
    public string SpeedText => $"{Model.VramSpeedGbps:0.##} Gbps";
    public double Bandwidth => Model.BandwidthGBs;
    public string BwText => $"{Model.BandwidthGBs:0} GB/s";
    public double Tdp => Model.TdpW;
    public string TdpText => $"{Model.TdpW} W";
    public double Change7d => (Point != null && WeekAgo != null && WeekAgo.AvgLow3 > 0)
        ? (Point.AvgLow3 / WeekAgo.AvgLow3 - 1) * 100 : double.NaN;
    public string Change7dText => double.IsNaN(Change7d) ? "-" : $"{Change7d:+0.0;-0.0}%";
    public IBrush ChangeBrush => double.IsNaN(Change7d) ? DimBrushValue : (Change7d <= 0 ? AppGoodBrushValue : AppBadBrushValue);
    public int Listings => Point?.ListingsValid ?? 0;
    public string ListingsText => Point == null ? "0" : Point.ListingsValid.ToString();
    public double AgeHours => Point == null ? 99999 : (DateTime.UtcNow - Point.Ts).TotalHours;
    public string LastScanText => Point == null ? "never" : MainWindow.TimeAgo(Point.Ts);
    public IBrush AgeBrush => Point == null || AgeHours > 26 ? AppWarnBrushValue : DimBrushValue;

    public string Url => Point?.Low1Url ?? "";

    private static readonly IBrush DimBrushValue = new SolidColorBrush(Color.Parse("#FF9A9AA6"));
    private static readonly IBrush AppGoodBrushValue = new SolidColorBrush(Color.Parse("#FF3DDC84"));
    private static readonly IBrush AppBadBrushValue = new SolidColorBrush(Color.Parse("#FFFF5C5C"));
    private static readonly IBrush AppWarnBrushValue = new SolidColorBrush(Color.Parse("#FFFFB454"));
}

public sealed class ListingDisplay
{
    public string RankText { get; set; } = "";
    public string Title { get; set; } = "";
    public string PriceText { get; set; } = "";
    public string Url { get; set; } = "";
    public bool IsFlagged { get; set; }
    public string FlagText => IsFlagged ? "\u26A0 review: " + Flag : "";
    public string Flag { get; set; } = "";
    public string FeedbackText { get; set; } = "";
    public IBrush RankBrush => IsFlagged ? FlagBrushValue : WarnBrushValue;
    private static readonly IBrush FlagBrushValue = new SolidColorBrush(Color.Parse("#FFFFB454"));
    private static readonly IBrush WarnBrushValue = new SolidColorBrush(Color.Parse("#FF9A9AA6"));
}

public partial class DealsPage : UserControl
{
    private List<DealsRow> _all = new();
    private DealsRow? _selected;

    public DealsPage()
    {
        InitializeComponent();
        Grid.SelectionChanged += OnSelectionChanged;
        FilterReset.Click += (_, _) =>
        {
            FilterBrand.SelectedIndex = 0;
            FilterSearch.Text = "";
            FilterVramMin.Text = FilterVramMax.Text = "";
            FilterSpeedMin.Text = FilterBwMin.Text = "";
            FilterTsMin.Text = FilterTsMax.Text = "";
            FilterTdpMax.Text = FilterPriceMax.Text = FilterPerfMin.Text = "";
            FilterInStock.IsChecked = false;
            Rebuild();
        };
        FilterBrand.SelectionChanged += (_, _) => Rebuild();
        FilterSearch.TextChanged += (_, _) => Rebuild();
        foreach (var name in new[] { nameof(FilterVramMin), nameof(FilterVramMax), nameof(FilterSpeedMin),
                                     nameof(FilterBwMin), nameof(FilterTsMin), nameof(FilterTsMax),
                                     nameof(FilterTdpMax), nameof(FilterPriceMax), nameof(FilterPerfMin) })
        {
            var tb = this.GetControl<TextBox>(name);
            tb.TextChanged += (_, _) => Rebuild();
        }
        FilterInStock.IsCheckedChanged += (_, _) => Rebuild();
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
        BtnRefreshModel.Click += (_, _) =>
        {
            if (_selected == null) return;
            if (!AppServices.Scanner.RunIfIdle("manual (single model)", new[] { _selected.Model }))
                Log.Info("A scan is already running; single-model refresh skipped.");
        };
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

    public void RefreshData()
    {
        var points = AppServices.Database.LatestPoints();
        var byModel = points.ToDictionary(p => p.ModelId, p => p);
        var weekAgo = AppServices.Database.PointsAtOrBefore(AppServices.Catalog.Models.Select(m => m.Id), DateTime.UtcNow.AddDays(-7));
        _all = AppServices.Catalog.Models
            .Select(m => new DealsRow
            {
                Model = m,
                Point = byModel.TryGetValue(m.Id, out var p) ? p : null,
                WeekAgo = weekAgo.TryGetValue(m.Id, out var w) ? w : null,
            })
            .ToList();
        Rebuild();
    }

    private static double? ParseNum(TextBox tb)
    {
        var t = tb.Text?.Trim().TrimStart('$');
        if (string.IsNullOrEmpty(t)) return null;
        return double.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private void Rebuild()
    {
        var brand = (FilterBrand.SelectedItem as ComboBoxItem)?.Content?.ToString();
        var search = (FilterSearch.Text ?? "").Trim().ToLowerInvariant();
        var vramMin = ParseNum(FilterVramMin); var vramMax = ParseNum(FilterVramMax);
        var speedMin = ParseNum(FilterSpeedMin); var bwMin = ParseNum(FilterBwMin);
        var tsMin = ParseNum(FilterTsMin); var tsMax = ParseNum(FilterTsMax);
        var tdpMax = ParseNum(FilterTdpMax); var priceMax = ParseNum(FilterPriceMax);
        var perfMin = ParseNum(FilterPerfMin);
        bool inStock = FilterInStock.IsChecked == true;

        IEnumerable<DealsRow> rows = _all;
        if (brand is "NVIDIA" or "AMD") rows = rows.Where(r => r.Model.Brand == brand);
        if (search.Length > 0) rows = rows.Where(r => r.ModelName.ToLowerInvariant().Contains(search));
        if (vramMin is { } vmin) rows = rows.Where(r => r.Model.VramGb >= vmin);
        if (vramMax is { } vmax) rows = rows.Where(r => r.Model.VramGb <= vmax);
        if (speedMin is { } smin) rows = rows.Where(r => r.Model.VramSpeedGbps >= smin);
        if (bwMin is { } bmin) rows = rows.Where(r => r.Model.BandwidthGBs >= bmin);
        if (tsMin is { } tmin) rows = rows.Where(r => r.Model.TimeSpyGraphics >= tmin);
        if (tsMax is { } tmax) rows = rows.Where(r => r.Model.TimeSpyGraphics <= tmax);
        if (tdpMax is { } wmax) rows = rows.Where(r => r.Model.TdpW <= wmax);
        if (priceMax is { } pmax) rows = rows.Where(r => r.Point != null && r.Point.Low1Total <= pmax);
        if (perfMin is { } fmin) rows = rows.Where(r => r.Point != null && r.PerfValue >= fmin);
        if (inStock) rows = rows.Where(r => r.Point != null);

        var list = rows.OrderByDescending(r => r.PerfValue).ToList();

        // Color the perf column: most points per dollar = green, worst = amber
        var priced = list.Where(r => r.Point != null).ToList();
        if (priced.Count > 0)
        {
            var ordered = priced.OrderByDescending(r => r.PerfValue).ToList();
            foreach (var r in list)
            {
                var idx = ordered.IndexOf(r);
                if (idx < 0) { r.PerfBrush = DimTextBrush; continue; }
                var frac = (double)idx / Math.Max(1, ordered.Count - 1);
                r.PerfBrush = frac < 0.25 ? GoodBrush
                    : frac > 0.75 ? WarnBrush
                    : TextBrush;
            }
        }

        Grid.ItemsSource = list;
        if (_selected != null)
        {
            var again = list.FirstOrDefault(r => ReferenceEquals(r.Model, _selected.Model));
            if (again != null) Grid.SelectedItem = again;
        }
    }

    private static readonly IBrush GoodBrush = new SolidColorBrush(Color.Parse("#FF3DDC84"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#FFFFB454"));
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#FFE9E9EE"));
    private static readonly IBrush DimTextBrush = new SolidColorBrush(Color.Parse("#FF9A9AA6"));

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Grid.SelectedItem is DealsRow row)
        {
            _selected = row;
            LoadDetails(row);
        }
    }

    private void LoadDetails(DealsRow row)
    {
        var m = row.Model;
        _selected = row;
        DetailsName.Text = m.Name;
        DetailsSpecs.Text =
            $"{m.Brand} | {m.VramGb} GB {m.VramType} @ {m.VramSpeedGbps:0.##} Gbps ({m.BandwidthGBs:0} GB/s) | {m.TdpW} W TDP | " +
            $"Time Spy {m.TimeSpyGraphics:N0} | MSRP ${m.MsrpUsd} ({m.ReleaseYear})";
        var hasListing = row.Point != null;
        BtnOpenLowest.IsEnabled = hasListing;
        BtnCopyLink.IsEnabled = hasListing;
        BtnRefreshModel.IsEnabled = true;
        RebuildListings(m.Id);
        var flaggedCount = _currentListings.Count(s => s.IsFlagged);
        DetailsHint.Text = hasListing
            ? (flaggedCount > 0 ? $"{flaggedCount} flagged listing(s) - shown in amber, excluded from averages." : "Double-click a row to open the lowest listing.")
            : "No clean used listing in the last scan - check flagged entries.";
    }

    private List<ListingSnapshotRow> _currentListings = new();

    private void RebuildListings(string modelId)
    {
        var snaps = AppServices.Database.LatestSnapshots(modelId, 10);
        bool showFlagged = ChkShowFlagged.IsChecked == true;
        _currentListings = snaps;
        ListingsList.ItemsSource = snaps
            .Where(s => showFlagged || !s.IsFlagged)
            .Select(s => new ListingDisplay
            {
                RankText = s.IsFlagged ? "\u26A0" : $"#{s.Rank}",
                Title = s.Title + (s.LotCount > 1 ? $"  [{s.LotCount}x lot]" : ""),
                // Ship < 0 = eBay does not expose the shipping cost (flagged rows only).
                PriceText = s.Ship < 0
                    ? $"${s.Price:F2} + ?ship"
                    : $"${s.Price:F2} + {(s.Ship <= 0 ? "free" : $"${s.Ship:F2}")} = ${s.Total:F2}",
                Url = s.Url,
                IsFlagged = s.IsFlagged,
                Flag = s.Flag,
                FeedbackText = string.IsNullOrEmpty(s.Seller) ? "" : $"{s.Seller}",
            }).ToList();
    }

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

    private void OnGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        OpenSelected();
    }
}
