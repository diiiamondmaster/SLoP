using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SLoP.Core;

/// <summary>A GPU model tracked by the app (from the baked-in catalog).</summary>
public sealed class GpuModel
{
    public string Id { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Name { get; set; } = "";
    public string Series { get; set; } = "";
    public int VramGb { get; set; }
    public string VramType { get; set; } = "";
    public double VramSpeedGbps { get; set; }
    public double BandwidthGBs { get; set; }
    public int TdpW { get; set; }
    public int TimeSpyGraphics { get; set; }
    /// <summary>3DMark Steel Nomad DX12 graphics score (v3.3, the official UL
    /// Solutions median - docs/PERF_SCORES.md). 0 = no published median (legacy
    /// 2GB/DX11 cards, cut-down variants without their own UL page): the score
    /// formula's zero-trap guard then falls back to Time Spy alone.</summary>
    public int SteelNomad { get; set; }
    public int MsrpUsd { get; set; }
    public int ReleaseYear { get; set; }
    public string SearchQuery { get; set; } = "";
    /// <summary>VRAM sizes real sibling products of this model name were sold with
    /// (e.g. the GTX 1050 Ti shipped as both 2GB and 4GB but is one catalog model).
    /// Titles stating one of these never trip the VRAM-mismatch rule.</summary>
    public int[] AltVramGb { get; set; } = Array.Empty<int>();
    public string[] IncludePatterns { get; set; } = Array.Empty<string>();
    /// <summary>Matches that only count when a GPU-context word is also present
    /// (bare model numbers, AMD's collision-prone "rx NNN" tokens, Titan names).</summary>
    public string[] LooseIncludePatterns { get; set; } = Array.Empty<string>();
    /// <summary>GPU-context patterns (ANY must match) required to accept a loose match.</summary>
    public string[] ContextPatterns { get; set; } = Array.Empty<string>();
    /// <summary>Bare tokens ("3060", "titan xp") used ONLY for cross-model mention
    /// detection - broader than the matching patterns so "3060 3070 3080 3090"
    /// keyword spam is recognized without brand prefixes.</summary>
    public string[] MentionPatterns { get; set; } = Array.Empty<string>();
    public string[] ExcludePatterns { get; set; } = Array.Empty<string>();
    public string[] RequirePatterns { get; set; } = Array.Empty<string>();
    public bool DefaultEnabled { get; set; } = true;

    // Compiled at load time
    [NonSerialized] public Regex[]? IncludeRegex;
    [NonSerialized] public Regex[]? LooseIncludeRegex;
    [NonSerialized] public Regex[]? ContextRegex;
    [NonSerialized] public Regex[]? MentionRegex;
    [NonSerialized] public Regex[]? ExcludeRegex;
    [NonSerialized] public Regex[]? RequireRegex;

    /// <summary>Per-model scam floor for the eBay API price filter (item price).</summary>
    public decimal ApiPriceFloor => Math.Max(15m, Math.Round((decimal)(MsrpUsd * 0.08m), 0));

    /// <summary>Client-side floor applied to price+shipping total.</summary>
    public decimal ClientFloorBase => Math.Max(20m, Math.Round((decimal)(MsrpUsd * 0.10m), 0));
}

/// <summary>A candidate listing returned by the eBay Browse API.</summary>
public sealed class ListingCandidate
{
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Condition { get; set; } = "";
    public string ConditionId { get; set; } = "";
    public string Seller { get; set; } = "";
    public int? SellerFeedbackScore { get; set; }
    public double? SellerFeedbackPct { get; set; }
    /// <summary>Primary eBay category name (missing on some items).</summary>
    public string PrimaryCategory { get; set; } = "";
    public string ItemEndDate { get; set; } = "";
    public decimal Price { get; set; }
    public decimal? Shipping { get; set; }
    public string Currency { get; set; } = "USD";
    public string PostalCode { get; set; } = "";
    public string Country { get; set; } = "";
    /// <summary>v6.4: the search response's primary thumbnail URL (eBay's own
    /// CDN image, ~225px). Stored on snapshots so the lists can show what the
    /// listing actually looks like; a missing/placeholder image is NEVER a
    /// filter signal (big sellers leave placeholder art up for days).</summary>
    public string ImageUrl { get; set; } = "";
    public int CardCount { get; set; } = 1;          // detected multi-card lot size
    /// <summary>v3.2 (live-verified 2026-12-04): true when the SEARCH response's
    /// <c>pickupOptions</c> array is present - eBay populates it exactly for listings
    /// that offer seller-arranged local pickup. Combined with a missing shipping cost
    /// it is the local-pickup-ONLY marker (the owner-reported shape); a real shipping
    /// cost alongside it means the listing ships AND offers pickup - those stay.</summary>
    public bool LocalPickup { get; set; }
    public string? RejectReason { get; set; }         // set when filtered out as junk
    /// <summary>Non-empty when the listing is suspicious (review queue): shown in the Deal
    /// List but excluded from price statistics. Empty = clean.</summary>
    public string FlagReason { get; set; } = "";
    /// <summary>For expanded multi-variation listings: this candidate's own selection
    /// label from the item-group aspects (e.g. "256GB" or "i7-2600K"). The parser
    /// prefers it over the (ambiguous, multi-option) parent title.</summary>
    public string VariantLabel { get; set; } = "";
    /// <summary>True when this candidate is one selection of a multi-variation
    /// ("drop-down") listing (set during expansion). Its URL already carries ?var=.</summary>
    public bool IsVariant { get; set; }

    public decimal Total => Price + (Shipping ?? 0m);
    public decimal PerCardTotal => Total / Math.Max(1, CardCount);
    public bool ShippingUnknown => Shipping is null;
}

/// <summary>A recorded market price point for a model (average of lowest 3 valid listings).</summary>
public sealed class PricePoint
{
    public long Id { get; set; }
    public long RunId { get; set; }
    public string ModelId { get; set; } = "";
    public DateTime Ts { get; set; }
    public double AvgLow3 { get; set; }
    public double Low1Price { get; set; }
    public double Low1Ship { get; set; }
    public double Low1Total { get; set; }
    public string Low1ItemId { get; set; } = "";
    public string Low1Title { get; set; } = "";
    public string Low1Url { get; set; } = "";
    public string Low1Seller { get; set; } = "";
    public string Low1Condition { get; set; } = "";
    public string Low1End { get; set; } = "";
    public bool Low1IsLot { get; set; }
    public int ListingsFound { get; set; }
    public int ListingsValid { get; set; }
    /// <summary>$/GB of the lowest listing (RAM / drive series only; null for GPUs).</summary>
    public double? Low1PerGb { get; set; }
    /// <summary>Average total price ($) of the 3 best clean listings (RAM series only;
    /// null for GPUs and drives, whose AvgLow3 is already a $ total).</summary>
    public double? AvgLow3Total { get; set; }
    /// <summary>v7.5: the store that produced the point - "ebay" (default), "newegg",
    /// "aliexpress". The eBay trend and median checks filter on it.</summary>
    public string Source { get; set; } = "ebay";

    /// <summary>RAM series ids all start with "ram-" (see PartsCatalog).</summary>
    public bool IsRamSeries => ModelId.StartsWith("ram-", StringComparison.Ordinal);

    /// <summary>The chartable $ value of the point: the trend average in dollars.
    /// GPUs and drives store it in AvgLow3 directly; RAM stores a per-GB average in
    /// AvgLow3 and (since v1.6) the dollar average here. Falls back to the lowest
    /// listing's total for RAM rows recorded before v1.6.</summary>
    public double TrendUsd => IsRamSeries ? (AvgLow3Total ?? Low1Total) : AvgLow3;
}

/// <summary>One of the top-N listings snapshotted for a model at scan time.</summary>
public sealed class ListingSnapshotRow
{
    public long Id { get; set; }
    public string ModelId { get; set; } = "";
    public DateTime Ts { get; set; }
    public int Rank { get; set; }
    public string ItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public double Price { get; set; }
    public double Ship { get; set; }
    public double Total { get; set; }
    public string Seller { get; set; } = "";
    public string Url { get; set; } = "";
    public string Condition { get; set; } = "";
    public string EndTime { get; set; } = "";
    public int LotCount { get; set; } = 1;
    /// <summary>Review-queue reason ("" = clean listing, counted toward the price point).</summary>
    public string Flag { get; set; } = "";
    /// <summary>v7.4: where the listing came from - "ebay" (default), "newegg",
    /// "aliexpress". Local scrapers write their source so the list can badge it.</summary>
    public string Source { get; set; } = "ebay";
    /// <summary>v7.5: the ZIP (and ISO country) the store quoted this listing's
    /// shipping for. Null for eBay rows and for a store that names no location.</summary>
    public string? ShipZip { get; set; }
    public string? ShipCountry { get; set; }
    /// <summary>v7.5: the product specification the listing was sorted by, as a
    /// compact "key=value;key=value" string (the same coding as <see cref="Attrs"/>).</summary>
    public string? Specs { get; set; }
    public double? CapacityGb { get; set; }
    public int? Sticks { get; set; }
    public int? SpeedMt { get; set; }
    public double? PerGb { get; set; }
    public double? AdjPerGb { get; set; }
    /// <summary>v6.0: cooler/case/monitor attributes as "k=v;k=v"
    /// (sockets, tdp, argb, form, bays35, bays25, glass, fans, fanargb, inches,
    /// res, hz, panel, dp). See PartListing.AttrOf.</summary>
    public string? Attrs { get; set; }
    /// <summary>Motherboards only: ATX / MicroATX (v2.0) - ITX/EATX later. The
    /// column exists so a full motherboard spec database can be layered on without
    /// another schema break.</summary>
    public string? FormFactor { get; set; }

    /// <summary>v6.4: the listing's thumbnail URL ("" = none stored). Shown in
    /// the details drawer; never used to reject anything.</summary>
    public string ThumbUrl { get; set; } = "";
    /// <summary>v6.1.2: TRUE when the listing has not ended. Buy-It-Now listings
    /// roll their end date forward, so a past date means it is really gone; a
    /// missing/unparseable end date counts as live. The single shared definition
    /// for the parts lists, the wizard market and the peek (the owner's report:
    /// the wizard priced an ended 2TB HDD the browser could not find).</summary>
    public bool IsLive =>
        !DateTime.TryParse(EndTime, null, System.Globalization.DateTimeStyles.RoundtripKind, out var end) ||
        end > DateTime.UtcNow.AddMinutes(5);
    /// <summary>NVMe listings only (v3.0): PCIe generation parsed from the title
    /// (3/4/5, 0 = Gen3-default/unstated) - a filterable listing attribute now that
    /// all NVMe generations share one series.</summary>
    public int? PcieGen { get; set; }
    /// <summary>PSU listings only (v3.0): "full"/"semi"/null (non-modular or
    /// unstated) - a filterable listing attribute.</summary>
    public string? ModularType { get; set; }
    /// <summary>Drives only (v3.0): best-effort HDD market era ("c.2015-2018").</summary>
    public string? DriveEra { get; set; }

    public bool IsFlagged => !string.IsNullOrEmpty(Flag);
}

public sealed class ScanRunRow
{
    public long Id { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public string Trigger { get; set; } = "";
    public int ModelsOk { get; set; }
    public int ModelsErr { get; set; }
    public int ModelsEmpty { get; set; }
}
