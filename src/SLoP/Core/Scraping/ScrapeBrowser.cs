using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace SLoP.Core.Scraping;

/// <summary>What one page fetch produced.</summary>
public sealed class PageFetchResult
{
    public string? Html { get; init; }
    /// <summary>`document.body.innerText` of the page - the rendered text with
    /// line structure kept, which is what the label scans read.</summary>
    public string? Text { get; init; }
    /// <summary>Empty when the page was read; otherwise why it was not.</summary>
    public string Error { get; init; } = "";
    /// <summary>True when the site answered with a CAPTCHA wall. Retrying at once
    /// only deepens the block, so the store is skipped for the rest of the run.</summary>
    public bool Blocked { get; init; }
    public bool Ok => Html != null;

    public static PageFetchResult FromHtml(string html, string? text = null) => new() { Html = html, Text = text };
    public static PageFetchResult Failed(string error) => new() { Error = error };
    public static PageFetchResult Captcha(string error) => new() { Error = error, Blocked = true };
}

/// <summary>
/// v7.5: the one headful Chromium that every web-store scraper shares (Newegg and
/// AliExpress). The browser stays out of the user's way and still shows what it is
/// doing:
///
/// - It runs headful, because Cloudflare and AliExpress both recognise headless
///   Chromium, but off-screen (window at -32000,-32000) with the window style of a
///   tool window (WS_EX_TOOLWINDOW, WS_EX_APPWINDOW cleared), so it owns no taskbar
///   button and no Alt+Tab entry. The owner asked for exactly that: nothing on the
///   taskbar, but still a look at what is going on.
/// - It publishes a small JPEG of the page it is working on about once a second
///   (<see cref="PreviewFrame"/>); the Scan page and the floating preview window
///   show it.
/// - It owns one persistent profile for every store, so the Cloudflare clearance
///   cookie and the AliExpress region cookie survive restarts.
///
/// On Linux with no X display it starts a private Xvfb on :99 (when Xvfb is
/// installed) so the same headful path works there.
/// </summary>
public sealed class ScrapeBrowser : IDisposable
{
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private const int ViewWidth = 1400;
    private const int ViewHeight = 900;

    /// <summary>Maximal number of tabs loading at once. Every tab is a page in the
    /// same window, so more tabs cost no taskbar presence and no window.</summary>
    public const int MaxParallelPages = 5;
    /// <summary>AliExpress region cookie - United States, USD, English. The
    /// search cards quote prices and delivery times for the region in this
    /// cookie; without it the site geolocates by IP address.</summary>
    public const string AliExpressRegionCookie = "site=glo&c_tp=USD&region=US&b_locale=en_US";

    private readonly string? _browserPath;
    private readonly SemaphoreSlim _pageSlots = new(MaxParallelPages, MaxParallelPages);
    private readonly SemaphoreSlim _launchGate = new(1, 1);
    private readonly List<IPage> _pool = new();
    private IPlaywright? _playwright;
    private IBrowserContext? _context;
    private IPage? _activePage;
    private Process? _xvfb;
    private HashSet<int> _pidsBeforeLaunch = new();
    private Timer? _hideTimer;
    private CancellationTokenSource? _runCts;
    private Task? _previewLoop;

    /// <summary>True while a scrape run is in progress - the preview loop only
    /// runs then (screenshots cost a render each; idle time costs nothing).</summary>
    public bool IsRunning { get; private set; }

    /// <summary>What the scraper is doing right now ("Newegg - computer cases - page 2/3").</summary>
    public string Activity { get; private set; } = "";

    public string ProfileDir { get; }

    /// <summary>A frame of the page being read, as a small JPEG. Raised on a
    /// background thread - views marshal to the UI thread.</summary>
    public event Action<byte[]>? PreviewFrame;

    /// <summary>Raised (background thread) whenever <see cref="Activity"/> changes.</summary>
    public event Action<string>? ActivityChanged;

    public ScrapeBrowser(string? browserPath = null)
    {
        _browserPath = browserPath;
        ProfileDir = Path.Combine(AppSettings.SettingsDir, "browser", "web");
    }

    /// <summary>The Chromium executable the app should use: an explicit override,
    /// then the bundled build, then the SLOP_BROWSER_PATH environment variable.</summary>
    public static string? ResolveBrowserPath(string? overridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            return overridePath;
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "chromium", "chrome-win", "chrome.exe"),
            Path.Combine(baseDir, "chromium", "chrome-win64", "chrome.exe"),
            Path.Combine(baseDir, "chromium", "chrome-linux", "chrome"),
            Path.Combine(baseDir, "chromium", "chrome-linux64", "chrome"),
        };
        var bundled = candidates.FirstOrDefault(File.Exists);
        if (bundled != null) return bundled;
        var env = Environment.GetEnvironmentVariable("SLOP_BROWSER_PATH");
        return !string.IsNullOrWhiteSpace(env) && File.Exists(env) ? env : null;
    }

    // ---------------------------------------------------------------- run / activity

    /// <summary>Starts a run: marks the browser busy and starts the preview loop.
    /// The browser itself launches lazily on the first fetch.</summary>
    public void BeginRun()
    {
        if (IsRunning) return;
        IsRunning = true;
        var cts = new CancellationTokenSource();
        _runCts = cts;
        _previewLoop = Task.Run(() => PreviewLoopAsync(cts.Token));
    }

    public void EndRun()
    {
        IsRunning = false;
        try { _runCts?.Cancel(); } catch { }
        SetActivity("");
    }

    public void SetActivity(string activity)
    {
        Activity = activity ?? "";
        ActivityChanged?.Invoke(Activity);
    }

    // ---------------------------------------------------------------- pages

    /// <summary>A page from the shared tab pool. The caller returns it with
    /// <see cref="ReleasePage"/>; at most <see cref="MaxParallelPages"/> load at once.</summary>
    public async Task<IPage> AcquirePageAsync(CancellationToken ct)
    {
        await _pageSlots.WaitAsync(ct);
        IPage page;
        try
        {
            var context = await EnsureContextAsync(ct);
            IPage? pooled = null;
            lock (_pool)
            {
                // Hand out a live tab and drop the ones the site closed meanwhile.
                for (var i = _pool.Count - 1; i >= 0 && pooled == null; i--)
                    if (!_pool[i].IsClosed) { pooled = _pool[i]; _pool.RemoveAt(i); }
                _pool.RemoveAll(p => p.IsClosed);
            }
            if (pooled == null)
            {
                try { page = await context.NewPageAsync(); }
                catch (PlaywrightException)
                {
                    // The browser died since it was launched. Forget it so the next
                    // attempt (FetchAsync retries) starts a fresh one.
                    await _launchGate.WaitAsync(ct);
                    try { if (_context == context) _context = null; }
                    finally { _launchGate.Release(); }
                    throw;
                }
            }
            else page = pooled;
        }
        catch
        {
            _pageSlots.Release();
            throw;
        }
        return page;
    }

    public void ReleasePage(IPage page)
    {
        lock (_pool)
            if (!page.IsClosed) _pool.Add(page);
        _pageSlots.Release();
    }

    /// <summary>Runs <paramref name="action"/> on a tab of the shared pool - for the
    /// steps that click or type (the ship-to picker) rather than just load a URL.</summary>
    public async Task<T> UsePageAsync<T>(Func<IPage, Task<T>> action, CancellationToken ct)
    {
        var page = await AcquirePageAsync(ct);
        try { return await action(page); }
        finally { ReleasePage(page); }
    }

    /// <summary>
    /// Loads <paramref name="url"/> in one tab and returns the rendered HTML once
    /// <paramref name="isReady"/> accepts it. Challenge pages (Cloudflare) resolve by
    /// themselves in a persistent profile, so they are polled instead of reloaded;
    /// a CAPTCHA wall is reported as <see cref="PageFetchResult.Blocked"/> right away.
    /// </summary>
    /// <param name="isReady">Receives the page HTML; true when the wanted content is present.</param>
    /// <param name="attempts">Navigation attempts before giving up.</param>
    /// <param name="scrollOnce">Scroll to the bottom once after the content shows, so
    /// the cards a page renders lazily on scroll are in the HTML that is read.</param>
    public async Task<PageFetchResult> FetchAsync(string url, Func<string, bool> isReady, CancellationToken ct,
        int attempts = 4, int settleMs = 1500, bool scrollOnce = false)
    {
        string? lastError = null;
        for (var attempt = 1; attempt <= Math.Max(1, attempts); attempt++)
        {
            ct.ThrowIfCancellationRequested();
            IPage? page = null;
            try
            {
                page = await AcquirePageAsync(ct);
                _activePage = page;
                await page.GotoAsync(url, new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = 45000,
                });
                // Give the challenge page time to clear and the content page time to
                // render its cards: the first (cold) load of a session needs longer.
                var deadline = DateTime.UtcNow.AddSeconds(attempt == 1 ? 30 : 15);
                while (true)
                {
                    await page.WaitForTimeoutAsync(800);
                    var html = await page.ContentAsync();
                    if (IsCaptchaWall(html, page.Url))
                        return PageFetchResult.Captcha("The site answered with a CAPTCHA wall.");
                    if (isReady(html))
                    {
                        await page.WaitForTimeoutAsync(settleMs);
                        if (scrollOnce)
                        {
                            try
                            {
                                await page.EvaluateAsync("window.scrollTo(0, document.body.scrollHeight)");
                                await page.WaitForTimeoutAsync(settleMs);
                            }
                            catch { /* scrolling is only a nudge for lazy cards */ }
                        }
                        html = await page.ContentAsync();
                        if (isReady(html))
                        {
                            string? text = null;
                            try
                            {
                                text = await page.EvaluateAsync<string?>(
                                    "() => document.body ? document.body.innerText : ''");
                            }
                            catch { /* the text is a convenience; the HTML is the record */ }
                            return PageFetchResult.FromHtml(html, text ?? "");
                        }
                    }
                    if (DateTime.UtcNow >= deadline) break;
                }
                lastError = IsChallenge(await page.ContentAsync())
                    ? "still on the security challenge after waiting"
                    : "the page loaded without the expected content";
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
            finally
            {
                if (page != null) ReleasePage(page);
            }
            if (attempt < attempts)
                await Task.Delay(2000 + attempt * 1500, ct);
        }
        return PageFetchResult.Failed(lastError ?? "unknown error");
    }

    /// <summary>Cloudflare's "Just a moment..." interstitial.</summary>
    public static bool IsChallenge(string html)
    {
        var lower = html.ToLowerInvariant();
        return lower.Contains("just a moment") ||
               lower.Contains("performing security verification") ||
               lower.Contains("cf-chl") ||
               lower.Contains("attention required");
    }

    /// <summary>AliExpress's slider/verification wall. It redirects to a URL
    /// containing "_____tmd_____" and titles the page "CAPTCHA Verification".</summary>
    public static bool IsCaptchaWall(string html, string? url = null)
    {
        if (url?.Contains("_____tmd_____", StringComparison.Ordinal) == true) return true;
        var lower = html.ToLowerInvariant();
        return lower.Contains("_____tmd_____") ||
               lower.Contains("<title>captcha verification</title>");
    }

    // ---------------------------------------------------------------- browser

    /// <summary>(Re)applies the AliExpress region cookie. It is set when the
    /// browser starts; this re-asserts it before each AliExpress search in case
    /// the site replaced it during an earlier visit.</summary>
    public async Task SetAliExpressRegionAsync()
    {
        var context = await EnsureContextAsync(CancellationToken.None);
        await context.AddCookiesAsync(new[]
        {
            new Cookie { Name = "aep_usuc_f", Value = AliExpressRegionCookie, Domain = ".aliexpress.com", Path = "/" },
        });
    }

    private async Task<IBrowserContext> EnsureContextAsync(CancellationToken ct)
    {
        if (_context != null) return _context;
        // Several tabs may be requested at the same moment; only the first launches.
        await _launchGate.WaitAsync(ct);
        try
        {
            if (_context != null) return _context;
            await LaunchCoreAsync();
            return _context!;
        }
        finally { _launchGate.Release(); }
    }

    private async Task LaunchCoreAsync()
    {
        EnsureDisplay();
        Directory.CreateDirectory(ProfileDir);
        // v7.4 kept the Newegg profile in browser/newegg. Keep that clearance cookie.
        var legacy = Path.Combine(AppSettings.SettingsDir, "browser", "newegg");
        try
        {
            if (Directory.Exists(legacy) && !Directory.Exists(ProfileDir) &&
                Directory.GetFileSystemEntries(ProfileDir).Length == 0)
                Directory.Move(legacy, ProfileDir);
        }
        catch { /* a half-moved profile just starts clean */ }

        _pidsBeforeLaunch = SnapshotBrowserPids();
        _playwright ??= await Playwright.CreateAsync();
        _context = await LaunchAsync();
        // Every tab gets the same small script: hide the automation flags that
        // Cloudflare's challenge checks first.
        await _context.AddInitScriptAsync("""
            Object.defineProperty(navigator, 'webdriver', { get: () => undefined });
            Object.defineProperty(navigator, 'languages', { get: () => ['en-US', 'en'] });
            Object.defineProperty(navigator, 'plugins', { get: () => [1, 2, 3, 4, 5] });
            window.chrome = window.chrome || { runtime: {} };
            """);
        // AliExpress quotes prices and delivery for the region in this cookie; without
        // it the site geolocates by IP (a Hong Kong exit shows HK$ and local delivery).
        await _context.AddCookiesAsync(new[]
        {
            new Cookie { Name = "aep_usuc_f", Value = AliExpressRegionCookie, Domain = ".aliexpress.com", Path = "/" },
        });
        StartWindowHiding();
    }

    private async Task<IBrowserContext> LaunchAsync()
    {
        var options = new BrowserTypeLaunchPersistentContextOptions
        {
            Headless = false,
            UserAgent = UserAgent,
            Locale = "en-US",
            ViewportSize = new ViewportSize { Width = ViewWidth, Height = ViewHeight },
            TimezoneId = "America/New_York",
            Args = new[]
            {
                "--disable-blink-features=AutomationControlled",
                "--no-sandbox",
                "--no-first-run",
                "--no-default-browser-check",
                "--disable-dev-shm-usage",
                "--disable-backgrounding-occluded-windows",
                "--disable-renderer-backgrounding",
                "--window-position=-32000,-32000",
                "--window-size=1400,900",
            },
        };
        var path = ResolveBrowserPath(_browserPath);
        if (path != null) options.ExecutablePath = path;
        try
        {
            return await _playwright!.Chromium.LaunchPersistentContextAsync(ProfileDir, options);
        }
        catch (Exception first)
        {
            // A profile left locked by a crashed earlier run makes Chromium refuse
            // to start. Clear it once and retry before giving up.
            Log.Warn($"Browser start failed ({first.Message}); resetting the profile and retrying.");
            try
            {
                if (Directory.Exists(ProfileDir)) Directory.Delete(ProfileDir, recursive: true);
            }
            catch { }
            Directory.CreateDirectory(ProfileDir);
            return await _playwright!.Chromium.LaunchPersistentContextAsync(ProfileDir, options);
        }
    }

    /// <summary>Linux without a display: start a private Xvfb so the headful
    /// browser can run. Windows needs nothing.</summary>
    private void EnsureDisplay()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))) return;
        var xvfb = new[] { "/usr/bin/Xvfb", "/usr/local/bin/Xvfb" }.FirstOrDefault(File.Exists);
        if (xvfb == null) return;
        try
        {
            _xvfb = Process.Start(new ProcessStartInfo
            {
                FileName = xvfb,
                Arguments = ":99 -screen 0 1400x900x24 -nolisten tcp",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            Thread.Sleep(1200);
            Environment.SetEnvironmentVariable("DISPLAY", ":99");
        }
        catch { _xvfb = null; }
    }

    // ---------------------------------------------------------------- preview

    private async Task PreviewLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && IsRunning)
        {
            try
            {
                var page = PickPreviewPage();
                if (page != null)
                {
                    // The viewport frame as a small JPEG (quality 45 keeps it around
                    // 40-80 KB); the views decode it straight to preview width.
                    var bytes = await page.ScreenshotAsync(new PageScreenshotOptions
                    {
                        Type = ScreenshotType.Jpeg,
                        Quality = 45,
                        Timeout = 2500,
                    });
                    PreviewFrame?.Invoke(bytes);
                }
            }
            catch
            {
                // A tab that is mid-navigation may refuse to pose for a moment; the
                // next tick simply tries again.
            }
            try { await Task.Delay(1100, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private IPage? PickPreviewPage()
    {
        var context = _context;
        if (context == null) return null;
        if (_activePage is { IsClosed: false }) return _activePage;
        return context.Pages.FirstOrDefault(p => !p.IsClosed);
    }

    // ---------------------------------------------------------------- taskbar

    /// <summary>Windows only: keeps every window of the browser this class launched
    /// off the taskbar and out of Alt+Tab (WS_EX_TOOLWINDOW, WS_EX_APPWINDOW
    /// cleared). Chromium creates its window a moment after launch and a new one
    /// whenever a profile is reset, so the check repeats once a second.</summary>
    private void StartWindowHiding()
    {
        if (!OperatingSystem.IsWindows()) return;
        _hideTimer?.Dispose();
        _hideTimer = new Timer(_ => HideBrowserWindows(), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    /// <summary>Ids of the processes running the browser executable that were NOT
    /// running before this class launched its own. Comparing against the snapshot
    /// keeps a browser the owner has open themselves (same chrome.exe, different
    /// instance) untouched.</summary>
    private HashSet<int> SnapshotBrowserPids()
    {
        var pids = new HashSet<int>();
        if (!OperatingSystem.IsWindows()) return pids;
        var exe = ResolveBrowserPath(_browserPath);
        if (exe == null) return pids;
        try
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                try
                {
                    if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase))
                        pids.Add(p.Id);
                }
                catch { /* x64 cannot read an elevated process's path - skip */ }
                finally { p.Dispose(); }
            }
        }
        catch { }
        return pids;
    }

    internal void HideBrowserWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        var current = SnapshotBrowserPids();
        var ours = new HashSet<int>(current);
        ours.ExceptWith(_pidsBeforeLaunch);
        if (ours.Count == 0) return;
        Native.EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!Native.IsWindowVisible(hwnd)) return true;
                Native.GetWindowThreadProcessId(hwnd, out var pid);
                if (!ours.Contains((int)pid)) return true;
                var ex = Native.GetWindowLong(hwnd, Native.GwlExStyle);
                var wanted = (ex | Native.WsExToolWindow) & ~Native.WsExAppWindow;
                if (wanted != ex)
                {
                    Native.SetWindowLongPtr(hwnd, Native.GwlExStyle, new IntPtr(wanted));
                    Native.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                        Native.SwpNoMove | Native.SwpNoSize | Native.SwpNoZOrder | Native.SwpNoActivate | Native.SwpFrameChanged);
                }
            }
            catch { }
            return true;
        }, IntPtr.Zero);
    }

    internal static class Native
    {
        public const int GwlExStyle = -20;
        public const int WsExToolWindow = 0x00000080;
        public const int WsExAppWindow = 0x00040000;
        public const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoZOrder = 0x0004,
            SwpNoActivate = 0x0010, SwpFrameChanged = 0x0020;

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    }

    public void Dispose()
    {
        try { _hideTimer?.Dispose(); } catch { }
        _hideTimer = null;
        try { _runCts?.Cancel(); } catch { }
        try { Task.Run(() => _context?.CloseAsync()).Wait(4000); } catch { }
        try { _playwright?.Dispose(); } catch { }
        _context = null;
        _playwright = null;
        try { if (_xvfb is { HasExited: false }) _xvfb.Kill(entireProcessTree: true); } catch { }
        try { _xvfb?.Dispose(); } catch { }
        _xvfb = null;
    }
}
