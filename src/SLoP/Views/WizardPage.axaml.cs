using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SLoP.Core;

namespace SLoP.Views;

/// <summary>
/// v4.1 - the build wizard, rebuilt as a run-through flow: Goal -> (Owned) ->
/// Requirements -> a separate results page. Every entry into the page starts a
/// fresh wizard (MainWindow calls <see cref="StartFresh"/> on navigation).
///
/// Results are compact title cards first; clicking one opens the full build
/// detail, and every part there has a "Peek" button that opens a mini parts
/// list (similar parts + the live listing backups) without leaving the wizard.
/// The solver's default card is the best price-to-performance build under
/// budget, with a separate minimum-spend card for the price floor.
/// </summary>
public partial class WizardPage : UserControl
{
    /// <summary>The session compare tray: pinned builds survive page switches
    /// and re-solves (the sheet's "across multiple wizard runs").</summary>
    private static readonly List<PinnedBuild> Pinned = new();

    private static readonly string[] RamSteps = { "8", "16", "32", "64", "128" };
    private static readonly string[] RamTooltips =
    {
        "8 GB: unusable for modern gaming - half a game or 2 Chrome tabs.",
        "16 GB: barely enough - games only, light titles, close background apps.",
        "32 GB: ideal - big modern games + Discord, browser tabs, and everything open at once.",
        "64 GB: specialty use cases - heavy video editing, VMs, modding.",
        "128 GB+: local AI enthusiasts - running local LLMs, heavy simulation, workstation loads.",
    };
    private static readonly (string text, string label)[] SliderTexts =
    {
        ("-2", "Max eye-candy / ultra 60 FPS"),
        ("-1", "Visuals-first / high-ultra"),
        ("0", "Adaptive / mixed (default)"),
        ("+1", "Smoothness-first / medium-high"),
        ("+2", "Competitive / low settings max FPS"),
    };
    private static readonly (string key, string label)[] MultiModes =
    {
        ("size", "Size match only"),
        ("size-res", "Size + resolution match"),
        ("trifecta", "Exact trifecta (size + res + Hz)"),
        ("custom", "Custom per-display"),
    };

    private static readonly (WizardSlot slot, string label)[] SlotOrder =
    {
        (WizardSlot.Gpu, "GPU"), (WizardSlot.Cpu, "CPU"), (WizardSlot.Motherboard, "Motherboard"),
        (WizardSlot.Ram, "RAM"), (WizardSlot.Storage, "Storage"), (WizardSlot.Psu, "PSU"),
        (WizardSlot.Case, "Case"), (WizardSlot.Cooler, "Cooler"), (WizardSlot.Monitor, "Monitor"),
        (WizardSlot.Extras, "Extras"),
    };

    private readonly Dictionary<WizardSlot, SlotState> _slots = WizardPresets.SlotsFor(WizardPresets.FullPc);
    private readonly Dictionary<WizardSlot, string> _owned = new();
    private readonly Dictionary<WizardSlot, ToggleButton[]> _slotButtons = new();

    private WizardRequest? _lastRequest;
    private WizardResult? _lastResult;
    private WizardSolver? _solver;
    private int _presetIndex;
    private int _step = 1;
    private bool _ready;

    // Step 3 state (chips are rebuilt from these).
    private string _workload = "Gaming";
    private int _slider;
    private int _ramGb = 32;
    private int _monitorSize = 27;
    private int _monitorCount = 1;
    private int _secondarySize = 24;
    private string _multiMode = "size-res";
    private string _res = "1080p";
    private string _refresh = "90-120";
    private bool _allowDefects;
    private bool _allowAio;
    private string _storageTier = "1tb-nvme";
    private bool _m2Override;
    private int _gameTb;
    private bool _gameSsd = true;
    private bool _gameHdd = true;
    private bool _requirementsFirst;
    private readonly Flyout _storageWarningFlyout = new() { Placement = PlacementMode.Bottom };

    // Overlay state.
    private string? _openArchetype;
    private WizardSlot _peekSlot;
    private string _peekPartId = "";
    private FlyoutBase? _openFlyout;

    // v7.3 modes.
    private WizardMode _mode = WizardMode.Guided;
    private readonly HashSet<string> _guidedGames = new(StringComparer.OrdinalIgnoreCase) { "Fortnite", "Valorant" };
    private string _guidedRes = "1080p";
    private string _guidedRefresh = "90-120";
    private GuidedBuildResult? _guidedResult;
    private WizardMatrix? _matrix;
    private BuildCandidate? _proSelected;

    public WizardPage()
    {
        InitializeComponent();
        BuildPresetButtons();
        BuildSlotGrid();
        BuildGuidedPanels();
        Wire();
        _ready = true;
        StartFresh();
    }

    /// <summary>Called by the main window every time the wizard page is opened:
    /// the wizard starts fresh (the owner's request - "when you come back to it
    /// again it starts a fresh wizard"). Pinned builds in the compare tray are
    /// session state and deliberately survive.</summary>
    public void StartFresh()
    {
        _lastRequest = null;
        _lastResult = null;
        _solver = null;
        _presetIndex = 0;
        _owned.Clear();
        _workload = "Gaming";
        _slider = 0;
        _ramGb = 32;
        _monitorSize = 27;
        _monitorCount = 1;
        _secondarySize = 24;
        _multiMode = "size-res";
        _res = "1080p";
        _refresh = "90-120";
        _allowDefects = false;
        _allowAio = false;
        _storageTier = "1tb-nvme";
        _m2Override = false;
        _gameTb = 0;
        _gameSsd = true;
        _gameHdd = true;
        _requirementsFirst = false;

        foreach (var (slot, _) in SlotOrder)
            _slots[slot] = WizardPresets.SlotsFor(WizardPresets.FullPc)[slot];

        BudgetBox.Text = "800";
        ChkAdvanced.IsChecked = false;
        ChkAio.IsChecked = false;
        SlotGrid.IsVisible = false;
        BuildPresetButtons();
        SyncSlotGrid();
        RebuildOwnedPickers();
        RebuildStep3();
        BuildCards.Children.Clear();
        WhatIfList.Children.Clear();
        WhatIfDrawer.IsVisible = false;
        ResultsPanel.IsVisible = false;
        GuidedResultsPanel.IsVisible = false;
        ProResultsPanel.IsVisible = false;
        SolveStatus.Text = "";
        OverlayHost.IsVisible = false;
        _openArchetype = null;
        _peekPartId = "";
        _mode = WizardMode.Guided;
        _guidedResult = null;
        _matrix = null;
        _proSelected = null;
        _guidedGames.Clear();
        _guidedGames.Add("Fortnite");
        _guidedGames.Add("Valorant");
        _guidedRes = "1080p";
        _guidedRefresh = "90-120";
        GuidedBudgetBox.Text = "800";
        ChkGuidedUsed.IsChecked = true;
        ModeGuided.IsChecked = true;
        ModePro.IsChecked = false;
        ModeClassic.IsChecked = false;
        ApplyModeVisibility();
        BuildGuidedPanels();
        ShowStep(1);
    }

    /// <summary>Dirty-page refresh after a scan: only re-solve when the results
    /// page is actually showing (the wizard form itself needs no data).</summary>
    public void RefreshData()
    {
        if (_step != 4 || _lastRequest == null) return;
        if (_mode == WizardMode.Pro) _ = SolveProAsync();
        else if (_mode == WizardMode.Guided) _ = SolveGuidedAsync();
        else _ = SolveAsync(keepExclusions: true);
    }

    /// <summary>Dev automation (--shots DIR): solves once with the current form
    /// values so the screenshot walk can capture a populated results page.</summary>
    public async Task SolveForShots()
    {
        if (_mode == WizardMode.Guided) await SolveGuidedAsync();
        else if (_mode == WizardMode.Pro) await SolveProAsync();
        else await SolveAsync(keepExclusions: true);
        await Task.Delay(400);
    }

    /// <summary>Dev automation: jump straight to a step (the form keeps its
    /// current values) so the screenshot walk can capture each screen.</summary>
    public void ShowStepForShots(int step) => ShowStep(step);

    /// <summary>Dev automation: apply the Upgrade preset and show the owned
    /// hardware step (the visual owned-part pickers).</summary>
    public void ShowOwnedStepForShots()
    {
        _presetIndex = 1;
        ApplyPreset(WizardPresets.Upgrade);
        ShowStep(2);
    }

    /// <summary>Dev automation: return to the Full PC preset and show a step.</summary>
    public void ShowFullPcStepForShots(int step)
    {
        _presetIndex = 0;
        ApplyPreset(WizardPresets.FullPc);
        ShowStep(step);
    }

    /// <summary>Dev automation: open an owned-part picker flyout (the visual
    /// category chips / name list) for a screenshot.</summary>
    public void OpenOwnedFlyoutForShots(WizardSlot slot)
    {
        var flyout = BuildOwnedFlyout(slot);
        _openFlyout = flyout;
        flyout.ShowAt(OwnedPickers);
    }

    /// <summary>Dev automation: switch to Pro, solve the performance map and
    /// leave the results page visible for a screenshot.</summary>
    public async Task SolveProForShots()
    {
        CloseOverlay();
        ModePro.IsChecked = true;
        _presetIndex = 0;
        ApplyPreset(WizardPresets.FullPc);
        ShowStep(3);
        await SolveProAsync();
        await Task.Delay(500);
    }

    /// <summary>Dev automation: open the first build's detail overlay.</summary>
    public void OpenFirstBuildForShots()
    {
        var b = _guidedResult?.AllBuilds.FirstOrDefault()
                ?? _lastResult?.Balanced ?? _lastResult?.AllBuilds.FirstOrDefault();
        if (b != null) OpenBuildDetail(b);
    }

    /// <summary>Dev automation: open the GPU part's peek overlay.</summary>
    public void OpenFirstPeekForShots()
    {
        var b = _guidedResult?.AllBuilds.FirstOrDefault()
                ?? _lastResult?.Balanced ?? _lastResult?.AllBuilds.FirstOrDefault();
        if (b == null) return;
        var pick = b.Parts.GetValueOrDefault(WizardSlot.Gpu) ?? b.Parts.Values.FirstOrDefault();
        if (pick != null) OpenPeek(pick.Slot, pick);
    }

    // ---------------- step navigation ----------------

    private bool AnyOwned => SlotOrder.Any(s => _slots[s.slot] == SlotState.Owned);

    /// <summary>v5.0: the tiny selection-time warning for HDD (performance) and
    /// M.2 SATA (compatibility) boot drives. The same warnings also ride on the
    /// solved part row.</summary>
    private void ShowStorageWarning(string tier)
    {
        string? message = tier switch
        {
            "2tb-hdd" or "4tb-hdd" =>
                "HDD boot drive: much slower boot and load times than an SSD. Fine for bulk storage, painful as the system drive.",
            "256gb-m2sata" or "1tb-m2sata" =>
            "M.2 SATA boot drive: confirm your board has an M.2 SATA (B-key/M-key SATA) slot - many M.2 slots are NVMe-only.",
            _ => null,
        };
        if (message == null) return;
        _storageWarningFlyout.Content = new TextBlock
        {
            Text = message, MaxWidth = 320, TextWrapping = TextWrapping.Wrap, FontSize = 11.5,
            Foreground = ResourceBrush("App.Warn"),
        };
        _storageWarningFlyout.ShowAt(StorageCombo);
    }

    private void ShowStep(int step)
    {
        _openFlyout?.Hide();
        _openFlyout = null;
        _step = step;
        Step1Panel.IsVisible = step == 1;
        Step2Panel.IsVisible = step == 2 && _mode != WizardMode.Guided;
        Step3Panel.IsVisible = step == 3 && _mode != WizardMode.Guided;
        ResultsPanel.IsVisible = step == 4 && _mode == WizardMode.Classic;
        GuidedResultsPanel.IsVisible = step == 4 && _mode == WizardMode.Guided;
        ProResultsPanel.IsVisible = step == 4 && _mode == WizardMode.Pro;
        StepFooter.IsVisible = step == 3 && _mode != WizardMode.Guided;
        UpdateHeader();
        BodyScroll.Offset = new Vector(0, 0);
    }

    /// <summary>v7.3: the mode picker changes which Step-1 panel is visible and
    /// which results page a solve lands on.</summary>
    private void SwitchMode(WizardMode mode)
    {
        if (!_ready) { _mode = mode; return; }
        _mode = mode;
        ApplyModeVisibility();
        // A result from another mode is not meaningful; go back to the start.
        if (_step == 4) ShowStep(1);
        UpdateHeader();
    }

    private void ApplyModeVisibility()
    {
        ClassicStartPanel.IsVisible = _mode != WizardMode.Guided;
        GuidedStartPanel.IsVisible = _mode == WizardMode.Guided;
    }

    private void UpdateHeader()
    {
        BtnHeaderBack.IsVisible = _step != 1;
        if (_mode == WizardMode.Guided)
        {
            if (_step == 1)
            {
                StepTitleText.Text = "What do you want to play?";
                StepSubText.Text = "Answer four questions. No sockets, no DDR generations - just what you play, your monitor and your budget.";
                StepCountText.Text = "Guided build";
            }
            else
            {
                StepTitleText.Text = "Your three builds";
                StepSubText.Text = "Good is the smart minimum, Better is the balanced pick, Best is the stretch. Every price is a live listing.";
                StepCountText.Text = "Results";
            }
            return;
        }
        if (_mode == WizardMode.Pro)
        {
            switch (_step)
            {
                case 1:
                    StepTitleText.Text = "Pro build - what are you building?";
                    StepSubText.Text = "Pick the slots you need and lock what you own. The results page is a performance map, not a single build.";
                    break;
                case 2:
                    StepTitleText.Text = "Lock in what you already own";
                    StepSubText.Text = "Owned parts cost $0 and still enforce their hard compatibility rules.";
                    break;
                case 3:
                    StepTitleText.Text = "Requirements and budget";
                    StepSubText.Text = "The map ignores the budget as a hard wall: every complete build is plotted, then the matrix picks the cheapest one per performance band.";
                    break;
                default:
                    StepTitleText.Text = "Performance map";
                    StepSubText.Text = "Every dot is a complete build. The dashed line is the cheapest build at each performance level.";
                    break;
            }
            var totalP = AnyOwned ? 3 : 2;
            var indexP = _step == 1 ? 1 : _step == 2 ? 2 : _step == 3 ? (AnyOwned ? 3 : 2) : 0;
            StepCountText.Text = _step == 4 ? "Results" : $"Step {indexP} of {totalP}";
            return;
        }
        switch (_step)
        {
            case 1:
                StepTitleText.Text = "What are you building?";
                StepSubText.Text = "Pick a preset, then flip any slot between NEED, OWNED and IGNORE.";
                break;
            case 2:
                StepTitleText.Text = "Lock in what you already own";
                StepSubText.Text = "Owned parts cost $0 and still enforce their hard compatibility rules.";
                break;
            case 3:
                StepTitleText.Text = "Your requirements";
                StepSubText.Text = "Budget is a ceiling, not a target - the wizard finds the best value under it.";
                break;
            default:
                StepTitleText.Text = "Your builds";
                StepSubText.Text = "Best value first. Click a build to see every part, its backups and the live listings.";
                break;
        }

        var total = AnyOwned ? 3 : 2;
        var index = _step == 1 ? 1 : _step == 2 ? 2 : _step == 3 ? (AnyOwned ? 3 : 2) : 0;
        StepCountText.Text = _step == 4 ? "Results" : $"Step {index} of {total}";
    }

    private void BackFromCurrentStep()
    {
        if (_step == 2) ShowStep(1);
        else if (_step == 3) ShowStep(AnyOwned ? 2 : 1);
        else if (_step == 4) ShowStep(3);
    }

    // ---------------- Step 1 ----------------

    private void BuildPresetButtons()
    {
        PresetPanel.Children.Clear();
        for (int i = 0; i < WizardPresets.All.Length; i++)
        {
            var (id, label, hint) = WizardPresets.All[i];
            var slots = WizardPresets.SlotsFor(id);
            var need = string.Join(", ", SlotOrder.Where(s => slots[s.slot] == SlotState.Need).Select(s => s.label));
            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(new TextBlock
            {
                Text = label, FontSize = 13, FontWeight = FontWeight.SemiBold,
                Foreground = ResourceBrush("App.Text"),
            });
            content.Children.Add(new TextBlock
            {
                Text = hint, FontSize = 10.5, Foreground = ResourceBrush("App.Faint"),
                TextWrapping = TextWrapping.Wrap, MaxWidth = 300,
            });
            content.Children.Add(new TextBlock
            {
                Text = "NEED: " + need, FontSize = 9.5, Foreground = ResourceBrush("App.Faint"),
                TextWrapping = TextWrapping.Wrap, MaxWidth = 300,
            });

            var b = new Button { Classes = { "preset" }, Content = content, Tag = id };
            if (i == _presetIndex) b.Classes.Add("selected");
            var idx = i;
            b.Click += (_, _) =>
            {
                _presetIndex = idx;
                ApplyPreset(id);
            };
            PresetPanel.Children.Add(b);
        }
    }

    private void ApplyPreset(string id)
    {
        foreach (var slot in SlotOrder) _slots[slot.slot] = WizardPresets.SlotsFor(id)[slot.slot];
        _owned.Clear();
        SyncSlotGrid();
        RebuildOwnedPickers();
        RebuildStep3();
        BuildPresetButtons();
        UpdateHeader();
    }

    private void BuildSlotGrid()
    {
        SlotRows.Children.Clear();
        _slotButtons.Clear();
        foreach (var (slot, label) in SlotOrder)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var name = new TextBlock
            {
                Text = label, Width = 96, FontSize = 11.5, Foreground = ResourceBrush("App.Dim"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(name);
            var buttons = new ToggleButton[3];
            for (int state = 0; state < 3; state++)
            {
                var st = (SlotState)state;
                var b = new ToggleButton
                {
                    Classes = { "seg" }, Content = st switch
                    {
                        SlotState.Need => "Need",
                        SlotState.Owned => "Owned",
                        _ => "Ignore",
                    },
                    Padding = new Thickness(10, 3.5), FontSize = 11,
                };
                ToolTip.SetTip(b, st switch
                {
                    SlotState.Need => "The solver picks and price-optimizes this slot from live listings",
                    SlotState.Owned => "You lock in your existing part ($0, compatibility still enforced)",
                    _ => "Excluded from the build and the budget",
                });
                b.IsCheckedChanged += (_, _) =>
                {
                    if (b.IsChecked != true) return;
                    foreach (var other in buttons) if (!ReferenceEquals(other, b)) other.IsChecked = false;
                    _slots[slot] = st;
                    if (st != SlotState.Owned) _owned.Remove(slot);
                    RebuildOwnedPickers();
                    RebuildStep3();
                    UpdateHeader();
                };
                buttons[state] = b;
                row.Children.Add(b);
            }
            _slotButtons[slot] = buttons;
            SlotRows.Children.Add(row);
        }
        SyncSlotGrid();
    }

    private void SyncSlotGrid()
    {
        foreach (var (slot, _) in SlotOrder)
            if (_slotButtons.TryGetValue(slot, out var buttons))
                for (int state = 0; state < 3; state++)
                    buttons[state].IsChecked = _slots[slot] == (SlotState)state;
    }

    // ---------------- Step 2: owned hardware ----------------

    private sealed record OwnedChoice(string Id, string Label, string Detail);

    private static List<OwnedChoice> OwnedChoices(WizardSlot slot) => slot switch
    {
        WizardSlot.Gpu => AppServices.Catalog.Models
            .Select(m => new OwnedChoice(m.Id, m.Name, $"{m.VramGb}GB {m.VramType} - score {PerfScores.GpuScore(m):0}"))
            .ToList(),
        WizardSlot.Cpu => Core.CpuCatalog.LoadDefault().Models
            .Select(m => new OwnedChoice(m.Id, m.Name, $"{m.Socket} - gaming {m.Cgs:0}"))
            .ToList(),
        WizardSlot.Motherboard => Core.PartsCatalog.MotherboardSeries
            .GroupBy(s => s.CapacityLabel)
            .Select(g => new OwnedChoice(g.First().Id, g.Key, "socket"))
            .ToList(),
        WizardSlot.Ram => Core.PartsCatalog.RamSeries
            .GroupBy(s => s.TypeName + "|" + s.CapacityLabel)
            .Select(g => new OwnedChoice(g.First().Id, $"{g.First().TypeName} - {g.First().CapacityLabel}",
                g.First().Sticks + " stick" + (g.First().Sticks > 1 ? "s" : "")))
            .ToList(),
        WizardSlot.Storage => Core.PartsCatalog.DriveSeries
            .GroupBy(s => s.TypeName + "|" + s.CapacityLabel)
            .Select(g => new OwnedChoice(g.First().Id, $"{g.First().TypeName} {g.First().CapacityLabel}", "owned drive"))
            .ToList(),
        WizardSlot.Psu => Core.PartsCatalog.PsuSeries
            .GroupBy(s => s.WattageW)
            .Select(g => new OwnedChoice(g.Key.ToString(), $"{g.Key}W PSU", "wattage"))
            .ToList(),
        _ => new List<OwnedChoice>(),
    };

    private static (string name, string detail)? OwnedDisplay(WizardSlot slot, string id)
    {
        switch (slot)
        {
            case WizardSlot.Gpu:
                var g = AppServices.Catalog.Find(id);
                return g == null ? null : (g.Name, $"{g.VramGb}GB {g.VramType} - score {PerfScores.GpuScore(g):0}");
            case WizardSlot.Cpu:
                var c = Core.CpuCatalog.LoadDefault().Find(id);
                return c == null ? null : (c.Name, $"{c.Socket} - gaming {c.Cgs:0} / work {c.Mts:0}");
            case WizardSlot.Motherboard:
                var m = Core.PartsCatalog.Find(id);
                return m == null ? null : (m.Name, "Socket " + m.CapacityLabel);
            case WizardSlot.Ram:
                var r = Core.PartsCatalog.Find(id);
                return r == null ? null : (r.Name, $"{r.TypeName} - {r.CapacityLabel}");
            case WizardSlot.Storage:
                var st = Core.PartsCatalog.Find(id);
                return st == null ? null : (st.Name, st.CapacityLabel);
            case WizardSlot.Psu:
                return int.TryParse(id, out var w) ? ($"{w}W PSU", $"{w}W") : null;
            default:
                return null;
        }
    }

    private static string SlotLabel(WizardSlot slot) =>
        slot == WizardSlot.GameStorage ? "Game storage" : SlotOrder.First(s => s.slot == slot).label;

    private void RebuildOwnedPickers()
    {
        OwnedPickers.Children.Clear();
        foreach (var (slot, _) in SlotOrder)
        {
            if (_slots[slot] != SlotState.Owned) continue;
            OwnedPickers.Children.Add(OwnedCard(slot));
        }
    }

    private Border OwnedCard(WizardSlot slot)
    {
        var card = new Border
        {
            Background = ResourceBrush("App.Inset"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            BorderBrush = ResourceBrush("App.BorderSoft"),
            BorderThickness = new Thickness(1),
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var left = new StackPanel { Spacing = 1 };
        left.Children.Add(new TextBlock
        {
            Text = SlotLabel(slot).ToUpperInvariant(), FontSize = 9, Foreground = ResourceBrush("App.Faint"),
            LetterSpacing = 0.6,
        });

        var selected = _owned.TryGetValue(slot, out var id) ? OwnedDisplay(slot, id) : null;
        var nameText = selected?.name ?? (slot is WizardSlot.Cooler or WizardSlot.Case or WizardSlot.Monitor
            ? "Owned - no details needed"
            : "Not selected yet");
        left.Children.Add(new TextBlock
        {
            Text = nameText, FontSize = 12.5, FontWeight = FontWeight.SemiBold,
            Foreground = selected == null && slot is not (WizardSlot.Cooler or WizardSlot.Case or WizardSlot.Monitor)
                ? ResourceBrush("App.Warn") : ResourceBrush("App.Text"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var detail = selected?.detail ?? (slot switch
        {
            WizardSlot.Monitor => "The target display sets its resolution and refresh",
            WizardSlot.Cooler => "Owned - cooler fit hooks are null-safe",
            WizardSlot.Case => "Owned - GPU length / cooler height checks pass when unknown",
            _ => "Pick the detail the solver needs",
        });
        left.Children.Add(new TextBlock
        {
            Text = detail, FontSize = 10.5, Foreground = ResourceBrush("App.Faint"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        grid.Children.Add(left);

        if (slot is not (WizardSlot.Cooler or WizardSlot.Case or WizardSlot.Monitor))
        {
            var change = new Button
            {
                Classes = { "pill" }, Content = selected == null ? "Choose" : "Change",
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
            };
            change.Click += (_, _) =>
            {
                var flyout = BuildOwnedFlyout(slot);
                _openFlyout = flyout;
                flyout.ShowAt(change);
            };
            Grid.SetColumn(change, 1);
            grid.Children.Add(change);
        }

        card.Child = grid;
        return card;
    }

    private Flyout BuildOwnedFlyout(WizardSlot slot)
    {
        var flyout = new Flyout { Placement = PlacementMode.Bottom };
        var choices = OwnedChoices(slot);

        if (slot is WizardSlot.Gpu or WizardSlot.Cpu)
        {
            var panel = new StackPanel { Spacing = 6, Width = 420 };
            panel.Children.Add(new TextBlock
            {
                Text = "Choose your " + SlotLabel(slot).ToLowerInvariant(), FontSize = 12.5, FontWeight = FontWeight.SemiBold,
            });
            var search = new TextBox { Watermark = "Search by name...", };
            panel.Children.Add(search);
            var scroll = new ScrollViewer { MaxHeight = 300 };
            var list = new StackPanel { Spacing = 2 };
            scroll.Content = list;
            panel.Children.Add(scroll);

            void Apply()
            {
                list.Children.Clear();
                var q = (search.Text ?? "").Trim();
                var filtered = (q.Length == 0 ? choices : choices.Where(c =>
                    c.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.Detail.Contains(q, StringComparison.OrdinalIgnoreCase))).Take(80).ToList();
                foreach (var c in filtered)
                {
                    var row = new Button
                    {
                        Classes = { "ghost" }, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(8, 5),
                    };
                    var stack = new StackPanel { Spacing = 0 };
                    stack.Children.Add(new TextBlock { Text = c.Label, FontSize = 12, FontWeight = FontWeight.SemiBold });
                    stack.Children.Add(new TextBlock { Text = c.Detail, FontSize = 10.5, Foreground = ResourceBrush("App.Faint") });
                    row.Content = stack;
                    row.Click += (_, _) =>
                    {
                        _owned[slot] = c.Id;
                        flyout.Hide();
                        RebuildOwnedPickers();
                    };
                    list.Children.Add(row);
                }
                if (filtered.Count == 0)
                    list.Children.Add(new TextBlock { Text = "No matching part.", FontSize = 11, Foreground = ResourceBrush("App.Faint") });
            }

            search.TextChanged += (_, _) => Apply();
            Apply();
            flyout.Content = panel;
        }
        else
        {
            var panel = new StackPanel { Spacing = 8, Width = 360 };
            panel.Children.Add(new TextBlock
            {
                Text = "Choose your " + SlotLabel(slot).ToLowerInvariant(), FontSize = 12.5, FontWeight = FontWeight.SemiBold,
            });
            var wrap = new WrapPanel();
            foreach (var c in choices)
            {
                var chip = Chip(c.Label, _owned.TryGetValue(slot, out var cur) && cur == c.Id, () =>
                {
                    _owned[slot] = c.Id;
                    flyout.Hide();
                    RebuildOwnedPickers();
                });
                wrap.Children.Add(chip);
            }
            panel.Children.Add(wrap);
            flyout.Content = panel;
        }

        return flyout;
    }

    private static ToggleButton Chip(string text, bool selected, Action action)
    {
        var b = new ToggleButton
        {
            Classes = { "seg" }, Content = text, Padding = new Thickness(9, 3.5),
            FontSize = 11.5, IsChecked = selected,
        };
        b.IsCheckedChanged += (_, _) =>
        {
            if (b.IsChecked == true) action();
        };
        return b;
    }

    // ---------------- Step 3 ----------------

    private void RebuildStep3()
    {
        if (!_ready) return;

        var gpuActive = _slots[WizardSlot.Gpu] != SlotState.Ignore;
        var cpuActive = _slots[WizardSlot.Cpu] != SlotState.Ignore;
        var ramActive = _slots[WizardSlot.Ram] != SlotState.Ignore;
        var coolerActive = _slots[WizardSlot.Cooler] != SlotState.Ignore;
        var monitorNeed = _slots[WizardSlot.Monitor] == SlotState.Need;

        TargetPanel.IsVisible = gpuActive || cpuActive || monitorNeed;
        MonitorPanel.IsVisible = monitorNeed;
        RamPanel.IsVisible = ramActive || cpuActive;
        CoolingPanel.IsVisible = cpuActive || coolerActive;
        StoragePanel.IsVisible = _slots[WizardSlot.Storage] == SlotState.Need;

        // Workload chips.
        WorkloadPanel.Children.Clear();
        foreach (var (key, label) in new[] { ("Gaming", "Gaming"), ("Hybrid", "Hybrid / streaming"), ("Workstation", "Workstation") })
            WorkloadPanel.Children.Add(Chip(label, _workload == key, () => { _workload = key; RebuildStep3(); }));

        // Target display chips.
        ResolutionPanel.Children.Clear();
        foreach (var r in new[] { "1080p", "1440p", "4K" })
            ResolutionPanel.Children.Add(Chip(r, _res == r, () => { _res = r; RebuildStep3(); }));

        RefreshPanel.Children.Clear();
        foreach (var (key, label) in new[] { ("60-75", "60-75Hz"), ("90-120", "90-120Hz"), ("144-180", "144-180Hz"), ("240+", "240Hz+") })
            RefreshPanel.Children.Add(Chip(label, _refresh == key, () => { _refresh = key; RebuildStep3(); }));

        // Monitor size.
        MonitorSizePanel.Children.Clear();
        foreach (var size in new[] { 24, 27, 32, 34 })
        {
            var s = size;
            MonitorSizePanel.Children.Add(Chip(s + "\"", _monitorSize == s, () => { _monitorSize = s; RebuildStep3(); }));
        }
        BtnMonitorConfig.Content = $"{_monitorCount} display{(_monitorCount > 1 ? "s" : "")} - configure";
        ChkDefect.IsChecked = _allowDefects;

        // RAM chips.
        RamChipsPanel.Children.Clear();
        foreach (var step in RamSteps)
        {
            var gb = int.Parse(step);
            RamChipsPanel.Children.Add(Chip(gb + " GB", _ramGb == gb, () => { _ramGb = gb; RebuildStep3(); }));
        }
        var ramIdx = Math.Clamp(Array.IndexOf(RamSteps, _ramGb.ToString()), 0, RamTooltips.Length - 1);
        RamHintText.Text = RamTooltips[ramIdx];
        RamTooltipText.Text = RamTooltips[ramIdx] + " " +
            "If the requested capacity cannot be built from live listings, the wizard steps down (64 GB -> 32 GB -> 16 GB) and shows a warning badge - it never invents a price.";

        // Storage combos (v5.0: tagged items, 256GB tiers, game storage).
        StorageCombo.SelectedItem = StorageCombo.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(i => (string?)i.Tag == _storageTier) ?? StorageCombo.Items.OfType<ComboBoxItem>().First(i => (string?)i.Tag == "1tb-nvme");
        ChkM2Override.IsChecked = _m2Override;
        GameStorageCombo.SelectedItem = GameStorageCombo.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(i => (string?)i.Tag == _gameTb.ToString()) ?? GameStorageCombo.Items.OfType<ComboBoxItem>().First();
        ChkGameSsd.IsChecked = _gameSsd;
        ChkGameHdd.IsChecked = _gameHdd;
        ChkRequirementsFirst.IsChecked = _requirementsFirst;

        SettingsSlider.Value = _slider;
        SliderValueText.Text = SliderTexts[_slider + 2].label;
    }

    private void ShowMonitorFlyout()
    {
        var flyout = new Flyout { Placement = PlacementMode.Bottom };
        flyout.Content = MonitorFlyoutContent(flyout);
        _openFlyout = flyout;
        flyout.ShowAt(BtnMonitorConfig);
    }

    private Control MonitorFlyoutContent(Flyout flyout)
    {
        var panel = new StackPanel { Spacing = 10, Width = 400 };
        panel.Children.Add(new TextBlock { Text = "Monitor setup", FontSize = 13, FontWeight = FontWeight.SemiBold });

        var countRow = new WrapPanel();
        for (int n = 1; n <= 4; n++)
        {
            var count = n;
            countRow.Children.Add(Chip(count.ToString(), _monitorCount == count, () =>
            {
                _monitorCount = count;
                flyout.Content = MonitorFlyoutContent(flyout);
                RebuildStep3();
            }));
        }
        panel.Children.Add(LabeledRow("Displays", countRow));

        if (_monitorCount > 1)
        {
            var secondary = new Button
            {
                Classes = { "pill" },
                Content = "Secondary displays...",
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            secondary.Click += (_, _) =>
            {
                var sf = new Flyout { Placement = PlacementMode.Bottom };
                sf.Content = SecondaryFlyoutContent(sf);
                sf.ShowAt(secondary);
            };
            panel.Children.Add(secondary);
        }

        var defect = new CheckBox
        {
            Content = "Allow minor defects (dead pixels / thin lines)",
            IsChecked = _allowDefects, FontSize = 12,
        };
        defect.IsCheckedChanged += (_, _) => _allowDefects = defect.IsChecked == true;
        panel.Children.Add(defect);

        panel.Children.Add(TipBanner("Tip: local resale and thrift stores often have secondary 1080p monitors for $10-20 - often cheaper than any shipping-included listing."));
        return panel;
    }

    private Control SecondaryFlyoutContent(Flyout flyout)
    {
        var panel = new StackPanel { Spacing = 10, Width = 400 };
        panel.Children.Add(new TextBlock { Text = "Secondary displays", FontSize = 13, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "How should the wizard match the extra displays across separate listings?",
            FontSize = 11, Foreground = ResourceBrush("App.Dim"), TextWrapping = TextWrapping.Wrap,
        });
        var wrap = new WrapPanel();
        foreach (var (key, label) in MultiModes)
        {
            wrap.Children.Add(Chip(label, _multiMode == key, () =>
            {
                _multiMode = key;
                flyout.Content = SecondaryFlyoutContent(flyout);
                RebuildStep3();
            }));
        }
        panel.Children.Add(wrap);

        if (_multiMode == "custom")
        {
            var sizeRow = new WrapPanel();
            foreach (var size in new[] { 22, 24, 27, 32 })
            {
                var s = size;
                sizeRow.Children.Add(Chip(s + "\"", _secondarySize == s, () =>
                {
                    _secondarySize = s;
                    flyout.Content = SecondaryFlyoutContent(flyout);
                }));
            }
            panel.Children.Add(LabeledRow("Secondary size", sizeRow));
        }

        panel.Children.Add(TipBanner("Tip: a big main monitor plus cheap secondary 1080p panels is the usual custom layout - check local resale for the side displays."));
        return panel;
    }

    private static Border TipBanner(string text) => new()
    {
        Classes = { "tip" },
        Child = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 11,
            Foreground = ResourceBrushStatic("App.Tip"),
        },
    };

    private static StackPanel LabeledRow(string label, Control content)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(new TextBlock
        {
            Text = label, FontSize = 11.5, Foreground = ResourceBrushStatic("App.Faint"),
            VerticalAlignment = VerticalAlignment.Center, Width = 96,
        });
        row.Children.Add(content);
        return row;
    }

    // ---------------- wiring ----------------

    private void Wire()
    {
        ChkAdvanced.IsCheckedChanged += (_, _) =>
        {
            SlotGrid.IsVisible = ChkAdvanced.IsChecked == true;
        };
        BtnNext1.Click += (_, _) =>
        {
            if (_mode == WizardMode.Guided) { _ = SolveGuidedAsync(); return; }
            RebuildOwnedPickers();
            ShowStep(AnyOwned ? 2 : 3);
        };
        BtnNext2.Click += (_, _) => ShowStep(3);
        BtnBack2.Click += (_, _) => ShowStep(1);
        BtnBack3.Click += (_, _) => ShowStep(AnyOwned ? 2 : 1);
        BtnHeaderBack.Click += (_, _) => BackFromCurrentStep();
        BtnResultsBack.Click += (_, _) => ShowStep(3);
        BtnNewRun.Click += (_, _) => StartFresh();

        SettingsSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name != "Value") return;
            _slider = (int)Math.Clamp(SettingsSlider.Value, -2, 2);
            SliderValueText.Text = SliderTexts[_slider + 2].label;
        };
        ChkAio.IsCheckedChanged += (_, _) => _allowAio = ChkAio.IsChecked == true;
        ChkDefect.IsCheckedChanged += (_, _) => _allowDefects = ChkDefect.IsChecked == true;
        StorageCombo.SelectionChanged += (_, _) =>
        {
            _storageTier = (StorageCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "1tb-nvme";
            ShowStorageWarning(_storageTier);
        };
        ChkM2Override.IsCheckedChanged += (_, _) => _m2Override = ChkM2Override.IsChecked == true;
        GameStorageCombo.SelectionChanged += (_, _) =>
        {
            _gameTb = int.TryParse((GameStorageCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out var tb) ? tb : 0;
        };
        ChkGameSsd.IsCheckedChanged += (_, _) => _gameSsd = ChkGameSsd.IsChecked == true;
        ChkGameHdd.IsCheckedChanged += (_, _) => _gameHdd = ChkGameHdd.IsChecked == true;
        ChkRequirementsFirst.IsCheckedChanged += (_, _) =>
        {
            _requirementsFirst = ChkRequirementsFirst.IsChecked == true;
            BudgetBox.IsEnabled = !_requirementsFirst;
        };
        BtnMonitorConfig.Click += (_, _) => ShowMonitorFlyout();
        BtnSolve.Click += (_, _) =>
        {
            if (_mode == WizardMode.Pro) _ = SolveProAsync();
            else _ = SolveAsync(keepExclusions: false);
        };
        // v7.3: mode picker.
        ModeGuided.IsCheckedChanged += (_, _) => { if (ModeGuided.IsChecked == true) SwitchMode(WizardMode.Guided); };
        ModePro.IsCheckedChanged += (_, _) => { if (ModePro.IsChecked == true) SwitchMode(WizardMode.Pro); };
        ModeClassic.IsCheckedChanged += (_, _) => { if (ModeClassic.IsChecked == true) SwitchMode(WizardMode.Classic); };
        BtnGuidedSolve.Click += (_, _) => _ = SolveGuidedAsync();
        BtnGuidedBack.Click += (_, _) => { ShowStep(1); };
        BtnGuidedNew.Click += (_, _) => StartFresh();
        BtnProBack.Click += (_, _) => ShowStep(3);
        BtnProNew.Click += (_, _) => StartFresh();
        ProChart.SelectedChanged += p => SelectProBuild(p?.Build);
        BtnClearCompare.Click += (_, _) => { Pinned.Clear(); RenderCompareTray(); };
        OverlayHost.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, OverlayHost)) CloseOverlay();
        };
    }

    // ---------------- solving ----------------

    private WizardRequest CollectRequest(bool keepExclusions)
    {
        var req = new WizardRequest
        {
            Preset = WizardPresets.All[Math.Clamp(_presetIndex, 0, WizardPresets.All.Length - 1)].id,
            Advanced = ChkAdvanced.IsChecked == true,
            Slots = new Dictionary<WizardSlot, SlotState>(_slots),
            OwnedIds = new Dictionary<WizardSlot, string>(_owned),
            BudgetUsd = double.TryParse((BudgetBox.Text ?? "").Trim(), out var b) && b > 0 ? b : 800,
            Workload = _workload,
            SettingsSlider = _slider,
            RamCapacityGb = _ramGb,
            AllowUsedAio = _allowAio,
            MonitorResolution = _res,
            RefreshTier = _refresh,
            AllowMinorDefectPanels = _allowDefects,
            MonitorCount = _monitorCount,
            MultiMonitorMode = _multiMode,
            MonitorSizeIn = _monitorSize,
            SecondarySizeIn = _secondarySize,
            StorageTier = _storageTier,
            AllowM2OnLegacySocket = _m2Override,
            GameStorageTb = _gameTb,
            GameStorageAllowSsd = _gameSsd,
            GameStorageAllowHdd = _gameHdd,
            GameStorageMaxDrives = 4,
            RequirementsFirst = _requirementsFirst,
        };
        if (keepExclusions && _lastRequest != null)
            foreach (var id in _lastRequest.ExcludedItemIds) req.ExcludedItemIds.Add(id);
        return req;
    }

    private async Task SolveAsync(bool keepExclusions)
    {
        if (!_ready) return;
        var req = CollectRequest(keepExclusions);
        _lastRequest = req;
        SolveStatus.Text = "Loading live prices...";
        BtnSolve.IsEnabled = false;
        try
        {
            var solver = await Task.Run(() =>
            {
                var market = WizardMarket.FromDb(AppServices.Database, AppServices.Catalog, Core.CpuCatalog.LoadDefault());
                return new WizardSolver(AppServices.Catalog, Core.CpuCatalog.LoadDefault(), market);
            });
            _solver = solver;
            var sw = Stopwatch.StartNew();
            var result = solver.Solve(req);
            sw.Stop();
            SolveStatus.Text = $"Solved in {sw.ElapsedMilliseconds} ms";
            _lastResult = result;
            ShowStep(4);
            RenderResults(result);
        }
        catch (Exception ex)
        {
            Core.Log.Error("Wizard solve failed", ex);
            SolveStatus.Text = "Solve failed - see the log";
        }
        finally
        {
            BtnSolve.IsEnabled = true;
        }
    }

    /// <summary>Instant re-solve after an Exclude click - the market snapshot is
    /// already in memory, so only the solve runs (the sheet's &lt;50ms).</summary>
    private void ReSolveAndRefresh()
    {
        if (_solver == null || _lastRequest == null) return;
        if (_mode == WizardMode.Pro)
        {
            var m = _solver.SolveMatrix(_lastRequest);
            _matrix = m;
            RenderProResults(m);
            return;
        }
        if (_mode == WizardMode.Guided)
        {
            var g = _solver.SolveGuided(_lastRequest);
            _guidedResult = g;
            RenderGuidedResults(g);
            return;
        }
        var result = _solver.Solve(_lastRequest);
        _lastResult = result;
        RenderResults(result);
        if (OverlayHost.IsVisible && _peekPartId.Length > 0)
        {
            OverlayContent.Content = BuildPeek(_peekSlot, _peekPartId);
        }
        else if (OverlayHost.IsVisible && _openArchetype != null)
        {
            var b = result.AllBuilds.FirstOrDefault(x => x.Archetype == _openArchetype);
            if (b != null) OverlayContent.Content = BuildDetail(b);
            else CloseOverlay();
        }
    }

    // ---------------- results ----------------

    private void RenderResults(WizardResult result)
    {
        BuildCards.Children.Clear();
        WhatIfList.Children.Clear();

        var builds = result.AllBuilds;
        if (builds.Count == 0)
        {
            ResultsSummary.Text = "no complete build - see the warnings below";
            BuildCards.Children.Add(new Border
            {
                Classes = { "card" }, Padding = new Thickness(14, 10), MaxWidth = 720,
                Child = new TextBlock
                {
                    Text = "Nothing could be solved with these requirements. " +
                           string.Join(" ", result.Warnings) +
                           " Try a higher budget, set owned parts to OWNED, or run a scan first.",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ResourceBrush("App.Dim"),
                },
            });
        }
        else
        {
            ResultsSummary.Text = $"{builds.Count} builds - best value first - budget ${_lastRequest?.BudgetUsd:0} - " +
                                  $"{_lastRequest?.MonitorResolution} {_lastRequest?.RefreshTier}Hz - every price is the live cheapest clean listing";
            foreach (var b in builds) BuildCards.Children.Add(BuildCard(b));
        }

        foreach (var pivot in result.Pivots)
        {
            WhatIfList.Children.Add(new TextBlock
            {
                Text = pivot, TextWrapping = TextWrapping.Wrap, FontSize = 11.5,
                Foreground = ResourceBrush("App.Dim"), Margin = new Thickness(0, 0, 0, 2),
            });
        }
        WhatIfDrawer.IsVisible = result.Pivots.Count > 0;
    }

    // ---------------- v7.3: Guided mode ----------------

    private static readonly string[] GuidedGameList =
    {
        "Fortnite", "Valorant", "CS2", "Apex Legends", "GTA V", "Cyberpunk 2077",
        "Elden Ring", "Baldur's Gate 3", "Minecraft", "Warzone", "Rocket League", "Starfield",
    };

    private static readonly (string label, string res, string refresh)[] GuidedTargets =
    {
        ("1080p 60Hz", "1080p", "60-75"),
        ("1080p 144Hz", "1080p", "144-180"),
        ("1440p 60Hz", "1440p", "60-75"),
        ("1440p 144Hz", "1440p", "144-180"),
        ("4K 60Hz", "4K", "60-75"),
    };

    private void BuildGuidedPanels()
    {
        if (!_ready) return;
        GuidedGamesPanel.Children.Clear();
        foreach (var game in GuidedGameList)
        {
            var g = game;
            GuidedGamesPanel.Children.Add(Chip(g, _guidedGames.Contains(g), () =>
            {
                if (_guidedGames.Contains(g)) _guidedGames.Remove(g);
                else if (_guidedGames.Count >= 3) { _guidedGames.Remove(_guidedGames.First()); _guidedGames.Add(g); }
                else _guidedGames.Add(g);
                BuildGuidedPanels();
            }));
        }

        GuidedTargetsPanel.Children.Clear();
        foreach (var (label, res, refresh) in GuidedTargets)
        {
            var (r, h) = (res, refresh);
            GuidedTargetsPanel.Children.Add(Chip(label, _guidedRes == r && _guidedRefresh == h, () =>
            {
                _guidedRes = r;
                _guidedRefresh = h;
                BuildGuidedPanels();
            }));
        }
    }

    private async Task SolveGuidedAsync()
    {
        if (!_ready) return;
        var budget = double.TryParse((GuidedBudgetBox.Text ?? "").Trim(), out var b) && b > 0 ? b : 800;
        var req = new WizardRequest
        {
            Mode = WizardMode.Guided,
            Games = _guidedGames.ToList(),
            Preset = WizardPresets.FullPc,
            Slots = WizardPresets.SlotsFor(WizardPresets.FullPc),
            BudgetUsd = budget,
            Workload = "Gaming",
            SettingsSlider = 0,
            RamCapacityGb = 32,
            AllowUsedAio = false,
            MonitorResolution = _guidedRes,
            RefreshTier = _guidedRefresh,
            StorageTier = "1tb-nvme",
            GameStorageTb = 0,
            GameStorageMaxDrives = 4,
            MonitorSizeIn = 27,
        };
        _lastRequest = req;
        _lastResult = null;
        _matrix = null;
        _proSelected = null;
        BtnGuidedSolve.IsEnabled = false;
        SolveStatus.Text = "Building your three options...";
        try
        {
            var solver = await Task.Run(() =>
            {
                var market = WizardMarket.FromDb(AppServices.Database, AppServices.Catalog, Core.CpuCatalog.LoadDefault());
                return new WizardSolver(AppServices.Catalog, Core.CpuCatalog.LoadDefault(), market);
            });
            _solver = solver;
            var result = await Task.Run(() => solver.SolveGuided(req));
            _guidedResult = result;
            RenderGuidedResults(result);
            ShowStep(4);
        }
        catch (Exception ex)
        {
            Core.Log.Error("Guided solve failed", ex);
            GuidedWarnings.Text = "The guided solve failed - see the log. Try Classic mode or raise the budget.";
        }
        finally { BtnGuidedSolve.IsEnabled = true; }
    }

    private void RenderGuidedResults(GuidedBuildResult result)
    {
        GuidedCards.Children.Clear();
        var builds = result.AllBuilds;
        GuidedSummary.Text = builds.Count == 0
            ? "No complete build could be assembled from the live listings. Run a scan first or raise the budget."
            : $"Budget ${_lastRequest?.BudgetUsd:0} - {_guidedRes} {_guidedRefresh}Hz - " +
              $"{(_lastRequest?.Games.Count ?? 0)} game{(_lastRequest?.Games.Count == 1 ? "" : "s")} selected - every price is the cheapest clean live listing";
        for (int i = 0; i < builds.Count; i++)
            GuidedCards.Children.Add(GuidedCard(builds[i], i, i < builds.Count - 1 ? builds[i + 1] : null));
        GuidedWarnings.Text = string.Join(" ", result.Warnings);
    }

    private Control GuidedCard(BuildCandidate b, int index, BuildCandidate? next)
    {
        var tier = index == 0 ? "GOOD" : index == 1 ? "BETTER" : "BEST";
        var color = index == 0 ? ResourceBrush("App.Good") : index == 1 ? ResourceBrush("App.Accent") : ResourceBrush("App.Warn");
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(new TextBlock
        {
            Text = tier, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = color,
        });
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        top.Children.Add(new TextBlock
        {
            Text = b.ArchetypeLabel.Contains(" - ") ? b.ArchetypeLabel.Split(" - ", 2)[1] : b.ArchetypeLabel,
            FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        var price = new TextBlock
        {
            Text = $"${b.TotalUsd:0}", FontSize = 18, FontWeight = FontWeight.Bold, Classes = { "mono" },
            Foreground = color, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(price, 1);
        top.Children.Add(price);
        stack.Children.Add(top);
        stack.Children.Add(new TextBlock
        {
            Text = $"performance {b.SystemScore:0}  -  {b.ValueScore:0.0} points per $100",
            FontSize = 10.5, Classes = { "mono" }, Foreground = ResourceBrush("App.Dim"),
        });

        foreach (var line in BuildExplainer.Why(b).Take(2))
            stack.Children.Add(new TextBlock
            {
                Text = "• " + line, FontSize = 10.5, TextWrapping = TextWrapping.Wrap,
                Foreground = ResourceBrush("App.Dim"),
            });
        stack.Children.Add(new TextBlock
        {
            Text = "What you give up: " + BuildExplainer.WhatYouGiveUp(b, next),
            FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Foreground = ResourceBrush("App.Faint"),
        });
        stack.Children.Add(new TextBlock
        {
            Text = BuildExplainer.UsedRisk(b), FontSize = 10, TextWrapping = TextWrapping.Wrap,
            Foreground = ResourceBrush("App.Faint"),
        });

        var parts = new StackPanel { Spacing = 1 };
        foreach (var slot in new[] { WizardSlot.Gpu, WizardSlot.Cpu, WizardSlot.Motherboard, WizardSlot.Ram, WizardSlot.Storage, WizardSlot.Psu })
        {
            if (!b.Parts.TryGetValue(slot, out var part)) continue;
            if (part.State == SlotState.Need && part.PriceUsd == null) continue;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(new TextBlock
            {
                Text = SlotLabel(slot) + ": " + part.Name, FontSize = 10,
                Foreground = ResourceBrush("App.Faint"), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var p = new TextBlock
            {
                Text = part.State == SlotState.Owned ? "owned" : $"${part.EffectivePrice:0}",
                FontSize = 10, Classes = { "mono" }, Foreground = ResourceBrush("App.Dim"),
            };
            Grid.SetColumn(p, 1);
            row.Children.Add(p);
            parts.Children.Add(row);
        }
        stack.Children.Add(parts);

        var detail = new Button
        {
            Classes = { "ghost", "small" }, Content = "See every part and the live listings",
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0),
        };
        detail.Click += (_, _) => OpenBuildDetail(b);
        stack.Children.Add(detail);

        return new Border
        {
            Classes = { "card" }, Padding = new Thickness(12, 10), MinWidth = 280, MaxWidth = 420,
            Child = stack,
        };
    }

    // ---------------- v7.3: Pro performance map ----------------

    private async Task SolveProAsync()
    {
        if (!_ready) return;
        var req = CollectRequest(keepExclusions: false);
        req.Mode = WizardMode.Pro;
        _lastRequest = req;
        _lastResult = null;
        _guidedResult = null;
        _matrix = null;
        _proSelected = null;
        BtnSolve.IsEnabled = false;
        SolveStatus.Text = "Mapping every build...";
        try
        {
            var solver = await Task.Run(() =>
            {
                var market = WizardMarket.FromDb(AppServices.Database, AppServices.Catalog, Core.CpuCatalog.LoadDefault());
                return new WizardSolver(AppServices.Catalog, Core.CpuCatalog.LoadDefault(), market);
            });
            _solver = solver;
            var matrix = await Task.Run(() => solver.SolveMatrix(req));
            _matrix = matrix;
            RenderProResults(matrix);
            ShowStep(4);
        }
        catch (Exception ex)
        {
            Core.Log.Error("Pro solve failed", ex);
            SolveStatus.Text = "Map failed - see the log";
        }
        finally { BtnSolve.IsEnabled = true; }
    }

    private void RenderProResults(WizardMatrix matrix)
    {
        var builds = matrix.Builds;
        ProSummary.Text = builds.Count == 0
            ? "No complete build could be assembled from the live listings. Run a scan first."
            : $"{builds.Count:N0} complete builds - cheapest ${builds.Min(b => b.TotalUsd):0} - " +
              $"strongest score {builds.Max(b => b.SystemScore):0} - click a dot to open its cost breakdown";

        var paretoSet = new HashSet<BuildCandidate>(matrix.Pareto);
        var points = builds
            .OrderBy(b => b.TotalUsd)
            .Select(b => new ScatterPoint
            {
                Cost = b.TotalUsd,
                Score = b.SystemScore,
                Label = ShortBuildLabel(b),
                Detail = $"{ShortBuildLabel(b)} - ${b.TotalUsd:0} - score {b.SystemScore:0}",
                Build = b,
                IsPareto = paretoSet.Contains(b),
            })
            .ToList();
        ProChart.SetPoints(points);

        RenderMatrix(matrix);
        var first = matrix.Pareto.OrderByDescending(b => b.ValueScore).FirstOrDefault() ?? builds.FirstOrDefault();
        SelectProBuild(first);
    }

    private void RenderMatrix(WizardMatrix matrix)
    {
        MatrixRows.Children.Clear();
        if (matrix.Rows.Count == 0)
        {
            MatrixRows.Children.Add(new TextBlock
            {
                Text = "No performance band could be filled - the live listings do not cover enough performance levels.",
                FontSize = 11, Foreground = ResourceBrush("App.Warn"), TextWrapping = TextWrapping.Wrap,
            });
            return;
        }
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("56,*,78,70,70") };
        foreach (var (text, col) in new[] { ("Score", 0), ("Cheapest build in band", 1), ("Cost", 2), ("Score", 3), ("Value", 4) })
        {
            var t = new TextBlock
            {
                Text = text, FontSize = 10, FontWeight = FontWeight.SemiBold,
                Foreground = ResourceBrush("App.Faint"), Margin = new Thickness(4, 2, 4, 2),
            };
            Grid.SetColumn(t, col);
            header.Children.Add(t);
        }
        MatrixRows.Children.Add(header);
        foreach (var row in matrix.Rows)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("56,*,78,70,70") };
            var target = new TextBlock
            {
                Text = row.TargetLabel, FontSize = 11, Classes = { "mono" },
                Foreground = row.IsExact ? ResourceBrush("App.Text") : ResourceBrush("App.Warn"),
                Margin = new Thickness(4, 3, 4, 3),
            };
            Grid.SetColumn(target, 0);
            g.Children.Add(target);
            var name = new TextBlock
            {
                Text = row.Build == null ? "no build" : ShortBuildLabel(row.Build) +
                                                  (row.IsExact ? "" : "  (" + row.Note + ")"),
                FontSize = 10.5, Foreground = ResourceBrush("App.Dim"), TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(4, 3, 4, 3),
            };
            Grid.SetColumn(name, 1);
            g.Children.Add(name);
            foreach (var (text, col) in new[] { ($"${row.TotalUsd:0}", 2), ($"{row.SystemScore:0}", 3), ($"{row.ValueScore:0.0}", 4) })
            {
                var t = new TextBlock
                {
                    Text = text, FontSize = 10.5, Classes = { "mono" },
                    Foreground = ResourceBrush("App.Dim"), Margin = new Thickness(4, 3, 4, 3),
                };
                Grid.SetColumn(t, col);
                g.Children.Add(t);
            }
            if (row.Build != null)
            {
                var open = new Button
                {
                    Classes = { "ghost", "small" }, Content = "open", HorizontalAlignment = HorizontalAlignment.Right,
                };
                open.Click += (_, _) => SelectProBuild(row.Build);
                // Put the button in the name column overlay is awkward; add as a
                // fourth column instead by expanding the grid.
                g.ColumnDefinitions = new ColumnDefinitions("56,*,78,70,70,44");
                Grid.SetColumn(open, 5);
                g.Children.Add(open);
            }
            MatrixRows.Children.Add(g);
        }
    }

    private static string ShortBuildLabel(BuildCandidate b)
    {
        var gpu = b.Parts.GetValueOrDefault(WizardSlot.Gpu)?.Name.Replace("GeForce ", "").Replace("Radeon ", "").Replace("Intel ", "") ?? "no GPU";
        var cpu = b.Parts.GetValueOrDefault(WizardSlot.Cpu)?.Name.Replace("AMD ", "").Replace("Intel ", "") ?? "no CPU";
        return $"{gpu} + {cpu}";
    }

    private void SelectProBuild(BuildCandidate? b)
    {
        _proSelected = b;
        ProDetail.Children.Clear();
        if (b == null)
        {
            ProSelectedLine.Text = "Click a dot on the map to open a build.";
            ProChart.Select(null);
            ProCostChart.SetSeries(Array.Empty<ChartSeries>());
            return;
        }

        var point = ProChart.Find(b);
        ProChart.Select(point);

        ProSelectedLine.Text = $"{ShortBuildLabel(b)} - ${b.TotalUsd:0} - performance {b.SystemScore:0} - {b.ValueScore:0.0} points per $100";

        ProDetail.Children.Add(new TextBlock
        {
            Text = "Why this build", FontSize = 11.5, FontWeight = FontWeight.SemiBold,
            Foreground = ResourceBrush("App.Dim"),
        });
        foreach (var line in BuildExplainer.Why(b))
            ProDetail.Children.Add(new TextBlock
            {
                Text = "• " + line, FontSize = 10.5, TextWrapping = TextWrapping.Wrap,
                Foreground = ResourceBrush("App.Faint"),
            });

        var parts = new StackPanel { Spacing = 1 };
        foreach (var (slot, _) in SlotOrder)
        {
            if (!b.Parts.TryGetValue(slot, out var p)) continue;
            if (p.State == SlotState.Need && p.PriceUsd == null) continue;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("78,*,Auto") };
            row.Children.Add(new TextBlock
            {
                Text = SlotLabel(slot), FontSize = 10.5, Foreground = ResourceBrush("App.Faint"),
            });
            var name = new TextBlock
            {
                Text = p.Name + (p.Detail.Length > 0 ? "  " + p.Detail : ""), FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis, Foreground = ResourceBrush("App.Dim"),
            };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var price = new TextBlock
            {
                Text = p.State == SlotState.Owned ? "owned" : $"${p.EffectivePrice:0}", FontSize = 10.5,
                Classes = { "mono" }, Foreground = ResourceBrush("App.Text"),
            };
            Grid.SetColumn(price, 2);
            row.Children.Add(price);
            parts.Children.Add(row);
        }
        ProDetail.Children.Add(parts);

        ProDetail.Children.Add(new TextBlock
        {
            Text = "Compatibility", FontSize = 11.5, FontWeight = FontWeight.SemiBold,
            Foreground = ResourceBrush("App.Dim"), Margin = new Thickness(0, 6, 0, 0),
        });
        foreach (var line in BuildExplainer.Compatibility(b))
            ProDetail.Children.Add(new TextBlock
            {
                Text = "✓ " + line, FontSize = 10.5, TextWrapping = TextWrapping.Wrap,
                Foreground = ResourceBrush("App.Good"),
            });
        ProDetail.Children.Add(new TextBlock
        {
            Text = BuildExplainer.UsedRisk(b), FontSize = 10, TextWrapping = TextWrapping.Wrap,
            Foreground = ResourceBrush("App.Faint"), Margin = new Thickness(0, 4, 0, 0),
        });

        var ids = b.Parts.Values
            .Where(p => p.State == SlotState.Need && !string.IsNullOrWhiteSpace(p.Id))
            .Select(p => p.Id).Distinct().ToList();
        var history = AppServices.Database.BuildCostHistory(ids, 120);
        var series = new ChartSeries
        {
            Name = "This build",
            Brush = ResourceBrush("App.Accent"),
        };
        foreach (var (ts, total) in history) series.Points.Add((ts, total));
        ProCostChart.SetSeries(new[] { series });
    }

    private Control BuildCard(BuildCandidate b)
    {
        var over = b.TotalUsd > (_lastRequest?.BudgetUsd ?? 0);
        var grid = new Grid();
        var main = new Button
        {
            Classes = { "buildcard" }, MinWidth = 300, MaxWidth = 420, MinHeight = 210,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var stack = new StackPanel { Spacing = 3 };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        top.Children.Add(new TextBlock
        {
            Text = b.ArchetypeLabel, FontSize = 11.5, FontWeight = FontWeight.SemiBold,
            Foreground = b.Archetype == "balanced" ? ResourceBrush("App.Accent") : ResourceBrush("App.Dim"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var price = new TextBlock
        {
            Text = $"${b.TotalUsd:0}", FontSize = 17, FontWeight = FontWeight.Bold, Classes = { "mono" },
            Foreground = over ? ResourceBrush("App.Warn") : ResourceBrush("App.Good"),
        };
        Grid.SetColumn(price, 1);
        top.Children.Add(price);
        stack.Children.Add(top);

        stack.Children.Add(new TextBlock
        {
            Text = $"system {b.SystemScore:0}  -  {b.ValueScore:0.0} pts/$100",
            FontSize = 11, Classes = { "mono" }, Foreground = ResourceBrush("App.Dim"),
        });
        // v5.0: a short priced parts list makes the card self-explanatory without
        // opening the detail overlay.
        foreach (var slot in new[] { WizardSlot.Gpu, WizardSlot.Cpu, WizardSlot.Motherboard, WizardSlot.Ram, WizardSlot.Storage, WizardSlot.GameStorage, WizardSlot.Psu })
        {
            if (!b.Parts.TryGetValue(slot, out var part)) continue;
            if (part.State == SlotState.Need && part.PriceUsd == null) continue;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(new TextBlock
            {
                Text = SlotLabel(slot) + ": " + part.Name, FontSize = 10.5,
                Foreground = ResourceBrush("App.Faint"), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var priceText = new TextBlock
            {
                Text = part.State == SlotState.Owned ? "owned" : $"${part.EffectivePrice:0}",
                FontSize = 10.5, Classes = { "mono" }, Foreground = ResourceBrush("App.Dim"),
            };
            Grid.SetColumn(priceText, 1);
            row.Children.Add(priceText);
            stack.Children.Add(row);
        }
        stack.Children.Add(new TextBlock
        {
            Text = BudgetLine(b), FontSize = 10.5,
            Foreground = over ? ResourceBrush("App.Warn") : ResourceBrush("App.Good"),
        });
        main.Content = stack;
        main.Click += (_, _) => OpenBuildDetail(b);
        grid.Children.Add(main);

        var pin = new Button
        {
            Classes = { "ghost", "small" }, Content = "+ Pin",
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 6, 6),
        };
        pin.Click += (_, _) => PinBuild(b);
        pin.ZIndex = 1;
        grid.Children.Add(pin);
        return grid;
    }

    private static string PartsSummary(BuildCandidate b)
    {
        var bits = new List<string>();
        foreach (var (slot, _) in SlotOrder)
        {
            if (!b.Parts.TryGetValue(slot, out var p)) continue;
            // Untracked slots (cooler/case/monitor) are warnings, not parts -
            // keep the glanceable card to the priced/owned parts only.
            if (p.State == SlotState.Need && p.PriceUsd == null) continue;
            bits.Add(slot switch
            {
                WizardSlot.Gpu => p.Name.Replace("GeForce ", "").Replace("Radeon ", ""),
                WizardSlot.Cpu => p.Name,
                WizardSlot.Motherboard => p.Name,
                WizardSlot.Ram => p.Detail,
                WizardSlot.Storage => p.Detail,
                WizardSlot.Psu => p.Detail,
                _ => p.Name,
            });
        }
        if (b.Parts.TryGetValue(WizardSlot.GameStorage, out var gs))
            bits.Add(gs.Detail);
        return string.Join(" - ", bits);
    }

    private string BudgetLine(BuildCandidate b)
    {
        var budget = _lastRequest?.BudgetUsd ?? 0;
        var diff = budget - b.TotalUsd;
        return diff >= 0 ? $"${diff:0} under budget" : $"${-diff:0} over budget (within the 8% slack)";
    }

    private void OpenBuildDetail(BuildCandidate b)
    {
        _openArchetype = b.Archetype;
        _peekPartId = "";
        OverlayContent.Content = BuildDetail(b);
        OverlayHost.IsVisible = true;
    }

    private Control BuildDetail(BuildCandidate b)
    {
        var over = b.TotalUsd > (_lastRequest?.BudgetUsd ?? 0);
        var card = new Border { Classes = { "card" }, MaxWidth = 940, Padding = new Thickness(16) };
        var stack = new StackPanel { Spacing = 8 };

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        var back = new Button { Classes = { "ghost" }, Content = "< Results", VerticalAlignment = VerticalAlignment.Center };
        back.Click += (_, _) => CloseOverlay();
        head.Children.Add(back);

        var title = new StackPanel { Spacing = 1, Margin = new Thickness(10, 0, 0, 0) };
        title.Children.Add(new TextBlock { Text = b.ArchetypeLabel, FontSize = 16, FontWeight = FontWeight.Bold });
        title.Children.Add(new TextBlock
        {
            Text = b.ArchetypeHint, FontSize = 11, Foreground = ResourceBrush("App.Faint"),
            TextWrapping = TextWrapping.Wrap, MaxWidth = 520,
        });
        Grid.SetColumn(title, 1);
        head.Children.Add(title);

        var metrics = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        metrics.Children.Add(new TextBlock
        {
            Text = $"${b.TotalUsd:0}", FontSize = 20, FontWeight = FontWeight.Bold, Classes = { "mono" },
            Foreground = over ? ResourceBrush("App.Warn") : ResourceBrush("App.Good"),
        });
        metrics.Children.Add(new TextBlock
        {
            Text = $"system {b.SystemScore:0}", FontSize = 13, Foreground = ResourceBrush("App.Dim"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        metrics.Children.Add(new TextBlock
        {
            Text = $"{b.ValueScore:0.0} pts/$100", FontSize = 12, Classes = { "mono" },
            Foreground = ResourceBrush("App.Dim"), VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetColumn(metrics, 2);
        head.Children.Add(metrics);

        var pin = new Button
        {
            Classes = { "ghost", "small" }, Content = "+ Compare",
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
        };
        pin.Click += (_, _) => PinBuild(b);
        Grid.SetColumn(pin, 3);
        head.Children.Add(pin);
        stack.Children.Add(head);

        foreach (var w in b.Warnings)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "! " + w, TextWrapping = TextWrapping.Wrap, FontSize = 11,
                Foreground = ResourceBrush("App.Warn"),
            });
        }

        var partsStack = new StackPanel { Spacing = 4 };
        partsStack.Children.Add(new TextBlock
        {
            Text = "PARTS", FontSize = 9.5, FontWeight = FontWeight.SemiBold,
            Foreground = ResourceBrush("App.Faint"), LetterSpacing = 0.7, Margin = new Thickness(0, 4, 0, 0),
        });
        foreach (var (slot, _) in SlotOrder)
        {
            if (b.Parts.TryGetValue(slot, out var pick))
                partsStack.Children.Add(PartRow(slot, pick));
        }
        if (b.Parts.TryGetValue(WizardSlot.GameStorage, out var gameStorage))
            partsStack.Children.Add(PartRow(WizardSlot.GameStorage, gameStorage));
        // v5.0: long builds used to push the footer off the overlay; the parts list
        // scrolls inside a bounded viewport and the footer stays visible.
        stack.Children.Add(new ScrollViewer { MaxHeight = 520, Content = partsStack });

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        var back2 = new Button { Classes = { "ghost" }, Content = "< Back to results" };
        back2.Click += (_, _) => CloseOverlay();
        footer.Children.Add(back2);
        // v6.0 (owner ask): one click opens every part's live listing on eBay.
        var openAll = new Button { Classes = { "accent", "small" }, Content = "Open all part listings on eBay" };
        ToolTip.SetTip(openAll, "Opens the live listing page of every priced part in this build in your browser");
        openAll.Click += (_, _) =>
        {
            foreach (var pick in b.Parts.Values)
            {
                var url = pick.Listings.FirstOrDefault()?.Url;
                if (!string.IsNullOrEmpty(url) && url.StartsWith("http", StringComparison.Ordinal))
                    MainWindow.OpenUrl(url);
            }
        };
        footer.Children.Add(openAll);
        stack.Children.Add(footer);

        card.Child = stack;
        return card;
    }

    private Border PartRow(WizardSlot slot, PartPick pick)
    {
        var row = new Border
        {
            Background = ResourceBrush("App.Inset"),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7),
            BorderBrush = ResourceBrush("App.BorderSoft"), BorderThickness = new Thickness(1),
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,112,96,Auto,Auto") };

        var left = new StackPanel { Spacing = 1 };
        left.Children.Add(new TextBlock
        {
            Text = SlotLabel(slot).ToUpperInvariant(), FontSize = 9, Foreground = ResourceBrush("App.Faint"),
            LetterSpacing = 0.6,
        });
        left.Children.Add(new TextBlock
        {
            Text = pick.Name, FontSize = 12, FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        left.Children.Add(new TextBlock
        {
            Text = pick.Detail, FontSize = 10, Foreground = ResourceBrush("App.Faint"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        grid.Children.Add(left);

        var price = new TextBlock
        {
            Text = pick.State == SlotState.Owned ? "owned ($0)"
                : pick.PriceUsd == null ? "not tracked"
                : $"${pick.EffectivePrice:0}" + (pick.CombinedListings > 1 ? " (2 listings)" : ""),
            FontSize = 12.5, FontWeight = FontWeight.SemiBold, Classes = { "mono" },
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = pick.PriceUsd == null && pick.State == SlotState.Need
                ? ResourceBrush("App.Warn") : ResourceBrush("App.Text"),
        };
        Grid.SetColumn(price, 1);
        grid.Children.Add(price);

        if (pick.Score > 0 && !string.IsNullOrEmpty(pick.ScoreLabel))
        {
            var score = new TextBlock
            {
                Text = $"{pick.Score:0} {pick.ScoreLabel}", FontSize = 11, Classes = { "mono" },
                Foreground = ResourceBrush("App.Dim"), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            Grid.SetColumn(score, 2);
            grid.Children.Add(score);
        }

        var peek = new Button
        {
            Classes = { "ghost", "small" }, Content = "Peek",
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
        };
        ToolTip.SetTip(peek, "Open a mini parts list for this slot - similar parts and the live backups");
        peek.Click += (_, _) => OpenPeek(slot, pick);
        Grid.SetColumn(peek, 3);
        grid.Children.Add(peek);

        var exclude = new Button
        {
            Classes = { "ghost", "small" }, Content = "Exclude",
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0),
            IsEnabled = pick.Listings.Count > 0,
        };
        ToolTip.SetTip(exclude, "Exclude the shown listing - the next-best backup takes its place");
        exclude.Click += (_, _) =>
        {
            var listing = pick.Chosen ?? pick.Listings.FirstOrDefault();
            if (listing == null) return;
            _lastRequest?.ExcludedItemIds.Add(listing.ItemId);
            ReSolveAndRefresh();
        };
        Grid.SetColumn(exclude, 4);
        grid.Children.Add(exclude);

        // v5.0: pick-level warnings (HDD boot performance, M.2 SATA compatibility,
        // legacy-socket step-down) are rendered instead of silently dropped.
        if (pick.Warnings.Count > 0)
        {
            var withWarnings = new StackPanel { Spacing = 4 };
            withWarnings.Children.Add(grid);
            foreach (var w in pick.Warnings)
                withWarnings.Children.Add(new TextBlock
                {
                    Text = "! " + w, FontSize = 10.5, TextWrapping = TextWrapping.Wrap,
                    Foreground = ResourceBrush("App.Warn"),
                });
            row.Child = withWarnings;
        }
        else row.Child = grid;
        return row;
    }

    // ---------------- part peek (the mini parts list) ----------------

    private sealed record PeekPart(string Id, string Name, string Detail, double? Price, double Score = 0);

    private void OpenPeek(WizardSlot slot, PartPick pick)
    {
        _peekSlot = slot;
        _peekPartId = pick.Id;
        OverlayContent.Content = BuildPeek(slot, pick.Id);
        OverlayHost.IsVisible = true;
    }

    private Control BuildPeek(WizardSlot slot, string partId)
    {
        var card = new Border { Classes = { "card" }, MaxWidth = 1040, Padding = new Thickness(0) };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };

        // header
        var head = new Border
        {
            Background = ResourceBrush("App.Panel"), Padding = new Thickness(14, 10),
            BorderBrush = ResourceBrush("App.BorderSoft"), BorderThickness = new Thickness(0, 0, 0, 1),
        };
        var hg = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var back = new Button { Classes = { "ghost" }, Content = "< Back to build", VerticalAlignment = VerticalAlignment.Center };
        back.Click += (_, _) => ClosePeek();
        hg.Children.Add(back);
        var title = new StackPanel { Spacing = 1, Margin = new Thickness(10, 0, 0, 0) };
        title.Children.Add(new TextBlock
        {
            Text = SlotLabel(slot).ToUpperInvariant(), FontSize = 9, Foreground = ResourceBrush("App.Faint"),
            LetterSpacing = 0.7,
        });
        title.Children.Add(new TextBlock
        {
            Text = PeekParts(slot, partId).FirstOrDefault(p => p.Id == partId)?.Name ?? "Part",
            FontSize = 15, FontWeight = FontWeight.SemiBold,
        });
        Grid.SetColumn(title, 1);
        hg.Children.Add(title);
        head.Child = hg;
        Grid.SetRow(head, 0);
        grid.Children.Add(head);

        // body
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("300,16,*"), Margin = new Thickness(14) };

        var left = new StackPanel { Spacing = 6 };
        var search = new TextBox { Watermark = "Search similar parts..." };
        left.Children.Add(search);
        var leftScroll = new ScrollViewer { MaxHeight = 470 };
        var leftList = new StackPanel { Spacing = 2 };
        leftScroll.Content = leftList;
        left.Children.Add(leftScroll);

        var right = new StackPanel { Spacing = 6 };
        var rightScroll = new ScrollViewer { MaxHeight = 470 };
        var rightList = new StackPanel { Spacing = 4 };
        rightScroll.Content = rightList;
        right.Children.Add(rightScroll);

        var all = PeekParts(slot, partId);
        void ApplyLeft()
        {
            leftList.Children.Clear();
            var q = (search.Text ?? "").Trim();
            var filtered = (q.Length == 0 ? all : all.Where(p =>
                p.Name.Contains(q, StringComparison.OrdinalIgnoreCase))).Take(12).ToList();
            foreach (var p in filtered)
            {
                var row = new Button
                {
                    Classes = { "ghost" }, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(8, 5),
                    Background = p.Id == partId ? ResourceBrush("App.AccentSoft") : null,
                };
                var stack = new StackPanel { Spacing = 0 };
                stack.Children.Add(new TextBlock
                {
                    Text = p.Name, FontSize = 11.5, FontWeight = FontWeight.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                stack.Children.Add(new TextBlock
                {
                    Text = p.Detail, FontSize = 10, Foreground = ResourceBrush("App.Faint"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                row.Content = stack;
                row.Click += (_, _) =>
                {
                    _peekPartId = p.Id;
                    OverlayContent.Content = BuildPeek(slot, p.Id);
                };
                leftList.Children.Add(row);
            }
            if (filtered.Count == 0)
                leftList.Children.Add(new TextBlock
                {
                    Text = "No similar tracked parts.", FontSize = 11, Foreground = ResourceBrush("App.Faint"),
                });
        }
        search.TextChanged += (_, _) => ApplyLeft();
        ApplyLeft();
        body.Children.Add(left);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        var listings = _solver?.Market.ListingsFor(partId)
            .Where(l => !_lastRequest?.ExcludedItemIds.Contains(l.ItemId) ?? true)
            .Take(8).ToList() ?? new List<ListingSnapshotRow>();

        // A small summary card fills the top of the listings column so the
        // pane reads as a part, not just a list of rows.
        var summaryPart = all.FirstOrDefault(p => p.Id == partId);
        if (summaryPart != null)
        {
            var summaryCard = new Border
            {
                Background = ResourceBrush("App.Inset"),
                BorderBrush = ResourceBrush("App.BorderSoft"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7),
            };
            var summaryStack = new StackPanel { Spacing = 2 };
            summaryStack.Children.Add(new TextBlock
            {
                Text = summaryPart.Name, FontSize = 12.5, FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            summaryStack.Children.Add(new TextBlock
            {
                Text = summaryPart.Detail + $" - {listings.Count} live backup" + (listings.Count == 1 ? "" : "s"),
                FontSize = 10.5, Foreground = ResourceBrush("App.Faint"), TextWrapping = TextWrapping.Wrap,
            });
            summaryCard.Child = summaryStack;
            rightList.Children.Add(summaryCard);
        }

        if (listings.Count == 0)
        {
            rightList.Children.Add(new TextBlock
            {
                Text = "No live listing for this part in the current scan.",
                FontSize = 11.5, Foreground = ResourceBrush("App.Faint"), TextWrapping = TextWrapping.Wrap,
            });
        }
        for (int i = 0; i < listings.Count; i++)
        {
            var l = listings[i];
            var row = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#FF12141A")),
                BorderBrush = ResourceBrush("App.BorderSoft"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6),
            };
            var rg = new Grid { ColumnDefinitions = new ColumnDefinitions("26,*,78,Auto,Auto") };
            rg.Children.Add(new TextBlock
            {
                Text = (i + 1).ToString(), FontSize = 12, FontWeight = FontWeight.Bold,
                Foreground = ResourceBrush("App.Dim"), VerticalAlignment = VerticalAlignment.Center,
            });
            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            Grid.SetColumn(titleStack, 1);
            titleStack.Children.Add(new TextBlock
            {
                Text = l.Title, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = l.Condition, FontSize = 9.5, Foreground = ResourceBrush("App.Faint"),
            });
            rg.Children.Add(titleStack);
            // v6.1.1: the popup sub-list leads with the TOTAL (item + shipping) -
            // the same number the budget math uses - with the shipping share as a
            // small "incl." note, plus the RAM $/GB. Shipping is shown once, never
            // as an add-on tag next to a total that already contains it.
            var priceStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 0,
            };
            priceStack.Children.Add(new TextBlock
            {
                Text = $"${l.Total:0}", FontSize = 11.5, Classes = { "mono" },
            });
            priceStack.Children.Add(new TextBlock
            {
                Text = l.Ship < 0 ? "ship unknown" : l.Ship <= 0 ? "free ship" : $"incl. ${l.Ship:0} ship",
                FontSize = 9.5, Foreground = ResourceBrush("App.Faint"),
            });
            if (l.PerGb is { } pg && slot is WizardSlot.Ram or WizardSlot.GameStorage)
                priceStack.Children.Add(new TextBlock
                {
                    Text = $"${pg:F2}/GB", FontSize = 9.5, Classes = { "mono" },
                    Foreground = ResourceBrush("App.Dim"),
                });
            Grid.SetColumn(priceStack, 2);
            rg.Children.Add(priceStack);
            var open = new Button { Content = "Open", Classes = { "small" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            open.Click += (_, _) => MainWindow.OpenUrl(l.Url);
            Grid.SetColumn(open, 3);
            rg.Children.Add(open);
            var ex = new Button { Content = "Exclude", Classes = { "ghost", "small" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            ex.Click += (_, _) =>
            {
                _lastRequest?.ExcludedItemIds.Add(l.ItemId);
                ReSolveAndRefresh();
            };
            Grid.SetColumn(ex, 4);
            rg.Children.Add(ex);
            row.Child = rg;
            rightList.Children.Add(row);
        }

        Grid.SetRow(body, 1);
        grid.Children.Add(body);

        var footer = new Border
        {
            Background = ResourceBrush("App.Panel"), Padding = new Thickness(14, 8),
            BorderBrush = ResourceBrush("App.BorderSoft"), BorderThickness = new Thickness(0, 1, 0, 0),
        };
        var footerStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var close = new Button { Classes = { "ghost" }, Content = "< Back to build" };
        close.Click += (_, _) => ClosePeek();
        footerStack.Children.Add(close);
        footerStack.Children.Add(new TextBlock
        {
            Text = "Browsing only - picking a similar part here does not change the build.",
            FontSize = 10.5, Foreground = ResourceBrush("App.Faint"), VerticalAlignment = VerticalAlignment.Center,
        });
        footer.Child = footerStack;
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);

        card.Child = grid;
        return card;
    }

    private List<PeekPart> PeekParts(WizardSlot slot, string? selectedId = null)
    {
        IEnumerable<PeekPart> parts = slot switch
        {
            WizardSlot.Gpu => AppServices.Catalog.Models.Where(m => m.DefaultEnabled)
                .Select(m => new PeekPart(m.Id, m.Name,
                    $"{m.VramGb}GB - score {PerfScores.GpuScore(m):0}" +
                    (MarketPrice(m.Id) is { } p ? $" - ${p:0}" : ""), MarketPrice(m.Id), PerfScores.GpuScore(m))),
            WizardSlot.Cpu => Core.CpuCatalog.LoadDefault().Models
                .Select(m => new PeekPart(m.Id, m.Name,
                    $"{m.Socket} - gaming {m.Cgs:0}" +
                    (MarketPrice(m.Id) is { } p ? $" - ${p:0}" : ""), MarketPrice(m.Id), m.Cgs)),
            WizardSlot.Motherboard => Core.PartsCatalog.MotherboardSeries
                .Select(s => new PeekPart(s.Id, s.Name,
                    $"Socket {s.CapacityLabel}" + (MarketPrice(s.Id) is { } p ? $" - ${p:0}" : ""), MarketPrice(s.Id))),
            WizardSlot.Ram => Core.PartsCatalog.RamSeries
                .Select(s => new PeekPart(s.Id, s.Name,
                    $"{s.TypeName} - {s.CapacityLabel}" + (MarketPrice(s.Id) is { } p ? $" - ${p:0}" : ""), MarketPrice(s.Id))),
            WizardSlot.Storage => Core.PartsCatalog.DriveSeries
                .Select(s => new PeekPart(s.Id, s.Name,
                    s.CapacityLabel + (MarketPrice(s.Id) is { } p ? $" - ${p:0}" : ""), MarketPrice(s.Id))),
            WizardSlot.Psu => Core.PartsCatalog.PsuSeries
                .Select(s => new PeekPart(s.Id, s.Name,
                    $"{s.WattageW}W" + (MarketPrice(s.Id) is { } p ? $" - ${p:0}" : ""), MarketPrice(s.Id))),
            _ => Enumerable.Empty<PeekPart>(),
        };
        var selectedScore = parts.FirstOrDefault(p => p.Id == selectedId)?.Score ?? 0;
        return parts
            .OrderBy(p => selectedId != null && p.Id == selectedId ? 0 : 1)
            .ThenBy(p => selectedScore > 0 && p.Score > 0 ? Math.Abs(p.Score - selectedScore) : double.MaxValue)
            .ThenBy(p => p.Price is null)
            .ThenBy(p => p.Name)
            .ToList();
    }

    private double? MarketPrice(string id) => _solver?.Market.LivePrice(id);

    private void ClosePeek()
    {
        if (_openArchetype != null && _lastResult != null)
        {
            var b = _lastResult.AllBuilds.FirstOrDefault(x => x.Archetype == _openArchetype);
            if (b != null)
            {
                OverlayContent.Content = BuildDetail(b);
                return;
            }
        }
        CloseOverlay();
    }

    private void CloseOverlay()
    {
        OverlayHost.IsVisible = false;
        _openArchetype = null;
        _peekPartId = "";
    }

    // ---------------- compare tray ----------------

    private void PinBuild(BuildCandidate b)
    {
        Pinned.Add(new PinnedBuild
        {
            ArchetypeLabel = b.ArchetypeLabel,
            RequestSummary = $"{_lastRequest?.Workload} - {_lastRequest?.MonitorResolution} {_lastRequest?.RefreshTier}Hz - ${_lastRequest?.BudgetUsd:0} budget",
            TotalUsd = b.TotalUsd,
            GpuScore = b.GpuScore,
            CpuCgs = b.CpuCgs,
            SystemScore = b.SystemScore,
            ValueScore = b.ValueScore,
            PartsSummary = string.Join(" | ", b.Parts.Values.Select(p => $"{p.Name} ${p.EffectivePrice:0}")),
        });
        RenderCompareTray();
    }

    private void RenderCompareTray()
    {
        CompareTray.IsVisible = Pinned.Count > 0;
        CompareList.Children.Clear();
        foreach (var pin in Pinned)
        {
            var card = new Border
            {
                Classes = { "stat" }, Padding = new Thickness(10, 6), Margin = new Thickness(0, 0, 8, 6),
                MaxWidth = 320,
            };
            var stack = new StackPanel { Spacing = 2 };
            stack.Children.Add(new TextBlock
            {
                Text = $"{pin.ArchetypeLabel} - ${pin.TotalUsd:0}", FontSize = 12, FontWeight = FontWeight.SemiBold,
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"system {pin.SystemScore:0} - {pin.ValueScore:0.0} pts/$100 - GPU {pin.GpuScore:0} - CPU {pin.CpuCgs:0}",
                FontSize = 10.5, Classes = { "mono" }, Foreground = ResourceBrush("App.Dim"),
            });
            stack.Children.Add(new TextBlock
            {
                Text = pin.PartsSummary, FontSize = 10, Foreground = ResourceBrush("App.Faint"),
                TextWrapping = TextWrapping.Wrap, MaxHeight = 44, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var remove = new Button
            {
                Classes = { "ghost", "small" }, Content = "Unpin", FontSize = 10, Padding = new Thickness(6, 1),
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0),
            };
            var captured = pin;
            remove.Click += (_, _) => { Pinned.Remove(captured); RenderCompareTray(); };
            stack.Children.Add(remove);
            card.Child = stack;
            CompareList.Children.Add(card);
        }
    }

    // ---------------- helpers ----------------

    private static IBrush ResourceBrush(string key)
    {
        if (Avalonia.Application.Current!.TryGetResource(key, Avalonia.Application.Current.ActualThemeVariant, out var v) && v is IBrush b)
            return b;
        return Brushes.Gray;
    }

    private static IBrush ResourceBrushStatic(string key) => ResourceBrush(key);
}
