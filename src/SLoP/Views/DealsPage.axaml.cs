using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using SLoP.Core;

namespace SLoP.Views;

public sealed class DealsRow
{
    public required GpuModel Model { get; init; }
    public required PricePoint? Point { get; init; }
    public required PricePoint? WeekAgo { get; init; }
    /// <summary>Cheapest clean LIVE snapshot (v1.7): the best-deal column prefers a
    /// listing that has not ended over the last price point's possibly-ended one.</summary>
    public ListingSnapshotRow? BestLive { get; set; }

    public string ModelName => Model.Name;
    public string Brand => Model.Brand;
    public double LowestTotal => BestLive?.Total ?? Point?.Low1Total ?? double.MaxValue;
    // v6.1.1: the list column shows the TOTAL (item + shipping) again - the v5.1
    // item-only number read like every price on the page being off. Shipping is
    // not shown twice: no inline ship tag, just the per-listing breakdown drawer.
    public string LowestText => BestLive is { } b ? $"${b.Total:F2}"
        : Point == null ? "-" : $"${Point.Low1Total:F2}";
    public double PerfValue => Point == null || Model.TimeSpyGraphics == 0 || Point.AvgLow3 <= 0
        ? double.MinValue : PerfScores.PointsPerHundred(Score, Point.AvgLow3);
    public string PerfText => Point == null ? "-" : $"{PerfValue:F0}";
    public IBrush PerfBrush { get; set; } = Brushes.Transparent;
    public IBrush LowestBrush => Point == null ? DimBrushValue : GoodBrushValue;

    /// <summary>v3.3: the anchored GPU score (1080 Ti = 100, uncapped) - sigmoid
    /// blend of Time Spy and Steel Nomad, Time Spy alone when no SN median
    /// exists (PerfScores.cs / docs/PERF_SCORES.md).</summary>
    public double Score => PerfScores.GpuScore(Model);
    public string ScoreText => $"{Score:F0}";
    public IBrush ScoreBrush { get; set; } = Brushes.Transparent;
    /// <summary>Steel Nomad's share of the score's authority (the sigmoid weight).
    /// Shows "TS" for cards with no SN median.</summary>
    public string ScoreBasisText => Model.SteelNomad > 0
        ? $"{(PerfScores.GpuSteelNomadWeight(Model.TimeSpyGraphics) * 100):F0}% Steel Nomad"
        : "Time Spy only";
    public int TimeSpy => Model.TimeSpyGraphics;
    public string TimeSpyText => Model.TimeSpyGraphics.ToString("N0", CultureInfo.InvariantCulture);
    public double VramGb => Model.VramGb;
    public string VramText => $"{Model.VramGb} GB {Model.VramType}";
    public double VramSpeed => Model.VramSpeedGbps;
    public double Bandwidth => Model.BandwidthGBs;
    public double Tdp => Model.TdpW;
    public string TdpText => $"{Model.TdpW} W";
    public double Change7d => (Point != null && WeekAgo != null && WeekAgo.AvgLow3 > 0)
        ? (Point.AvgLow3 / WeekAgo.AvgLow3 - 1) * 100 : double.NaN;
    public string Change7dText => double.IsNaN(Change7d) ? "-" : $"{Change7d:+0.0;-0.0}%";
    public IBrush ChangeBrush => double.IsNaN(Change7d) ? DimBrushValue : (Change7d <= 0 ? GoodBrushValue : BadBrushValue);
    public int Listings => Point?.ListingsValid ?? 0;
    public string ListingsText => Point == null ? "0" : Point.ListingsValid.ToString();
    public double AgeHours => Point == null ? 99999 : (DateTime.UtcNow - Point.Ts).TotalHours;
    public string LastScanText => Point == null ? "never" : MainWindow.TimeAgo(Point.Ts);
    public IBrush AgeBrush => Point == null || AgeHours > 26 ? WarnBrushValue : DimBrushValue;

    public string Url => BestLive?.Url ?? Point?.Low1Url ?? "";

    private static readonly IBrush DimBrushValue = new SolidColorBrush(Color.Parse("#FFA3A7B3"));
    private static readonly IBrush GoodBrushValue = new SolidColorBrush(Color.Parse("#FF4ADE80"));
    private static readonly IBrush BadBrushValue = new SolidColorBrush(Color.Parse("#FFF87171"));
    private static readonly IBrush WarnBrushValue = new SolidColorBrush(Color.Parse("#FFFBBF24"));
}

public sealed class ListingDisplay : System.ComponentModel.INotifyPropertyChanged
{
    public string RankText { get; set; } = "";
    public string Title { get; set; } = "";
    public string PriceText { get; set; } = "";
    public string Url { get; set; } = "";
    public bool IsFlagged { get; set; }
    public string FlagText => IsFlagged ? "Review: " + Flag : "";
    public string Flag { get; set; } = "";
    public string FeedbackText { get; set; } = "";
    /// <summary>v6.4: the listing's eBay thumbnail (async, display-only).</summary>
    public string ThumbUrl { get; set; } = "";
    private Avalonia.Media.IImage? _thumb;
    public Avalonia.Media.IImage? Thumb
    {
        get => _thumb;
        set { _thumb = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Thumb))); }
    }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    /// <summary>The underlying snapshot (v2.3) - carries everything the Kick action
    /// needs (item id, full listing fields) to record it in kicked.db.</summary>
    public ListingSnapshotRow? Snapshot { get; set; }
    public IBrush RankBrush => IsFlagged ? FlagBrushValue : WarnBrushValue;
    private static readonly IBrush FlagBrushValue = new SolidColorBrush(Color.Parse("#FFFBBF24"));
    private static readonly IBrush WarnBrushValue = new SolidColorBrush(Color.Parse("#FF70747F"));
}

public partial class DealsPage : UserControl
{

    /// <summary>Raised when an async RefreshData finishes rebinding the grid - the
    /// window re-reads the page subtitle then (row counts arrive AFTER the switch).</summary>
    public event Action? DataLoaded;
    private List<DealsRow> _all = new();
    private List<DealsRow> _visible = new();
    private DealsRow? _selected;
    private int _refreshGen;

    /// <summary>Visible/total/priced row counts - feeds the --shots page report (v2.0.1).</summary>
    public (int visible, int all, int priced) RowCounts =>
        (_visible.Count, _all.Count, _all.Count(r => r.Point != null));

    /// <summary>Text filters rebuild 240 ms after the last keystroke (v1.6 freeze fix:
    /// every keystroke used to re-filter, re-sort, recolor and rebind the grid - and
    /// reload every chart series - instantly, which stalled the UI while typing).</summary>
    private readonly Avalonia.Threading.DispatcherTimer _searchDebounce =
        new() { Interval = TimeSpan.FromMilliseconds(240), IsEnabled = false };

    public DealsPage()
    {
        InitializeComponent();
        ShowDetails(false);
        Grid.SelectionChanged += OnSelectionChanged;
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); Rebuild(); };

        // brand segmented control (mutually exclusive)
        void Brand(ToggleButton b, string? name)
        {
            b.IsCheckedChanged += (_, _) =>
            {
                if (b.IsChecked == true)
                {
                    foreach (var other in new[] { SegBrandAll, SegBrandNvidia, SegBrandAmd, SegBrandIntel })
                        if (!ReferenceEquals(other, b)) other.IsChecked = false;
                    _brand = name;
                    Rebuild();
                }
                else if (_brand == name && name != null)
                {
                    // unchecking the active brand falls back to All
                    SegBrandAll.IsChecked = true;
                }
            };
        }
        Brand(SegBrandAll, null);
        Brand(SegBrandNvidia, "NVIDIA");
        Brand(SegBrandAmd, "AMD");
        Brand(SegBrandIntel, "Intel");

        FilterVram.SelectionChanged += (_, _) => Rebuild();
        FilterSearch.TextChanged += (_, _) => _searchDebounce.Start();
        foreach (var name in new[] { nameof(FilterVramMin), nameof(FilterVramMax), nameof(FilterSpeedMin),
                                     nameof(FilterBwMin), nameof(FilterTsMin), nameof(FilterTsMax),
                                     nameof(FilterTdpMax), nameof(FilterPriceMax), nameof(FilterPerfMin),
                                     nameof(FilterScoreMin) })
        {
            var tb = this.GetControl<TextBox>(name);
            tb.TextChanged += (_, _) => _searchDebounce.Start();
        }
        FilterInStock.IsCheckedChanged += (_, _) => Rebuild();
        FilterMore.Click += (_, _) =>
        {
            MorePanel.IsVisible = !MorePanel.IsVisible;
            FilterMore.Classes.Set("active", MorePanel.IsVisible);
        };
        FilterReset.Click += (_, _) =>
        {
            SegBrandAll.IsChecked = true;
            FilterSearch.Text = "";
            FilterVram.SelectedIndex = 0;
            FilterVramMin.Text = FilterVramMax.Text = "";
            FilterSpeedMin.Text = FilterBwMin.Text = "";
            FilterTsMin.Text = FilterTsMax.Text = FilterTdpMax.Text = FilterPriceMax.Text = FilterPerfMin.Text = "";
            FilterScoreMin.Text = "";
            FilterInStock.IsChecked = false;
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
        BtnRefreshModel.Click += (_, _) =>
        {
            if (_selected == null) return;
            if (!AppServices.Scanner.RunIfIdle("manual (single model)", new[] { _selected.Model }))
                Log.Info("A scan is already running; single-model refresh skipped.");
        };
    }

    private string? _brand;

    /// <summary>One-line market summary for the window subtitle.</summary>
    public string SummaryText()
    {
        var withListing = _all.Count(r => r.Point != null);
        return $"{_all.Count} models tracked | {withListing} with a live clean listing | sorted by pts/$100";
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

        /// <summary>Loads rows OFF the UI thread (v1.6 freeze fix); the queries are
        /// batched for all models and only the result marshals back to the UI. Also
        /// loads each model's clean snapshots so the Best deal column can prefer a
        /// LIVE listing over the price point's possibly-ended one (v1.7).</summary>
    public void RefreshData()
    {
        var ids = AppServices.Catalog.Models.Select(m => m.Id).ToList();
        var gen = ++_refreshGen;
        _ = LoadAsync();
        async System.Threading.Tasks.Task LoadAsync()
        {
            var rows = await System.Threading.Tasks.Task.Run(() =>
            {
                var byModel = AppServices.Database.LatestPoints(null)
                    .Where(p => ids.Contains(p.ModelId))
                    .ToDictionary(p => p.ModelId, p => p);
                var weekAgo = AppServices.Database.PointsAtOrBefore(ids, DateTime.UtcNow.AddDays(-7), null);
                var snaps = AppServices.Database.LatestSnapshotsBatch(ids, 10, "ebay");
                var soon = DateTime.UtcNow.AddMinutes(5);
                return AppServices.Catalog.Models
                    .Select(m =>
                    {
                        var r = new DealsRow
                        {
                            Model = m,
                            Point = byModel.TryGetValue(m.Id, out var p) ? p : null,
                            WeekAgo = weekAgo.TryGetValue(m.Id, out var w) ? w : null,
                        };
                        r.BestLive = snaps.TryGetValue(m.Id, out var list)
                            ? list.Where(s => !s.IsFlagged && IsLive(s, soon)).OrderBy(s => s.Total).FirstOrDefault()
                            : null;
                        return r;
                    })
                    .ToList();
            }).ConfigureAwait(true);
            if (gen != _refreshGen) return;
            _all = rows;
            Rebuild();
            DataLoaded?.Invoke();
        }
    }

    /// <summary>True when the snapshot's listing has not ended (Buy-It-Now listings
    /// roll their end date forward, so a past date means it is really gone).</summary>
    private static bool IsLive(ListingSnapshotRow s, DateTime? now = null) =>
        !DateTime.TryParse(s.EndTime, null, System.Globalization.DateTimeStyles.RoundtripKind, out var end) ||
        end > (now ?? DateTime.UtcNow.AddMinutes(5));

    private static double? ParseNum(TextBox tb)
    {
        var t = tb.Text?.Trim().TrimStart('$');
        if (string.IsNullOrEmpty(t)) return null;
        return double.TryParse(t, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static int ComboVal(ComboBox cb) => cb.SelectedIndex switch
    {
        1 => 8, 2 => 12, 3 => 16, 4 => 24, _ => 0,
    };

    private void Rebuild()
    {
        var search = (FilterSearch.Text ?? "").Trim().ToLowerInvariant();
        var vramMinCombo = ComboVal(FilterVram);
        var vramMin = ParseNum(FilterVramMin); var vramMax = ParseNum(FilterVramMax);
        var speedMin = ParseNum(FilterSpeedMin); var bwMin = ParseNum(FilterBwMin);
        var tsMin = ParseNum(FilterTsMin);
        var tsMax = ParseNum(FilterTsMax);
        var tdpMax = ParseNum(FilterTdpMax); var priceMax = ParseNum(FilterPriceMax);
        var perfMin = ParseNum(FilterPerfMin);
        var scoreMin = ParseNum(FilterScoreMin);
        bool inStock = FilterInStock.IsChecked == true;

        IEnumerable<DealsRow> rows = _all;
        if (_brand is "NVIDIA" or "AMD" or "Intel") rows = rows.Where(r => r.Model.Brand == _brand);
        if (search.Length > 0) rows = rows.Where(r => r.ModelName.ToLowerInvariant().Contains(search));
        if (vramMinCombo > 0) rows = rows.Where(r => r.Model.VramGb >= vramMinCombo);
        if (tsMin is { } tsmin) rows = rows.Where(r => r.Model.TimeSpyGraphics >= tsmin);
        if (vramMin is { } vmin) rows = rows.Where(r => r.Model.VramGb >= vmin);
        if (vramMax is { } vmax) rows = rows.Where(r => r.Model.VramGb <= vmax);
        if (speedMin is { } smin) rows = rows.Where(r => r.Model.VramSpeedGbps >= smin);
        if (bwMin is { } bmin) rows = rows.Where(r => r.Model.BandwidthGBs >= bmin);
        if (tsMax is { } tmax) rows = rows.Where(r => r.Model.TimeSpyGraphics <= tmax);
        if (tdpMax is { } wmax) rows = rows.Where(r => r.Model.TdpW <= wmax);
        if (priceMax is { } pmax) rows = rows.Where(r => r.Point != null && r.LowestTotal <= pmax);
        if (perfMin is { } fmin) rows = rows.Where(r => r.Point != null && r.PerfValue >= fmin);
        if (scoreMin is { } scmin) rows = rows.Where(r => r.Score >= scmin);
        if (inStock) rows = rows.Where(r => r.Point != null);

        var list = rows.OrderByDescending(r => r.PerfValue).ToList();

        // Color the perf column: most points per dollar = green, worst = amber.
        // v3.3: the Score column colors on its own scale too.
        var priced = list.Where(r => r.Point != null).ToList();
        if (priced.Count > 0)
        {
            var ordered = priced.OrderByDescending(r => r.PerfValue).ToList();
            var scoreOrdered = list.OrderByDescending(r => r.Score).ToList();
            foreach (var r in list)
            {
                var idx = ordered.IndexOf(r);
                if (idx < 0) { r.PerfBrush = DimTextBrush; continue; }
                var frac = (double)idx / Math.Max(1, ordered.Count - 1);
                r.PerfBrush = frac < 0.25 ? GoodBrush
                    : frac > 0.75 ? WarnBrush
                    : TextBrush;
                var sidx = scoreOrdered.IndexOf(r);
                var sfrac = (double)sidx / Math.Max(1, scoreOrdered.Count - 1);
                r.ScoreBrush = sfrac < 0.15 ? GoodBrush : TextBrush;
            }
        }

        _visible = list;
        Grid.ItemsSource = list;
        UpdateSummary();

        if (_selected != null)
        {
            var again = list.FirstOrDefault(r => ReferenceEquals(r.Model, _selected.Model));
            if (again != null) Grid.SelectedItem = again;
        }
    }

    private void UpdateSummary()
    {
        CountText.Text = $"{_visible.Count} of {_all.Count} models";
        var best = _visible.Where(r => r.Point != null).OrderByDescending(r => r.PerfValue).FirstOrDefault();
        BestValueText.Text = best == null
            ? "no live listings match"
            : $"best value: {best.ModelName} - {best.PerfValue:F0} pts/$100";
    }

    private static readonly IBrush GoodBrush = new SolidColorBrush(Color.Parse("#FF4ADE80"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#FFFBBF24"));
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#FFEDEEF2"));
    private static readonly IBrush DimTextBrush = new SolidColorBrush(Color.Parse("#FFA3A7B3"));

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Grid.SelectedItem is DealsRow row)
        {
            _selected = row;
            LoadDetails(row);
        }
    }

        /// <summary>v5.0: the drawer collapses to a single guidance line until a row is
    /// selected - two empty panels used to eat ~170 px of the table.</summary>
    private void ShowDetails(bool selected)
    {
        EmptyHint.IsVisible = !selected;
        ListingsScroll.IsVisible = selected;
        BtnOpenLowest.IsVisible = selected;
        BtnCopyLink.IsVisible = selected;
        BtnRefreshModel.IsVisible = selected;
        ChkShowFlagged.IsVisible = selected;
        DetailsPane.MinHeight = selected ? 120 : 58;
    }

private void LoadDetails(DealsRow row)
    {
        ShowDetails(true);
        var m = row.Model;
        _selected = row;
        DetailsName.Text = m.Name;
        DetailsSpecs.Text =
            $"{m.Brand} | {m.VramGb} GB {m.VramType} @ {m.VramSpeedGbps:0.##} Gbps ({m.BandwidthGBs:0} GB/s) | {m.TdpW} W TDP | " +
            $"score {row.Score:F0} ({row.ScoreBasisText}) | Time Spy {m.TimeSpyGraphics:N0}" +
            (m.SteelNomad > 0 ? $" | Steel Nomad {m.SteelNomad:N0}" : "") +
            $" | MSRP ${m.MsrpUsd} ({m.ReleaseYear})";
        var hasListing = row.Point != null;
        BtnOpenLowest.IsEnabled = hasListing;
        BtnCopyLink.IsEnabled = hasListing;
        BtnRefreshModel.IsEnabled = true;
        RebuildListings(m.Id);
    }

    private List<ListingSnapshotRow> _currentListings = new();

    private void RebuildListings(string modelId)
    {
        // Live listings only (v1.7): ended items are hidden until the next scan refreshes them.
        var snaps = AppServices.Database.LatestSnapshots(modelId, 10)
            .Where(s => IsLive(s))
            .ToList();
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
                Snapshot = s,
                ThumbUrl = s.ThumbUrl,
            }).ToList();
        // v6.4: thumbnails, off the UI thread, cached - a missing image is fine.
        _ = LoadThumbsAsync(ListingsList.ItemsSource.OfType<ListingDisplay>());
    }

    private async Task LoadThumbsAsync(IEnumerable<ListingDisplay> displays)
    {
        foreach (var d in displays.Where(d => d.ThumbUrl.Length > 0 && d.Thumb == null).ToList())
        {
            var bytes = await AppServices.Thumbs.GetBytesAsync(d.ThumbUrl).ConfigureAwait(true);
            if (bytes == null) continue;
            try
            {
                using var ms = new System.IO.MemoryStream(bytes);
                d.Thumb = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(ms, 108);
            }
            catch { }
        }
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

    /// <summary>v2.3: manually kick one listing - gone from the list, the calculations
    /// and future scans, recorded in kicked.db (v6.4: with a REASON and an undo).
    /// The reason is the data the filter fixes are mined from.</summary>
    private async void OnKickListing(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ListingDisplay { Snapshot: { } snap } })
        {
            var dialog = new KickDialog();
            dialog.Load(snap, _selected?.Model.Name ?? "GPU");
            var confirmed = await dialog.ShowDialog<bool>(App.MainWindowInstance!);
            if (!confirmed) return;
            ListingKick.Kick(snap, "GPU", _selected?.Model.Id ?? "", _selected?.Model.Name ?? "", dialog.Reason);
            RefreshData();
            if (_selected != null) RebuildListings(_selected.Model.Id);
        }
    }

    private void OnGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        OpenSelected();
    }
}
