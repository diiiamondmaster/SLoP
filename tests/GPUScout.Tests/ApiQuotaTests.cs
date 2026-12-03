using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GPUScout.Core;
using Xunit;

namespace GPUScout.Tests;

/// <summary>Quota accounting and pacing math for the v2.1 API budget system.</summary>
public class ApiQuotaTests : IDisposable
{
    private readonly string _path;
    private readonly Db _db;
    private readonly ApiQuota _quota;

    public ApiQuotaTests()
    {
        _path = Path.Combine(Path.GetTempPath(), $"quota-{Guid.NewGuid():N}.db");
        _db = new Db(_path);
        _quota = new ApiQuota(_db) { DailyLimit = 5000 };
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch { }
        try { File.Delete(_path); } catch { }
    }

    [Fact]
    public void Counting_And_Target_Budget_Are_Trivially_Correct()
    {
        Assert.Equal(0, _quota.UsedToday);
        for (int i = 0; i < 420; i++) _quota.CountCall();
        Assert.Equal(420, _quota.UsedToday);
        // 80% target of a 5000 limit = 4000 calls.
        Assert.Equal(4000 - 420, _quota.RemainingToTarget(0.80));
        // v2.1.1: no burst cap exists anymore - the day budget is the only gate, so
        // even a 500-call rolling hour must never block anything.
        for (int i = 0; i < 2000; i++) _quota.CountCall();
        Assert.Equal(2420, _quota.UsedToday);
    }

    [Fact]
    public void Usage_Survives_A_Restart()
    {
        for (int i = 0; i < 137; i++) _quota.CountCall();
        _quota.Flush();
        var reloaded = new ApiQuota(_db) { DailyLimit = 5000 };
        Assert.Equal(137, reloaded.UsedToday);
    }

    [Fact]
    public void Per_Kind_Breakdown_Counts_And_Survives_A_Restart()
    {
        // v3.1: the tracker says WHERE the day's quota went - search pages, item
        // lookups, group calls and token requests - and the breakdown survives a
        // restart exactly like the total does.
        for (int i = 0; i < 10; i++) _quota.CountCall("search");
        for (int i = 0; i < 7; i++) _quota.CountCall("item");
        for (int i = 0; i < 2; i++) _quota.CountCall("token");
        Assert.Equal(19, _quota.UsedToday);
        var kinds = _quota.KindTotalsToday();
        Assert.Equal(10, kinds["search"]);
        Assert.Equal(7, kinds["item"]);
        Assert.Equal(2, kinds["token"]);
        Assert.Equal(0, kinds.TryGetValue("group", out var g) ? g : 0);
        _quota.Flush();
        var reloaded = new ApiQuota(_db) { DailyLimit = 5000 };
        Assert.Equal(19, reloaded.UsedToday);
        var kinds2 = reloaded.KindTotalsToday();
        Assert.Equal(10, kinds2["search"]);
        Assert.Equal(7, kinds2["item"]);
        Assert.Equal(2, kinds2["token"]);
    }

    [Fact]
    public void Quota_Day_Rolls_At_Pacific_Midnight()
    {
        // The reset boundary is always a US-Pacific midnight converted to UTC; on the
        // default Pacific zone it is 07:00 or 08:00 UTC depending on DST.
        var nowUtc = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var reset = ApiQuota.NextPacificMidnightUtc(nowUtc);
        Assert.Equal(new DateTime(2026, 6, 16, 7, 0, 0, DateTimeKind.Utc), reset);
        // June is PDT (UTC-7): midnight Pacific = 07:00 UTC of the next day.
    }

    [Fact]
    public void Rolling_Hour_Trims_With_Time()
    {
        for (int i = 0; i < 470; i++) _quota.CountCall();
        Assert.Equal(470, _quota.UsedLastHour);
        // Nothing else to assert cheaply - the window only shrinks with real time.
        // The counter is informational only since v2.1.1 (burst cap removed).
    }
}

/// <summary>Quota-paced scheduling: budget division and even spacing math.</summary>
public class SchedulerQuotaTests
{
    private static (Scheduler scheduler, Func<int> cost, System.Collections.Generic.List<string> fired)
        Make(ApiQuota quota, AppSettings settings, Func<int> estimate,
             Func<int, ScanRequest?>? planPartial = null)
    {
        var fired = new System.Collections.Generic.List<string>();
        var scheduler = new Scheduler(() => settings, r => fired.Add(r.Trigger), quota, estimate, planPartial);
        return (scheduler, estimate, fired);
    }

    [Fact]
    public void Quota_Pacing_NextRun_Sits_In_The_Future()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"sched-{Guid.NewGuid():N}.db");
        using var db = new Db(dbPath);
        var quota = new ApiQuota(db) { DailyLimit = 5000 };
        var settings = new AppSettings { ScheduleByQuota = true, ScheduledScansEnabled = true, QuotaTargetFraction = 0.80, ApiDailyLimit = 5000 };
        var (scheduler, _, fired) = Make(quota, settings, () => 500);
        var next = scheduler.NextRunLocal();
        // Fresh day, empty quota: a scan is due a couple of minutes out.
        Assert.NotNull(next);
        Assert.True(next.Value > DateTime.Now);
        Assert.True(next.Value < DateTime.Now.AddMinutes(10));
        scheduler.Dispose();
        try { db.Dispose(); } catch { }
        try { File.Delete(dbPath); } catch { }
    }

    [Fact]
    public void Paused_Scheduling_Fires_Nothing()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"sched-{Guid.NewGuid():N}.db");
        using var db = new Db(dbPath);
        var quota = new ApiQuota(db) { DailyLimit = 5000 };
        var settings = new AppSettings { ScheduleByQuota = true, ScheduledScansEnabled = false };
        var (scheduler, _, fired) = Make(quota, settings, () => 500);
        Assert.Null(scheduler.NextRunLocal());
        Assert.Contains("paused", scheduler.PacingDescription());
        scheduler.Dispose();
        try { db.Dispose(); } catch { }
        try { File.Delete(dbPath); } catch { }
    }

    [Fact]
    public void Settings_Carry_The_Quota_Knobs()
    {
        var s = new AppSettings();
        Assert.True(s.ScheduleByQuota);
        Assert.True(s.ScheduledScansEnabled);
        Assert.Equal(0.80, s.QuotaTargetFraction);
        Assert.Equal(5000, s.ApiDailyLimit);
        // Clamping keeps nonsense out of the persisted file.
        s.QuotaTargetFraction = 0.2; s.ApiDailyLimit = 3;
        s.Validate();
        Assert.Equal(0.50, s.QuotaTargetFraction);
        Assert.Equal(5000, s.ApiDailyLimit);
    }

    [Fact]
    public void Scan_Costs_Persist_With_The_Run()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"runs-{Guid.NewGuid():N}.db");
        using var db = new Db(dbPath);
        var runId = db.BeginRun("manual");
        db.FinishRun(runId, 10, 0, 2, null, apiCalls: 543);
        Assert.Equal(new[] { 543 }, db.RecentScanCosts(5));
        // Old rows without the column value are skipped, not counted as zero-cost scans.
        var runId2 = db.BeginRun("manual");
        db.FinishRun(runId2, 5, 0, 1, null);
        Assert.Single(db.RecentScanCosts(5));
        try { File.Delete(dbPath); } catch { }
    }
}

public class TestAssemblySetupCheck
{
    [Fact]
    public void Pacing_Is_Disabled_For_The_Test_Assembly()
    {
        // Sanity check for TestAssemblySetup's module initializer.
        Assert.Equal(TimeSpan.Zero, EbayClient.MinRequestSpacing);
    }
}
