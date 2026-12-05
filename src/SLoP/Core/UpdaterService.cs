using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core;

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
/// Self-updater backed by GitHub Releases. All user data lives in %APPDATA%\SLoP, so
/// replacing the application folder never touches settings, the database or logs.
/// </summary>
public sealed class UpdaterService
{
    public const string RepoOwner = "diiiamondmaster";
    // v6.2.0 rename: the repo now lives at github.com/diiiamondmaster/SLoP (old
    // repo URLs redirect there, so pre-rename builds keep working).
    public const string RepoName = "SLoP";
    public static string ReleasesUrl => $"https://github.com/{RepoOwner}/{RepoName}/releases";
    private static string ApiUrl => $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    public static Version CurrentVersion => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 1);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("SLoP-Updater");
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
        return ParseRelease(doc, CurrentVersion);
    }

    /// <summary>Pure parsing half of CheckAsync (v6.2.0 rename): turns a GitHub
    /// /releases/latest document into an UpdateInfo. Asset rule: the FIRST zip whose
    /// name contains the app name (SLoP) is the update package - assets named for
    /// the pre-rename app are ignored, so a renamed build never tries to install
    /// an old-branded package.</summary>
    internal static UpdateInfo? ParseRelease(JsonDocument doc, Version current)
    {
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        if (string.IsNullOrEmpty(tag)) return null;
        var version = ParseTag(tag);
        if (version == null || version <= current) return null;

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
                    && name.Contains("SLoP", StringComparison.OrdinalIgnoreCase))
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
        if (!info.HasAsset) throw new InvalidOperationException("This release has no SLoP zip asset.");
        Directory.CreateDirectory(UpdatesDir);
        var zipPath = Path.Combine(UpdatesDir, $"slop-{info.Tag}.zip");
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
        if (exe == null) throw new InvalidOperationException("The downloaded package does not contain SLoP.exe.");
        return Path.GetDirectoryName(exe)!;
    }

    private static string? FindExe(string dir)
    {
        var direct = Path.Combine(dir, "SLoP.exe");
        if (File.Exists(direct)) return direct;
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var p = FindExe(sub);
            if (p != null) return p;
        }
        return null;
    }

    /// <summary>Applies the downloaded package: backs up the database, swaps the app folder, restarts.
    /// v1.6 hardening after an update failed on one test machine: the app folder is
    /// checked for writability BEFORE anything is downloaded, the package exe is
    /// version-checked against the running one, and the apply script now logs every
    /// step to logs\update.log, force-kills a stuck SLoP process, retries the
    /// copy in backup mode and refreshes the Windows icon cache (stale icons were
    /// the "icon didn't change" symptom).</summary>
    public static void Install(string pkgDir, Version expectedVersion)
    {
        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var exePath = Path.Combine(appDir, "SLoP.exe");
        if (!File.Exists(exePath))
        {
            // Running from a non-standard layout (e.g. dotnet SLoP.dll): report cleanly.
            throw new InvalidOperationException(
                "Automatic update only works for the packaged Windows build (SLoP.exe). Please update manually from the Releases page.");
        }
        EnsureAppDirWritable(appDir);
        VerifyPackage(pkgDir, expectedVersion);

        // Safety backup of the market-data database.
        try
        {
            var dbPath = Path.Combine(AppSettings.SettingsDir, "slop.db");
            if (File.Exists(dbPath))
            {
                var backups = Path.Combine(AppSettings.SettingsDir, "backups");
                Directory.CreateDirectory(backups);
                File.Copy(dbPath, Path.Combine(backups, $"slop-{DateTime.Now:yyyyMMdd-HHmmss}.db"), true);
            }
        }
        catch (Exception ex) { Log.Warn($"Database backup before update failed: {ex.Message}"); }

        var script = Path.Combine(UpdatesDir, "apply_update.cmd");
        File.WriteAllText(script, BuildApplyScript(appDir, pkgDir, expectedVersion));
        Log.Info($"Applying update to v{expectedVersion} from {pkgDir} (progress: %APPDATA%\\SLoP\\logs\\update.log)...");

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

    /// <summary>Update API kept for compatibility with older callers.</summary>
    [Obsolete("Use Install(pkgDir, expectedVersion).")]
    public static void Install(string pkgDir) => Install(pkgDir, CurrentVersion);

    /// <summary>The #1 reason an update "fails to push" on a machine: the app folder is
    /// not writable (Program Files without admin, policy-locked folder, OneDrive sync
    /// lock). Fails fast with a human explanation instead of a half-copied app.</summary>
    private static void EnsureAppDirWritable(string appDir)
    {
        try
        {
            var probe = Path.Combine(appDir, $".update-probe-{Environment.TickCount}");
            File.WriteAllText(probe, "w");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Cannot update in place: this copy of SLoP is in a folder Windows will not let the app rewrite ({appDir}). " +
                $"Move the SLoP folder somewhere writable (e.g. C:\\Users\\Public\\SLoP or the Desktop) and update from there, " +
                $"or download the new version manually from {ReleasesUrl}. ({ex.Message})");
        }
    }

    /// <summary>Pre-flight for the update dialog: null when an in-place update can be
    /// applied, otherwise a human-readable explanation why not (checked before the
    /// download starts, so nothing is wasted on a machine that can't install).</summary>
    public static string? UpdateBlocker()
    {
        if (!OperatingSystem.IsWindows())
            return "Automatic install is Windows-only. Download the zip from the Releases page instead.";
        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!File.Exists(Path.Combine(appDir, "SLoP.exe")))
            return "Automatic update only works for the packaged Windows build (SLoP.exe). Please update manually from the Releases page.";
        try
        {
            EnsureAppDirWritable(appDir);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Refuses to install a package whose exe is not newer than the running
    /// build (a truncated or mislabeled download, or a stale cached package).</summary>
    private static void VerifyPackage(string pkgDir, Version expected)
    {
        var exe = FindExe(pkgDir);
        if (exe == null)
            throw new InvalidOperationException("The downloaded package does not contain SLoP.exe.");
        try
        {
            var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion;
            if (Version.TryParse(v, out var pv) && pv < expected)
                throw new InvalidOperationException(
                    $"The downloaded package reports v{pv}, expected v{expected} - the download is stale or corrupt. Try again.");
        }
        catch (InvalidOperationException) { throw; }
        catch (Exception ex)
        {
            Log.Warn($"Could not read package version: {ex.Message}");
        }
    }

    private static string BuildApplyScript(string appDir, string pkgDir, Version version)
    {
        // Notes on the weird bits:
        //  - deliberately FLAT: no parenthesized if-blocks, so %ERRORLEVEL% / %TRIES%
        //    expand at execution time (inside a block they expand at parse time and
        //    the wait counter would never tick - the update would hang forever).
        //  - ping-based delay instead of `timeout`: `timeout` fails with "Input
        //    redirection is not supported" when stdin is redirected, which happens on
        //    some machines when cmd is started hidden from a GUI process.
        //  - the log goes next to the app's normal logs so one support bundle has both.
        //  - robocopy exit codes 0-7 are success flavors; >=8 is a real failure and
        //    gets one backup-mode (/B) retry, which survives ACL/AV weirdness.
        //  - ie4uinit refreshes the shell icon cache so the NEW exe icon actually
        //    shows (Windows happily keeps showing the old one otherwise).
        var log = Path.Combine(AppSettings.SettingsDir, "logs", "update.log");
        string L(string text) => $"echo %DATE% %TIME% {text} >>\"{log}\"";
        return string.Join("\r\n", new[]
        {
            "@echo off",
            "setlocal EnableExtensions",
            $"set \"APPDIR={appDir}\"",
            $"set \"PKGDIR={pkgDir}\"",
            "if not exist \"%APPDATA%\\SLoP\\logs\" mkdir \"%APPDATA%\\SLoP\\logs\"",
            L($"update to v{version}: begin (pkg={pkgDir})"),
            "set /a TRIES=0",
            ":waitloop",
            "tasklist /FI \"IMAGENAME eq SLoP.exe\" 2>NUL | find /I \"SLoP.exe\" >NUL",
            "if %ERRORLEVEL%==0 goto stillrunning",
            "goto copy",
            ":stillrunning",
            "set /a TRIES+=1",
            "if %TRIES% GEQ 90 goto forcekill",
            "ping -n 2 -w 1000 127.0.0.1 >NUL",
            "goto waitloop",
            ":forcekill",
            L("app still running after 90s - force killing"),
            "taskkill /F /IM SLoP.exe >NUL 2>&1",
            ":copy",
            L("app exited - copying files"),
            "robocopy \"%PKGDIR%\" \"%APPDIR%\" /MIR /R:5 /W:2 /MT:8 /NFL /NDL /NJH /NJS /NP >NUL",
            "if %ERRORLEVEL% GEQ 8 goto retrybackup",
            "goto check",
            ":retrybackup",
            L("robocopy failed - retrying once in backup mode"),
            "robocopy \"%PKGDIR%\" \"%APPDIR%\" /MIR /B /R:5 /W:2 /NFL /NDL /NJH /NJS /NP >NUL",
            ":check",
            "if not exist \"%APPDIR%\\SLoP.exe\" goto fail",
            L("copy finished - refreshing icon cache"),
            "ie4uinit.exe -show >NUL 2>&1",
            "ie4uinit.exe -ClearIconCache >NUL 2>&1",
            L("restarting app"),
            "start \"\" \"%APPDIR%\\SLoP.exe\"",
            L($"update to v{version}: done"),
            "del \"%~f0\"",
            "exit /b 0",
            ":fail",
            L("CRITICAL: SLoP.exe missing after copy - update failed, folder may be damaged"),
            "del \"%~f0\"",
            "exit /b 1",
        }) + "\r\n";
    }
}
