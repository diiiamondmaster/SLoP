#!/usr/bin/env python3
"""One-off source patch for the v7.9 "scan" branch (G-S3a, G-S4, G-S9, test fixes).

Exact-string replacements with a loud anchor check; line endings are preserved.
Usage: python3 -I agent_scan_patch2.py
"""
import pathlib
import sys

ROOT = pathlib.Path("/home/z/my-project/work/wt-scan")
FAILED = []


def patch(rel, old, new, count=1):
    p = ROOT / rel
    raw = p.read_bytes()
    s = raw.decode("utf-8")
    crlf = "\r\n" in s
    if crlf:
        old = old.replace("\n", "\r\n")
        new = new.replace("\n", "\r\n")
    n = s.count(old)
    if n != count:
        print(f"ANCHOR MISMATCH {rel}: expected {count}, found {n}: {old.strip()[:80]!r}")
        FAILED.append(rel)
        return
    p.write_bytes(s.replace(old, new).encode("utf-8"))
    print(f"patched {rel}: {old.strip()[:60]!r}")


V79 = "tests/SLoP.Tests/V79ScanTests.cs"
SCHED = "src/SLoP/Core/Scheduler.cs"

# ---------------------------------------------------------------- test fix: wrong expectation
patch(V79,
      '    [InlineData(PartKind.Laptop, "Computers/Tablets & Networking|Computer Components & Parts|Memory (RAM)", true)]',
      '    [InlineData(PartKind.Laptop, "Computers/Tablets & Networking|Monitors|Monitors", true)]')

# ---------------------------------------------------------------- test double: hung model must not crash the host
patch(V79, r'''            Interlocked.Increment(ref _hits);
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var verdict = Answer(reader.ReadToEnd());
            if (verdict == null)
            {
                Thread.Sleep(TimeSpan.FromSeconds(30));
                return;
            }
            var v = verdict.Value;''', r'''            Interlocked.Increment(ref _hits);
            // A hung model is left unanswered and untouched until the server is
            // disposed: closing the request from here (after a 30 s sleep) took the
            // Linux test host down with it.
            var verdict = default((bool isThePart, double confidence, string reason)?);
            var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            try { verdict = Answer(reader.ReadToEnd()); }
            finally { if (verdict != null) reader.Dispose(); }
            if (verdict == null) return;
            var v = verdict.Value;''')

# ---------------------------------------------------------------- G-S3a: token request retried once
patch("src/SLoP/Core/EbayClient.cs", r'''        var body = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["scope"] = Scope,
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/identity/v1/oauth2/token")
        {
            Content = new FormUrlEncodedContent(body),
        };
        await PaceAsync(ct);
        CountApiCall("token");
        using var resp = await _http.SendAsync(req, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var msg = TryReadError(json, out var code) ? code.message : json;
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                throw new EbayApiException(401, "eBay rejected the App ID / Cert ID (401 Unauthorized). Double-check the keys in Settings.", msg);
            throw new EbayApiException((int)resp.StatusCode, $"eBay token request failed: {(int)resp.StatusCode} {msg}");
        }
        var tok = JsonSerializer.Deserialize<TokenResponse>(json, JsonOpts)
            ?? throw new EbayApiException(0, "Could not parse eBay token response.");
        if (string.IsNullOrEmpty(tok.AccessToken))
            throw new EbayApiException(0, "eBay token response contained no access token.");
        lock (_tokenLock)
        {
            _token = tok.AccessToken;
            _tokenExpiryUtc = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(60, tok.ExpiresIn - 300));
        }
        return tok.AccessToken;
    }''', r'''        var body = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["scope"] = Scope,
        };
        // v7.9: two attempts, like the searches - one dropped or 5xx/429 answer
        // from the identity server must not fail the whole scan.
        for (int attempt = 0; ; attempt++)
        {
            (string? token, int status) r = (null, 0);
            try { r = await RequestTokenOnceAsync(body, ct); }
            catch (EbayApiException) { throw; }
            catch (Exception ex) when (!ct.IsCancellationRequested
                                       && ex is HttpRequestException or System.IO.IOException or OperationCanceledException) { }
            if (r.token != null) return r.token;
            if (attempt > 0 || ct.IsCancellationRequested)
                throw new EbayApiException(r.status,
                    $"eBay token request failed: {(r.status == 0 ? "the eBay identity server did not answer" : $"{r.status} still failing after one retry")}.");
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    /// <summary>One token request. A 429 or 5xx answer comes back as a null token
    /// (worth one retry); a 401 or an unparsable body throws, because asking again
    /// cannot change that answer.</summary>
    private async Task<(string? token, int status)> RequestTokenOnceAsync(Dictionary<string, string> body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/identity/v1/oauth2/token")
        {
            Content = new FormUrlEncodedContent(body),
        };
        await PaceAsync(ct);
        CountApiCall("token");
        using var resp = await _http.SendAsync(req, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var msg = TryReadError(json, out var code) ? code.message : json;
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                throw new EbayApiException(401, "eBay rejected the App ID / Cert ID (401 Unauthorized). Double-check the keys in Settings.", msg);
            if (resp.StatusCode != System.Net.HttpStatusCode.TooManyRequests && (int)resp.StatusCode < 500)
                throw new EbayApiException((int)resp.StatusCode, $"eBay token request failed: {(int)resp.StatusCode} {msg}");
            return (null, (int)resp.StatusCode);
        }
        var tok = JsonSerializer.Deserialize<TokenResponse>(json, JsonOpts)
            ?? throw new EbayApiException(0, "Could not parse eBay token response.");
        if (string.IsNullOrEmpty(tok.AccessToken))
            throw new EbayApiException(0, "eBay token response contained no access token.");
        lock (_tokenLock)
        {
            _token = tok.AccessToken;
            _tokenExpiryUtc = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Max(60, tok.ExpiresIn - 300));
        }
        return (tok.AccessToken, 200);
    }''')

# ---------------------------------------------------------------- G-S3a: PartsMockServer hardening
PARTS = "tests/SLoP.Tests/PartsTests.cs"
patch(PARTS, r'''        var port = 21000 + new Random().Next(0, 900);
        BaseUrl = $"http://127.0.0.1:{port}";''', r'''        // v7.9: let the OS pick a free port - "21000 + random" could pick a port
        // that another test class (or another program) was already using.
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        BaseUrl = $"http://127.0.0.1:{port}";''')
patch(PARTS, r'''                while (_listener.IsListening)
                {
                    var ctx = _listener.GetContext();
                    _ = Handle(ctx);
                }
            }
            catch { }
        });
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url!.AbsolutePath;
        if (path.EndsWith("/oauth2/token"))
        {
            await WriteJson(ctx, @"{""access_token"":""mock-parts-token"",""expires_in"":7200,""token_type"":""Bearer""}");
            return;
        }''', r'''                while (true)
                {
                    HttpListenerContext ctx;
                    // v7.9: a failed accept (a client that went away) must not stop
                    // the server - every later request then had nothing to talk to.
                    try { ctx = _listener.GetContext(); }
                    catch (Exception)
                    {
                        if (!IsListening()) break;
                        System.Threading.Thread.Sleep(50);
                        continue;
                    }
                    _ = Handle(ctx);
                }
            }
            catch { }
        });
    }

    private bool IsListening()
    {
        try { return _listener.IsListening; }
        catch { return false; }
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url!.AbsolutePath;
        if (path.EndsWith("/oauth2/token"))
        {
            await WriteJson(ctx, @"{""access_token"":""mock-parts-token"",""expires_in"":7200,""token_type"":""Bearer""}");
            return;
        }''')
patch(PARTS, r'''        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentType = "application/json";
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();''', r'''        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = bytes.Length;   // v7.9: a plain, non-chunked answer
        try
        {
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
        catch (Exception) { try { ctx.Response.Abort(); } catch { } }   // the client gave up''',
      count=None) if False else None

# the WriteJson helper may exist more than once in the file: patch every copy
p = ROOT / PARTS
s = p.read_bytes().decode("utf-8")
crlf = "\r\n" in s
old = r'''        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentType = "application/json";
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();'''
new = r'''        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = bytes.Length;   // v7.9: a plain, non-chunked answer
        try
        {
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
        catch (Exception) { try { ctx.Response.Abort(); } catch { } }   // the client gave up'''
if crlf:
    old = old.replace("\n", "\r\n")
    new = new.replace("\n", "\r\n")
n = s.count(old)
if n == 0:
    print("ANCHOR MISMATCH PartsTests.cs WriteJson")
    FAILED.append(PARTS)
else:
    p.write_bytes(s.replace(old, new).encode("utf-8"))
    print(f"patched PartsTests.cs WriteJson x{n}")

# ---------------------------------------------------------------- G-S4 / S-04: one "budget spent" line per quota day
patch(SCHED, r'''    /// <summary>One scheduling evaluation. Internal for tests (the production timer
    /// calls it every 20 s).</summary>''', r'''    private DateTime _announcedDayUtc;   // quota day (named by its reset moment) the announce flags belong to
    /// <summary>Test seam: how many "daily budget spent" lines this scheduler wrote.</summary>
    internal int SpentLogCount { get; private set; }

    /// <summary>One scheduling evaluation. Internal for tests (the production timer
    /// calls it every 20 s).</summary>''')
patch(SCHED, r'''        // Reset the due-moment when the quota day rolled over.
        if (_nextQuotaScanUtc > resetUtc) { _nextQuotaScanUtc = nowUtc; _quotaScanAnnounced = false; _partialAnnounced = false; _learningAnnounced = false; }''',
      r'''        // Start the announced state over once per quota day. v7.9 (S-04): this used
        // to test the due moment against the reset, but the wait-for-reset moment IS
        // reset + 1 minute, so the flags were cleared every 20 s and the "daily
        // budget spent" line was written every tick (225 lines on 2026-12-07).
        if (_announcedDayUtc != resetUtc)
        {
            _announcedDayUtc = resetUtc;
            _quotaScanAnnounced = false;
            _partialAnnounced = false;
            _learningAnnounced = false;
            if (_nextQuotaScanUtc > resetUtc) _nextQuotaScanUtc = nowUtc;
        }''')
patch(SCHED, r'''whole scans are learned from ({wholeScans} so far) - waiting for reset.");''',
      r'''whole scans are learned from ({wholeScans} so far) - waiting for reset.");
                    SpentLogCount++;''')
patch(SCHED, r'''target calls). No more scheduled scans until reset.");''',
      r'''target calls). No more scheduled scans until reset.");
                    SpentLogCount++;''')
# S-11: the last full scan of the day must not block the priority partials until the reset
patch(SCHED, r'''        var minInterval = TimeSpan.FromMinutes(20);       // never hot-loop the API
        _nextQuotaScanUtc = nowUtc + (interval < minInterval ? minInterval : interval);''',
      r'''        var minInterval = TimeSpan.FromMinutes(20);       // never hot-loop the API
        // v7.9 (S-11): when this is the last full scan the budget allows, do not
        // push the due moment to the reset itself - look again 20 minutes later so
        // the budget it leaves over can run as priority partial scans.
        if (scansLeft <= 1 && interval > minInterval) interval = minInterval;
        _nextQuotaScanUtc = nowUtc + (interval < minInterval ? minInterval : interval);''')

# ---------------------------------------------------------------- G-S4 / S-05: cost estimate from whole, finished scans
patch("src/SLoP/Core/Db.cs",
      "SELECT api_calls FROM scan_runs WHERE finished_at IS NOT NULL AND api_calls > 0 ORDER BY id DESC LIMIT @n",
      "SELECT api_calls FROM scan_runs WHERE finished_at IS NOT NULL AND api_calls > 0 AND COALESCE(is_partial,0) = 0 AND note IS NULL ORDER BY id DESC LIMIT @n")

# ---------------------------------------------------------------- G-S4 / S-17 and S-18
QUOTA = "src/SLoP/Core/ApiQuota.cs"
patch(QUOTA, "        if (nowUtc < _dayStartUtc.AddDays(1)) return;",
      "        if (nowUtc < NextPacificMidnightUtc(_dayStartUtc)) return;   // v7.9 (S-17): the real next Pacific midnight, not a fixed 24 h")
patch(QUOTA, r'''        catch { /* fresh database: everything starts at zero */ }''', r'''        catch (Exception ex)
        {
            // v7.9 (S-18): a fresh database has the table (Db creates it) and reads
            // zero rows, so getting here means the day's usage could not be read.
            // Treat the day as spent instead of handing the scheduler a full budget
            // it may not have (eBay answers that with 429s); manual scans still run.
            _usedToday = DailyLimit;
            try { Log.Warn($"API quota: today's usage could not be read from the database ({ex.Message}) - scheduled scans wait for the quota reset."); } catch { }
        }''')
patch(QUOTA, r'''        FlushLocked(nowUtc);
        _dayStartUtc = DayStartUtc(nowUtc);
        try { _usedToday = _db.SumApiCallsSince(_dayStartUtc); } catch { _usedToday = 0; }''', r'''        FlushLocked(nowUtc);
        var dayStart = DayStartUtc(nowUtc);
        // v7.9 (S-18): on a read failure keep the last known total and try again on
        // the next call - never fall back to zero.
        try { _usedToday = _db.SumApiCallsSince(dayStart); _dayStartUtc = dayStart; }
        catch { }''')

# ---------------------------------------------------------------- G-S9: a cancelled scan is not a crash
patch("src/SLoP/Core/ScanService.cs", r'''            try { await RunScanAsync(request, CancellationTokenSourceFactory()); }
            catch (Exception ex) { Log.Error("Scan crashed", ex); }''', r'''            try { await RunScanAsync(request, CancellationTokenSourceFactory()); }
            catch (OperationCanceledException) { Log.Info("Scan cancelled."); }
            catch (Exception ex) { Log.Error("Scan crashed", ex); }''')

# ---------------------------------------------------------------- new tests
p = ROOT / V79
s = p.read_bytes().decode("utf-8")
crlf = "\r\n" in s
nl = "\r\n" if crlf else "\n"
body = s.rstrip()
if not body.endswith("}"):
    print("V79 does not end with a class brace")
    FAILED.append(V79)
else:
    tests = r'''
    // ------------------------------------------------- G-S4 quota pacing

    [Fact]
    public void Daily_Budget_Spent_Is_Logged_Once_Per_Quota_Day()
    {
        // The owner's log of 2026-12-07 holds 225 of these lines, one every 20 s.
        var settings = new AppSettings { ScheduledScansEnabled = true, ScheduleByQuota = true, ApiDailyLimit = 5000 };
        var quota = new ApiQuota(_db);
        var triggered = 0;
        using var scheduler = new Scheduler(() => settings, _ => triggered++, quota, () => 10000, null, () => 0);
        for (int i = 0; i < 10; i++) scheduler.Tick();   // ten ticks = 200 s of the production timer
        Assert.Equal(1, scheduler.SpentLogCount);
        Assert.Equal(0, triggered);
    }

    [Fact]
    public void Last_Full_Scan_Of_The_Day_Is_Followed_Up_Before_The_Reset()
    {
        if ((ApiQuota.NextPacificMidnightUtc(DateTime.UtcNow) - DateTime.UtcNow).TotalMinutes < 90)
            return;   // too close to the quota reset to tell "in 20 minutes" from "at the reset"
        var settings = new AppSettings { ScheduledScansEnabled = true, ScheduleByQuota = true, ApiDailyLimit = 10000 };
        var quota = new ApiQuota(_db);
        var triggered = 0;
        using var scheduler = new Scheduler(() => settings, _ => triggered++, quota, () => 6000, null, () => 10);
        scheduler.ForceNextDueNow();
        scheduler.Tick();
        Assert.Equal(1, triggered);
        // 8,000 target calls at ~6,000 per scan: one scan left. Its due moment used
        // to be the quota reset itself, so the 2,000 calls left over were stranded.
        var next = scheduler.NextRunLocal()!.Value;
        var minutes = (next - DateTime.Now).TotalMinutes;
        Assert.True(minutes <= 25, $"next scan in {minutes:F0} minutes");
    }

    [Fact]
    public void Scan_Cost_Estimate_Uses_Whole_Finished_Scans_Only()
    {
        using var c = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = _dbPath }.ToString());
        c.Open();
        void Run(int partial, int calls, string? note)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO scan_runs(started_at, trigger_kind, is_partial, finished_at, api_calls, note) VALUES(@s, 'scheduled 04:00', @p, @f, @c, @n)";
            cmd.Parameters.AddWithValue("@s", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@p", partial);
            cmd.Parameters.AddWithValue("@f", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@c", calls);
            cmd.Parameters.AddWithValue("@n", (object?)note ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        for (int i = 0; i < 5; i++) Run(0, 600, null);   // whole scans
        Run(0, 5, "quota");                              // stopped by the day budget after 5 calls
        for (int i = 0; i < 3; i++) Run(1, 30, null);    // priority partials - the newest rows
        var costs = _db.RecentScanCosts(5);
        Assert.Equal(5, costs.Count);
        Assert.All(costs, x => Assert.Equal(600, x));
    }
}
'''
    tests = tests.replace("\n", nl)
    p.write_bytes((body[:-1].rstrip() + nl + tests).encode("utf-8"))
    print("tests appended to V79ScanTests.cs")

print("FAILED:", FAILED)
sys.exit(1 if FAILED else 0)
