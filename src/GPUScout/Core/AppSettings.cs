using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GPUScout.Core;

public enum StartMode
{
    Normal,
    Minimized,
    Tray,
}

/// <summary>User settings, persisted as JSON in %APPDATA%/GPUScout (survives app updates).</summary>
public sealed class AppSettings
{
    public string EbayAppId { get; set; } = "";
    public string EbayCertId { get; set; } = "";
    public string ZipCode { get; set; } = "10001";

    /// <summary>Scan times in local time, "HH:mm" 24h format.</summary>
    public List<string> ScanTimes { get; set; } = DefaultScanTimes();

    public bool StartWithWindows { get; set; } = true;
    public StartMode StartMode { get; set; } = StartMode.Minimized;
    /// <summary>When true, closing the window keeps the app running in the system tray.</summary>
    public bool KeepRunningInTray { get; set; } = true;

    public bool IncludeMultiCardLots { get; set; } = false;
    public decimal MinTotalFloorUsd { get; set; } = 20m;
    public double MsrpFloorFraction { get; set; } = 0.10;
    public bool UsOnlyItems { get; set; } = false;
    public bool ScanOnStartIfStale { get; set; } = true;
    public int StaleHours { get; set; } = 4;

    /// <summary>null = built-in defaults, otherwise the full replacement list.</summary>
    public List<string>? GenericExclusions { get; set; }
    public List<string> ExtraExclusions { get; set; } = new();
    public List<string> DisabledModels { get; set; } = new();

    /// <summary>Override for testing (mock server). Default = production eBay.</summary>
    public string ApiBaseUrl { get; set; } = EbayClient.DefaultBaseUrl;

    /// <summary>Models selected on the Price History page.</summary>
    public List<string> ChartModels { get; set; } = new();

    public bool DemoData { get; set; } = false;

    /// <summary>Set once the v1.1 history scrub (re-judging v1.0.x rows with the new
    /// filter) has run; the scrub never repeats.</summary>
    public bool HistoryScrubDone { get; set; } = false;

    public static List<string> DefaultScanTimes() => new()
    { "00:00", "03:00", "06:00", "09:00", "12:00", "15:00", "18:00", "21:00" };

    // ---------------- persistence ----------------

    [JsonIgnore] public static string SettingsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GPUScout");

    [JsonIgnore] private static string SettingsPath => Path.Combine(SettingsDir, "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOpts);
                if (s != null) { s.Validate(); return s; }
            }
        }
        catch { /* corrupted settings -> fall back to defaults */ }
        return new AppSettings();
    }

    public void Save()
    {
        Validate();
        Directory.CreateDirectory(SettingsDir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOpts));
    }

    public void Validate()
    {
        if (ScanTimes == null || ScanTimes.Count == 0) ScanTimes = DefaultScanTimes();
        ScanTimes = SanitizeTimes(ScanTimes);
        if (string.IsNullOrWhiteSpace(ZipCode)) ZipCode = "10001";
        if (string.IsNullOrWhiteSpace(ApiBaseUrl)) ApiBaseUrl = EbayClient.DefaultBaseUrl;
        if (StaleHours < 1) StaleHours = 4;
        if (StaleHours > 48) StaleHours = 48;
        if (MinTotalFloorUsd < 0) MinTotalFloorUsd = 20m;
        DisabledModels ??= new List<string>();
        ExtraExclusions ??= new List<string>();
        // v1.1 migration: a saved exclusion list that is exactly the old v1.0.x defaults
        // (which hard-rejected untested/as-is listings and had no PC/merch rules) is
        // upgraded to the new defaults. Custom edits are always preserved.
        if (GenericExclusions != null && GenericExclusions.SequenceEqual(ListingFilter.LegacyV101Exclusions))
            GenericExclusions = null;
    }

    public static List<string> SanitizeTimes(IEnumerable<string> times)
    {
        var result = new List<string>();
        foreach (var t in times)
        {
            if (TimeSpan.TryParse(t?.Trim(), out var ts) && ts >= TimeSpan.Zero && ts < TimeSpan.FromDays(1))
            {
                var norm = $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}";
                if (!result.Contains(norm)) result.Add(norm);
            }
        }
        result.Sort(StringComparer.Ordinal);
        return result;
    }
}
