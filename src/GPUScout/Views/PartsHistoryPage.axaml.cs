using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using GPUScout.Core;

namespace GPUScout.Views;

public sealed class SeriesCheckItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Family { get; init; }
    public bool Checked { get; set; }
}

/// <summary>Dedicated price-history chart page for one part kind (RAM or drives),
/// the exact counterpart of the GPU "Price history" page: series picker on the left,
/// one big chart on the right. All list/filter duties live on PartsListPage - the
/// chart gets the whole page (v1.6: charts were cramped inside the combined page).
/// Both kinds plot DOLLARS (RAM: average of the 3 best kits; drives: average of the
/// 3 lowest listings). $/TB is a drive-list metric only and never appears here.</summary>
public partial class PartsHistoryPage : UserControl
{
    private PartKind _kind = PartKind.Ram;
    private bool _ready;
    private int _days = 30;
    private int _reloadGen;
    private List<SeriesCheckItem> _series = new();
    private readonly Dictionary<string, ChartSeries> _chartSeries = new();
    private readonly List<LegendItem> _legend = new();
    private readonly Dictionary<string, IBrush> _palette = new();
    private readonly Dictionary<string, CheckBox> _seriesChecks = new();

    private readonly Avalonia.Threading.DispatcherTimer _searchDebounce =
        new() { Interval = TimeSpan.FromMilliseconds(200), IsEnabled = false };

    public PartsHistoryPage()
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

        SeriesSearch.TextChanged += (_, _) => _searchDebounce.Start();
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); RebuildSeriesList(); };
        BtnResetZoom.Click += (_, _) => Chart.ResetView();
        BtnSelectAll.Click += (_, _) =>
        {
            foreach (var s in VisibleSeries()) s.Checked = true;
            RefreshCheckStates();
            SaveSelection();
            ReloadChart();
        };
        BtnClearAll.Click += (_, _) => Preset(null);
        foreach (var c in PriceChart.Palette)
            _palette[c] = new SolidColorBrush(Color.Parse(c));
    }

    /// <summary>Configures the page for RAM, drives or PSUs; call once before showing.</summary>
    public void Init(PartKind kind)
    {
        _kind = kind;
        var ram = kind == PartKind.Ram;
        var psu = kind == PartKind.Psu;
        var mobo = kind == PartKind.Motherboard;
        PickerTitle.Text = ram ? "RAM series" : psu ? "PSU wattages" : mobo ? "Board sockets" : "Drive series";
        GroupLabel.Text = ram ? "MEMORY TYPE" : psu ? "FORM" : mobo ? "SOCKET" : "CATEGORY";
        ChartTitle.Text = ram ? "RAM trend price" : psu ? "PSU trend price" : mobo ? "Motherboard trend price" : "Drive trend price";
        ChartSubtitle.Text = ram
            ? "average price of the 3 best clean kits, item + shipping"
            : "average of the 3 lowest clean listings, item + shipping";

        // one preset pill per family: "DDR4" checks every DDR4 capacity, "NVMe Gen4"
        // checks every Gen4 capacity bucket, "ATX PSU" checks every wattage
        PresetPanel.Children.Clear();
        if (psu)
        {
            foreach (var t in Core.PartsCatalog.PsuTypes)
            {
                var pill = new Button { Content = t.Name, Classes = { "pill" }, Margin = new Avalonia.Thickness(0, 0, 6, 4) };
                pill.Click += (_, _) => Preset(t.Id);
                PresetPanel.Children.Add(pill);
            }
        }
        else if (kind == PartKind.Motherboard)
        {
            // One pill per platform (Intel/AMD/server/Threadripper).
            var groups = new (string label, string[] sockets)[]
            {
                ("Intel LGA 115x", new[] { "LGA 1155", "LGA 1150", "LGA 1200" }),
                ("LGA 1700/1851", new[] { "LGA 1700", "LGA 1851" }),
                ("X79/X99/3647", new[] { "LGA 2011", "LGA 2011-3", "LGA 3647" }),
                ("AMD AM4/AM5", new[] { "AM4", "AM5" }),
                ("sTR4", new[] { "sTR4" }),
            };
            foreach (var g in groups)
            {
                var pill = new Button { Content = g.label, Classes = { "pill" }, Margin = new Avalonia.Thickness(0, 0, 6, 4) };
                var sockets = g.sockets;
                pill.Click += (_, _) => PresetSockets(sockets);
                PresetPanel.Children.Add(pill);
            }
        }
        else
        {
            foreach (var t in ram ? Core.PartsCatalog.RamTypes.Cast<object>() : Core.PartsCatalog.DriveTypes.Cast<object>())
            {
                var typeId = ram ? ((RamTypeDef)t).Id : ((DriveTypeDef)t).Id;
                var name = ram ? ((RamTypeDef)t).Name : ((DriveTypeDef)t).Name;
                var pill = new Button { Content = name, Classes = { "pill" }, Margin = new Avalonia.Thickness(0, 0, 6, 4) };
                pill.Click += (_, _) => Preset(typeId);
                PresetPanel.Children.Add(pill);
            }
        }

        _ready = true;
    }

    private IEnumerable<PartSeries> CatalogOfKind => _kind switch
    {
        PartKind.Ram => Core.PartsCatalog.RamSeries,
        PartKind.Psu => Core.PartsCatalog.PsuSeries,
        PartKind.Motherboard => Core.PartsCatalog.MotherboardSeries,
        _ => Core.PartsCatalog.DriveSeries,
    };

    private List<string> SavedSelection() => _kind switch
    {
        PartKind.Ram => AppServices.Settings.ChartRamSeries,
        PartKind.Psu => AppServices.Settings.ChartPsuSeries,
        PartKind.Motherboard => AppServices.Settings.ChartMoboSeries,
        _ => AppServices.Settings.ChartDriveSeries,
    };

    private static string[] DefaultSelection(PartKind kind) => kind switch
    {
        // v2.2 RAM series: (family x per-stick x sticks x speed) ids
        PartKind.Ram => new[]
        {
            "ram-ddr4-8gbx1-3200", "ram-ddr4-8gbx2-3200", "ram-ddr4-16gbx2-3200",
            "ram-ddr5-16gbx2-6000", "ram-ddr5-24gbx2-6000",
        },
        PartKind.Psu => new[] { "psu-650w", "psu-750w", "psu-850w" },
        PartKind.Motherboard => new[] { "mobo-lga-1700", "mobo-lga-1200", "mobo-am4", "mobo-am5" },
        _ => new[] { "drv-nvme4-1tb", "drv-nvme4-2tb", "drv-hdd-2tb", "drv-sata-ssd-1tb" },
    };

    private void SaveSelection()
    {
        var sel = _series.Where(s => s.Checked).Select(s => s.Id).ToList();
        switch (_kind)
        {
            case PartKind.Ram: AppServices.Settings.ChartRamSeries = sel; break;
            case PartKind.Psu: AppServices.Settings.ChartPsuSeries = sel; break;
            case PartKind.Motherboard: AppServices.Settings.ChartMoboSeries = sel; break;
            default: AppServices.Settings.ChartDriveSeries = sel; break;
        }
        AppServices.Settings.Save();
        UpdateSelectedCount();
    }

    public void RefreshData()
    {
        if (!_ready) return;
        var saved = SavedSelection();
        var defaults = DefaultSelection(_kind);
        var validIds = CatalogOfKind.Select(s => s.Id).ToHashSet();
        // A saved selection full of stale ids (e.g. pre-v2.2 RAM series ids) would
        // otherwise check nothing and leave the chart blank - drop the dead ids and
        // fall back to the defaults when nothing survives.
        saved = saved.Where(validIds.Contains).ToList();
        _series = CatalogOfKind
            .Select(s => new SeriesCheckItem
            {
                Id = s.Id,
                Name = s.Name,
                // v2.2 fix: the picker groups AND the preset pills match on Family.
                // For motherboards that must be the SOCKET (CapacityLabel) - the old
                // TypeName ("Motherboard" for every board) matched nothing, so the
                // platform pills silently selected an empty set.
                Family = s.Kind == PartKind.Motherboard ? s.CapacityLabel : s.TypeName,
                Checked = saved.Count > 0
                    ? saved.Contains(s.Id)
                    : defaults.Contains(s.Id),
            })
            .ToList();
        RebuildSeriesList();
        ReloadChart();
    }

    /// <summary>Checks every series whose Family (socket) is in the set - the
    /// board platform pills.</summary>
    private void PresetSockets(string[] sockets)
    {
        foreach (var s in _series) s.Checked = sockets.Contains(s.Family);
        RefreshCheckStates();
        SaveSelection();
        ReloadChart();
    }

    private void Preset(string? typeId)
    {
        foreach (var s in _series)
            s.Checked = typeId != null && s.Family == TypeName(typeId);
        RefreshCheckStates();
        SaveSelection();
        ReloadChart();
    }

    private string TypeName(string typeId) => _kind == PartKind.Ram
        ? (Core.PartsCatalog.RamType(typeId)?.Name ?? typeId)
        : (Core.PartsCatalog.DriveType(typeId)?.Name ?? typeId);

    private IEnumerable<SeriesCheckItem> VisibleSeries()
    {
        var search = (SeriesSearch.Text ?? "").Trim().ToLowerInvariant();
        return _series.Where(s => search.Length == 0 || s.Name.ToLowerInvariant().Contains(search));
    }

    /// <summary>Rebuilds the picker grouped by family caption (DDR4, NVMe Gen4, ...),
    /// mirroring the GPU history picker's per-series grouping.</summary>
    private void RebuildSeriesList()
    {
        SeriesList.Children.Clear();
        _seriesChecks.Clear();
        string? lastFamily = null;
        foreach (var s in VisibleSeries())
        {
            if (s.Family != lastFamily)
            {
                lastFamily = s.Family;
                SeriesList.Children.Add(new Border { Height = 10 });
                SeriesList.Children.Add(new TextBlock
                {
                    Text = s.Family,
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#FF70747F")),
                    Margin = new Avalonia.Thickness(6, 0, 0, 3),
                });
            }
            var cb = new CheckBox
            {
                Content = s.Name,
                IsChecked = s.Checked,
                FontSize = 12.5,
                Margin = new Avalonia.Thickness(8, 1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var item = s;
            cb.IsCheckedChanged += (_, _) =>
            {
                item.Checked = cb.IsChecked == true;
                SaveSelection();
                ReloadChart();
            };
            _seriesChecks[item.Id] = cb;
            SeriesList.Children.Add(cb);
        }
        UpdateSelectedCount();
    }

    private void RefreshCheckStates()
    {
        foreach (var (id, cb) in _seriesChecks)
            cb.IsChecked = _series.First(s => s.Id == id).Checked;
        UpdateSelectedCount();
    }

    private void UpdateSelectedCount()
    {
        var n = _series.Count(s => s.Checked);
        SelectedCount.Text = $"{n}/{_series.Count} selected";
    }

    /// <summary>Plots the trend average in dollars. The History query runs off the UI
    /// thread (v1.6 freeze fix) and only the newest request is allowed to apply.</summary>
    private void ReloadChart()
    {
        if (!_ready) return;
        var gen = ++_reloadGen;
        var ids = _series.Where(s => s.Checked).Select(s => s.Id).ToList();
        var since = DateTime.UtcNow.AddDays(-_days);
        _ = LoadAsync();
        async Task LoadAsync()
        {
            var history = await Task.Run(() => AppServices.Database.History(ids, since)).ConfigureAwait(true);
            if (gen != _reloadGen) return;
            _chartSeries.Clear();
            _legend.Clear();
            foreach (var id in ids)
            {
                var s = CatalogOfKind.FirstOrDefault(x => x.Id == id);
                if (s == null) continue;
                var pts = history.Where(p => p.ModelId == id).OrderBy(p => p.Ts).ToList();
                if (pts.Count == 0) continue;
                var brush = _palette[PriceChart.Palette[_chartSeries.Count % PriceChart.Palette.Length]];
                var cs = new ChartSeries { Name = s.Name, Brush = brush };
                foreach (var p in pts)
                    cs.Points.Add((p.Ts.ToLocalTime(), p.TrendUsd));
                _chartSeries[id] = cs;
                _legend.Add(new LegendItem
                {
                    Label = $"{s.Name}  \u00B7  ${cs.Latest:F2}",
                    Brush = brush,
                    TextBrush = new SolidColorBrush(Color.Parse("#FFC9CCD6")),
                    ModelId = id,
                });
            }
            Chart.SetSeries(_chartSeries.Values);
            Legend.ItemsSource = _legend;
            ChartInfoText.Text = _chartSeries.Count == 0
                ? "Nothing plotted - pick series on the left"
                : $"{_chartSeries.Count} series plotted";
        }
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
}
