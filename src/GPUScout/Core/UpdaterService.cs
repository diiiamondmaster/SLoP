using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GPUScout.Core;

public sealed class UpdateInfo
{
    public Version Version { get; set; } = new();
    public string Tag { get; set; } = "";
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    public string ZipUrl { get; set; } = "";
    public long ZipSizeBytes { get; set; }
    public bool HasAsset => !string.IsNullOrEmpty(ZipUrl);
}

/// <summary>
/// Self-updater backed by GitHub Releases. All user data lives in %APPDATA%\GPUScout, so
/// replacing the application folder never touches settings, the database or logs.
/// </summary>
public sealed class UpdaterService
{
    public const string RepoOwner = "diiiamondmaster";
    public const string RepoName = "gpuscout";
    public static string ReleasesUrl => $"https://github.com/{RepoOwner}/{RepoName}/releases";
    private static string ApiUrl => $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    public static Version CurrentVersion => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 1);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("GPUScout-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>Returns the latest release, or null when already up-to-date / no release found.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync(ApiUrl, ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"GitHub API returned {(int)resp.StatusCode}. (Rate limits reset hourly; try again shortly.)");
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        if (string.IsNullOrEmpty(tag)) return null;
        var version = ParseTag(tag);
        if (version == null || version <= CurrentVersion) return null;

        var info = new UpdateInfo
        {
            Version = version,
            Tag = tag,
            Name = root.TryGetProperty("name", out var n) ? n.GetString() ?? tag : tag,
            Notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
        };
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var an) ? an.GetString() : null;
                var url = a.TryGetProperty("browser_download_url", out var au) ? au.GetString() : null;
                if (name != null && url != null && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && name.Contains("GPUScout", StringComparison.OrdinalIgnoreCase))
                {
                    info.ZipUrl = url;
                    info.ZipSizeBytes = a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var l) ? l : 0;
                    break;
                }
            }
        }
        return info;
    }

    public static Version? ParseTag(string tag)
    {
        var digits = tag.TrimStart('v', 'V');
        return Version.TryParse(digits, out var v) ? v : null;
    }

    public static string UpdatesDir => Path.Combine(AppSettings.SettingsDir, "updates");

    /// <summary>Downloads and extracts the update package. Returns the extracted package directory.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<(long received, long total)>? progress,
        CancellationToken ct = default)
    {
        if (!info.HasAsset) throw new InvalidOperationException("This release has no GPUScout zip asset.");
        Directory.CreateDirectory(UpdatesDir);
        var zipPath = Path.Combine(UpdatesDir, $"gpuscout-{info.Tag}.zip");
        var pkgDir = Path.Combine(UpdatesDir, $"pkg-{info.Tag}");

        using (var resp = await Http.GetAsync(info.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? info.ZipSizeBytes;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zipPath);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;
                progress?.Report((received, total));
            }
        }

        if (Directory.Exists(pkgDir)) Directory.Delete(pkgDir, true);
        ZipFile.ExtractToDirectory(zipPath, pkgDir);

        // The package may extract into a single subfolder; normalize to the folder containing the exe.
        var exe = FindExe(pkgDir);
        if (exe == null) throw new InvalidOperationException("The downloaded package does not contain GPUScout.exe.");
        return Path.GetDirectoryName(exe)!;
    }

    private static string? FindExe(string dir)
    {
        var direct = Path.Combine(dir, "GPUScout.exe");
        if (File.Exists(direct)) return direct;
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var p = FindExe(sub);
            if (p != null) return p;
        }
        return null;
    }

    /// <summary>Applies the downloaded package: backs up the database, swaps the app folder, restarts.</summary>
    public static void Install(string pkgDir)
    {
        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var exePath = Path.Combine(appDir, "GPUScout.exe");
        if (!File.Exists(exePath))
        {
            // Running from a non-standard layout (e.g. dotnet GPUScout.dll): report cleanly.
            throw new InvalidOperationException(
                "Automatic update only works for the packaged Windows build (GPUScout.exe). Please update manually from the Releases page.");
        }

        // Safety backup of the market-data database.
        try
        {
            var dbPath = Path.Combine(AppSettings.SettingsDir, "gpuscout.db");
            if (File.Exists(dbPath))
            {
                var backups = Path.Combine(AppSettings.SettingsDir, "backups");
                Directory.CreateDirectory(backups);
                File.Copy(dbPath, Path.Combine(backups, $"gpuscout-{DateTime.Now:yyyyMMdd-HHmmss}.db"), true);
            }
        }
        catch (Exception ex) { Log.Warn($"Database backup before update failed: {ex.Message}"); }

        var script = Path.Combine(UpdatesDir, "apply_update.cmd");
        var lines = new[]
        {
            "@echo off",
            "setlocal",
            $"set \"APPDIR={appDir}\"",
            $"set \"PKGDIR={pkgDir}\"",
            ":waitloop",
            "tasklist /FI \"IMAGENAME eq GPUScout.exe\" 2>NUL | find /I \"GPUScout.exe\" >NUL",
            "if %ERRORLEVEL%==0 (",
            "  timeout /t 1 /nobreak >NUL",
            "  goto waitloop",
            ")",
            "robocopy \"%PKGDIR%\" \"%APPDIR%\" /MIR /R:3 /W:2 /NFL /NDL /NJH /NJS /NP >NUL",
            "if exist \"%APPDIR%\\GPUScout.exe\" start \"\" \"%APPDIR%\\GPUScout.exe\"",
            "del \"%~f0\"",
        };
        File.WriteAllText(script, string.Join("\r\n", lines) + "\r\n");
        Log.Info($"Applying update from {pkgDir}...");

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{script}\"",
            UseShellExecute = true,
            CreateNoWindow = true,
            WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
        };
        System.Diagnostics.Process.Start(psi);
        Environment.Exit(0);
    }
}
