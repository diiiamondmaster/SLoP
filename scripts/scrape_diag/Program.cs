using System.Linq;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SLoP.Core;
using SLoP.Core.Scraping;
var path = Environment.GetEnvironmentVariable("SLOP_BROWSER_PATH");
var dbPath=Path.Combine(Path.GetTempPath(),"live-svc-"+Guid.NewGuid().ToString("N")+".db");
var statePath=Path.Combine(Path.GetTempPath(),"live-svc-state-"+Guid.NewGuid().ToString("N")+".json");
using var db=new Db(dbPath);
var settings=new AppSettings{ScrapeNewegg=true, ScrapeAliexpress=false, WebScrapeTimeBudgetMinutes=2};
using var svc = new LocalScrapeService(db, () => settings, path, statePath);
var sw=System.Diagnostics.Stopwatch.StartNew();
var summary = await svc.RunAsync();
Console.WriteLine($"elapsed={sw.Elapsed.TotalSeconds:F0}s listings={summary.Listings} mapped={summary.Mapped} rejected={summary.Rejected} series={summary.SeriesTouched} pages={summary.PagesFetched} details={summary.DetailsFetched}");
Console.WriteLine($"searchesDone={summary.SearchesDone} remaining={summary.SearchesRemaining} blocked={summary.Blocked} checks={summary.HumanChecks}");
foreach (var n in summary.Notes) Console.WriteLine("NOTE " + n);
foreach (var e in summary.Errors.Take(10)) Console.WriteLine("ERR " + e);
foreach (var s in new[]{"case-atx","case-atx-solid","case-matx","case-matx-solid","cooler-air","cooler-aio-240"}) {
 var rows=db.LatestSnapshots(s,5); Console.WriteLine($"{s}: {rows.Count}"+(rows.Count>0?" first="+rows[0].Title.Substring(0,Math.Min(80,rows[0].Title.Length))+" src="+rows[0].Source:""));
}
var cov=svc.Coverage(); foreach(var c in cov) Console.WriteLine($"COV {c.Source} covered={c.Covered}/{c.Planned} held={c.HeldUp} resting={c.Resting} next={c.Next}");
try{File.Delete(dbPath);File.Delete(statePath);}catch{}
