using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Playwright;

namespace SLoP.Core.Scraping;

/// <summary>What a loaded page turned out to be.</summary>
public enum PageKind
{
    /// <summary>An ordinary page - the wanted content may still be rendering.</summary>
    Content,
    /// <summary>Cloudflare's "Just a moment..." interstitial. In a real browser
    /// profile it usually clears by itself; the tick-box variant needs a person.</summary>
    Challenge,
    /// <summary>A CAPTCHA wall - AliExpress's slider, px-captcha, DataDome.</summary>
    Captcha,
    /// <summary>The store refused the request outright ("Attention Required!",
    /// "Pardon Our Interruption"). Waiting or clicking does not help; the store
    /// needs a pause before it is asked again.</summary>
    Denied,
}

/// <summary>
/// A check only a person can clear, waiting in the real browser window. The
/// browser puts its window on screen and on top for as long as the check is
/// open, so the owner can tick the box or slide the slider, and the scraper
/// continues the same page once the content shows.
/// </summary>
public sealed class HumanCheckRequest
{
    public required string Url { get; init; }
    public required PageKind Kind { get; init; }
    public required IPage Page { get; init; }
    /// <summary>Accepts the page HTML; true once the wanted content is there.</summary>
    public required Func<string, bool> IsReady { get; init; }

    public string Host
    {
        get
        {
            try { return new Uri(Url).Host.Replace("www.", "", StringComparison.Ordinal); }
            catch { return Url; }
        }
    }

    /// <summary>"Newegg is waiting for a security check - tick the box in the
    /// browser window to continue."</summary>
    public string Message => Kind == PageKind.Captcha
        ? $"{Host} wants a human check (slide the puzzle in the browser window) - the scan continues on its own once it is done"
        : $"{Host} is waiting for a security check (tick the box in the browser window) - the scan continues on its own once it is done";
}

/// <summary>What one page fetch produced.</summary>
public sealed class PageFetchResult
{
    public string? Html { get; init; }
    /// <summary>`document.body.innerText` of the page - the rendered text with
    /// line structure kept, which is what the label scans read.</summary>
    public string? Text { get; init; }
    /// <summary>Empty when the page was read; otherwise why it was not.</summary>
    public string Error { get; init; } = "";
    /// <summary>True when the store put a check in the way that was not cleared,
    /// or refused the request. Pressing on would only deepen the block, so the
    /// store pauses for a while.</summary>
    public bool Blocked { get; init; }
    public PageKind Kind { get; init; } = PageKind.Content;
    public bool Ok => Html != null;

    public static PageFetchResult FromHtml(string html, string? text = null) => new() { Html = html, Text = text };
    public static PageFetchResult Failed(string error) => new() { Error = error };
    public static PageFetchResult Captcha(string error) => new() { Error = error, Blocked = true, Kind = PageKind.Captcha };
    /// <summary>The store said no. Nothing to solve: the store waits it out.</summary>
    public static PageFetchResult Denied(string error) => new() { Error = error, Blocked = true, Kind = PageKind.Denied };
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
/// v7.6 adds the recovery from a check in the way (<see cref="FetchAsync"/>):
/// a challenge is given time to clear on its own, then the real browser window is
/// put on screen and the owner is asked to clear it (<see cref="HumanCheckChanged"/>);
/// the page is polled until the content shows and the SAME search then continues.
/// A check that nobody clears, or a store that refuses outright, is reported as
/// <see cref="PageFetchResult.Blocked"/> so the scraper pauses that store instead
/// of hammering it. Every navigation also waits its turn (<see cref="SearchPauseMs"/>),
/// because a store that is asked too fast answers with a check.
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

    /// <summary>Pause before every search-page navigation. AliExpress lets a
    /// session run about 34 searches and then answers with its slider - the same
    /// number at a 7 second pace and at a 20 second one (measured v7.6), so the
    /// pause keeps the load polite rather than avoiding the check.</summary>
    public const int SearchPauseMs = 3500;
    /// <summary>Pause before a product-page navigation (three tabs share it).</summary>
    public const int ProductPauseMs = 1200;
    /// <summary>How long a challenge page gets to clear by itself before a person
    /// is asked. A Cloudflare interstitial in a real browser profile normally
    /// takes two to five seconds.</summary>
    public static readonly TimeSpan ChallengeGrace = TimeSpan.FromSeconds(20);
    /// <summary>How many checks a person may be asked to clear in one pass.
    /// After this many the store is paused instead - something else is wrong.</summary>
    public const int MaxHumanChecksPerRun = 3;

    private readonly string? _browserPath;
    private readonly SemaphoreSlim _pageSlots = new(MaxParallelPages, MaxParallelPages);
    private readonly SemaphoreSlim _launchGate = new(1, 1);
    private readonly SemaphoreSlim _humanGate = new(1, 1);
    private readonly List<IPage> _pool = new();
    private IPlaywright? _playwright;
    private IBrowserContext? _context;
    private IPage? _activePage;
    private Process? _xvfb;
    private HashSet<int> _pidsBeforeLaunch = new();
    private Timer? _hideTimer;
    private CancellationTokenSource? _runCts;
    private Task? _previewLoop;
    private int _humanChecksThisRun;
    /// <summary>Stores whose check nobody cleared in this pass. AliExpress
    /// answers every later search of a flagged session with the same CAPTCHA
    /// (measured v7.6: 68 of 68), so those are reported at once instead of
    /// asking the owner again for each one.</summary>
    private readonly HashSet<string> _checkFailedHosts = new(StringComparer.OrdinalIgnoreCase);
    private long _humanWaitTicks;
    /// <summary>Pacing is per store: when the last navigation to each host
    /// started, and the turn lock that hands out the next slot. Newegg and
    /// AliExpress rate-limit separately, so the stores can be searched at the
    /// same time while each keeps its own pause between requests.</summary>
    private readonly ConcurrentDictionary<string, DateTime> _lastNavigation = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _turnLocks = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _previewWanted = true;

    /// <summary>True while a scrape run is in progress - the preview loop only
    /// runs then (screenshots cost a render each; idle time costs nothing).</summary>
    public bool IsRunning { get; private set; }

    /// <summary>What the scraper is doing right now ("Newegg - computer cases - page 2/3").</summary>
    public string Activity { get; private set; } = "";

    /// <summary>True while a check is waiting for the owner in the browser window.</summary>
    public bool HumanCheckActive { get; private set; }

    /// <summary>How long a check waits for the owner before the store is paused.</summary>
    public TimeSpan HumanCheckTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Time this pass spent waiting for the owner to clear a check. The
    /// pass budget does not count it: the time a person spends on a tick box is
    /// not time the scraper was searching.</summary>
    public TimeSpan HumanWait => TimeSpan.FromTicks(Interlocked.Read(ref _humanWaitTicks));

    /// <summary>Set false when no view shows the preview: the loop then takes no
    /// screenshots (they cost a render each) until a view wants them again.</summary>
    public bool PreviewWanted
    {
        get => _previewWanted;
        set => _previewWanted = value;
    }

    public string ProfileDir { get; }

    /// <summary>A frame of the page being read, as a small JPEG. Raised on a
    /// background thread - views marshal to the UI thread.</summary>
    public event Action<byte[]>? PreviewFrame;

    /// <summary>Raised (background thread) whenever <see cref="Activity"/> changes.</summary>
    public event Action<string>? ActivityChanged;

    /// <summary>Raised (background thread) when a check starts waiting for the
    /// owner (the request) and when it is over (null).</summary>
    public event Action<HumanCheckRequest?>? HumanCheckChanged;

    /// <summary>Replaces the built-in "show the window and wait for the owner"
    /// step - the seam the tests use to answer a check without a browser.</summary>
    public Func<HumanCheckRequest, CancellationToken, Task<bool>>? HumanCheckHandler { get; set; }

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
        _humanChecksThisRun = 0;
        _humanWaitTicks = 0;
        _lastNavigation.Clear();
        lock (_checkFailedHosts) _checkFailedHosts.Clear();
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
    /// <paramref name="isReady"/> accepts it.
    ///
    /// A check in the way is handled in three steps. A challenge page is first
    /// given <see cref="ChallengeGrace"/> to clear by itself, which is what a
    /// Cloudflare interstitial does in a real browser profile. If it is still
    /// there (or a CAPTCHA wall came up at once), the browser window is put on
    /// screen and the owner is asked to clear it; the page is polled until the
    /// content shows and the search then continues where it was. A store that
    /// refuses outright, or a check nobody clears, is returned as
    /// <see cref="PageFetchResult.Blocked"/> right away.
    /// </summary>
    /// <param name="isReady">Receives the page HTML; true when the wanted content is present.</param>
    /// <param name="attempts">Navigation attempts before giving up.</param>
    /// <param name="scrollOnce">Scroll to the bottom once after the content shows, so
    /// the cards a page renders lazily on scroll are in the HTML that is read.</param>
    /// <param name="pauseMs">Wait after the previous navigation anywhere in the
    /// browser before this one starts.</param>
    public async Task<PageFetchResult> FetchAsync(string url, Func<string, bool> isReady, CancellationToken ct,
        int attempts = 4, int settleMs = 1500, bool scrollOnce = false, int pauseMs = SearchPauseMs)
    {
        string? lastError = null;
        var host = HostOf(url);
        for (var attempt = 1; attempt <= Math.Max(1, attempts); attempt++)
        {
            ct.ThrowIfCancellationRequested();
            await WaitTurnAsync(url, pauseMs, ct);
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
                var graceUntil = DateTime.UtcNow.Add(ChallengeGrace);
                bool FailedBefore() { lock (_checkFailedHosts) return _checkFailedHosts.Contains(host); }
                var asked = false;
                DateTime? nextAutoUtc = null;
                while (true)
                {
                    await page.WaitForTimeoutAsync(800);
                    var html = await page.ContentAsync();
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
                        continue;
                    }
                    var kind = Classify(html, page.Url);
                    if (kind == PageKind.Denied)
                        return PageFetchResult.Denied($"The store refused the request: {DenialName(html)}.");
                    if (kind == PageKind.Challenge)
                    {
                        // v7.6: Cloudflare's turnstile checkbox is inside a
                        // challenges.cloudflare.com iframe. Clicking it in a real
                        // (headful, persistent-profile) browser clears the check
                        // without asking the owner. Measured on Newegg: the
                        // click changes "Just a moment..." into the results page.
                        // The click is retried every two seconds for the grace
                        // period; if the check still stands the search is held
                        // over (the service carries on) instead of waiting five
                        // minutes for a person - the owner's "stop stalling on the
                        // verification page" report.
                        if (nextAutoUtc is { } next && DateTime.UtcNow >= next ||
                            nextAutoUtc is null)
                        {
                            nextAutoUtc = DateTime.UtcNow.AddSeconds(2);
                            if (await TryAutoClearTurnstileAsync(page, ct))
                            {
                                deadline = DateTime.UtcNow.AddSeconds(20);
                                continue;
                            }
                        }
                        if (DateTime.UtcNow >= graceUntil)
                            return new PageFetchResult { Error = "the security check was not cleared", Blocked = true, Kind = PageKind.Challenge };
                    }
                    else if (kind == PageKind.Captcha)
                    {
                        // AliExpress's slider needs a person. Wait once, for a
                        // bounded time; if nobody clears it the store rests.
                        var mayAsk = !asked && !FailedBefore() && Volatile.Read(ref _humanChecksThisRun) < MaxHumanChecksPerRun;
                        if (mayAsk)
                        {
                            asked = true;
                            Interlocked.Increment(ref _humanChecksThisRun);
                            var cleared = await RequestHumanCheckAsync(new HumanCheckRequest
                            {
                                Url = url, Kind = kind, Page = page, IsReady = isReady,
                            }, ct);
                            if (!cleared)
                            {
                                lock (_checkFailedHosts) _checkFailedHosts.Add(host);
                                return PageFetchResult.Captcha("The CAPTCHA was not cleared.");
                            }
                            // Cleared: give the page that follows a moment to render.
                            deadline = DateTime.UtcNow.AddSeconds(15);
                        }
                        else if (FailedBefore() && DateTime.UtcNow >= graceUntil)
                            break;
                    }
                    if (DateTime.UtcNow >= deadline) break;
                }
                // Out of time. A check that is still in front of the content is
                // retried on the next navigation attempt; only the last attempt
                // reports a block (the store is paused), so one challenge page
                // never ends a search that a reload would have cleared.
                var last = Classify(await page.ContentAsync(), page.Url);
                if (last is PageKind.Challenge or PageKind.Captcha)
                {
                    if (attempt >= Math.Max(1, attempts))
                        return last == PageKind.Captcha
                            ? PageFetchResult.Captcha("The CAPTCHA was not cleared.")
                            : new PageFetchResult { Error = "still on the security challenge after waiting", Blocked = true, Kind = PageKind.Challenge };
                    lastError = last == PageKind.Captcha
                        ? "the CAPTCHA was not cleared"
                        : "still on the security challenge after waiting";
                }
                else lastError = "the page loaded without the expected content";
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                lastError = ex.Message;
                // A crashed tab stays open as a dead page. Close it so the next
                // attempt gets a fresh tab instead of a dead one from the pool.
                if (page != null && !page.IsClosed && ex.Message.Contains("crash", StringComparison.OrdinalIgnoreCase))
                {
                    try { await page.CloseAsync(); } catch { }
                }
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

    /// <summary>Every navigation waits its turn: at least <paramref name="pauseMs"/>
    /// after the previous navigation to the same store, in any tab. The slot is
    /// taken under the store's lock, so three tabs loading product pages still
    /// start one after another at the set distance. The first of a pass starts at once.</summary>
    private async Task WaitTurnAsync(string url, int pauseMs, CancellationToken ct)
    {
        if (pauseMs <= 0) return;
        var host = HostOf(url);
        var gate = _turnLocks.GetOrAdd(host, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (_lastNavigation.TryGetValue(host, out var last))
            {
                var wait = last.AddMilliseconds(pauseMs) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            }
            _lastNavigation[host] = DateTime.UtcNow;
        }
        finally { gate.Release(); }
    }

    private static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;

    /// <summary>Clicks Cloudflare's turnstile checkbox inside its iframe. The
    /// checkbox is the only interactive element in the challenge frame, and a
    /// click in a real browser profile clears the managed challenge. Returns true
    /// when the click was delivered; the caller then waits for the content page.</summary>
    private static async Task<bool> TryAutoClearTurnstileAsync(IPage page, CancellationToken ct)
    {
        try
        {
            IFrame? frame = null;
            foreach (var f in page.Frames)
            {
                if (f.Url.Contains("challenges.cloudflare.com", StringComparison.OrdinalIgnoreCase) ||
                    f.Url.Contains("turnstile", StringComparison.OrdinalIgnoreCase))
                {
                    frame = f;
                    break;
                }
            }
            if (frame == null) return false;

            // The turnstile body is the checkbox. Clicking its centre is the
            // same gesture a person makes; the iframe is small and centred.
            var box = await frame.Locator("body").BoundingBoxAsync(new LocatorBoundingBoxOptions { Timeout = 4000 });
            if (box == null) return false;
            await page.Mouse.ClickAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
            await page.WaitForTimeoutAsync(1500);
            return true;
        }
        catch (Exception ex)
        {
            Log.Info($"[scrape] the automatic turnstile click did not land: {ex.Message}");
            return false;
        }
    }

    /// <summary>Asks for a human check: one at a time (two tabs never both want
    /// the owner), through the handler, and never more often than the owner can
    /// be expected to keep clearing them.</summary>
    private async Task<bool> RequestHumanCheckAsync(HumanCheckRequest request, CancellationToken ct)
    {
        await _humanGate.WaitAsync(ct);
        try
        {
            var handler = HumanCheckHandler ?? DefaultHumanCheckAsync;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { return await handler(request, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Warn($"[scrape] the human check on {request.Host} could not be shown: {ex.Message}");
                return false;
            }
            finally { Interlocked.Add(ref _humanWaitTicks, clock.Elapsed.Ticks); }
        }
        finally { _humanGate.Release(); }
    }

    /// <summary>
    /// The built-in check step: the browser window comes on screen and stays on
    /// top, the app says what it waits for, and the page is polled until the
    /// content shows. Then the window goes back off-screen and the caller
    /// continues. With no desktop to show a window on (a server, a build box) it
    /// only gives the page a short moment to clear by itself.
    /// </summary>
    private async Task<bool> DefaultHumanCheckAsync(HumanCheckRequest request, CancellationToken ct)
    {
        var interactive = HasDesktop();
        var timeout = interactive ? HumanCheckTimeout : TimeSpan.FromSeconds(15);
        Log.Warn($"[scrape] {request.Message} (waiting up to {timeout.TotalSeconds:0} s).");
        HumanCheckActive = true;
        HumanCheckChanged?.Invoke(request);
        if (interactive) await ShowBrowserWindowAsync(request.Page, true);
        try
        {
            var deadline = DateTime.UtcNow.Add(timeout);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                await request.Page.WaitForTimeoutAsync(1000);
                string html;
                try { html = await request.Page.ContentAsync(); }
                catch { return false; }                      // the tab was closed
                if (Classify(html, request.Page.Url) == PageKind.Denied) return false;
                if (Classify(html, request.Page.Url) == PageKind.Content && request.IsReady(html))
                {
                    await request.Page.WaitForTimeoutAsync(1200);
                    Log.Info($"[scrape] the check on {request.Host} was cleared - continuing.");
                    return true;
                }
            }
            Log.Warn($"[scrape] the check on {request.Host} was not cleared in time.");
            return false;
        }
        finally
        {
            if (interactive) await ShowBrowserWindowAsync(request.Page, false);
            HumanCheckActive = false;
            HumanCheckChanged?.Invoke(null);
        }
    }

    private static bool HasDesktop() =>
        OperatingSystem.IsWindows() || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));

    // ---------------------------------------------------------------- classification

    /// <summary>Cloudflare's "Just a moment..." interstitial (the page that
    /// precedes a managed challenge) - the old spelling, kept for callers that
    /// only want to know whether a challenge is in front of the content.</summary>
    public static bool IsChallenge(string html) => Classify(html) is PageKind.Challenge or PageKind.Denied;

    /// <summary>AliExpress's slider/verification wall. It redirects to a URL
    /// containing "_____tmd_____" and titles the page "CAPTCHA Verification".
    /// Deliberately narrow: the store adapters use it to say a READY page is not
    /// a result page, and an ordinary page may well reference a CAPTCHA service
    /// in its scripts.</summary>
    public static bool IsCaptchaWall(string html, string? url = null)
    {
        if (url?.Contains("_____tmd_____", StringComparison.Ordinal) == true) return true;
        var lower = (html ?? "").ToLowerInvariant();
        return lower.Contains("_____tmd_____") ||
               lower.Contains("<title>captcha verification</title>");
    }

    private static readonly string[] ChallengeMarkers =
    {
        "just a moment", "verifying you are human", "verify you are human", "performing security verification",
        "checking your browser", "needs to review the security of your connection",
        "enable javascript and cookies to continue", "cf-chl",
    };

    /// <summary>Challenge walls beyond AliExpress's. Only markers that occur on a
    /// challenge page itself make the list; "g-recaptcha", "cf-turnstile" and the
    /// like are also embedded in the forms of ordinary pages.</summary>
    private static readonly string[] CaptchaMarkers =
    {
        "<title>captcha", "px-captcha", "funcaptcha.com",
    };

    private static readonly (string marker, string name)[] Denials =
    {
        ("attention required", "Cloudflare \"Attention Required!\" page"),
        ("error 1020", "Cloudflare error 1020 (access denied by the site's rules)"),
        ("used cloudflare to restrict access", "Cloudflare access rule"),
        ("incapsula incident", "Incapsula block page"),
        ("pardon our interruption", "the store's \"Pardon Our Interruption\" page"),
        ("you have been blocked", "an explicit block page"),
        ("has been blocked", "an explicit block page"),
        ("request blocked", "an explicit block page"),
    };

    /// <summary>
    /// Tells a check page from ordinary content. Checked only when the wanted
    /// content is absent: a normal page may reference a CAPTCHA service in its
    /// scripts, so the markers alone never condemn a page that has its content.
    /// </summary>
    public static PageKind Classify(string? html, string? url = null)
    {
        if (string.IsNullOrEmpty(html))
            return url?.Contains("_____tmd_____", StringComparison.Ordinal) == true ? PageKind.Captcha : PageKind.Content;
        if (IsCaptchaWall(html, url)) return PageKind.Captcha;
        var lower = html.ToLowerInvariant();
        foreach (var m in CaptchaMarkers)
            if (lower.Contains(m)) return PageKind.Captcha;
        foreach (var (marker, _) in Denials)
            if (lower.Contains(marker)) return PageKind.Denied;
        foreach (var m in ChallengeMarkers)
            if (lower.Contains(m)) return PageKind.Challenge;
        return PageKind.Content;
    }

    /// <summary>Which refusal a store answered with, for the note in the log.</summary>
    public static string DenialName(string html)
    {
        var lower = (html ?? "").ToLowerInvariant();
        foreach (var (marker, name) in Denials)
            if (lower.Contains(marker)) return name;
        return "a block page";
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
                // No view shows the preview and no check waits for the owner: skip
                // the screenshot (it costs a render) and look again next tick.
                if (_previewWanted || HumanCheckActive)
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

    // ---------------------------------------------------------------- window

    /// <summary>Windows only: keeps every window of the browser this class launched
    /// off the taskbar and out of Alt+Tab (WS_EX_TOOLWINDOW, WS_EX_APPWINDOW
    /// cleared). Chromium creates its window a moment after launch and a new one
    /// whenever a profile is reset, so the check repeats once a second. It never
    /// moves a window, so a window put on screen for a human check stays there.</summary>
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

    /// <summary>The browser windows this class launched (by process id).</summary>
    private HashSet<int> OwnBrowserPids()
    {
        var ours = SnapshotBrowserPids();
        ours.ExceptWith(_pidsBeforeLaunch);
        return ours;
    }

    internal void HideBrowserWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        var ours = OwnBrowserPids();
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

    /// <summary>
    /// Puts the real browser window on screen (and on top of everything, so it is
    /// not buried under the app) while a person clears a check, and back to its
    /// off-screen place afterwards. The tool-window style stays, so the window
    /// never joins the taskbar.
    /// </summary>
    public async Task ShowBrowserWindowAsync(IPage page, bool onScreen)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                MoveBrowserWindows(onScreen);
                if (onScreen)
                    try { await page.BringToFrontAsync(); } catch { }
                return;
            }
            // Other desktops (Linux): the browser's own window command.
            var context = _context;
            if (context == null || page.IsClosed) return;
            var cdp = await context.NewCDPSessionAsync(page);
            try
            {
                var target = await cdp.SendAsync("Browser.getWindowForTarget");
                if (target == null) return;
                var windowId = target.Value.GetProperty("windowId").GetInt64();
                var bounds = new Dictionary<string, object>();
                if (onScreen)
                {
                    bounds["left"] = 120;
                    bounds["top"] = 80;
                    bounds["width"] = 1180;
                    bounds["height"] = 820;
                }
                else
                {
                    bounds["left"] = -32000;
                    bounds["top"] = -32000;
                }
                await cdp.SendAsync("Browser.setWindowBounds", new Dictionary<string, object>
                {
                    ["windowId"] = windowId,
                    ["bounds"] = bounds,
                });
            }
            finally
            {
                try { await cdp.DetachAsync(); } catch { }
            }
        }
        catch (Exception ex)
        {
            // The check can still be cleared through the preview if the window
            // could not be moved; say why it did not come up.
            if (onScreen) Log.Warn("[scrape] the browser window could not be put on screen: " + ex.Message);
        }
    }

    private void MoveBrowserWindows(bool onScreen)
    {
        if (!OperatingSystem.IsWindows()) return;
        var ours = OwnBrowserPids();
        if (ours.Count == 0) return;
        Native.EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!Native.IsWindowVisible(hwnd)) return true;
                Native.GetWindowThreadProcessId(hwnd, out var pid);
                if (!ours.Contains((int)pid)) return true;
                if (onScreen)
                    Native.SetWindowPos(hwnd, Native.HwndTopMost, 120, 80, 1180, 820,
                        Native.SwpNoActivate | Native.SwpFrameChanged | Native.SwpShowWindow);
                else
                    Native.SetWindowPos(hwnd, Native.HwndNoTopMost, -32000, -32000, 0, 0,
                        Native.SwpNoSize | Native.SwpNoActivate | Native.SwpFrameChanged);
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
            SwpNoActivate = 0x0010, SwpFrameChanged = 0x0020, SwpShowWindow = 0x0040;
        /// <summary>SetWindowPos insert-after values: keep above every window / stop doing so.</summary>
        public static readonly IntPtr HwndTopMost = new(-1);
        public static readonly IntPtr HwndNoTopMost = new(-2);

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
