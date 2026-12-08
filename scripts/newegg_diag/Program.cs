using System;
using System.IO;
using System.Threading.Tasks;
using SLoP.Core;
using SLoP.Core.Scraping;
var dbPath=Path.Combine(Path.GetTempPath(),"newegg-e2e-"+Guid.NewGuid().ToString("N")+".db");
using var db=new Db(dbPath);
var settings=new AppSettings{ScrapeNewegg=true};
using var svc=new LocalScrapeService(db,()=>settings);
var sw=System.Diagnostics.Stopwatch.StartNew();
var summary=await svc.RunAsync();
Console.WriteLine($"elapsed={sw.Elapsed.TotalSeconds:F1}s listings={summary.Listings} mapped={summary.Mapped} rejected={summary.Rejected} series={summary.SeriesTouched} blocked={summary.Blocked}");
foreach(var e in summary.Errors) Console.WriteLine("ERR "+e);
foreach(var n in summary.Notes) Console.WriteLine(n);
foreach(var s in new[]{"case-atx","case-matx","mon-27-1440p","mon-24-1080p","mobo-am4","cooler-air","cooler-aio-360","fan-120","wifi-pcie"}){
 var rows=db.LatestSnapshots(s,5);
 Console.WriteLine($"{s}: {rows.Count} rows"+(rows.Count>0?$" first={rows[0].Title} src={rows[0].Source}":""));
}
try{File.Delete(dbPath);}catch{}
