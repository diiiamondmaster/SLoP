using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SLoP.Core;

public enum StartMode
{
    Normal,
    Minimized,
    Tray,
}

/// <summary>User settings, persisted as JSON in %APPDATA%/SLoP (survives app updates).</summary>
public sealed class AppSettings
{
    public string EbayAppId { get; set; } = "";
    public string EbayCertId { get; set; } = "";
    public string ZipCode { get; set; } = "10001";

    /// <summary>Scan times in local time, "HH:mm" 24h format (used by the fixed-times
    /// schedule mode; the default quota mode ignores them).</summary>
    public List<string> ScanTimes { get; set; } = DefaultScanTimes();

    // ---------------- v2.1: API quota scheduling ----------------

    /// <summary>Master switch for automatic scans. When false, NOTHING fires on a
    /// schedule (quota stays untouched for manual testing); manual scans are always
    /// available from the Scan page.</summary>
    public bool ScheduledScansEnabled { get; set; } = true;

    /// <summary>Quota-paced scheduling (the default): scans are spaced evenly across
    /// the remaining quota-day so the target fraction of the daily API limit is spent
    /// by reset time. When false, the legacy fixed ScanTimes list is used instead.</summary>
    public bool ScheduleByQuota { get; set; } = true;

    /// <summary>Fraction of the daily eBay API limit scheduled scans may consume
    /// (0.50-0.95, default 0.80: the eBay default keyset allows 5,000 calls/day, so
    /// 80% leaves about two full manual scans of headroom). Suggested band: 75-85%.</summary>
    public double QuotaTargetFraction { get; set; } = 0.80;

    /// <summary>The eBay keyset's daily API call limit (default 5,000/day per
    /// application - raise only after eBay approves an Application Growth Check).</summary>
    public int ApiDailyLimit { get; set; } = 5000;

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

    /// <summary>Scan categories: GPUs (78 models), RAM (14 desktop + 10 laptop
    /// capacity series), drives (25 capacity buckets), PSUs (10 common wattages).</summary>
    public bool ScanGpus { get; set; } = true;
    public bool ScanRam { get; set; } = true;
    public bool ScanDrives { get; set; } = true;
    public bool ScanPsus { get; set; } = true;
    // v6.0: the new sourcing categories - all on by default, the quota pacer
    // spreads them; turn any off in Settings.
    public bool ScanCoolers { get; set; } = true;
    public bool ScanCases { get; set; } = true;
    public bool ScanMonitors { get; set; } = true;
    public bool ScanLaptops { get; set; } = true;
    /// <summary>v6.3: the separate laptop-charger market (one search per wattage).</summary>
    public bool ScanChargers { get; set; } = true;
    public bool ScanCpus { get; set; } = true;
    public bool ScanMotherboards { get; set; } = true;
    /// <summary>v7.4: local-store accessories (Wi-Fi adapters, case fans).</summary>
    public bool ScanAccessories { get; set; } = true;
    // (v1.7: RamInclude4StickKits was removed - max-sticks is now a per-view filter
    // on the RAM list page, so every kit size stays in the scan and the database.)

    // ---------------- v6.4: seller trust (owner spec) ----------------
    // "Unrated sellers are usually just gamers selling old gear... I will take
    // that bet when eBay has near-perfect buyer protections. But sellers with bad
    // reviews are generally just bad." So: a low/zero feedback SCORE never flags
    // anything; only a positive-feedback PERCENTAGE below this threshold does
    // (flag, never reject - the listing stays visible in the review queue).
    // 90 = the used-parts norm; anything below is a genuinely bad-review seller.
    public double MinSellerPositivePct { get; set; } = 90.0;

    // ---------------- v6.4: local AI listing review (owner spec) ----------------
    // v7.0 adds the built-in llama.cpp engine: the runtime and models are
    // downloaded, hash-verified and run on 127.0.0.1, so the app ships no AI
    // weight. The custom OpenAI-compatible endpoint stays for remote servers.
    /// <summary>Master switch. Off by default - the app is fully functional without
    /// any AI; when on, ONLY borderline listings are sent to the local endpoint.</summary>
    public bool AiReviewEnabled { get; set; } = false;
    /// <summary>v7.0: use the bundled llama.cpp runtime and auto-downloaded
    /// models. When false, the custom OpenAI-compatible endpoint below is used.</summary>
    public bool AiUseBundled { get; set; } = true;
    /// <summary>v7.1: which of the pinned built-in text models to download and
    /// run (see AiModelManifest.TextModels). Empty = the recommended default.</summary>
    public string AiTextModelId { get; set; } = "";
    /// <summary>v7.1: which of the pinned built-in vision models to use for the
    /// image check. Empty = the recommended default.</summary>
    public string AiVisionModelId { get; set; } = "";
    /// <summary>Any OpenAI-compatible chat endpoint (custom mode). Default =
    /// Ollama on localhost; LM Studio and llama.cpp's server work the same way.</summary>
    public string AiEndpoint { get; set; } = "http://127.0.0.1:11434/v1";
    /// <summary>The small text model (custom mode). 0.5B-1B instruct models run
    /// fine on an old CPU; the built-in mode uses Qwen2.5 1.5B Instruct.</summary>
    public string AiModel { get; set; } = "qwen2.5-1.5b-instruct";
    /// <summary>Optional vision model for the image check (custom mode, e.g.
    /// moondream). The built-in mode uses Qwen2.5-VL 3B Instruct.</summary>
    public string AiVisionModel { get; set; } = "qwen2.5-vl-3b-instruct";
    /// <summary>Send the listing thumbnail along (needs AiVisionModel). Images only
    /// ANNOTATE - a placeholder/missing picture is never a rejection.</summary>
    public bool AiImageCheckEnabled { get; set; } = false;
    /// <summary>Hard cap on AI calls per scan - keeps an old CPU server responsive
    /// and bounds latency; cached verdicts never count against it.</summary>
    public int AiBudgetPerScan { get; set; } = 40;

    // ---------------- v7.2: background re-check of scanned listings ----------------
    /// <summary>Off by default. When on, the app walks previously scanned listings
    /// in the background (cheapest clean rows first) and asks the local AI for a
    /// second opinion. A confident two-pass junk verdict moves the row into the
    /// review queue; nothing is ever deleted. Every action is logged in
    /// ai_recheck_log and the listing can be restored from the review queue.</summary>
    public bool AiBackgroundRecheckEnabled { get; set; } = false;
    /// <summary>How many listings one background pass may inspect. Each listing
    /// costs two model calls (normal + adversarial), so 25 listings is ~50 calls
    /// and takes a few minutes on an old CPU. Cached verdicts cost nothing.</summary>
    public int AiBackgroundRecheckBudget { get; set; } = 25;
    /// <summary>Minutes between background passes. The pass only does work when
    /// there are unreviewed listings left, so a short interval is cheap.</summary>
    public int AiBackgroundRecheckMinutes { get; set; } = 20;

    // ---------------- v7.4 / v7.5: web store scraping ----------------
    /// <summary>Scrape Newegg (cases, monitors, motherboards, CPU coolers, power
    /// supplies, chargers, drives and memory) with the bundled browser.</summary>
    public bool ScrapeNewegg { get; set; } = false;
    /// <summary>Scrape AliExpress (case fans, Wi-Fi, ARGB controllers, thermal
    /// paste, zip ties, cable extensions, RAM heatsinks, cases, monitors,
    /// coolers, motherboards, power supplies and chargers) through its search
    /// pages. No API key or affiliate account is needed.</summary>
    public bool ScrapeAliexpress { get; set; } = false;
    /// <summary>v7.5: run the web stores on their own clock. This schedule is
    /// independent of the eBay scan's quota-paced one.</summary>
    public bool WebScrapeScheduleEnabled { get; set; } = true;
    /// <summary>v7.5: minutes between web-store passes (15 to 1440, default 30).</summary>
    public int WebScrapeIntervalMinutes { get; set; } = 30;
    /// <summary>v7.5: when the last web-store pass started (UTC).</summary>
    public DateTime WebScrapeLastRunUtc { get; set; } = DateTime.MinValue;
    /// <summary>v7.6: how long one web-store pass may search and read product
    /// pages, in minutes (5 to 240, default 24). Searches that do not fit are
    /// run by the next pass, which continues where this one stopped.</summary>
    public int WebScrapeTimeBudgetMinutes { get; set; } = Scraping.LocalScrapeService.DefaultBudgetMinutes;
    /// <summary>v7.6: how long a security check (a tick box or a slide puzzle)
    /// waits for the owner to clear it in the browser window, in minutes (1 to
    /// 30, default 5). A check nobody clears pauses the store for an hour and
    /// the search runs again after that.</summary>
    public int WebScrapeHumanCheckMinutes { get; set; } = Scraping.LocalScrapeService.DefaultHumanCheckMinutes;
    /// <summary>v7.5: show the floating live preview of the scraper browser
    /// while a pass is running. It can be minimized like any other window, and
    /// the scan goes on whether it is shown, minimized or switched off. When a
    /// store asks for a security check the preview comes up on its own and the
    /// browser window is shown for the check.</summary>
    public bool ScrapePreviewPopup { get; set; } = true;
    /// <summary>Optional explicit Chromium/Edge executable for the scraper
    /// browser. Empty = the Chromium bundled with the app, then an installed
    /// Edge/Chrome channel.</summary>
    public string BrowserExecutablePath { get; set; } = "";

    /// <summary>null = built-in defaults, otherwise the full replacement list.</summary>
    public List<string>? GenericExclusions { get; set; }
    public List<string> ExtraExclusions { get; set; } = new();
    public List<string> DisabledModels { get; set; } = new();

    /// <summary>Override for testing (mock server). Default = production eBay.</summary>
    public string ApiBaseUrl { get; set; } = EbayClient.DefaultBaseUrl;

    /// <summary>Models selected on the Price History page.</summary>
    public List<string> ChartModels { get; set; } = new();
    /// <summary>Series selected on the RAM / Drive / PSU price history pages.</summary>
    public List<string> ChartRamSeries { get; set; } = new();
    public List<string> ChartDriveSeries { get; set; } = new();
    public List<string> ChartPsuSeries { get; set; } = new();
    public List<string> ChartCpuModels { get; set; } = new();
    public List<string> ChartMoboSeries { get; set; } = new();

    public bool DemoData { get; set; } = false;

    /// <summary>Set once the v1.1 history scrub (re-judging v1.0.x rows with the new
    /// filter) has run; the scrub never repeats. Superseded by HistoryScrubVersion.</summary>
    public bool HistoryScrubDone { get; set; } = false;

    /// <summary>Bumped every time the filter defaults change enough to justify
    /// re-judging stored price history (v1.1 = 1, v1.3 gutted-card rules = 2).
    /// When lower than <see cref="ListingFilter.DefaultsVersion"/>'s scrub epoch the
    /// app re-runs the scrub on startup.</summary>
    public int HistoryScrubVersion { get; set; } = 0;

    /// <summary>Which version of <see cref="ListingFilter.DefaultExclusions"/> the saved
    /// GenericExclusions list was written against (0 = written by v1.0.x which had no
    /// stamp). Lets the app refresh the default entries underneath the user's custom ones.</summary>
    public int ExclusionsDefaultsVersion { get; set; } = 0;

    public static List<string> DefaultScanTimes() => new()
    { "00:00", "04:00", "08:00", "12:00", "16:00", "20:00" };

    // ---------------- persistence ----------------

    [JsonIgnore] public static string SettingsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SLoP");

    [JsonIgnore] private static string SettingsPath => Path.Combine(SettingsDir, "settings.json");

    // ---------------- v6.2.0 rename migration ----------------

    /// <summary>The app was called GPUScout before v6.2.0. These constants name the
    /// pre-rename data folder and database so the migration below can find them.</summary>
    public const string LegacyFolderName = "GPUScout";
    public const string LegacyDbName = "gpuscout.db";

    /// <summary>One-time rename migration (GPUScout -> SLoP): moves the whole
    /// %APPDATA%\GPUScout folder to %APPDATA%\SLoP so the user's settings, price
    /// history, kicked listings and logs survive the rebrand untouched. If the old
    /// folder is locked (the previous app still running in the tray), falls back to
    /// copying anything the new folder is missing. Never throws - a failed migration
    /// just means the app starts with fresh data.</summary>
    public static List<string> MigrateLegacyData(string? baseDir = null)
    {
        var actions = new List<string>();
        try
        {
            baseDir ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(baseDir)) return actions;
            var legacy = Path.Combine(baseDir, LegacyFolderName);
            var current = Path.Combine(baseDir, "SLoP");
            if (!Directory.Exists(legacy)) return actions;

            if (!Directory.Exists(current))
            {
                try
                {
                    Directory.Move(legacy, current);
                    actions.Add($"moved {LegacyFolderName} -> SLoP");
                }
                catch (Exception)
                {
                    // Locked by the still-running old build: copy instead of move.
                }
            }
            if (Directory.Exists(legacy) && Directory.Exists(current))
            {
                foreach (var file in Directory.EnumerateFiles(legacy, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(current, Path.GetRelativePath(legacy, file));
                    if (File.Exists(target)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target);
                    actions.Add($"copied {Path.GetRelativePath(legacy, file)}");
                }
            }
            // The database was renamed with the app: bring gpuscout.db over as
            // slop.db (demo database too). An existing slop.db always wins.
            RenameLegacyDb(current, actions);
            RenameLegacyDb(Path.Combine(current, "demo"), actions);
        }
        catch (Exception ex)
        {
            try { System.IO.File.AppendAllText(Path.Combine(SettingsDir, "logs", $"slop-{DateTime.Now:yyyyMMdd}.log"),
                $"legacy data migration failed: {ex.Message}{Environment.NewLine}"); } catch { }
        }
        return actions;
    }

    private static void RenameLegacyDb(string dir, List<string> actions)
    {
        try
        {
            var oldDb = Path.Combine(dir, LegacyDbName);
            var newDb = Path.Combine(dir, "slop.db");
            if (File.Exists(oldDb) && !File.Exists(newDb))
            {
                File.Move(oldDb, newDb);
                actions.Add($"renamed {LegacyDbName} -> slop.db" + (dir.EndsWith("demo") ? " (demo)" : ""));
            }
        }
        catch (Exception) { /* keep the old file in place rather than failing startup */ }
    }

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
        // v7.5: the stores quote shipping to a 5-digit US ZIP code.
        var zipDigits = new string((ZipCode ?? "").Where(char.IsDigit).ToArray());
        ZipCode = zipDigits.Length >= 5 ? zipDigits[..5] : "10001";
        // v7.5: the web-store interval keeps its bounds whatever the settings file says.
        WebScrapeIntervalMinutes = Scraping.LocalScrapeScheduler.Clamp(WebScrapeIntervalMinutes);
        // v7.6: the pass budget and the wait for a security check keep their bounds too.
        WebScrapeTimeBudgetMinutes = Scraping.LocalScrapeService.ClampBudget(WebScrapeTimeBudgetMinutes);
        WebScrapeHumanCheckMinutes = Scraping.LocalScrapeService.ClampHumanCheck(WebScrapeHumanCheckMinutes);
        if (string.IsNullOrWhiteSpace(ApiBaseUrl)) ApiBaseUrl = EbayClient.DefaultBaseUrl;
        if (StaleHours < 1) StaleHours = 4;
        if (StaleHours > 48) StaleHours = 48;
        if (MinTotalFloorUsd < 0) MinTotalFloorUsd = 20m;
        if (QuotaTargetFraction < 0.50) QuotaTargetFraction = 0.50;
        if (QuotaTargetFraction > 0.95) QuotaTargetFraction = 0.95;
        if (ApiDailyLimit < 500) ApiDailyLimit = 5000;
        if (ApiDailyLimit > 200000) ApiDailyLimit = 200000;
        DisabledModels ??= new List<string>();
        ExtraExclusions ??= new List<string>();
        // v1.3 migration: refresh the default exclusion entries underneath the user's
        // custom ones. A list saved by an older build contains that build's defaults
        // (plus any custom edits). Without this, every default pattern added after the
        // user first saved their settings would silently never apply - which is exactly
        // how gutted "no core / no vram" cards kept slipping past v1.1/v1.2 filters.
        UpgradeSavedExclusions();
    }

    /// <summary>
    /// Splits a saved exclusion list into (old default entries, custom entries) and
    /// rebuilds it as: current defaults (via null) + the user's custom entries moved to
    /// ExtraExclusions. Entries that appear in ANY historical default list (v1.0.1,
    /// v1.1, v1.2) are treated as defaults; everything else is the user's own and is
    /// preserved. Runs only when the list was written by an older defaults version.
    /// </summary>
    public void UpgradeSavedExclusions()
    {
        if (ExclusionsDefaultsVersion >= ListingFilter.DefaultsVersion) return;

        if (GenericExclusions != null)
        {
            var customs = new List<string>();
            foreach (var p in GenericExclusions)
                if (!string.IsNullOrWhiteSpace(p) && !ListingFilter.KnownDefaultPatterns.Contains(p))
                    customs.Add(p);
            GenericExclusions = null;
            if (customs.Count > 0)
            {
                ExtraExclusions ??= new List<string>();
                foreach (var c in customs)
                    if (!ExtraExclusions.Contains(c))
                        ExtraExclusions.Add(c);
            }
        }
        ExclusionsDefaultsVersion = ListingFilter.DefaultsVersion;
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
