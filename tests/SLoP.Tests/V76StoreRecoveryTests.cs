using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SLoP.Core;
using SLoP.Core.Scraping;
using Xunit;

namespace SLoP.Tests;

/// <summary>
/// v7.6: how a web-store pass gets past the checks a store puts in its way. A
/// security check holds its search over instead of ending the pass, a CAPTCHA or
/// a refusal rests the store, the saved position never skips a search that did
/// not run, and the Scan page is told how much of the plan is covered.
/// </summary>
public class V76StoreRecoveryTests
{
    private const string N = NeweggScraper.Source;

        private sealed class Rig : IDisposable
        {
            private readonly string _dbPath = Path.Combine(Path.GetTempPath(), "slop-v76-" + Guid.NewGuid().ToString("N") + ".db");
            private readonly string _statePath = Path.Combine(Path.GetTempPath(), "slop-v76-" + Guid.NewGuid().ToString("N") + ".json");
            public readonly Db Db;
            public DateTime Now = new(2026, 12, 9, 14, 0, 0, DateTimeKind.Utc);
            public readonly List<string> Asked = new();

            public Rig() { Db = new Db(_dbPath); }

            /// <summary>A service whose searches are answered by <paramref name="answer"/>
            /// (the target and the number of times this search was asked so far).</summary>
            public LocalScrapeService Service(Func<LocalScrapeTarget, int, Task<ScrapeResult>> answer, TimeSpan? searchBudget = null) =>
                new(Db, () => new AppSettings { ScrapeNewegg = true }, (t, _) =>
                {
                    var attempt = Asked.Count(q => q == t.Query) + 1;
                    Asked.Add(t.Query);
                    return answer(t, attempt);
                }, (l, _) => Task.FromResult(l), _statePath, () => Now, searchBudget);

            public ScrapeState State() => ScrapeState.Load(_statePath);

            /// <summary>Writes a checkpoint for a pass to start from.</summary>
            public void Seed(Action<ScrapeSourceState> seed, int planVersion = ScrapePlan.Version)
            {
                var state = new ScrapeState { PlanVersion = planVersion };
                seed(state.For(N));
                state.Save(_statePath);
            }

        public void Dispose() { Db.Dispose(); try { File.Delete(_dbPath); } catch { } try { File.Delete(_statePath); } catch { } }
    }

    private static ScrapeResult Empty() => new() { Source = N, NoResults = true };

    private static ScrapeResult Blocked(PageKind kind) => new() { Source = N, Blocked = true, BlockedKind = kind };

    private static Task<ScrapeResult> EmptyAsync(LocalScrapeTarget t, int attempt) => Task.FromResult(Empty());

    private static ScrapeCoverage CoverageOf(LocalScrapeService service) => Assert.Single(service.Coverage());

    // ------------------------------------------------------------ held-over searches

    [Fact]
    public async Task A_Security_Check_Holds_Its_Search_Over_And_The_Pass_Carries_On()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        var service = rig.Service((t, _) => Task.FromResult(t.Key == plan[2].Key ? Blocked(PageKind.Challenge) : Empty()));

        var summary = await service.RunAsync();

        // Every other search ran; the held-over one was tried again at the end of the pass.
        Assert.Equal(plan.Length - 1, summary.SearchesDone);
        Assert.Equal(plan.Length + 1, rig.Asked.Count);
        Assert.Equal(2, rig.Asked.Count(q => q == plan[2].Query));
        Assert.False(summary.Blocked);
        Assert.Equal(1, summary.SearchesRemaining);
        Assert.Equal(2, summary.HumanChecks);
        Assert.Contains(summary.Notes, n => n.Contains("was not cleared") && n.Contains(plan[2].Query));

        var coverage = CoverageOf(service);
        Assert.False(coverage.Resting);
        Assert.Equal(plan.Length - 1, coverage.Covered);
        Assert.Equal(1, coverage.HeldUp);
        Assert.Equal(plan[2].Query, coverage.Next);
        Assert.Contains("held up by a security check", coverage.Status);
    }

    [Fact]
    public async Task The_Held_Over_Search_Runs_First_In_The_Next_Pass()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        var clear = false;
        var service = rig.Service((t, _) => Task.FromResult(!clear && t.Key == plan[2].Key ? Blocked(PageKind.Challenge) : Empty()));
        await service.RunAsync();
        clear = true;
        rig.Asked.Clear();

        await service.RunAsync();

        Assert.Equal(plan[2].Query, rig.Asked[0]);
        Assert.Equal(plan.Length, rig.Asked.Count);
        Assert.Equal(plan.Length, rig.Asked.Distinct().Count());
        var coverage = CoverageOf(service);
        Assert.Equal(0, coverage.HeldUp);
        Assert.Equal(plan.Length, coverage.Covered);
        Assert.Empty(rig.State().For(N).Deferred);
    }

    [Fact]
    public async Task A_Check_That_Clears_Later_In_The_Pass_Leaves_Nothing_Held_Over()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        // The first attempt on the third search meets the check, the second one loads.
        var service = rig.Service((t, attempt) => Task.FromResult(t.Key == plan[2].Key && attempt == 1 ? Blocked(PageKind.Challenge) : Empty()));

        var summary = await service.RunAsync();

        Assert.Equal(plan.Length, summary.SearchesDone);
        Assert.Equal(0, summary.SearchesRemaining);
        Assert.Contains(summary.Notes, n => n.Contains("was not cleared"));
        var coverage = CoverageOf(service);
        Assert.Equal(plan.Length, coverage.Covered);
        Assert.Equal(0, coverage.HeldUp);
        Assert.Equal(plan[0].Query, coverage.Next);
    }

    [Fact]
    public async Task Three_Checks_In_A_Row_Do_Not_Stop_The_Pass()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        // What the live run on Newegg showed: searches 8 to 10 behind a check, search 11 fine.
        var held = new HashSet<string> { plan[7].Key, plan[8].Key, plan[9].Key };
        var service = rig.Service((t, _) => Task.FromResult(held.Contains(t.Key) ? Blocked(PageKind.Challenge) : Empty()));

        var summary = await service.RunAsync();

        Assert.False(summary.Blocked);
        Assert.Equal(plan.Length - 3, summary.SearchesDone);
        Assert.Equal(3, CoverageOf(service).HeldUp);
        Assert.Equal(plan[10].Query, rig.Asked[10]);
    }

    [Fact]
    public async Task Four_Checks_In_A_Row_Rest_The_Store()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        var service = rig.Service((t, _) => Task.FromResult(Blocked(PageKind.Challenge)));

        var summary = await service.RunAsync();

        Assert.Equal(0, summary.SearchesDone);
        Assert.True(summary.Blocked);
        Assert.Equal(LocalScrapeService.MaxHeldUpInARow + 1, rig.Asked.Count);
        Assert.Equal(plan.Length, summary.SearchesRemaining);
        var coverage = CoverageOf(service);
        Assert.True(coverage.Resting);
        Assert.Equal(rig.Now.Add(LocalScrapeService.CheckCooldown), coverage.CooldownUntilUtc!.Value);
        Assert.Equal(0, coverage.Covered);
        Assert.Equal(LocalScrapeService.MaxHeldUpInARow, coverage.HeldUp);
        Assert.Equal(plan[0].Query, coverage.Next);
        Assert.Equal(plan.Take(LocalScrapeService.MaxHeldUpInARow).Select(t => t.Key), rig.State().For(N).Deferred);
        // The search that made the store rest is not stepped over either.
        Assert.Equal(LocalScrapeService.MaxHeldUpInARow, rig.State().For(N).Cursor);
    }

    [Fact]
    public async Task Held_Over_Searches_Are_Repeated_After_The_Rest()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        var clear = false;
        var service = rig.Service((t, _) => Task.FromResult(!clear ? Blocked(PageKind.Challenge) : Empty()));
        await service.RunAsync();
        rig.Now = rig.Now.Add(LocalScrapeService.CheckCooldown + TimeSpan.FromMinutes(1));
        clear = true;
        rig.Asked.Clear();

        await service.RunAsync();

        Assert.Equal(plan.Length, rig.Asked.Distinct().Count());
        Assert.Equal(plan.Length, CoverageOf(service).Covered);
    }

    // ---------------------------------------------------------------- resting

    [Fact]
    public async Task A_Captcha_Rests_The_Store_Without_Holding_The_Search_Over()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        var service = rig.Service((t, _) => Task.FromResult(t.Key == plan[3].Key ? Blocked(PageKind.Captcha) : Empty()));

        var summary = await service.RunAsync();

        Assert.Equal(3, summary.SearchesDone);
        Assert.True(summary.Blocked);
        Assert.Equal(4, rig.Asked.Count);
        Assert.Equal(plan.Length - 3, summary.SearchesRemaining);
        var coverage = CoverageOf(service);
        Assert.Equal(3, coverage.Covered);
        Assert.Equal(0, coverage.HeldUp);
        Assert.Equal(plan[3].Query, coverage.Next);
        Assert.Contains("CAPTCHA", coverage.LastNote);
    }

    [Fact]
    public async Task A_Refusal_Rests_The_Store_For_Two_Hours()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        var service = rig.Service((t, _) => Task.FromResult(t.Key == plan[5].Key ? Blocked(PageKind.Denied) : Empty()));

        await service.RunAsync();

        var coverage = CoverageOf(service);
        Assert.True(coverage.Resting);
        Assert.Equal(rig.Now.Add(LocalScrapeService.DenialCooldown), coverage.CooldownUntilUtc!.Value);
        Assert.Contains("refused", coverage.LastNote);
        Assert.Equal(5, coverage.Covered);
        Assert.Equal(plan[5].Query, coverage.Next);
    }

    [Fact]
    public async Task While_The_Store_Rests_Nothing_Is_Asked_Of_It()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        var service = rig.Service((t, _) => Task.FromResult(t.Key == plan[3].Key ? Blocked(PageKind.Captcha) : Empty()));
        await service.RunAsync();
        rig.Asked.Clear();

        var resting = await service.RunAsync();

        Assert.Empty(rig.Asked);
        Assert.Contains(resting.Notes, n => n.StartsWith($"{N} rests until", StringComparison.Ordinal));
        Assert.Equal(plan.Length - 3, resting.SearchesRemaining);

        // Half an hour later the store is asked again, starting with the search the CAPTCHA stopped.
        rig.Now = rig.Now.Add(LocalScrapeService.CheckCooldown + TimeSpan.FromSeconds(1));
        var clear = rig.Service(EmptyAsync);
        await clear.RunAsync();
        Assert.Equal(plan[3].Query, rig.Asked[0]);
        Assert.False(CoverageOf(clear).Resting);
        Assert.Equal(plan.Length - 3, rig.Asked.Count);
        Assert.Equal(plan.Length, CoverageOf(clear).Covered);
    }

    [Fact]
    public async Task A_Pass_That_Ran_Out_Of_Time_Before_Anything_Searches_Says_So()
    {
        using var rig = new Rig();

        var summary = await rig.Service(EmptyAsync, TimeSpan.Zero).RunAsync();

        Assert.Empty(rig.Asked);
        Assert.Equal(0, summary.SearchesDone);
        Assert.Contains(summary.Notes, n => n.EndsWith("the pass had no time left for a search", StringComparison.Ordinal));
        Assert.Equal(ScrapePlan.Newegg().Length, summary.SearchesRemaining);
    }

    // ------------------------------------------------------- position and coverage

    [Fact]
    public async Task A_Pass_That_Runs_Out_Of_Time_Leaves_The_Rest_For_The_Next_One()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        // Each search takes a moment; the share of the budget for searches is small.
        var service = rig.Service(async (t, _) => { await Task.Delay(25); return Empty(); }, TimeSpan.FromMilliseconds(60));

        await service.RunAsync();

        var done = rig.Asked.Count;
        Assert.InRange(done, 1, plan.Length / 4);
        var coverage = CoverageOf(service);
        Assert.Equal(done, coverage.Covered);
        Assert.Equal(plan[done].Query, coverage.Next);
        Assert.Equal(done, rig.State().For(N).RotationDone);
        Assert.Equal(done, rig.State().For(N).Cursor);

        rig.Asked.Clear();
        var next = rig.Service(EmptyAsync);
        var second = await next.RunAsync();

        Assert.Equal(plan.Skip(done).Select(t => t.Query), rig.Asked);
        Assert.Equal(plan.Length, CoverageOf(next).Covered);
        Assert.Equal(0, second.SearchesRemaining);
    }

    [Fact]
    public async Task The_Coverage_Counts_From_Where_The_Rotation_Started()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        // An earlier pass covered the first 60 searches of this rotation.
        rig.Seed(st => { st.Cursor = 60; st.RotationDone = 60; st.Loaded.AddRange(plan.Take(60).Select(t => t.Key)); });
        var service = rig.Service(async (t, _) => { await Task.Delay(25); return Empty(); }, TimeSpan.FromMilliseconds(60));

        var summary = await service.RunAsync();

        var coverage = CoverageOf(service);
        var thisPass = coverage.Covered - 60;
        Assert.InRange(thisPass, 1, plan.Length / 4);
        Assert.Equal(plan[60 + thisPass].Query, coverage.Next);
        Assert.Equal(plan.Length - coverage.Covered, summary.SearchesRemaining);
        Assert.Equal(60 + thisPass, rig.State().For(N).RotationDone);
        Assert.Equal(60 + thisPass, rig.State().For(N).Loaded.Count);
    }

    [Fact]
    public async Task A_Search_That_Does_Not_Load_Is_Held_Over_And_Never_Stops_The_Store()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        var broken = new HashSet<string> { plan[4].Key, plan[90].Key };
        var service = rig.Service((t, _) => Task.FromResult(broken.Contains(t.Key)
            ? new ScrapeResult { Source = N, Errors = { "the page loaded without the expected content" } }
            : Empty()));

        var summary = await service.RunAsync();

        Assert.False(summary.Blocked);
        Assert.Equal(plan.Length - 2, summary.SearchesDone);
        Assert.Contains(summary.Errors, e => e.Contains("did not load twice"));
        // Tried twice at its place in the rotation and twice more at the end of the pass.
        Assert.Equal(4, rig.Asked.Count(q => q == plan[4].Query));
        var coverage = CoverageOf(service);
        Assert.Equal(2, coverage.HeldUp);
        Assert.Equal(plan.Length - 2, coverage.Covered);
        Assert.Equal(plan[4].Query, coverage.Next);

        // The next pass starts with the two that did not load.
        rig.Asked.Clear();
        await rig.Service(EmptyAsync).RunAsync();
        Assert.Equal(plan[4].Query, rig.Asked[0]);
        Assert.Equal(plan[90].Query, rig.Asked[1]);
        Assert.Equal(plan.Length, CoverageOf(rig.Service(EmptyAsync)).Covered);
    }

    [Fact]
    public async Task Pages_That_Do_Not_Load_Are_Left_For_The_Next_Rotation_After_Four()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        var service = rig.Service((t, _) => Task.FromResult(
            new ScrapeResult { Source = N, Errors = { "Page crashed" } }));

        var summary = await service.RunAsync();

        // No page loads at all: the pass carries on through the plan instead of resting.
        // Every search is tried twice, the four held-over ones twice more at the end.
        Assert.False(summary.Blocked);
        Assert.Equal(0, summary.SearchesDone);
        Assert.Equal((plan.Length + LocalScrapeService.MaxHeldUpInARow) * 2, rig.Asked.Count);
        Assert.Equal(LocalScrapeService.MaxHeldUpInARow, CoverageOf(service).HeldUp);
        Assert.Equal(0, CoverageOf(service).Covered);
        Assert.Equal(plan.Length, summary.SearchesRemaining);
    }

    // --------------------------------------------------------------- checkpoint

    [Fact]
    public async Task A_Checkpoint_From_An_Older_Plan_Starts_The_Plan_Over()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        rig.Seed(st => { st.Cursor = 50; st.RotationDone = 50; st.Deferred.Add(plan[3].Key); }, planVersion: ScrapePlan.Version - 1);
        var before = CoverageOf(rig.Service(EmptyAsync));
        Assert.Equal(plan[0].Query, before.Next);
        Assert.Equal(0, before.HeldUp);
        Assert.Equal(0, before.Covered);

        var summary = await rig.Service((t, _) => Task.FromResult(t.Key == plan[3].Key ? Blocked(PageKind.Captcha) : Empty())).RunAsync();

        Assert.Equal(plan[0].Query, rig.Asked[0]);
        Assert.Equal(3, summary.SearchesDone);
        var st = rig.State();
        Assert.Equal(ScrapePlan.Version, st.PlanVersion);
        Assert.Equal(3, st.For(N).Cursor);
        Assert.Equal(3, st.For(N).RotationDone);
        Assert.Empty(st.For(N).Deferred);
    }

    [Fact]
    public void A_Held_Over_Search_That_Left_The_Plan_Is_Forgotten()
    {
        using var rig = new Rig();
        var service = rig.Service(EmptyAsync);
        var plan = ScrapePlan.Newegg();
        rig.Seed(st => { st.Deferred.Add("newegg|case|a search that is gone"); st.Deferred.Add(plan[3].Key); });

        var coverage = CoverageOf(service);

        Assert.Equal(1, coverage.HeldUp);
        Assert.Equal(plan[3].Query, coverage.Next);
    }

    [Fact]
    public void The_Saved_Position_Survives_A_Restart()
    {
        using var rig = new Rig();
        var plan = ScrapePlan.Newegg();
        rig.Seed(st => { st.Cursor = 17; st.RotationDone = 17; st.Loaded.AddRange(plan.Take(17).Select(t => t.Key)); st.Deferred.Add(plan[2].Key); });

        var state = rig.State();

        Assert.Equal(17, state.For(N).Cursor);
        Assert.Equal(17, state.For(N).RotationDone);
        Assert.Equal(17, state.For(N).Loaded.Count);
        Assert.Equal(plan[2].Key, Assert.Single(state.For(N).Deferred));
    }

    // ------------------------------------------------------------------- the plan

    [Fact]
    public void Every_Store_Plan_Has_Unique_Searches_And_Puts_The_Parts_A_Build_Needs_First()
    {
        foreach (var plan in new[] { ScrapePlan.Newegg(), ScrapePlan.AliExpress() })
        {
            Assert.Equal(plan.Length, plan.Select(t => t.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(plan.Length, plan.Select(t => t.Query.Trim().ToLowerInvariant()).Distinct().Count());
            Assert.All(plan, t => Assert.Equal(plan[0].Source, t.Source));
            // The tiers never go backwards: what a build needs is searched before storage and memory.
            var tiers = plan.Select(t => t.Tier).ToArray();
            Assert.Equal(tiers.OrderBy(t => t), tiers);
            Assert.All(plan, t => Assert.False(string.IsNullOrWhiteSpace(t.Query)));
        }
    }

    [Fact]
    public void Each_Store_Plans_Broadly_And_Only_What_It_Sells_Well()
    {
        var newegg = ScrapePlan.Newegg();
        var ali = ScrapePlan.AliExpress();
        Assert.True(newegg.Length >= 100, $"Newegg plans {newegg.Length} searches");
        Assert.True(ali.Length >= 80, $"AliExpress plans {ali.Length} searches");

        // One search per tracked board size, screen size and resolution, socket, wattage.
        var sizes = MonitorTypeDef.Sizes.Select(s => s.inches).ToArray();
        foreach (var inches in sizes)
            foreach (var res in MonitorTypeDef.Resolutions)
            {
                Assert.Contains(newegg, t => t.Category == SeriesMapper.Monitor && t.SizeHint == inches.ToString() && t.ResHint == res);
                Assert.Contains(ali, t => t.Category == SeriesMapper.Monitor && t.SizeHint == inches.ToString() && t.ResHint == res);
            }
        foreach (var socket in PartsCatalog.MotherboardSeries)
        {
            Assert.Contains(newegg, t => t.Category == SeriesMapper.Motherboard && t.Query == ScrapePlan.MoboQuery(socket));
            Assert.Contains(ali, t => t.Category == SeriesMapper.Motherboard && t.Query == ScrapePlan.MoboQuery(socket));
        }
        foreach (var w in PartsCatalog.PsuTypes.SelectMany(p => p.Wattages))
        {
            Assert.Contains(newegg, t => t.Category == SeriesMapper.Psu && t.Query == $"{w}W power supply");
            Assert.Contains(ali, t => t.Category == SeriesMapper.Psu && t.Query == $"{w}W power supply");
        }
        foreach (var w in PartsCatalog.ChargerTypes.SelectMany(c => c.Wattages))
        {
            Assert.Contains(newegg, t => t.Category == SeriesMapper.Charger && t.Query == $"{w}W laptop charger");
            Assert.Contains(ali, t => t.Category == SeriesMapper.Charger && t.Query == $"{w}W laptop charger");
        }
        foreach (var form in new[] { "ATX", "mATX", "ITX", "E-ATX" })
        {
            Assert.Contains(newegg, t => t.Category == SeriesMapper.Case && t.FormHint == form);
            Assert.Contains(ali, t => t.Category == SeriesMapper.Case && t.FormHint == form);
        }
        foreach (var mm in new[] { "240mm", "280mm", "360mm" })
        {
            Assert.Contains(newegg, t => t.Category == SeriesMapper.Cooler && t.Query.Contains(mm, StringComparison.Ordinal));
            Assert.Contains(ali, t => t.Category == SeriesMapper.Cooler && t.Query.Contains(mm, StringComparison.Ordinal));
        }

        // Drives and memory are Newegg-only (a capacity on the box is the capacity on the drive);
        // fans and Wi-Fi are AliExpress-only.
        Assert.DoesNotContain(ali, t => t.Category is SeriesMapper.Drive or SeriesMapper.Ram or SeriesMapper.Gpu);
        Assert.Contains(newegg, t => t.Category == SeriesMapper.Drive);
        Assert.Contains(newegg, t => t.Category == SeriesMapper.Ram);
        Assert.Empty(newegg.Where(t => t.Category is SeriesMapper.Fan or SeriesMapper.Wifi));
        Assert.Contains(ali, t => t.Category == SeriesMapper.Fan);
        Assert.Contains(ali, t => t.Category == SeriesMapper.Wifi);
        foreach (var q in new[] { "thermal paste", "zip ties", "cable extension", "ram heatsink", "argb controller" })
        {
            Assert.Contains(newegg, t => t.Query.Contains(q, StringComparison.Ordinal));
            Assert.Contains(ali, t => t.Query.Contains(q, StringComparison.Ordinal));
        }
        // Every drive type and capacity, every RAM family and capacity chunk has its search.
        foreach (var type in PartsCatalog.DriveTypes)
            foreach (var cap in type.CapacityLabels)
                Assert.Contains(newegg, t => t.Category == SeriesMapper.Drive && t.Query == type.QueryFor(cap));
        foreach (var family in PartsCatalog.RamTypes)
            foreach (var chunk in family.SearchChunks)
                Assert.Contains(newegg, t => t.Category == SeriesMapper.Ram && t.Query == ScrapePlan.RamQuery(family, chunk));
    }

    // ---------------------------------------------------------- classifying pages

    [Theory]
    [InlineData("<html><head><title>Just a moment...</title></head><body></body></html>", PageKind.Challenge)]
    [InlineData("<html><body>Verifying you are human. This may take a few seconds.</body></html>", PageKind.Challenge)]
    [InlineData("<html><body>Performing security verification, please wait</body></html>", PageKind.Challenge)]
    [InlineData("<html><head><title>CAPTCHA Verification</title></head><body></body></html>", PageKind.Captcha)]
    [InlineData("<html><body><div id=\"px-captcha\" role=\"form\"></div></body></html>", PageKind.Captcha)]
    [InlineData("<html><head><title>Attention Required! | Cloudflare</title></head><body></body></html>", PageKind.Denied)]
    [InlineData("<html><body>error code: 1020<br>You have been blocked</body></html>", PageKind.Denied)]
    [InlineData("<html><body>Pardon Our Interruption...</body></html>", PageKind.Denied)]
    [InlineData("<html><body><div class=\"goods-container\"><a class=\"goods-title\">A power supply</a></div></body></html>", PageKind.Content)]
    [InlineData("<html><body><script src=\"https://www.google.com/recaptcha/api.js\"></script><form>search</form></body></html>", PageKind.Content)]
    [InlineData("<html><body>Your privacy choices</body></html>", PageKind.Content)]
    public void Check_Pages_Are_Told_Apart_From_Content(string html, PageKind expected)
    {
        Assert.Equal(expected, ScrapeBrowser.Classify(html));
    }

    [Fact]
    public void The_AliExpress_Captcha_Redirect_Is_Recognised_With_And_Without_The_Address()
    {
        Assert.Equal(PageKind.Captcha, ScrapeBrowser.Classify("<html><body></body></html>", "https://www.aliexpress.com/_____tmd_____/punish?x=x"));
        Assert.Equal(PageKind.Captcha, ScrapeBrowser.Classify(null, "https://www.aliexpress.com/_____tmd_____/punish?x=x"));
        Assert.Equal(PageKind.Content, ScrapeBrowser.Classify("<html><body>search results</body></html>", "https://www.aliexpress.com/w/wholesale-case.html"));
    }

    [Fact]
    public void The_Refusal_Is_Named()
    {
        Assert.Contains("1020", ScrapeBrowser.DenialName("<html><body>error 1020</body></html>"));
        Assert.Equal("a block page", ScrapeBrowser.DenialName("<html><body></body></html>"));
    }
}
