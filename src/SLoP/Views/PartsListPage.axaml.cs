using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SLoP.Core;

namespace SLoP.Views;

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

    /// <summary>v6.0: the new kinds' spec line - sockets/ARGB for coolers, form
    /// factor/bays/glass/fans for cases, refresh/panel for monitors, and the
    /// laptop's GPU score / pts per $100 / state.</summary>
    public string SpecText
    {
        get
        {
            var a = Best?.Attrs ?? "";
            string A(string k) => PartListing.AttrOf(a, k) ?? "";
            return Series.Kind switch
            {
                PartKind.Cooler => Best == null ? "-"
                    : $"{(A("sockets").Length > 0 ? A("sockets") : "universal fit")}" +
                      $"{(A("tdp").Length > 0 ? $" - {A("tdp")}W" : "")}",
                PartKind.Case => Best == null ? "-"
                    : $"{(A("form").Length > 0 ? A("form") : Series.CapacityLabel)}" +
                      $"{(A("side").Length > 0 ? $" - {A("side")}" : A("glass").Length > 0 ? " - glass" : "")}" +
                      $"{(A("bays35").Length > 0 ? $" - {A("bays35")}x 3.5\"" : "")}" +
                      $"{(A("bays25").Length > 0 ? $", {A("bays25")}x 2.5\"" : "")}" +
                      $"{(A("rad").Length > 0 ? $" - {A("rad")}mm rad" : "")}" +
                      $"{(A("gpulen").Length > 0 ? $" - GPU {A("gpulen")}mm" : "")}" +
                      $"{(A("cpuheight").Length > 0 ? $" - CPU {A("cpuheight")}mm" : "")}",
                PartKind.Monitor => Best == null ? "-"
                    : $"{(A("inches").Length > 0 ? $"{A("inches")}\" " : "")}" +
                      $"{(A("hz").Length > 0 ? $"{A("hz")}Hz" : "refresh n/a")}" +
                      $"{(A("panel").Length > 0 ? $" {A("panel")}" : "")}" +
                      $"{(A("res").Length > 0 ? $" {A("res")}" : "")}" +
                      $"{(A("dp").Length > 0 ? " - dead px" : "")}" +
                      $"{(A("nostand").Length > 0 ? " - no stand" : "")}" +
                      $"{(A("damage").Length > 0 ? " - cosmetic wear" : "")}",
                PartKind.Motherboard => Best == null ? "-"
                    : $"{(A("ramslots").Length > 0 ? $"{A("ramslots")} RAM slots" : "RAM slots n/a")}" +
                      $"{(A("form").Length > 0 ? $" - {A("form")}" : "")}",
                PartKind.Charger => Best == null ? "-"
                    : $"{(A("cbrand").Length > 0 ? A("cbrand") : "brand n/a")}" +
                      $"{(A("cconn").Length > 0 ? $" - {A("cconn")}" : "")}" +
                      $"{(A("cuniversal").Length > 0 ? " - universal" : "")}",
                PartKind.Laptop => Point is { AvgLow3: > 0 }
                    ? $"{LaptopGpuScore:0} GPU - {LaptopPtsPer100:0.0} pts/$100"
                    : $"{LaptopGpuScore:0} GPU",
                PartKind.Accessory => Best == null ? "-" : AccessorySpec(),
                _ => "",
            };
        }
    }

    /// <summary>v7.5: the order the accessory details are read in for the spec
    /// line and the listings drawer.</summary>
    private static readonly string[] AccessoryDetailKeys =
    {
        "bus", "fan_size", "lighting", "pack", "size", "conductivity", "sizes", "length", "width", "color",
        "wifi_standard", "speed", "bluetooth", "ports", "power", "memory", "connectors", "gauge",
    };

    /// <summary>v7.5: the accessory series' spec line, read from the listing's
    /// stored details (fan size, lighting, pack size, conductivity, ...). The
    /// v7.4 switch knew four series by name; this reads whatever the mapper
    /// recorded, so every new series gets a line too.</summary>
    public string AccessorySpec() => DetailLine(Best!, false);

    /// <summary>The stored details of one listing as one compact line
    /// ("120 mm · ARGB · 3 pcs · free shipping").</summary>
    public static string DetailLine(ListingSnapshotRow row, bool storeOnly)
    {
        if (!row.Source.Equals("ebay", StringComparison.OrdinalIgnoreCase) || !storeOnly)
        {
            var specs = row.Specs is { Length: > 0 } raw ? Core.Scraping.ScrapeSpecsCodec.Decode(raw) : null;
            var bits = new List<string>();
            if (specs != null)
            {
                var keys = storeOnly
                    ? new[] { "side_panel", "board_fit", "fans_included", "fan_size", "lighting", "pack", "conductivity", "size", "length", "width", "color", "ports", "power", "memory", "connectors", "gauge", "wifi_standard", "speed", "bluetooth", "bus", "delivery", "panel_type", "refresh_hz", "socket", "memory_slots" }
                        .Concat(AccessoryDetailKeys.Where(k => !storeOnly)).Distinct().ToArray()
                    : AccessoryDetailKeys;
                foreach (var k in keys)
                    if (specs.TryGetValue(k, out var v) && v.Length > 0 && !bits.Contains(v)) bits.Add(v);
            }
            if (storeOnly && row.Ship >= 0 && row.ShipZip is { Length: > 0 } zip) bits.Add($"ships to {zip}");
            return string.Join(" · ", bits);
        }
        return "";
    }
    /// <summary>v7.4: local-store badge ("NEWEGG", "ALIEXPRESS") - empty for the
    /// eBay rows so the list stays unchanged for the existing data.</summary>
    public string SourceBadge => Best is { Source: { Length: > 0 } src } && !src.Equals("ebay", StringComparison.OrdinalIgnoreCase)
        ? src.ToUpperInvariant()
        : "";

    public string SpecSubText => (SourceBadge.Length > 0 ? SourceBadge + "  " : "") + (Series.Kind switch
    {
        PartKind.Cooler => Best?.Attrs is { Length: > 0 } a1 && (PartListing.AttrOf(a1, "argb")?.Length > 0)
            ? "ARGB lighting" : "",
        PartKind.Case => Best?.Attrs is { Length: > 0 } a2
            ? $"{(PartListing.AttrOf(a2, "fans") is { Length: > 0 } f ? $"{f} fans" : "fans n/a")}" +
              $"{(PartListing.AttrOf(a2, "fanargb") is { Length: > 0 } ? " ARGB" : "")}"
            : "",
        PartKind.Laptop => LaptopCpu + StateText + ChargerNeedText,
        _ => "",
    });

    /// <summary>v6.3: the charger the machine needs when it ships without one -
    /// "needs 180W barrel" - so the separate charger page has a target.</summary>
    public string ChargerNeedText
    {
        get
        {
            if (Series.Kind != PartKind.Laptop) return "";
            var a = Best?.Attrs ?? "";
            var have = PartListing.AttrOf(a, "charger") ?? "";
            if (have == "yes") return "";
            var brand = PartListing.AttrOf(a, "brand") ?? "";
            var need = LaptopChargerCatalog.Required(brand, Series.CapacityLabel);
            return string.IsNullOrEmpty(need) ? "" : $" - needs {need}";
        }
    }

    private Core.LaptopModel? LaptopModel => Series.Kind == PartKind.Laptop ? Core.LaptopCatalog.Find(Series.Id) : null;
    /// <summary>v6.1: catalog models carry their own anchored GPU score; the
    /// generic per-family series read it from the listing attrs (the score table
    /// lives in LaptopCatalog.GpuScores).</summary>
    public double LaptopGpuScore => LaptopModel?.GpuScore
        ?? (double.TryParse(PartListing.AttrOf(Best?.Attrs, "gpuscore"), out var s) ? s : 0);
    public double LaptopCpuScore => LaptopModel?.Cgs
        ?? (double.TryParse(PartListing.AttrOf(Best?.Attrs, "cpuscore"), out var c) ? c : 0);
    /// <summary>v6.3: the price-to-performance figure the owner asked for - the
    /// anchored GPU score per $100 of the best live listing's landed total (the
    /// old version divided by the best-of-3 average, which is not the price you
    /// would pay for the row's machine).</summary>
    public double LaptopPtsPer100 => BestTotal is { } t && t > 0 && t < double.MaxValue
        ? LaptopGpuScore / t * 100.0 : 0;
    public string GpuScoreText => Series.Kind == PartKind.Laptop && LaptopGpuScore > 0 ? $"{LaptopGpuScore:0}" : "-";
    public string CpuScoreText => Series.Kind == PartKind.Laptop && LaptopCpuScore > 0 ? $"{LaptopCpuScore:0}" : "-";
    public string PtsPer100Text => Series.Kind == PartKind.Laptop && LaptopPtsPer100 > 0 ? $"{LaptopPtsPer100:0.0}" : "-";
    /// <summary>"Included" / "No - needs 180W barrel" / "?" - the charger question
    /// the owner wants answered in the list, not buried in the drawer.</summary>
    public string ChargerText
    {
        get
        {
            if (Series.Kind != PartKind.Laptop) return "";
            var a = Best?.Attrs ?? "";
            var have = PartListing.AttrOf(a, "charger") ?? "";
            var brand = PartListing.AttrOf(a, "brand") ?? "";
            var need = LaptopChargerCatalog.Required(brand, Series.CapacityLabel);
            if (have == "yes") return "Included";
            if (have == "no") return string.IsNullOrEmpty(need) ? "No" : $"No - needs {need}";
            return string.IsNullOrEmpty(need) ? "?" : $"? - needs {need}";
        }
    }
    public string LaptopCpu => LaptopModel?.Cpu ?? (PartListing.AttrOf(Best?.Attrs, "cpu") ?? "");
    public string StateText => Series.Kind == PartKind.Laptop
        ? (Best is { } b && b.Flag.StartsWith("state:", StringComparison.Ordinal)
            ? $" - {b.Flag["state:".Length..].Trim()}" : "")
        : "";

    public double KitGb => IsRam ? Series.CapacityGb : (Best?.CapacityGb ?? Series.CapacityGb);
    public string SticksText => !IsRam ? "-" : Best?.Sticks is { } n && n > 0 ? (n == 1 ? "1" : $"{n}x") : "-";
    public string SpeedText => !IsRam ? "-" : Best?.SpeedMt is { } m and > 0 ? $"{m}" : "-";
    public string CapText => IsRam ? Series.CapacityLabel
        : (Best?.CapacityGb is { } gb and > 0 ? FormatCap(gb) : FormatCap(Series.CapacityGb));

    private static string FormatCap(double gb) => gb >= 1000 ? $"{gb / 1000.0:0.#} TB" : $"{gb:0} GB";

    /// <summary>RAM only: best listing's $/GB - the RAM list's default sort (user spec).</summary>
    public double PerGbValue => IsRam
        ? (Best?.PerGb ?? Point?.Low1PerGb ?? double.MaxValue)
        : double.MaxValue;
    public string PerGbText => PerGbValue is double.MaxValue ? "-" : $"${PerGbValue:F2}";
    /// <summary>Cheapest clean live listing total (item + shipping) - the sort key
    /// AND the displayed number behind the Best price column. v6.1.1: shipping is
    /// back inside the displayed total (the v5.1 change made the column show the
    /// bare item price, which read like every price on the page being wrong); the
    /// separate inline ship tag stays gone, so shipping is never shown twice.</summary>
    public double BestTotal => Best?.Total ?? (Point?.Low1Total ?? double.MaxValue);
    public string BestTotalText => Best switch
    {
        { } b => $"${b.Total:F2}",
        null => Point != null ? $"${Point.Low1Total:F2}*" : "-",
    };
    /// <summary>Drives only: best listing's $/TB. RAM rows never surface this (v1.6+).</summary>
    public double PerTb => !IsRam && (Best?.PerGb ?? Point?.Low1PerGb) is { } v
        ? Core.PartsCatalog.PerTb(v) : double.MaxValue;
    public string PerTbText => PerTb is double.MaxValue ? "-" : $"${PerTb:N0}";

    // ---------------- v6.4: laptop true cost ----------------
    private Dictionary<string, double> _chargerBests = new();

    /// <summary>Feeds the per-wattage charger best totals (loaded once per refresh)
    /// so laptop rows can compute true cost.</summary>
    public void InitChargerPrices(Dictionary<string, double> chargerBests) => _chargerBests = chargerBests;

    /// <summary>The live cheapest total of the charger series this machine needs
    /// (0 when it ships with its brick or when no charger is live).</summary>
    public double NeededChargerPrice
    {
        get
        {
            if (Series.Kind != PartKind.Laptop) return 0;
            var a = Best?.Attrs ?? "";
            var have = PartListing.AttrOf(a, "charger") ?? "";
            if (have == "yes") return 0;
            var brand = PartListing.AttrOf(a, "brand") ?? "";
            var seriesId = LaptopChargerCatalog.SeriesIdFor(brand, Series.CapacityLabel);
            return _chargerBests.TryGetValue(seriesId, out var price) ? price : 0;
        }
    }

    /// <summary>Best live machine total + the charger it needs = what you actually
    /// pay to start using it (the owner's "true cost" ask).</summary>
    public double TrueCost => Series.Kind == PartKind.Laptop && BestTotal is { } t && t < double.MaxValue
        ? t + NeededChargerPrice
        : double.MaxValue;

    public string TrueCostText
    {
        get
        {
            if (Series.Kind != PartKind.Laptop) return "-";
            if (BestTotal is double.MaxValue or double.NaN) return "-";
            var charger = NeededChargerPrice;
            return charger > 0 ? $"${BestTotal + charger:F2} (+${charger:F0})" : $"${BestTotal:F2}";
        }
    }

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

    /// <summary>v5.1: live clean backups from the last scan - the drawer's option
    /// count. RAM rows lead with this because the backup pool is the point.</summary>
    public int Backups => Snapshots.Count(s => !s.IsFlagged && s.IsLive);
    public string BackupsText => Backups.ToString();

    public string Url => Best?.Url ?? Point?.Low1Url ?? "";

    private static readonly IBrush DimBrush = new SolidColorBrush(Color.Parse("#FFA3A7B3"));
    private static readonly IBrush GoodBrush = new SolidColorBrush(Color.Parse("#FF4ADE80"));
    private static readonly IBrush BadBrush = new SolidColorBrush(Color.Parse("#FFF87171"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#FFFBBF24"));
}

public sealed class PartListingDisplay : System.ComponentModel.INotifyPropertyChanged
{
    public string RankText { get; set; } = "";
    public string Title { get; set; } = "";
    public string PriceText { get; set; } = "";
    public string ValueText { get; set; } = "";
    public string Url { get; set; } = "";
    public bool IsFlagged { get; set; }
    public string FlagText { get; set; } = "";
    /// <summary>v6.4: the listing's eBay thumbnail (loaded async, null = none).
    /// Display-only evidence - a missing or stock image is never a rejection.</summary>
    public string ThumbUrl { get; set; } = "";
    private Avalonia.Media.IImage? _thumb;
    public Avalonia.Media.IImage? Thumb
    {
        get => _thumb;
        set { _thumb = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Thumb))); }
    }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    /// <summary>The underlying snapshot (v2.3) - carries everything the Kick action
    /// needs to record the listing in kicked.db.</summary>
    public ListingSnapshotRow? Snapshot { get; set; }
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

    /// <summary>Raised when an async RefreshData finishes rebinding the grid - the
    /// window re-reads the page subtitle then (row counts arrive AFTER the switch).</summary>
    public event Action? DataLoaded;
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
        ShowDetails(false);
        ComboType.SelectionChanged += (_, _) => { RebuildSubFilter(); Rebuild(); };
        ComboSub.SelectionChanged += (_, _) => Rebuild();
        ComboMaxSticks.SelectionChanged += (_, _) => Rebuild();
        ComboGen.SelectionChanged += (_, _) => Rebuild();
        ComboModular.SelectionChanged += (_, _) => Rebuild();
        ComboCompleteness.SelectionChanged += (_, _) => Rebuild();
        ChkShowDefect.IsCheckedChanged += (_, _) => Rebuild();
        MaxPerTb.TextChanged += (_, _) => { _searchDebounce.Start(); };
        MinCap.TextChanged += (_, _) => { _searchDebounce.Start(); };
        MaxCap.TextChanged += (_, _) => { _searchDebounce.Start(); };
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); Rebuild(); };
        SearchBox.TextChanged += (_, _) => { _searchDebounce.Start(); };
        FilterReset.Click += (_, _) =>
        {
            SearchBox.Text = "";
            ComboMaxSticks.SelectedIndex = 0;
            MinCap.Text = ""; MaxCap.Text = "";
            ComboGen.SelectedIndex = 0;
            ComboModular.SelectedIndex = 0;
            ComboCompleteness.SelectedIndex = 0;
            ChkShowDefect.IsChecked = false;
            MaxPerTb.Text = "";
            RebuildSubFilter();
            Rebuild();
        };
        ChkShowFlagged.IsCheckedChanged += (_, _) =>
        {
            if (_selected != null) RebuildListings(_selected.Series.Id);
        };
        ChkShowEmpty.IsCheckedChanged += (_, _) => Rebuild();
        BtnOpenLowest.Click += (_, _) => OpenSelected();
        BtnUndoKick.Click += OnUndoKick;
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
        var cooler = kind == PartKind.Cooler;
        var pcCase = kind == PartKind.Case;
        var monitor = kind == PartKind.Monitor;
        var laptop = kind == PartKind.Laptop;
        var charger = kind == PartKind.Charger;
        var accessory = kind == PartKind.Accessory;
        TypeLabel.Text = ram ? "RAM type" : psu ? "Form" : mobo ? "Category" : "Category";
        SubLabel.Text = psu ? "Wattage" : mobo ? "Form factor" : "Capacity";
        var other = cooler || pcCase || monitor || laptop || charger || accessory;
        SticksPanel.IsVisible = ram;
        CapacityPanel.IsVisible = ram;
        GenPanel.IsVisible = false;
        ModularPanel.IsVisible = psu;
        SubPanel.IsVisible = !ram && !other;
        PerTbPanel.IsVisible = !ram && !psu && !mobo && !other;
        Column("$/TB").IsVisible = !ram && !psu && !mobo && !other;
        Column("$/GB").IsVisible = ram;
        Column("Capacity").IsVisible = !psu && !mobo && !other;
        Column("Sticks").IsVisible = ram;
        Column("Speed").IsVisible = ram;
        Column("True cost").IsVisible = laptop;
        // v6.0 kinds: the spec column shows sockets/ARGB (coolers), form
        // factor/bays/glass/fans (cases), refresh/panel (monitors) and the
        // laptop's GPU/pts/state. v6.3: motherboards use it for RAM slots too.
        Column("Spec").IsVisible = other || mobo;
        // v6.3: laptop-only score/value/charger columns.
        Column("GPU").IsVisible = laptop;
        Column("CPU").IsVisible = laptop;
        Column("Pts/$100").IsVisible = laptop;
        Column("Charger").IsVisible = laptop;
        ChkShowDefect.IsVisible = monitor;
        ChkShowDefect.IsChecked = false;
        CompletenessPanel.IsVisible = laptop;
        ComboCompleteness.SelectedIndex = 0;
        // v5.1: RAM leads with the backup pool; the old "Listings" count duplicated it.
        Column("Listings").IsVisible = !ram;
        Column("Backups").IsVisible = true;
        SearchBox.Watermark = ram ? "Search DDR4, 2x8GB, 3200, Samsung..."
            : psu ? "Search 650W, Corsair, EVGA..."
            : mobo ? "Search LGA 1700, Z690, ASUS..."
            : cooler ? "Search Peerless, AK620, AIO, AM5..."
            : pcCase ? "Search ATX, mesh, glass, 4 fans..."
            : monitor ? "Search 27, 1440p, 165Hz, OLED..."
            : laptop ? "Search Legion, Nitro, Katana, 3060..."
            : charger ? "Search 180W, Dell, USB-C, slim tip..."
            : accessory ? "Search Wi-Fi, fans, paste, ties, extensions, heatsinks, ARGB..."
            : "Search NVMe, 1TB, Samsung...";

        ComboType.Items.Clear();
        if (cooler || pcCase || monitor || laptop || charger)
            TypePanel.IsVisible = false;
        else if (accessory)
        {
            // v7.8: the category picker names the family too, so the new scrape
            // categories (paste, ties, cable extensions, heatsinks, controllers)
            // are visible as categories instead of hiding behind one "accessory" list.
            // "All accessory types" is the default so every family is visible at once.
            ComboType.Items.Add(new ComboBoxItem { Content = "All accessory types", Tag = "" });
            foreach (var t in Core.PartsCatalog.AccessorySeries)
                ComboType.Items.Add(new ComboBoxItem
                {
                    Content = $"{Core.PartsCatalog.AccessoryFamily(t)} - {t.Name}", Tag = t.Id,
                });
            ComboType.SelectedIndex = 0;
        }
        else if (kind == PartKind.Psu)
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
            if (ram)
            {
                // v5.0: an "All types" entry shows every family at once (the table has
                // room for all 41 capacities and it is the fastest way to compare).
                ComboType.Items.Add(new ComboBoxItem { Content = "All types", Tag = "" });
                foreach (var t in Core.PartsCatalog.RamTypes)
                    ComboType.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
                ComboType.SelectedIndex = 0;
            }
            else
            {
                foreach (var t in Core.PartsCatalog.DriveTypes)
                    ComboType.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
                ComboType.SelectedIndex = Array.FindIndex(Core.PartsCatalog.DriveTypes, t => t.Id == "nvme");
            }
        }
        UpdateUndoButton();
        SortHint.Text = ram ? "Sorted by $/GB (best value first) - click a column header to re-sort"
            : laptop ? "Sorted by GPU pts/$100 (best value first) - click a column header to re-sort"
            : "Lowest price first - click a column header to re-sort";
        _ready = true;
        RebuildSubFilter();
    }

    private string? SelectedTypeId => (ComboType.SelectedItem as ComboBoxItem)?.Tag?.ToString();
    private string? SelectedSub => (ComboSub.SelectedItem as ComboBoxItem)?.Content?.ToString();
    private int MaxSticks => ComboMaxSticks.SelectedIndex switch { 1 => 1, 2 => 2, 3 => 4, 4 => 8, _ => 0 };
    /// <summary>NVMe generation filter (v3.2): 0 = any, else 3/4/5. With the gen as a
    /// series dimension this filters whole ROWS - every "NVMe Gen4 <cap>" entry at
    /// once, exactly the "see them all and filter by them" ask.</summary>
    private int SelectedGen => ComboGen.SelectedIndex switch { 1 => 3, 2 => 4, 3 => 5, _ => 0 };
    /// <summary>PSU modular filter (v3.0): "" = any, else "full"/"semi"/"non".</summary>
    private string SelectedModular => ComboModular.SelectedIndex switch { 1 => "full", 2 => "semi", 3 => "non", _ => "" };
    /// <summary>v6.3 laptop completeness filter: "complete" (default), "incomplete"
    /// (working machines missing parts) or "all".</summary>
    private string CompletenessFilter => ComboCompleteness.SelectedIndex switch { 1 => "incomplete", 2 => "all", _ => "complete" };

    private DataGridColumn Column(string header) =>
        Grid.Columns.First(c => (c.Header is TextBlock tb ? tb.Text : c.Header as string) == header);

    private void RebuildSubFilter()
    {
        var id = SelectedTypeId;
        // v3.2: the PCIe-gen filter exists for the NVMe type (the generation is a
        // series dimension - the filter hides whole gen rows).
        GenPanel.IsVisible = _kind == PartKind.Drive && id == "nvme";
        ComboSub.Items.Clear();
        ComboSub.Items.Add(new ComboBoxItem { Content = "All" });
        if (_kind == PartKind.Psu)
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
        PartKind.Cooler => Core.PartsCatalog.CoolerSeries,
        PartKind.Case => Core.PartsCatalog.CaseSeries,
        PartKind.Monitor => Core.PartsCatalog.MonitorSeries,
        PartKind.Laptop => Core.LaptopCatalog.AllSeries,
        PartKind.Charger => Core.PartsCatalog.ChargerSeries,
        PartKind.Accessory => Core.PartsCatalog.AccessorySeries,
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
            var chargerBests = new Dictionary<string, double>();
            var rows = await Task.Run(() =>
            {
                var byId = AppServices.Database.LatestPoints(null)
                    .Where(p => ids.Contains(p.ModelId))
                    .ToDictionary(p => p.ModelId, p => p);
                var weekAgo = AppServices.Database.PointsAtOrBefore(ids, DateTime.UtcNow.AddDays(-7), null);
                var lowSnaps = AppServices.Database.LatestSnapshotsBatch(ids, 20);
                // v6.4: the laptop page also loads the charger-series bests so each
                // row can show TRUE cost (machine + the charger it needs at live prices).
                if (_kind == PartKind.Laptop)
                {
                    var chargerSnaps = AppServices.Database.LatestSnapshotsBatch(
                        Core.PartsCatalog.ChargerSeries.Select(x => x.Id).ToList(), 3);
                    foreach (var (chargerId, list) in chargerSnaps)
                    {
                        var best = list.Where(x => !x.IsFlagged && x.IsLive).OrderBy(x => x.Total).FirstOrDefault();
                        if (best != null) chargerBests[chargerId] = best.Total;
                    }
                }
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
            foreach (var r in _all.Where(r => r.Series.Kind == PartKind.Laptop))
                r.InitChargerPrices(chargerBests);
            Rebuild();
            DataLoaded?.Invoke();
        }
    }

    /// <summary>One-line summary for the window subtitle.</summary>
    public string SummaryText()
    {
        var withData = _all.Count(r => r.Point != null);
        var kindName = _kind switch
        {
            PartKind.Ram => "RAM capacities",
            PartKind.Psu => "PSU wattages",
            PartKind.Motherboard => "sockets",
            PartKind.Cooler => "cooler classes",
            PartKind.Case => "case form factors",
            PartKind.Monitor => "monitor bands",
            PartKind.Laptop => "laptop GPU families",
            PartKind.Charger => "charger wattages",
            _ => "drive buckets",
        };
        return $"{_all.Count} {kindName} tracked | {withData} with a live listing";
    }

    /// <summary>Picks the best snapshot for a row: the cheapest clean LIVE listing
    /// (v2.2 RAM: the row's series IS one exact kit config, so there is no pool
    /// filtering left - sticks/speed/capacity are properties of the row itself;
    /// the max-sticks/capacity/speed filters hide whole ROWS instead).
    /// v3.2: the NVMe PCIe-gen filter now hides whole ROWS too (the generation is a
    /// series dimension - "NVMe Gen4 1TB" - so a row's pool is already gen-pure);
    /// the modular/form-factor listing filters remain pool filters.</summary>
    private static ListingSnapshotRow? PickBest(PartsRow r, string? formFactor, string modularFilter = "", int maxSticks = 0,
        string completeness = "complete")
    {
        IEnumerable<ListingSnapshotRow> pool;
        // v6.3 (owner ask: "working ones that are missing parts as well, I wanted
        // to be able to look at those"): incomplete-but-working laptops are
        // flagged with a "state: ..." reason. They are hidden from the regular
        // best-price pool; the Completeness filter can shop them explicitly.
        if (r.Series.Kind == PartKind.Laptop && completeness is "incomplete" or "all")
        {
            pool = r.Snapshots.Where(s => s.IsLive && (completeness == "all" || s.IsFlagged) &&
                                          (!s.IsFlagged || s.Flag.StartsWith("state:", StringComparison.Ordinal)));
        }
        else
        {
            pool = r.Snapshots.Where(s => !s.IsFlagged);
        }
        // v6.1.2: the browser and the wizard now agree on liveness - only listings
        // that have not ended can be the row's Best (the wizard pricing an ended
        // HDD the browser could not show was the owner's report).
        pool = pool.Where(s => s.IsLive);
        // v5.0: max sticks is a listing filter (kit composition is a listing attribute).
        if (maxSticks > 0 && r.Series.Kind == PartKind.Ram)
            pool = pool.Where(s => !s.Sticks.HasValue || s.Sticks.Value <= maxSticks);
        if (r.Series.Kind == PartKind.Motherboard && formFactor is { Length: > 0 } ff)
            pool = pool.Where(s => s.FormFactor == ff);
        // v3.0/v3.2: PSU modular filter (listing attribute).
        if (modularFilter.Length > 0)
            pool = pool.Where(s => (s.ModularType ?? "") == modularFilter ||
                                   (modularFilter == "non" && string.IsNullOrEmpty(s.ModularType)));
        // v7.5: a listing whose shipping cost is unknown never outranks one with a
        // known cost - "?" must not read as "cheapest". Ties go to the lower total.
        return pool.OrderBy(s => s.Ship < 0 ? 1 : 0).ThenBy(s => s.Total).FirstOrDefault();
    }

    /// <summary>True when the snapshot's listing has not ended (Buy-It-Now listings
    /// roll their end date forward, so a past date means it is really gone).</summary>
    private static bool IsLive(ListingSnapshotRow s) => s.IsLive;

    private bool SeriesMatches(PartsRow r)
    {
        var s = r.Series;
        var typeId = SelectedTypeId;
        if (!string.IsNullOrEmpty(typeId) && s.TypeId != typeId) return false;
        // v3.2: NVMe generation ROW filter - the series dimension (all rows are
        // visible at "any", a Gen4 selection keeps exactly the Gen4 entries).
        if (_kind == PartKind.Drive && SelectedGen > 0 && s.Gen != SelectedGen) return false;
        var sub = SelectedSub;
        // v6.3: minor-defect monitor series are separate rows and hidden by
        // default - tick "Show minor-defect panels" to add them.
        if (_kind == PartKind.Monitor && s.Id.EndsWith("-defect", StringComparison.Ordinal) &&
            ChkShowDefect.IsChecked != true) return false;
        // v6.3: when shopping incomplete laptops, hide rows with no incomplete
        // live machine (nothing to show for that model).
        if (_kind == PartKind.Laptop && CompletenessFilter == "incomplete" &&
            !r.Snapshots.Any(x => x.IsLive && x.IsFlagged && x.Flag.StartsWith("state:", StringComparison.Ordinal)))
            return false;
        // Drives/PSUs: the sub combo narrows the capacity/wattage buckets (the series
        // dimension). RAM hides the sub combo entirely (v2.2 - the ranges below are it).
        if (!string.IsNullOrEmpty(sub) && sub != "All" && _kind is PartKind.Drive or PartKind.Psu)
        {
            if (s.CapacityLabel != sub) return false;
        }

        if (_kind == PartKind.Ram)
        {
            // v5.0: capacity range is a ROW filter (the series is the total capacity);
            // max sticks is a LISTING filter applied when the row's best listing is
            // picked (kit composition is a listing attribute now).
            if (GbFilter(MinCap, s.CapacityGb, fromBelow: true)) return false;
            if (GbFilter(MaxCap, s.CapacityGb, fromBelow: false)) return false;
        }

        // free-text search: series name or the best listing's title (brand, model...)
        var q = (SearchBox.Text ?? "").Trim().ToLowerInvariant();
        if (q.Length > 0)
        {
            var hay = (s.Name + " " + s.TypeName + " " + (r.Best?.Title ?? r.Point?.Low1Title ?? "") + " " +
                       (r.Best?.Attrs ?? "")).ToLowerInvariant();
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

    /// <summary>True when the value falls outside the [min,max] bound of a GB box.</summary>
    private static bool GbFilter(TextBox box, double valueGb, bool fromBelow)
    {
        var text = (box.Text ?? "").Trim().TrimStart('$').Replace("GB", "").Trim();
        if (text.Length == 0 || !double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var bound))
            return false;
        return fromBelow ? valueGb < bound : valueGb > bound;
    }

    private void Rebuild()
    {
        if (!_ready) return;
        string? form = _kind == PartKind.Motherboard && SelectedSub is "ATX" or "mATX" ? SelectedSub : null;
        var mod = _kind == PartKind.Psu ? SelectedModular : "";
        var completeness = _kind == PartKind.Laptop ? CompletenessFilter : "complete";
        foreach (var r in _all)
            r.Best = PickBest(r, form, mod, MaxSticks, completeness);

        // v5.0: series with no live listing and no recorded price point are hidden by
        // default (the attachment's "hide 0-listing series from the default table") -
        // the toolbar toggle brings them back for troubleshooting.
        var list = _all.Where(SeriesMatches)
            .Where(r => ChkShowEmpty.IsChecked == true || r.Point != null || r.Snapshots.Count > 0)
            .ToList();
        // Default order (user spec v2.2): RAM by $/GB ascending (best value first),
        // everything else by lowest price; unpriced rows sink to the bottom.
        if (_kind == PartKind.Ram)
            list.Sort((a, b) => a.PerGbValue.CompareTo(b.PerGbValue));
        else if (_kind == PartKind.Laptop)
            list.Sort((a, b) => b.LaptopPtsPer100.CompareTo(a.LaptopPtsPer100));   // GPU performance per $100, best first
        else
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
        var hiddenEmpty = _all.Count(r => SeriesMatches(r) && r.Point == null && r.Snapshots.Count == 0);
        CountText.Text = $"{_visible.Count} of {_all.Count} series" +
                         (hiddenEmpty > 0 && ChkShowEmpty.IsChecked != true
                             ? $" - {hiddenEmpty} empty hidden (tick 'Show empty series')"
                             : "");
        var best = _visible.Where(r => r.Best != null);
        BestValueText.Text = _kind switch
        {
            PartKind.Ram => best.OrderBy(r => r.PerGbValue).FirstOrDefault() is { } bv
                ? $"best value: {bv.Series.Name} - ${bv.PerGbValue:F2}/GB"
                : "no live listings match",
            PartKind.Drive => best.OrderBy(r => r.BestTotal).FirstOrDefault() is { } bd
                ? $"best value: {bd.Series.Name} - ${bd.PerTb:N0}/TB"
                : "no live listings match",
            PartKind.Laptop => best.OrderByDescending(r => r.LaptopPtsPer100).FirstOrDefault() is { } bl2
                ? $"best value: {bl2.Series.Name} - {bl2.LaptopPtsPer100:0.0} pts/$100"
                : "no live listings match",
            // Coolers, cases, monitors: no per-unit metric - the cheapest live wins.
            _ => best.OrderBy(r => r.BestTotal).FirstOrDefault() is { } bc
                ? $"cheapest live: {bc.Series.Name} - ${bc.BestTotal:F2}"
                : "no live listings match",
        };
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Grid.SelectedItem is PartsRow row)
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
        ChkShowFlagged.IsVisible = selected;
        DetailsPane.MinHeight = selected ? 120 : 58;
    }

private void LoadDetails(PartsRow row)
    {
        ShowDetails(true);
        var s = row.Series;
        _selected = row;
        DetailsName.Text = s.Name;
        var point = row.Point;
        DetailsSpecs.Text = row.Best == null
            ? "No live clean listing in the last scan - check flagged entries or rescan."
            : $"Best: {TruncTitle(row.Best.Title, 80)} | {point?.ListingsValid ?? 0} clean listings";
        BtnOpenLowest.IsEnabled = row.Best != null;
        BuildCompletionEstimate(row);
        RebuildListings(s.Id);
    }

    /// <summary>v6.4: the laptop "finish this machine" panel - for each part the
    /// seller says is missing, the live cheapest tracked part that fills the hole,
    /// plus the true-cost total (the owner's "add parts we already scraped to the
    /// laptops missing parts" direction, at live prices).</summary>
    private void BuildCompletionEstimate(PartsRow row)
    {
        CompletionBox.IsVisible = false;
        if (_kind != PartKind.Laptop || row.Best == null)
            return;
        var state = row.Best.Flag.StartsWith("state:", StringComparison.Ordinal)
            ? row.Best.Flag["state:".Length..].Split(";")[0]
            : "";
        var lines = new List<(string Line, double Price)>();
        double total = row.Best.Total;

        void AddPart(string missing, string seriesId, string label)
        {
            var best = AppServices.Database.LatestSnapshots(seriesId, 5)
                .Where(x => !x.IsFlagged && x.IsLive)
                .OrderBy(x => x.Total)
                .FirstOrDefault();
            if (best == null)
            {
                lines.Add(($"{label}: no live listing tracked - check the {missing} page", 0));
                return;
            }
            lines.Add(($"{label}: ${best.Total:F2} ({seriesId}, live cheapest)", best.Total));
            total += best.Total;
        }

        var flags = (state + "," + (PartListing.AttrOf(row.Best.Attrs, "state") ?? ""))
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (flags.Contains("noram")) AddPart("RAM", "ram-ddr4-16gb", "Missing RAM (16GB DDR4)");
        if (flags.Contains("nodrive")) AddPart("drive", "drv-nvme3-1tb", "Missing storage (1TB NVMe)");
        if (flags.Contains("nocharger") ||
            PartListing.AttrOf(row.Best.Attrs, "charger") == "no")
            AddPart("charger", LaptopChargerCatalog.SeriesIdFor(
                PartListing.AttrOf(row.Best.Attrs, "brand") ?? "", row.Series.CapacityLabel),
                "Missing charger");
        if (flags.Contains("nobattery") || flags.Contains("badbattery"))
            lines.Add(("Battery missing/worn: no tracked market - budget separately", 0));
        if (flags.Contains("noos"))
            lines.Add(("No OS: budget an install/license yourself", 0));

        if (lines.Count == 0)
        {
            CompletionBox.IsVisible = false;
            return;
        }
        CompletionList.ItemsSource = lines;
        CompletionTotal.Text = $"Machine ${row.Best.Total:F2} + parts ${total - row.Best.Total:F2} = ${total:F2} true cost";
        CompletionBox.IsVisible = true;
    }

    private static string TruncTitle(string t, int max) => t.Length <= max ? t : t[..(max - 1)] + "...";

    private void RebuildListings(string seriesId)
    {
        // Live listings only: ended items are hidden until the next scan refreshes them.
        // v7.5: cheapest first - clean listings, then listings with a known shipping
        // cost, then the total - so the drawer reads the same way whichever page a
        // listing came from and whichever store sold it (the stores print their
        // results in their own order, which is what made the list look shuffled).
        var snaps = AppServices.Database.LatestSnapshots(seriesId, 20)
            .Where(s => IsLive(s))
            .OrderBy(s => s.IsFlagged ? 1 : 0)
            .ThenBy(s => s.Ship < 0 ? 1 : 0)
            .ThenBy(s => s.Total)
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
                // v3.2: NVMe listings badge their generation (unstated = the Gen3
                // default the attribution applied).
                var gen = _kind == PartKind.Drive && SelectedTypeId == "nvme"
                    ? $" Gen{s.PcieGen ?? 3}" : "";
                var perTb = _kind == PartKind.Drive && s.PerGb is { } v
                    ? $"${Core.PartsCatalog.PerTb(v):N0}/TB"
                    : _kind == PartKind.Ram && s.PerGb is { } pg
                        ? $"${pg:F2}/GB"
                        : "";
                // v6.3: laptop charger/state and charger brand/connector ride the
                // drawer line so the buyer sees what the row's price includes.
                var lapBits = new List<string>();
                if (_kind == PartKind.Laptop)
                {
                    var ch = PartListing.AttrOf(s.Attrs, "charger");
                    if (ch == "yes") lapBits.Add("with charger");
                    else if (ch == "no") lapBits.Add("no charger");
                    if (s.Flag.StartsWith("state:", StringComparison.Ordinal))
                        lapBits.Add(s.Flag["state:".Length..].Split(';')[0].Trim());
                }
                if (_kind == PartKind.Charger)
                {
                    var cb = PartListing.AttrOf(s.Attrs, "cbrand");
                    var cc = PartListing.AttrOf(s.Attrs, "cconn");
                    if (cb is { Length: > 0 }) lapBits.Add(cb);
                    if (cc is { Length: > 0 }) lapBits.Add(cc);
                }
                var lap = lapBits.Count > 0 ? $" [{string.Join(", ", lapBits)}]" : "";
                // v7.5: a store listing shows where it comes from and its details.
                var store = s.Source.Equals("ebay", StringComparison.OrdinalIgnoreCase)
                    ? ""
                    : "  [" + s.Source.ToUpperInvariant() + (PartsRow.DetailLine(s, true) is { Length: > 0 } d ? " · " + d : "") + "]";
                var lots = s.LotCount > 1 ? $"  pack of {s.LotCount}" : "";
                return new PartListingDisplay
                {
                    RankText = s.IsFlagged ? "\u26A0" : $"#{s.Rank}",
                    Title = s.Title + (cap.Length > 0 ? $"  [{cap}{sticks}{speed}{form}{gen}]" : "") + lap + lots + store,
                    PriceText = s.Ship < 0
                        ? $"${s.Price:F2} + ?ship"
                        : $"${s.Price:F2} + {(s.Ship <= 0 ? "free" : $"${s.Ship:F2}")} = ${s.Total:F2}",
                    ValueText = perTb,
                    Url = s.Url,
                    IsFlagged = s.IsFlagged,
                    FlagText = s.IsFlagged ? "Review: " + s.Flag : "",
                    Snapshot = s,
                    ThumbUrl = s.ThumbUrl,
                };
            }).ToList();
        // v6.4: load the drawer's thumbnails off the UI thread (disk cache first,
        // eBay CDN second). A missing image is fine - nothing is ever rejected for it.
        _ = LoadThumbsAsync(ListingsList.ItemsSource.OfType<PartListingDisplay>());
    }

    /// <summary>Downloads/caches the drawer thumbnails and pushes them onto the
    /// display objects as they arrive (each row updates itself via INotifyPropertyChanged).</summary>
    private async Task LoadThumbsAsync(IEnumerable<PartListingDisplay> displays)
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
            catch { /* not a decodable image - show nothing, reject nothing */ }
        }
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

    /// <summary>v2.3: manually kick one listing - gone from the list, the calculations
    /// and future scans, recorded in kicked.db (v6.4: with a REASON and an undo).
    /// The reason is the data the filter fixes are mined from.</summary>
    private async void OnKickListing(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PartListingDisplay { Snapshot: { } snap } })
        {
            var kindLabel = _kind switch
            {
                PartKind.Ram => "RAM",
                PartKind.Drive => "Drive",
                PartKind.Psu => "PSU",
                PartKind.Motherboard => "Board",
                PartKind.Cooler => "Cooler",
                PartKind.Case => "Case",
                PartKind.Monitor => "Monitor",
                PartKind.Laptop => "Laptop",
                PartKind.Charger => "Charger",
                _ => "Part",
            };
            var series = _selected?.Series;
            var dialog = new KickDialog();
            dialog.Load(snap, series?.Name ?? kindLabel);
            var confirmed = await dialog.ShowDialog<bool>(App.MainWindowInstance!);
            if (!confirmed) return;
            ListingKick.Kick(snap, kindLabel, series?.Id ?? "", series?.Name ?? "", dialog.Reason);
            UpdateUndoButton();
            RefreshData();
            if (series != null) RebuildListings(series.Id);
        }
    }

    /// <summary>v6.4: shows/hides the "Undo last kick" button (misclick safety).</summary>
    private void UpdateUndoButton()
    {
        BtnUndoKick.IsVisible = ListingKick.CanUndo;
        if (ListingKick.CanUndo)
            BtnUndoKick.Content = "Undo: " + ListingKick.UndoPreview;
    }

    private void OnUndoKick(object? sender, RoutedEventArgs e)
    {
        var restored = ListingKick.UndoLast();
        if (restored >= 0)
            SortHint.Text = $"Undo restored {restored} row(s) - the listing is back exactly as it was.";
        UpdateUndoButton();
        RefreshData();
        if (_selected != null) RebuildListings(_selected.Series.Id);
    }
}
