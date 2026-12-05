using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using SLoP.Core;
using Xunit;

namespace SLoP.Tests;

/// <summary>v6.2.0 rename tests (GPUScout -> SLoP): the user's data must survive the
/// rename untouched, the updater must prefer SLoP-named packages over old-branded
/// ones, and no stale brand strings may linger in the shipped source.</summary>
public class V62RenameTests
{
    private static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "slop-rename-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    private static string LegacyBase(string legacyName)
    {
        var baseDir = TempDir();
        var legacy = Path.Combine(baseDir, legacyName);
        Directory.CreateDirectory(Path.Combine(legacy, "logs"));
        Directory.CreateDirectory(Path.Combine(legacy, "demo"));
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{ \"ZipCode\": \"10001\" }");
        File.WriteAllText(Path.Combine(legacy, AppSettings.LegacyDbName), "old main db");
        File.WriteAllText(Path.Combine(legacy, "kicked.db"), "old kicked db");
        File.WriteAllText(Path.Combine(legacy, "demo", AppSettings.LegacyDbName), "old demo db");
        File.WriteAllText(Path.Combine(legacy, "logs", "gpuscout-20261205.log"), "old log");
        return baseDir;
    }

    [Fact]
    public void Migration_Moves_Legacy_Folder_And_Renames_Databases()
    {
        var baseDir = LegacyBase(AppSettings.LegacyFolderName);

        var actions = AppSettings.MigrateLegacyData(baseDir);

        var slop = Path.Combine(baseDir, "SLoP");
        Assert.True(Directory.Exists(slop), "the whole legacy folder moves to SLoP");
        Assert.False(Directory.Exists(Path.Combine(baseDir, AppSettings.LegacyFolderName)));
        Assert.True(File.Exists(Path.Combine(slop, "slop.db")), "gpuscout.db becomes slop.db");
        Assert.False(File.Exists(Path.Combine(slop, AppSettings.LegacyDbName)));
        Assert.True(File.Exists(Path.Combine(slop, "demo", "slop.db")), "the demo database is renamed too");
        Assert.True(File.Exists(Path.Combine(slop, "kicked.db")), "kicked.db keeps its name");
        Assert.True(File.Exists(Path.Combine(slop, "settings.json")), "settings survive");
        Assert.True(File.Exists(Path.Combine(slop, "logs", "gpuscout-20261205.log")), "logs move along");
        Assert.Contains(actions, a => a.Contains("moved"));
        Assert.Contains(actions, a => a.Contains("slop.db"));
    }

    [Fact]
    public void Migration_Copies_When_Target_Already_Exists_And_Never_Overwrites()
    {
        var baseDir = LegacyBase(AppSettings.LegacyFolderName);
        var slop = Path.Combine(baseDir, "SLoP");
        Directory.CreateDirectory(slop);
        File.WriteAllText(Path.Combine(slop, "slop.db"), "new db wins");
        File.WriteAllText(Path.Combine(slop, "marker.txt"), "mine");

        AppSettings.MigrateLegacyData(baseDir);

        Assert.Equal("new db wins", File.ReadAllText(Path.Combine(slop, "slop.db")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(slop, "marker.txt")));
        Assert.True(File.Exists(Path.Combine(slop, "kicked.db")), "missing files are copied in");
        Assert.True(File.Exists(Path.Combine(slop, "settings.json")));
    }

    [Fact]
    public void Migration_Without_Legacy_Data_Is_A_NoOp()
    {
        var baseDir = TempDir();

        var actions = AppSettings.MigrateLegacyData(baseDir);

        Assert.Empty(actions);
        Assert.False(Directory.Exists(Path.Combine(baseDir, "SLoP")));
    }

    [Fact]
    public void Updater_Asset_Filter_Prefers_SLoP_Named_Zips()
    {
        var doc = JsonSerializer.SerializeToElement(new
        {
            tag_name = "v9.9.9",
            name = "v9.9.9 - renamed app",
            body = "notes",
            assets = new object[]
            {
                new { name = "GPUScout-v9.9.9-win-x64.zip", browser_download_url = "https://x/old.zip", size = 1 },
                new { name = "SLoP-v9.9.9-win-x64.zip", browser_download_url = "https://x/new.zip", size = 4242 },
            },
        });
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(doc));

        var info = UpdaterService.ParseRelease(json, new Version(6, 2, 0));

        Assert.NotNull(info);
        Assert.True(info!.HasAsset);
        Assert.Equal("https://x/new.zip", info.ZipUrl);
        Assert.Equal(4242, info.ZipSizeBytes);
        Assert.Equal(new Version(9, 9, 9), info.Version);
    }

    [Fact]
    public void Updater_Releases_Without_A_SLoP_Zip_Report_No_Asset()
    {
        var json = "{\"tag_name\":\"v9.9.9\",\"assets\":[{\"name\":\"GPUScout-v9.9.9-win-x64.zip\",\"browser_download_url\":\"https://x/old.zip\"}]}";
        using var doc = JsonDocument.Parse(json);

        var info = UpdaterService.ParseRelease(doc, new Version(6, 2, 0));

        Assert.NotNull(info);
        Assert.False(info!.HasAsset, "a renamed build must never install an old-branded package");
    }

    [Fact]
    public void Updater_Ignores_Releases_Not_Newer_Than_Itself()
    {
        using var doc = JsonDocument.Parse("{\"tag_name\":\"v6.1.2\",\"assets\":[]}");
        Assert.Null(UpdaterService.ParseRelease(doc, new Version(6, 2, 0)));
    }

    // ---------------- source-wide branding invariants ----------------

    private static string? FindRepo(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (Directory.Exists(candidate) || File.Exists(candidate)) return candidate;
            dir = dir.Parent!;
        }
        return null;
    }

    [Fact]
    public void Window_Title_And_Brand_Are_Renamed()
    {
        var axaml = FindRepo("src", "SLoP", "MainWindow.axaml");
        if (axaml == null) return; // repo layout not available (published test run)
        var text = File.ReadAllText(axaml);
        Assert.Contains("Title=\"SLoP - Scraped List of Parts\"", text);
        Assert.Contains("Scraped List of Parts", text);
        Assert.DoesNotContain("GPUScout", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>No stale brand strings in the shipped source: scans every .cs /
    /// .axaml / .csproj under src/, ignoring comments. The only allowed matches are
    /// the two legacy-name constants the rename migration itself needs, so this
    /// test fails the moment an old-name path, asset or UI string sneaks back in.</summary>
    [Fact]
    public void No_Stale_Brand_In_Source_Below_Src()
    {
        var src = FindRepo("src", "SLoP");
        if (src == null) return; // repo layout not available (published test run)

        var files = Directory.EnumerateFiles(src!, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs") || f.EndsWith(".axaml") || f.EndsWith(".csproj") || f.EndsWith(".manifest"))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
        var offenders = new System.Collections.Generic.List<string>();

        foreach (var file in files)
        {
            var isAppSettings = file.EndsWith(Path.Combine("Core", "AppSettings.cs"));
            foreach (var rawLine in File.ReadLines(file))
            {
                var line = rawLine.TrimStart();
                // ignore comment lines: history notes legitimately mention the old name
                if (line.StartsWith("//") || line.StartsWith("'") || line.StartsWith("<!--"))
                    continue;
                if (line.IndexOf("gpuscout", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (isAppSettings &&
                    (line.Contains("LegacyFolderName") || line.Contains("LegacyDbName") ||
                     line.Contains("GPUScout") && line.Contains("const")))
                    continue;
                offenders.Add($"{Path.GetFileName(file)}: {rawLine.Trim()}");
            }
        }

        Assert.True(offenders.Count == 0,
            "stale pre-rename brand strings found in src/:\n" + string.Join("\n", offenders.Take(10)));
    }
}
