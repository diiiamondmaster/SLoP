using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

/// <summary>
/// v1.3 gutted-card hardening. A real user report: a $500 "RTX 4090 ... no core no vram"
/// listing was accepted as a clean data point. Root cause had two parts:
///  1. the v1.0.1-era patterns (which many users still ran - see the migration tests)
///     had no rule for "no core" / "no pcb" / "without pcb" phrasings, and
///  2. water-block / cooler-shroud products listed as cards slipped through as flags.
/// These tests use the exact phrasings found in live eBay search results.
/// </summary>
public class GuttedCardTests
{
    private static readonly GpuCatalog Catalog = GpuCatalog.LoadDefault();
    private static GpuModel Model(string id) => Catalog.Find(id) ?? throw new ArgumentException(id);

    private static string? Evaluate(string modelId, string title, decimal price = 500m,
        string condition = "Used", string? category = null, decimal? ship = 0m)
    {
        var l = new ListingCandidate
        {
            ItemId = "t", Title = title, Price = price, Shipping = ship,
            Currency = "USD", Condition = condition, CardCount = 1,
            PrimaryCategory = category ?? "Graphics/Video Cards | Computers/Tablets & Networking | Computer Components & Parts",
        };
        return new ListingFilter(Catalog, new FilterOptions()).Evaluate(Model(modelId), l);
    }

    [Theory]
    [InlineData("rtx-4090", "NVIDIA GeForce RTX 4090 Founders Edition - No Core No VRAM")]
    [InlineData("rtx-4090", "PNY RTX 4090 GPU Heatsink Cooler F No PCB NO CORE NO VRAM")]
    [InlineData("rtx-4090", "ASUS NVIDIA GeForce RTX 4090 STRIX PCB, NO Vram, No Core")]
    [InlineData("rtx-4090", "ASUS TUF RTX 4090 OG Cooler Heatsink Fan Shroud Backplate + Bare PCB No GPU/VRAM")]
    [InlineData("rtx-3090", "Cooler Shroud For MSI RTX 3090 Trio Gaming X Cooling Heatsink Pcb (No Core VRAM)")]
    [InlineData("rtx-3090", "MSI RTX 3090 GAMING X TRIO 24G GPU (No Core & VRAM)  - FOR PARTS")]
    [InlineData("rtx-4090", "MSI NVIDIA RTX 4090 GAMING TRIO GPU Heatsink/Fans/Backplate - NO GPU/PCB BOARD")]
    [InlineData("rtx-4090", "MSI GeForce RTX 4090 SUPRIM X 24G Graphics Card GPU Heatsink/Fans *No PCB*")]
    [InlineData("rtx-3090-ti", "NVIDIA RTX 3090 Ti FOUNDER'S EDITION GPU Heatsink/Fans (without PCB board)")]
    [InlineData("rtx-4090", "NVIDIA RTX 4090 Core and VRAM removed, cooler only")]
    [InlineData("rtx-4090", "RTX 4090 FE shell - core removed, vram harvested")]
    [InlineData("rtx-3080-10gb", "Gigabyte RTX 3080 Gaming OC - GPU core missing")]
    [InlineData("rtx-3070", "EVGA RTX 3070 XC3 - no memory chips, bare pcb")]
    [InlineData("rtx-4090", "RTX 4090 gutted - stripped board")]
    [InlineData("rtx-2080-ti", "RTX 2080 Ti PCB no die no vram")]
    public void Gutted_Card_Phrasings_Are_Rejected(string modelId, string title)
    {
        var reason = Evaluate(modelId, title);
        Assert.NotNull(reason);
        Assert.DoesNotContain("shipping", reason, StringComparison.OrdinalIgnoreCase); // not just the shipping flag
    }

    [Theory]
    [InlineData("rtx-4090", "Corsair XG7 RGB RTX 4090 GPU Water Block")]
    [InlineData("rtx-4090", "Optimus RTX4090 TUF/STRIX water block (Read)")]
    [InlineData("rtx-3090", "EKWB EK GPU Quantum Vector Fe RTX 3090 Black  Water Block")]
    [InlineData("rtx-3070", "EK-Quantum Vector RTX 3070 Water Block")]
    [InlineData("rtx-4090", "Water cooler for ASUS ROG Strix LC GeForce RTX 4090 OC 24GB GDDR6X Graphics Card")]
    [InlineData("rtx-3090", "Cooler Shroud For MSI RTX 3090 Trio Gaming X")]
    [InlineData("rtx-3080-10gb", "RTX 3080 waterblock EK nickel")]
    [InlineData("rtx-3090", "Gigabyte Gaming NVIDIA GeForce RTX 3090 Turbo  *BOX / PACKAGING ONLY*")]
    [InlineData("rtx-4090", "Box for NVIDIA GeForce RTX 4090 Founders Edition 24GB")]
    public void Water_Block_And_Cooler_Products_Are_Rejected(string modelId, string title)
    {
        Assert.NotNull(Evaluate(modelId, title));
    }

    [Theory]
    [InlineData("rtx-3090", "NVIDIA GeForce RTX 3090 FE with water block installed - works great")]
    [InlineData("titan-x-pascal", "NVIDIA GeForce GTX Titan X Pascal EK Waterblocked 12GB GDDRX5 Graphics Card")]
    [InlineData("rtx-3080-10gb", "Gigabyte RTX 3080 Gaming OC Waterblock (card included)")]
    [InlineData("rtx-3090", "MSI RTX 3090 Gaming X Trio 24G pulled from my watercooled build")]
    [InlineData("titan-rtx", "NVIDIA Titan RTX 24GB GDDR6 Graphics Card (No Cooler Shroud) - AI Cuda GPU")]
    public void Cards_With_Blocks_Installed_Are_Kept(string modelId, string title)
    {
        var reason = Evaluate(modelId, title, price: 700m);
        Assert.Null(reason); // not rejected (flag ok - but these should be clean enough)
    }

    [Fact]
    public void Live_Cheap_Flagship_Dump_Contains_No_Clean_Junk()
    {
        // 396 live listings from cheap RTX 4090 / RTX 3090 searches (Nov 2026). The band
        // below the model-specific price floor is populated by boxes, coolers, backplates,
        // water blocks and gutted boards - a working card never sells there. A "clean"
        // verdict in that band is a filter bug (this is exactly how a $500 "no core no
        // vram" 4090 reached a real user's Deal List).
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "live_cheap_flagships.json");
        Assert.True(File.Exists(path), "fixture missing");
        var doc = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(path))!;
        var filter = new ListingFilter(Catalog, new FilterOptions());
        var m4090 = Model("rtx-4090");
        var m3090 = Model("rtx-3090");
        var m3090ti = Model("rtx-3090-ti");
        // No real working card exists under these prices in this market snapshot
        // (cheapest genuine 3090 in the dump: $1,599; cheapest 4090: $3,199).
        decimal Floor(GpuModel m) => m.Id == "rtx-4090" ? 1200m : 900m;
        int matched = 0, clean = 0;
        var cleanTitles = new List<string>();
        foreach (var e in doc)
        {
            var title = e.GetProperty("title").GetString()!;
            var price = decimal.Parse(e.GetProperty("price").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            foreach (var model in new[] { m4090, m3090, m3090ti })
            {
                if (!Catalog.TitleMatches(model, title)) continue;
                if (price >= Floor(model)) continue;              // above the junk band: real cards, fine
                matched++;
                var l = new ListingCandidate
                {
                    ItemId = e.GetProperty("itemId").GetString() ?? "", Title = title,
                    Price = price, Shipping = 0m, Currency = "USD",
                    Condition = e.GetProperty("condition").GetString() ?? "Used",
                    CardCount = ListingFilter.DetectCardCount(title),
                    PrimaryCategory = "Graphics/Video Cards | Computers/Tablets & Networking | Computer Components & Parts",
                };
                var reject = filter.Evaluate(model, l);
                if (reject == null && l.FlagReason.Length == 0)
                {
                    clean++;
                    cleanTitles.Add($"[{model.Id}] ${price} {title}");
                }
            }
        }
        Assert.True(matched > 40, $"dump too small: {matched} model matches");
        Assert.Empty(cleanTitles); // every matched listing is rejected or at least flagged
    }
}

/// <summary>
/// v1.3 settings migration: users who saved the exclusion list in Settings kept running
/// the OLD default patterns forever (the v1.1 migration only upgraded a list that was
/// byte-identical to the v1.0.1 defaults). The fix: stamp the defaults version, and on
/// upgrade keep only the user's own entries - defaults refresh underneath.
/// </summary>
public class ExclusionMigrationTests
{
    [Fact]
    public void Unstamped_Old_Default_List_Is_Upgraded_To_Current()
    {
        // a v1.0.x-era user who clicked Save: list == v1.0.1 defaults, no version stamp
        var s = new AppSettings { GenericExclusions = ListingFilter.LegacyV101Exclusions.ToList() };
        s.Validate();
        Assert.Null(s.GenericExclusions);
        Assert.Equal(ListingFilter.DefaultsVersion, s.ExclusionsDefaultsVersion);
    }

    [Fact]
    public void V1_1_And_V1_2_Default_Lists_Are_Upgraded()
    {
        foreach (var old in new[] { ListingFilter.V11Defaults, ListingFilter.V12Defaults })
        {
            var s = new AppSettings { GenericExclusions = old.ToList() };
            s.Validate();
            Assert.Null(s.GenericExclusions);
        }
    }

    [Fact]
    public void Old_Defaults_Plus_Custom_Keeps_Only_The_Custom()
    {
        // the user edited one line in v1.0.x: the v1.1 SequenceEqual migration skipped
        // them forever. Now the stale defaults are dropped and the custom line survives.
        var saved = ListingFilter.LegacyV101Exclusions.ToList();
        saved.Add(@"\bbanana\b");
        var s = new AppSettings { GenericExclusions = saved };
        s.Validate();
        Assert.Null(s.GenericExclusions);
        Assert.NotNull(s.ExtraExclusions);
        var custom = s.ExtraExclusions!;
        Assert.Contains(@"\bbanana\b", custom);
        Assert.DoesNotContain(ListingFilter.LegacyV101Exclusions[0], custom);
    }

    [Fact]
    public void Current_Version_List_Is_Left_Alone()
    {
        var s = new AppSettings
        {
            GenericExclusions = ListingFilter.DefaultExclusions.ToList(),
            ExclusionsDefaultsVersion = ListingFilter.DefaultsVersion,
        };
        s.Validate();
        Assert.NotNull(s.GenericExclusions); // current build's own list: untouched
        Assert.Empty(s.ExtraExclusions);
    }

    [Fact]
    public void Current_Defaults_Applied_After_Upgrade()
    {
        // the upgraded settings must produce a filter with the new gutted-card rules
        var s = new AppSettings { GenericExclusions = ListingFilter.LegacyV101Exclusions.ToList() };
        s.Validate();
        var filter = new ListingFilter(GpuCatalog.LoadDefault(), ScanService.BuildFilterOptions(s));
        var l = new ListingCandidate
        {
            ItemId = "x", Title = "NVIDIA GeForce RTX 4090 FE No Core No VRAM", Price = 500m,
            Shipping = 0m, Currency = "USD", Condition = "Used", CardCount = 1,
        };
        Assert.NotNull(filter.Evaluate(GpuCatalog.LoadDefault().Find("rtx-4090")!, l));
    }

    [Fact]
    public void Scrub_Version_Defaults_To_Unrun()
    {
        var s = new AppSettings();
        Assert.Equal(0, s.HistoryScrubVersion);
        Assert.False(s.HistoryScrubDone);
    }
}
