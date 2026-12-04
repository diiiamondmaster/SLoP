using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using GPUScout.Core;

namespace GPUScout.Views;

/// <summary>
/// v4.0 - the build wizard page (Core/BuildWizard.cs, docs/BUILD_WIZARD.md):
/// Step 1 presets + advanced slot overrides, Step 2 owned-hardware picker,
/// Step 3 branching requirements, then the four archetype build cards with
/// per-listing Exclude buttons, the what-if drawer and the session compare
/// tray. The solver itself is synchronous and in-memory; the only async part
/// is loading the market snapshot off the UI thread.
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

    private static readonly (WizardSlot slot, string label)[] SlotOrder =
    {
        (WizardSlot.Gpu, "GPU"), (WizardSlot.Cpu, "CPU"), (WizardSlot.Motherboard, "Motherboard"),
        (WizardSlot.Ram, "RAM"), (WizardSlot.Storage, "Storage"), (WizardSlot.Psu, "PSU"),
        (WizardSlot.Case, "Case"), (WizardSlot.Cooler, "Cooler"), (WizardSlot.Monitor, "Monitor"),
        (WizardSlot.Extras, "Extras"),
    };

    private readonly Dictionary<WizardSlot, SlotState> _slots = WizardPresets.SlotsFor(WizardPresets.FullPc);
    private readonly Dictionary<WizardSlot, string> _owned = new();
    private readonly Dictionary<WizardSlot, (TextBox search, ListBox list)> _ownedPickers = new();
    private readonly Dictionary<WizardSlot, ToggleButton[]> _slotButtons = new();

    private WizardRequest? _lastRequest;
    private WizardSolver? _solver;
    private int _presetIndex;
    private bool _ready;

    public WizardPage()
    {
        InitializeComponent();
        BuildPresetButtons();
        BuildSlotGrid();
        Wire();
        UpdateVisibility();
        RenderCompareTray();
        _ready = true;
    }

    /// <summary>Called by the main window when the page is opened after a scan
    /// (the dirty-page refresh system): reloads the market behind the current
    /// request if the user has already solved once.</summary>
    public void RefreshData()
    {
        if (_lastRequest != null) _ = SolveAsync(keepExclusions: true);
    }

    /// <summary>Dev automation (--shots DIR): solves once with the current form
    /// values so the screenshot walk can capture a populated results panel.</summary>
    public async System.Threading.Tasks.Task SolveForShots()
    {
        await SolveAsync(keepExclusions: true);
        await System.Threading.Tasks.Task.Delay(400);
    }

    // ---------------- Step 1 ----------------

    private void BuildPresetButtons()
    {
        PresetPanel.Children.Clear();
        for (int i = 0; i < WizardPresets.All.Length; i++)
        {
            var (id, label, hint) = WizardPresets.All[i];
            var b = new ToggleButton { Classes = { "seg" }, Content = label, Margin = new Thickness(0, 0, 8, 4) };
            ToolTip.SetTip(b, hint);
            var idx = i;
            b.IsCheckedChanged += (_, _) =>
            {
                if (b.IsChecked != true) return;
                _presetIndex = idx;
                foreach (var slot in SlotOrder) _slots[slot.slot] = WizardPresets.SlotsFor(id)[slot.slot];
                _owned.Clear();
                foreach (var pickers in _ownedPickers.Values)
                {
                    pickers.search.Text = "";
                    if (pickers.list.SelectedIndex >= 0) pickers.list.SelectedIndex = -1;
                }
                SyncSlotGrid();
                UpdateVisibility();
            };
            PresetPanel.Children.Add(b);
        }
        if (PresetPanel.Children.Count > 0) ((ToggleButton)PresetPanel.Children[0]).IsChecked = true;
    }

    private void BuildSlotGrid()
    {
        SlotRows.Children.Clear();
        _slotButtons.Clear();
        foreach (var (slot, label) in SlotOrder)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var name = new TextBlock { Text = label, Width = 100, FontSize = 12, Foreground = ResourceBrush("App.Dim"), VerticalAlignment = VerticalAlignment.Center };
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
                    Margin = new Thickness(0, 0, 4, 0),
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
                    if (st != SlotState.Owned && _owned.ContainsKey(slot)) _owned.Remove(slot);
                    UpdateVisibility();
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

    // ---------------- Step 2: owned pickers ----------------

    private sealed record OwnedChoice(string id, string label, string detail);

    private static List<OwnedChoice> OwnedChoices(WizardSlot slot) => slot switch
    {
        WizardSlot.Gpu => AppServices.Catalog.Models
            .Select(m => new OwnedChoice(m.Id, m.Name, $"{m.VramGb}GB - score {PerfScores.GpuScore(m):0}")).ToList(),
        WizardSlot.Cpu => Core.CpuCatalog.LoadDefault().Models
            .Select(m => new OwnedChoice(m.Id, m.Name, $"{m.Socket} - gaming {m.Cgs:0} / work {m.Mts:0}")).ToList(),
        WizardSlot.Motherboard => Core.PartsCatalog.MotherboardSeries
            .Select(s => new OwnedChoice(s.Id, s.Name, "socket " + s.CapacityLabel)).ToList(),
        WizardSlot.Ram => Core.PartsCatalog.RamSeries
            .Select(s => new OwnedChoice(s.Id, s.Name, s.TypeName)).ToList(),
        WizardSlot.Storage => Core.PartsCatalog.DriveSeries
            .Select(s => new OwnedChoice(s.Id, s.Name, s.CapacityLabel)).ToList(),
        WizardSlot.Psu => Core.PartsCatalog.PsuSeries
            .Select(s => new OwnedChoice(s.WattageW.ToString(), $"PSU {s.WattageW}W", "wattage")).ToList(),
        _ => new List<OwnedChoice>(),
    };

    private void RebuildOwnedPickers()
    {
        OwnedPickers.Children.Clear();
        _ownedPickers.Clear();
        OwnedSection.IsVisible = SlotOrder.Any(s => _slots[s.slot] == SlotState.Owned);
        if (!OwnedSection.IsVisible) return;

        foreach (var (slot, label) in SlotOrder)
        {
            if (_slots[slot] != SlotState.Owned) continue;
            if (slot is WizardSlot.Monitor or WizardSlot.Case or WizardSlot.Cooler or WizardSlot.Extras)
            {
                // Free-form owned slots: the monitor's res/Hz come from the
                // monitor panel; case/cooler/extras just exist at $0.
                continue;
            }

            var header = new TextBlock
            {
                Text = label + " you own", FontSize = 12.5, FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 4, 0, 2),
            };
            var search = new TextBox { Watermark = "Search " + label.ToLowerInvariant() + "...", Width = 320 };
            var list = new ListBox { MaxHeight = 150, Width = 460 };
            var choices = OwnedChoices(slot);

            void ApplyFilter()
            {
                var q = (search.Text ?? "").Trim();
                var items = (q.Length == 0 ? choices : choices.Where(c => c.label.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || c.detail.Contains(q, StringComparison.OrdinalIgnoreCase))).Take(40).ToList();
                list.ItemsSource = items;
                // re-select the currently locked part
                if (_owned.TryGetValue(slot, out var id))
                    list.SelectedIndex = items.FindIndex(c => c.id == id);
            }

            search.TextChanged += (_, _) => ApplyFilter();
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedItem is OwnedChoice c) _owned[slot] = c.id;
            };
            ApplyFilter();
            if (_owned.ContainsKey(slot) && list.SelectedIndex < 0)
            {
                // keep a locked part from a preset switch visible
                var idx = choices.FindIndex(c => c.id == _owned[slot]);
                if (idx >= 0) { list.ItemsSource = choices.Take(40).ToList(); list.SelectedIndex = Math.Min(idx, 39); }
            }

            var panel = new StackPanel { Spacing = 4 };
            panel.Children.Add(header);
            panel.Children.Add(search);
            panel.Children.Add(list);
            OwnedPickers.Children.Add(panel);
            _ownedPickers[slot] = (search, list);
        }
    }

    // ---------------- Step 3 wiring ----------------

    private void Wire()
    {
        ChkAdvanced.IsCheckedChanged += (_, _) =>
        {
            var on = ChkAdvanced.IsChecked == true;
            SlotGrid.IsVisible = on;
            AdvancedHint.IsVisible = on;
        };
        BudgetBox.TextChanged += (_, _) => { };
        WorkloadCombo.SelectionChanged += (_, _) => { };
        SettingsSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == "Value") UpdateSliderLabel();
        };
        RamSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == "Value") UpdateRamLabel();
        };
        ChkAio.IsCheckedChanged += (_, _) => { };
        ChkDefect.IsCheckedChanged += (_, _) => { };
        MonitorCountCombo.SelectionChanged += (_, _) => UpdateVisibility();
        BtnSolve.Click += (_, _) => _ = SolveAsync(keepExclusions: false);
        BtnReset.Click += (_, _) =>
        {
            _lastRequest = null;
            _owned.Clear();
            _presetIndex = 0;
            if (PresetPanel.Children.Count > 0) ((ToggleButton)PresetPanel.Children[0]).IsChecked = true;
            foreach (var (slot, _) in SlotOrder) _slots[slot] = WizardPresets.SlotsFor(WizardPresets.FullPc)[slot];
            SyncSlotGrid();
            BudgetBox.Text = "800";
            WorkloadCombo.SelectedIndex = 0;
            SettingsSlider.Value = 0;
            RamSlider.Value = 2;
            ChkAio.IsChecked = false;
            ChkDefect.IsChecked = false;
            ResolutionCombo.SelectedIndex = 1;
            RefreshCombo.SelectedIndex = 2;
            MonitorCountCombo.SelectedIndex = 0;
            MultiModeCombo.SelectedIndex = 1;
            StorageCombo.SelectedIndex = 1;
            ResultsPanel.IsVisible = false;
            UpdateVisibility();
            SolveStatus.Text = "";
        };
        BtnClearCompare.Click += (_, _) => { Pinned.Clear(); RenderCompareTray(); };
    }

    private void UpdateSliderLabel()
    {
        var idx = (int)Math.Clamp(SettingsSlider.Value, -2, 2) + 2;
        SliderValueText.Text = SliderTexts[idx].label;
    }

    private void UpdateRamLabel()
    {
        var idx = (int)Math.Clamp(RamSlider.Value, 0, 4);
        RamValueText.Text = RamSteps[idx] + " GB";
        RamTooltipLive.Text = RamTooltips[idx];
        RamTooltipText.Text = RamTooltips[idx] + " " +
            "If the requested capacity cannot be built from live listings, the wizard steps down (64 GB -> 32 GB -> 16 GB) and shows a warning badge - it never invents a price.";
    }

    private void UpdateVisibility()
    {
        RebuildOwnedPickers();
        Step2Hint.IsVisible = OwnedSection.IsVisible != true;

        var cpuActive = _slots[WizardSlot.Cpu] != SlotState.Ignore;
        var ramActive = _slots[WizardSlot.Ram] != SlotState.Ignore;
        RamPanel.IsVisible = ramActive || cpuActive;
        CoolingPanel.IsVisible = cpuActive || _slots[WizardSlot.Cooler] != SlotState.Ignore;
        MonitorPanel.IsVisible = _slots[WizardSlot.Monitor] != SlotState.Ignore;
        MultiMonitorPanel.IsVisible = MonitorCountCombo.SelectedIndex > 0;
        StoragePanel.IsVisible = _slots[WizardSlot.Storage] == SlotState.Need;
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
            Workload = WorkloadCombo.SelectedIndex switch
            {
                1 => "Hybrid", 2 => "Workstation", _ => "Gaming",
            },
            SettingsSlider = (int)Math.Clamp(SettingsSlider.Value, -2, 2),
            RamCapacityGb = int.Parse(RamSteps[(int)Math.Clamp(RamSlider.Value, 0, 4)]),
            AllowUsedAio = ChkAio.IsChecked == true,
            MonitorResolution = ResolutionCombo.SelectedIndex switch
            {
                0 => "1080p", 2 => "4K", _ => "1440p",
            },
            RefreshTier = RefreshCombo.SelectedIndex switch
            {
                0 => "60-75", 1 => "90-120", 3 => "240+", _ => "144-180",
            },
            AllowMinorDefectPanels = ChkDefect.IsChecked == true,
            MonitorCount = MonitorCountCombo.SelectedIndex + 1,
            MultiMonitorMode = MultiModeCombo.SelectedIndex switch
            {
                0 => "size", 2 => "trifecta", 3 => "custom", _ => "size-res",
            },
            StorageTier = StorageCombo.SelectedIndex switch
            {
                0 => "512gb-nvme", 2 => "2tb-nvme", 3 => "512gb-sata", 4 => "1tb-sata",
                5 => "1tb-m2sata", 6 => "2tb-hdd", 7 => "4tb-hdd", _ => "1tb-nvme",
            },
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
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = solver.Solve(req);
            sw.Stop();
            SolveStatus.Text = $"Solved in {sw.ElapsedMilliseconds} ms";
            RenderResults(result, req);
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

    /// <summary>Instant re-solve after an Exclude click - the market snapshot
    /// is already in memory, so only the solve runs (the sheet's &lt;50ms).</summary>
    private void ReSolve()
    {
        if (_solver == null || _lastRequest == null) return;
        var result = _solver.Solve(_lastRequest);
        RenderResults(result, _lastRequest);
    }

    // ---------------- results rendering ----------------

    private void RenderResults(WizardResult result, WizardRequest req)
    {
        ResultsPanel.IsVisible = true;
        BuildCards.Children.Clear();
        WhatIfList.Children.Clear();

        var builds = result.AllBuilds;
        if (builds.Count == 0)
        {
            ResultsSummary.Text = "no complete build - see the warnings below";
            var empty = new Border
            {
                Classes = { "card" }, Padding = new Thickness(14, 10),
                Child = new TextBlock
                {
                    Text = "Nothing could be solved with these requirements. " +
                           string.Join(" ", result.Warnings) +
                           " Try a higher budget, set owned parts to OWNED, or run a scan first.",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ResourceBrush("App.Dim"),
                },
            };
            BuildCards.Children.Add(empty);
        }
        else
        {
            ResultsSummary.Text = $"{builds.Count} builds - GPU score vs budget shown per card; every price is the live cheapest clean listing";
            foreach (var b in builds) BuildCards.Children.Add(BuildCard(b, result));
        }

        foreach (var pivot in result.Pivots)
        {
            var tb = new TextBlock
            {
                Text = pivot, TextWrapping = TextWrapping.Wrap, FontSize = 11.5,
                Foreground = ResourceBrush("App.Dim"), Margin = new Thickness(0, 0, 0, 2),
            };
            WhatIfList.Children.Add(tb);
        }
        WhatIfDrawer.IsVisible = result.Pivots.Count > 0;
    }

    private Border BuildCard(BuildCandidate b, WizardResult result)
    {
        var overBudget = b.TotalUsd > _lastRequest!.BudgetUsd;
        var root = new Border { Classes = { "card" }, Padding = new Thickness(14, 12) };
        var stack = new StackPanel { Spacing = 8 };

        // header: archetype + totals
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
        var title = new StackPanel { Orientation = Orientation.Vertical, Spacing = 2 };
        title.Children.Add(new TextBlock
        {
            Text = b.ArchetypeLabel, FontSize = 14.5, FontWeight = FontWeight.Bold,
            Foreground = overBudget ? ResourceBrush("App.Warn") : ResourceBrush("App.Text"),
        });
        title.Children.Add(new TextBlock
        {
            Text = b.ArchetypeHint, FontSize = 11, Foreground = ResourceBrush("App.Faint"),
            TextWrapping = TextWrapping.Wrap, MaxWidth = 560,
        });
        header.Children.Add(title);

        var totalText = new TextBlock
        {
            Text = $"${b.TotalUsd:0}", FontSize = 17, FontWeight = FontWeight.Bold, Classes = { "mono" },
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
            Foreground = overBudget ? ResourceBrush("App.Warn") : ResourceBrush("App.Good"),
        };
        ToolTip.SetTip(totalText, overBudget ? "Over your budget, within the 8% grace slack" : "Total of the primary listings, shipping included");
        Grid.SetColumn(totalText, 1);
        header.Children.Add(totalText);

        var sysText = new TextBlock
        {
            Text = $"sys {b.SystemScore:0}", FontSize = 13, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        };
        ToolTip.SetTip(sysText, "System Performance Score: " +
                      $"{PerfScores.SystemScoreWeights(_lastRequest!.Workload).gpu * 100:0}% GPU score + " +
                      $"{PerfScores.SystemScoreWeights(_lastRequest.Workload).cpu * 100:0}% effective CPU");
        Grid.SetColumn(sysText, 2);
        header.Children.Add(sysText);

        var valueText = new TextBlock
        {
            Text = $"value {b.ValueScore:0.0}", FontSize = 12, Classes = { "mono" },
            Foreground = ResourceBrush("App.Dim"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        ToolTip.SetTip(valueText, "Value Score: System Performance Score per $100 of total price");
        Grid.SetColumn(valueText, 3);
        header.Children.Add(valueText);
        stack.Children.Add(header);

        // part cards
        foreach (var slot in SlotOrder)
        {
            if (!b.Parts.TryGetValue(slot.slot, out var pick)) continue;
            stack.Children.Add(PartCard(pick));
        }

        // warnings
        foreach (var w in b.Warnings)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "! " + w, TextWrapping = TextWrapping.Wrap, FontSize = 11,
                Foreground = ResourceBrush("App.Warn"), Margin = new Thickness(0, 0, 0, 2),
            });
        }

        // actions
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var compare = new Button
        {
            Classes = { "ghost" }, Content = "+ Compare",
        };
        ToolTip.SetTip(compare, "Pin this build to the compare tray - it stays across wizard runs");
        compare.Click += (_, _) =>
        {
            Pinned.Add(new PinnedBuild
            {
                ArchetypeLabel = b.ArchetypeLabel,
                RequestSummary = $"{_lastRequest!.Workload} - {_lastRequest.MonitorResolution} {_lastRequest.RefreshTier}Hz - ${_lastRequest.BudgetUsd:0} budget",
                TotalUsd = b.TotalUsd,
                GpuScore = b.GpuScore,
                CpuCgs = b.CpuCgs,
                SystemScore = b.SystemScore,
                ValueScore = b.ValueScore,
                PartsSummary = string.Join(" | ", b.Parts.Values.Select(p => $"{p.Name} ${p.EffectivePrice:0}")),
            });
            RenderCompareTray();
        };
        actions.Children.Add(compare);
        stack.Children.Add(actions);

        root.Child = stack;
        return root;
    }

    private Border PartCard(PartPick pick)
    {
        var card = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#FF14161C")),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7),
            BorderBrush = ResourceBrush("App.BorderSoft"), BorderThickness = new Thickness(1),
        };
        var stack = new StackPanel { Spacing = 3 };

        // header line: name + detail + price + score
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        var nameStack = new StackPanel { Orientation = Orientation.Vertical };
        nameStack.Children.Add(new TextBlock
        {
            Text = pick.Name, FontSize = 12.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        nameStack.Children.Add(new TextBlock
        {
            Text = pick.Detail, FontSize = 10.5, Foreground = ResourceBrush("App.Faint"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        head.Children.Add(nameStack);

        var price = new TextBlock
        {
            Text = pick.State == SlotState.Owned ? "owned ($0)"
                : pick.PriceUsd == null ? "not tracked"
                : $"${pick.EffectivePrice:0}" + (pick.CombinedListings > 1 ? " (2 listings)" : ""),
            FontSize = 13, FontWeight = FontWeight.SemiBold, Classes = { "mono" },
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
            Foreground = pick.PriceUsd == null ? ResourceBrush("App.Warn") : ResourceBrush("App.Text"),
        };
        Grid.SetColumn(price, 1);
        head.Children.Add(price);

        if (pick.Score > 0 && !string.IsNullOrEmpty(pick.ScoreLabel))
        {
            var score = new TextBlock
            {
                Text = $"{pick.Score:0} {pick.ScoreLabel}", FontSize = 12, Classes = { "mono" },
                Foreground = ResourceBrush("App.Dim"), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            Grid.SetColumn(score, 2);
            head.Children.Add(score);
        }
        stack.Children.Add(head);

        // per-slot warnings (RAM step-down etc.)
        foreach (var w in pick.Warnings)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "! " + w, TextWrapping = TextWrapping.Wrap, FontSize = 10.5,
                Foreground = ResourceBrush("App.Warn"),
            });
        }

        // listings: the primary pick + backups, each with its own exclude button
        var n = Math.Min(pick.Listings.Count, pick.CombinedListings > 1 ? 2 : 1);
        for (int i = 0; i < Math.Max(n, pick.Listings.Count > 0 ? 1 : 0); i++)
        {
            if (i >= pick.Listings.Count) break;
            var l = pick.Listings[i];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };

            var link = new Button
            {
                Classes = { "ghost" }, Content = new TextBlock
                {
                    Text = l.Title, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 460,
                },
            };
            ToolTip.SetTip(link, "Open this listing on eBay");
            link.Click += (_, _) => MainWindow.OpenUrl(l.Url);
            row.Children.Add(link);

            var total = new TextBlock
            {
                Text = $"${l.Total:0}", FontSize = 11, Classes = { "mono" },
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
            };
            Grid.SetColumn(total, 1);
            row.Children.Add(total);

            if (l.Condition.Length > 0)
            {
                var cond = new TextBlock
                {
                    Text = l.Condition, FontSize = 10, Foreground = ResourceBrush("App.Faint"),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
                };
                Grid.SetColumn(cond, 2);
                row.Children.Add(cond);
            }

            // The Exclude button: bans this listing id in-session and promotes
            // the next backup (re-solve is instant).
            var exclude = new Button
            {
                Content = "\U0001F6AB", FontSize = 11, Padding = new Thickness(6, 2),
            };
            ToolTip.SetTip(exclude, "Exclude this listing - the next-best backup takes its place");
            exclude.Click += (_, _) =>
            {
                _lastRequest?.ExcludedItemIds.Add(l.ItemId);
                ReSolve();
            };
            Grid.SetColumn(exclude, 3);
            row.Children.Add(exclude);
            stack.Children.Add(row);
        }

        if (pick.Listings.Count > 1 && pick.CombinedListings == 1)
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"+ {pick.Listings.Count - 1} backup listing(s) - excluding the shown one promotes the next",
                FontSize = 10, Foreground = ResourceBrush("App.Faint"),
            });
        }

        card.Child = stack;
        return card;
    }

    // ---------------- compare tray ----------------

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
                Text = $"sys {pin.SystemScore:0} - value {pin.ValueScore:0.0} - GPU {pin.GpuScore:0} - CPU {pin.CpuCgs:0}",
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
}
