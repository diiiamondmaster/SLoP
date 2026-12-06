using System;
using System.Collections.Generic;
using System.Linq;
using SLoP.Core;

namespace SLoP;

/// <summary>Seeds realistic synthetic market data for demo mode (--demo), including simulated scans.</summary>
public static class DemoDataSeeder
{
    private static readonly Random Rnd = new(1234);

    public static void SeedHistoryIfNeeded(Core.Db db, Core.GpuCatalog catalog)
    {
        if (db.Stats().points > 0) return;
        // One real scan run for the seeded history so the footer's scan count and the
        // "Last scan" readout make sense in demo mode (RunId=0 rows matched no run, so
        // the footer said "0 scans" right after "Last scan: just now").
        var seedRun = db.BeginRun("demo history seed");
        var days = 21;
        foreach (var m in catalog.Models)
        {
            var basePrice = BasePrice(m);
            var trend = (Rnd.NextDouble() - 0.45) * 0.0025;
            for (int d = days; d >= 0; d--)
            {
                var day = DateTime.UtcNow.Date.AddDays(-d);
                foreach (var hour in new[] { 4, 12, 20 })
                {
                    var ts = day.AddHours(hour).ToUniversalTime();
                    var noise = 1 + (Rnd.NextDouble() - 0.5) * 0.05;
                    var price = basePrice * Math.Exp(trend * (days - d)) * noise;
                    db.InsertPricePoint(seedRun, new Core.PricePoint
                    {
                        RunId = seedRun,
                        ModelId = m.Id,
                        Ts = ts,
                        AvgLow3 = Math.Round(price, 2),
                        Low1Price = Math.Round(price * 0.97, 2),
                        Low1Ship = Math.Round(Rnd.NextDouble() < 0.5 ? 0 : 9.99 + Rnd.NextDouble() * 10, 2),
                        Low1Total = Math.Round(price, 2),
                        Low1ItemId = $"demo{Rnd.Next(100000, 999999)}",
                        Low1Title = DemoTitle(m),
                        Low1Url = "https://www.ebay.com/",
                        Low1Seller = DemoSeller(),
                        Low1Condition = "Used",
                        Low1End = "",
                        ListingsFound = 8 + Rnd.Next(20),
                        ListingsValid = 4 + Rnd.Next(6),
                    });
                }
            }
        }
        // Snapshot a few listings per model so the details pane has content.
        foreach (var m in catalog.Models)
        {
            var basePrice = BasePrice(m);
            var listings = Enumerable.Range(0, 3)
                .Select(i => new Core.ListingCandidate
                {
                    ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                    Title = DemoTitle(m),
                    Price = (decimal)Math.Round(basePrice * (1 + i * 0.03), 2),
                    Shipping = (decimal)(Rnd.NextDouble() < 0.4 ? 0 : Math.Round(8 + Rnd.NextDouble() * 12, 2)),
                    Currency = "USD",
                    Condition = "Used",
                    Seller = DemoSeller(),
                    Url = "https://www.ebay.com/",
                })
                .OrderBy(l => l.Total)
                .ToList();
            var rows = listings.Select((l, i) => new Core.ListingSnapshotRow
            {
                ModelId = m.Id, Ts = DateTime.UtcNow, Rank = i + 1, ItemId = l.ItemId, Title = l.Title,
                Price = (double)l.Price, Ship = (double)l.Shipping, Total = (double)l.Total,
                Seller = l.Seller, Url = l.Url, Condition = l.Condition,
            }).ToList();
            rows.Add(new Core.ListingSnapshotRow
            {
                ModelId = m.Id, Ts = DateTime.UtcNow, Rank = 101, ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                Title = $"[demo] {m.Brand} {m.Name} - UNTESTED pull, sold as-is",
                Price = Math.Round(basePrice * 0.28, 2), Ship = 0,
                Total = Math.Round(basePrice * 0.28, 2),
                Seller = "new_seller_2026", Url = "https://www.ebay.com/", Condition = "Used",
                Flag = "untested; sold as-is; seller has 0 feedback; price well below market median",
            });
            // A listing whose shipping cost eBay's API does not expose (calculated/pickup):
            // cheap item price, but the total is untrustworthy - stays in the review queue.
            rows.Add(new Core.ListingSnapshotRow
            {
                ModelId = m.Id, Ts = DateTime.UtcNow, Rank = 102, ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                Title = $"[demo] {m.Brand} {m.Name} - working pull, calculated shipping",
                Price = Math.Round(basePrice * 0.62, 2), Ship = -1,
                Total = Math.Round(basePrice * 0.62, 2),
                Seller = DemoSeller(), Url = "https://www.ebay.com/", Condition = "Used",
                Flag = "shipping cost not exposed by eBay API - excluded from stats (click to check)",
            });
            db.InsertSnapshots(0, m.Id, DateTime.UtcNow, rows);
        }
        Core.Log.Info($"Demo mode: seeded {catalog.Models.Count} models x {days + 1} days of price history.");
        SeedPartsHistory(db, seedRun);
        // v2.2 fix: the CPU catalog was seeded into NOTHING (SeedCpuHistory was dead
        // code), so the demo CPU list showed every price as "-" and the CPU history
        // chart stayed empty no matter what was selected.
        SeedCpuHistory(db, Core.CpuCatalog.LoadDefault().Models, seedRun);
        db.FinishRun(seedRun, catalog.Models.Count + 1, 0, 0, "demo seed");
    }

    // ---- parts (RAM / drives) demo data ----

    /// <summary>Base $/GB for a demo RAM series. The series IS one exact kit config
    /// now (v2.2), so the price is per-GB-of-kit with a mild volume discount on
    /// bigger kits; registered ECC pulls price like the cheap server market they are.</summary>
    private static double RamBasePerGb(PartSeries s)
    {
        var perGb = s.TypeId switch
        {
            "ddr3" => 0.90, "ddr4" => 1.10, "ddr5" => 2.40,
            "ddr3-reg" => 0.55, "ddr4-reg" => 0.70, "ddr5-reg" => 1.80,
            "ddr4-sodimm" => 1.45, "ddr5-sodimm" => 2.80, _ => 1.0,
        };
        // Bigger kits are slightly cheaper per GB - the real market's volume discount.
        var sizeIdx = s.CapacityGb switch { 4 => 0, 8 => 1, 16 => 2, 24 => 3, 32 => 3, 48 => 4, 64 => 4, _ => 5 };
        return perGb * (1.0 - 0.07 * sizeIdx);
    }

    /// <summary>Everything a demo RAM listing needs is on the series itself (v5.0):
    /// the series IS the total capacity; the kit composition is a listing attribute.</summary>
    private static string DemoRamTitle(PartSeries s)
    {
        var brands = new[] { "Samsung", "SK hynix", "Micron", "Crucial", "Kingston" };
        var b = brands[Rnd.Next(brands.Length)];
        var gen = s.TypeId.Contains("ddr3") ? "3" : s.TypeId.Contains("ddr4") ? "4" : "5";
        // A plausible kit shape for the total (2x for the common sizes, 1x otherwise).
        var sticks = s.CapacityGb is 16 or 32 or 64 ? 2 : 1;
        var kit = sticks > 1 ? $" ({sticks}x{s.CapacityGb / sticks}GB)" : "";
        var form = s.TypeId.Contains("sodimm") ? "SO-DIMM Laptop Memory" : "Desktop Memory";
        var ecc = PartsCatalog.IsRegEcc(s) ? " ECC Registered" : "";
        return $"[demo] {b} {s.CapacityGb}GB{kit} DDR{gen} {RepSpeed(s)}MHz{ecc} {form}";
    }

    /// <summary>A representative speed per generation (the demo data seeds the
    /// title's exact speed; real listings carry their own).</summary>
    private static int RepSpeed(PartSeries s)
    {
        var t = PartsCatalog.RamType(s.TypeId);
        if (t == null) return 0;
        return t.Gen switch { 3 => 1600, 4 => 3200, _ => 6000 };
    }

    private static double DriveBasePrice(PartSeries s) => (s.TypeId, s.CapacityLabel) switch
    {
        ("hdd", "500GB") => 11, ("hdd", "1TB") => 16, ("hdd", "2TB") => 24,
        ("hdd", "3TB") => 33, ("hdd", "4TB") => 42, ("hdd", "6TB") => 62,
        ("sata-ssd", "256GB") => 17, ("sata-ssd", "512GB") => 27, ("sata-ssd", "1TB") => 47, ("sata-ssd", "2TB") => 86,
        ("nvme", "256GB") => 16, ("nvme", "512GB") => 26, ("nvme", "1TB") => 43, ("nvme", "2TB") => 80,
        ("m2-sata", "256GB") => 18, ("m2-sata", "512GB") => 29, ("m2-sata", "1TB") => 54, ("m2-sata", "2TB") => 98,
        _ => 40,
    };

    private static double MoboBasePrice(PartSeries s) => s.CapacityLabel switch
    {
        "LGA 1155" => 38, "LGA 1150" => 42, "LGA 1200" => 68, "LGA 1700" => 118,
        "LGA 1851" => 155, "LGA 2011" => 82, "LGA 2011-3" => 98, "LGA 3647" => 210,
        "AM4" => 72, "AM5" => 138, "sTR4" => 240,
        // v4.0: the LGA 1151 generation split - v1 (H110/B250/Z270...) sits
        // between 1150 and 1200, v2 (H310/B360/Z390...) a step above it.
        "LGA 1151 v1" => 48, "LGA 1151 v2" => 58, _ => 60,
    };

    /// <summary>v4.0: demo board titles carry real chipset tokens (H110M routes
    /// to the v1 series, B360M to v2) so the demo data mirrors exactly what the
    /// live filter records for the two LGA 1151 generations.</summary>
    private static readonly string[] Lga1151V1Chipsets = { "H110M", "B250M", "H270", "Z270", "C236" };
    private static readonly string[] Lga1151V2Chipsets = { "H310M", "B360M", "B365M", "Z390", "C242" };

    private static string DemoMoboTitle(PartSeries s, string ff)
    {
        var brands = new[] { "ASUS", "MSI", "Gigabyte", "ASRock", "EVGA", "Supermicro" };
        var b = brands[Rnd.Next(brands.Length)];
        var chipset = s.CapacityLabel switch
        {
            "LGA 1151 v1" => Lga1151V1Chipsets[Rnd.Next(Lga1151V1Chipsets.Length)],
            "LGA 1151 v2" => Lga1151V2Chipsets[Rnd.Next(Lga1151V2Chipsets.Length)],
            _ => "",
        };
        return chipset.Length > 0
            ? $"[demo] {b} {chipset} {ff} LGA 1151 motherboard with I/O shield - tested working"
            : $"[demo] {b} {s.CapacityLabel} {ff} motherboard with I/O shield - tested working";
    }

    private static double PsuBasePrice(PartSeries s) => s.WattageW switch
    {
        400 => 18, 450 => 21, 500 => 24, 550 => 28, 600 => 32, 650 => 35,
        750 => 42, 850 => 52, 1000 => 72, 1200 => 95, _ => 35,
    };

    private static readonly string[] PsuBrandModels =
    {
        "Corsair RM650x", "EVGA 650 GQ", "Seasonic FOCUS GX-650", "Cooler Master MWE 650",
        "be quiet! Pure Power 12 650W", "Thermaltake Toughpower GX2 650W", "XFX 650W",
        "NZXT C650", "Antec EarthWatts 650", "Phanteks AMP 650W", "MSI MAG A650GL",
        "ASUS TUF 650W", "Gigabyte P650B", "Fractal Ion+ 660P", "ARCTIC P6 650W",
        "Enermax MARBLEBRON 650W", "Super Flower Leadex III 650W", "Rosewill 650W",
    };

    private static string DemoPsuTitle(PartSeries s) =>
        $"[demo] {PsuBrandModels[Rnd.Next(PsuBrandModels.Length)]} {s.WattageW}W 80 Plus Bronze ATX Power Supply - tested working";

    private static string DemoDriveTitle(PartSeries s)
    {
        var brands = new[] { "Samsung", "WD", "Crucial", "Seagate", "Kingston", "SK hynix" };
        var b = brands[Rnd.Next(brands.Length)];
        return s.TypeId switch
        {
            "hdd" => $"[demo] {b} {s.CapacityLabel} 3.5\" SATA HDD 7200RPM - tested, SMART OK",
            "sata-ssd" => $"[demo] {b} {s.CapacityLabel} 2.5\" SATA III SSD - tested",
            "m2-sata" => $"[demo] {b} {s.CapacityLabel} M.2 2280 SATA SSD - tested",
            "nvme" => $"[demo] {b} {s.CapacityLabel} NVMe Gen3 M.2 2280 SSD - tested",
            _ => $"[demo] {b} {s.CapacityLabel} NVMe M.2 SSD - tested",
        };
    }

    /// <summary>Seeds synthetic history + snapshots for every RAM/drive series (demo mode).</summary>
    /// <summary>One scan run per demo history day (v5.0: a run records at most one
    /// price point per model, so the 21-day history needs 21 runs).</summary>
    private static readonly Dictionary<DateTime, long> DemoHistoryRuns = new();

    private static long HistoryRun(Core.Db db, DateTime day)
    {
        if (DemoHistoryRuns.TryGetValue(day, out var id)) return id;
        id = db.BeginRun("demo history");
        db.FinishRun(id, 1, 0, 0, "demo history");
        DemoHistoryRuns[day] = id;
        return id;
    }

    // ---- v6.1.2: coolers / cases / monitors / laptops demo data ----
    // The demo walk's report.txt (MainWindow --shots) covers these categories
    // now; without seeded rows the UI read path cannot be verified for them.

    private static readonly string[] CoolerBrandModels =
    {
        "Thermalright Peerless Assassin 120", "DeepCool AK620", "Cooler Master Hyper 212 EVO",
        "be quiet! Dark Rock 4", "Noctua NH-U12S", "Scythe Fuma 2", "ARCTIC Freezer 34",
        "Corsair iCUE H100i", "NZXT Kraken 240", "ARCTIC Liquid Freezer II 280", "EVGA CLC 360",
    };

    private static (double price, string title, string attrs) DemoCooler(PartSeries s, int i)
    {
        var sockets = s.Id.Contains("240") || s.Id.Contains("280") || s.Id.Contains("360")
            ? (i % 2 == 0 ? "LGA1700,LGA1851,AM4,AM5" : "AM4,AM5")
            : (i % 3 == 0 ? "AM4,AM5" : i % 3 == 1 ? "LGA1700,LGA1851,LGA115X" : "LGA1700,AM4,AM5");
        var brand = CoolerBrandModels[Rnd.Next(CoolerBrandModels.Length)];
        var aio = s.TypeId == "aio";
        var price = aio ? s.Id.EndsWith("240") ? 72 : s.Id.EndsWith("280") ? 88 : 102
            : 24 + i * 4;
        return (price,
            $"[demo] {brand} {(aio ? $"{s.Id[^3..]}mm AIO liquid CPU cooler" : "dual-tower air CPU cooler")} for {sockets} - tested",
            $"sockets={sockets}{(aio ? "" : ";tdp=220")}");
    }

    private static (double price, string title, string attrs) DemoCase(PartSeries s, int i)
    {
        var atx = s.TypeId == "atx";
        var brand = Rnd.Next(3) == 0 ? "Phanteks" : Rnd.Next(3) == 0 ? "Fractal Design" : "Cooler Master";
        var bays35 = atx ? 2 : 1;
        var fans = atx ? 3 + (i % 2) : 2;
        var price = (atx ? 52 : 44) + i * 6;
        return (price,
            $"[demo] {brand} {(atx ? "mid tower ATX case" : "micro ATX mini tower case")} - {fans} fans, {bays35}x 3.5\" bays, tempered glass",
            $"form={(atx ? "ATX" : "mATX")};bays35={bays35};bays25=2;fans={fans};glass=1");
    }

    private static (double price, string title, string attrs) DemoMonitor(PartSeries s, int i)
    {
        var id = s.Id;                       // mon-24-1080p / mon-27-1440p / mon-32-4k / ...-oled
        var inches = id.Contains("24") ? 24 : id.Contains("27") ? 27 : 32;
        var res = id.Contains("1080p") ? "1080p" : id.Contains("1440p") ? "1440p" : "4K";
        var hz = id.Contains("24") ? 100 + i * 20 : id.Contains("27") ? 144 : 60;
        var oled = id.Contains("oled");
        var panel = oled ? "OLED" : i % 2 == 0 ? "IPS" : "VA";
        var brand = Rnd.Next(3) == 0 ? "LG" : Rnd.Next(3) == 0 ? "ASUS" : "Dell";
        var price = (inches switch { 24 => 78, 27 => 148, _ => 218 }) + (oled ? 190 : 0) + i * 14;
        var defect = id.EndsWith("-defect");
        return (price,
            defect
                ? $"[demo] {brand} {inches}\" {res} {hz}Hz {panel} monitor - one dead pixel, otherwise working"
                : $"[demo] {brand} {inches}\" {res} {hz}Hz {panel} gaming monitor - tested, no dead pixels",
            $"inches={inches};res={res};hz={hz};panel={panel}" + (defect ? ";defect=1;dp=1" : ""));
    }

    private static (double price, string title, string attrs) DemoCharger(PartSeries s, int i)
    {
        var watts = int.Parse(s.CapacityLabel.TrimEnd('W'));
        var brand = i % 2 == 0 ? "Dell" : "Lenovo";
        var conn = brand == "Dell" ? "barrel 7.4mm" : "slim tip";
        var price = Math.Round(8 + watts * 0.12 + i * 3, 2);
        return (price,
            $"[demo] {brand} {watts}W laptop charger AC adapter - tested",
            $"cbrand={brand.ToUpperInvariant()};cconn={conn}");
    }

    private static (double price, string title, string attrs) DemoLaptop(Core.LaptopModel m, int i)
    {
        var price = Math.Round(m.GpuScore * 1.1 + m.Cgs * 0.35 + 220 + i * 45, 0);
        var state = i == 2 ? ";state=no charger" : "";
        return (price,
            $"[demo] {m.Name} - {m.Gpu}, {m.Cpu}, tested",
            $"cpu={m.Cpu};gpuscore={m.GpuScore:0};cpuscore={m.Cgs:0};ram=16;storage=512{state}");
    }

    public static void SeedPartsHistory(Core.Db db, long runId = 0)
    {
        var days = 21;
        foreach (var s in PartsCatalog.All)
        {
            var isRam = s.Kind == PartKind.Ram;
            var isMobo = s.Kind == PartKind.Motherboard;
            // v6.1.2: coolers / cases / monitors get real demo titles, attrs and
            // prices (they used to fall into the drive title/price fallbacks,
            // which produced nonsense like an SSD title on a cooler series).
            var isCooler = s.Kind == PartKind.Cooler;
            var isCase = s.Kind == PartKind.Case;
            var isMonitor = s.Kind == PartKind.Monitor;
            var isCharger = s.Kind == PartKind.Charger;
            var demoCooler = new (double, string, string)[3];
            var demoCase = new (double, string, string)[3];
            var demoMon = new (double, string, string)[3];
            var demoCharger = new (double, string, string)[3];
            if (isCooler) for (int i = 0; i < 3; i++) demoCooler[i] = DemoCooler(s, i);
            if (isCase) for (int i = 0; i < 3; i++) demoCase[i] = DemoCase(s, i);
            if (isMonitor) for (int i = 0; i < 3; i++) demoMon[i] = DemoMonitor(s, i);
            if (isCharger) for (int i = 0; i < 3; i++) demoCharger[i] = DemoCharger(s, i);
            var baseVal = isRam ? RamBasePerGb(s) : s.Kind == PartKind.Psu ? PsuBasePrice(s)
                : isMobo ? MoboBasePrice(s)
                : isCooler ? demoCooler[0].Item1
                : isCase ? demoCase[0].Item1
                : isMonitor ? demoMon[0].Item1
                : isCharger ? demoCharger[0].Item1
                : DriveBasePrice(s);
            var trend = (Rnd.NextDouble() - 0.45) * 0.002;
            // v5.0: kit composition is a listing attribute - give the demo listings a
            // plausible 2-stick shape for the common capacities.
            var demoSticks = s.CapacityGb is 16 or 32 or 64 ? 2 : 1;
            var (capGb, sticks, ramSpeed) = isRam ? ((double)s.CapacityGb, demoSticks, RepSpeed(s)) : ((double)s.CapacityGb, 1, 0);
            var ff = isMobo ? (Rnd.NextDouble() < 0.65 ? "ATX" : "mATX") : "";

            // Snapshots first, so the newest price point can be derived from the
            // exact same listings the details pane shows (no seed-internal mismatch).
            var rows = new List<Core.ListingSnapshotRow>();
            for (int i = 0; i < 3; i++)
            {
                var total = isRam
                    ? Math.Round((baseVal * capGb) * (1 + i * 0.06), 2)
                    : isCooler || isCase || isMonitor || isCharger
                        ? Math.Round((i == 0 ? baseVal : rows[^1].Total * 1.07), 2)
                        : Math.Round(baseVal * (1 + i * 0.07), 2);
                var price = Math.Round(total * 0.92, 2);
                var attrs = isCooler ? demoCooler[i].Item3 : isCase ? demoCase[i].Item3
                    : isMonitor ? demoMon[i].Item3 : isCharger ? demoCharger[i].Item3 : null;
                rows.Add(new Core.ListingSnapshotRow
                {
                    ModelId = s.Id, Ts = DateTime.UtcNow, Rank = i + 1,
                    ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                    Title = isRam ? DemoRamTitle(s)
                        : s.Kind == PartKind.Psu ? DemoPsuTitle(s)
                        : isMobo ? DemoMoboTitle(s, ff)
                        : isCooler ? demoCooler[i].Item2
                        : isCase ? demoCase[i].Item2
                        : isMonitor ? demoMon[i].Item2
                        : isCharger ? demoCharger[i].Item2
                        : DemoDriveTitle(s),
                    Price = price, Ship = Math.Round(total - price, 2), Total = total,
                    Seller = DemoSeller(), Url = "https://www.ebay.com/", Condition = "Used",
                    LotCount = isRam ? sticks : 1,
                    CapacityGb = capGb, Sticks = isRam ? sticks : null,
                    SpeedMt = isRam ? ramSpeed : null,
                    FormFactor = isMobo ? ff : null,
                    PerGb = isRam || s.Kind == PartKind.Drive ? Math.Round(total / capGb, 3) : null,
                    Attrs = attrs,
                });
            }
            rows.Add(new Core.ListingSnapshotRow
            {
                ModelId = s.Id, Ts = DateTime.UtcNow, Rank = 101,
                ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                Title = isRam
                    ? DemoRamTitle(s) + " - UNTESTED pull, sold as-is"
                    : isCooler ? demoCooler[2].Item2 + " - UNTESTED pull, sold as-is"
                    : isCase ? demoCase[2].Item2 + " - UNTESTED pull, sold as-is"
                    : isMonitor ? demoMon[2].Item2 + " - UNTESTED pull, sold as-is"
                    : isCharger ? demoCharger[2].Item2 + " - UNTESTED pull, sold as-is"
                    : DemoDriveTitle(s) + " - UNTESTED pull, sold as-is",
                Price = Math.Round((isRam ? baseVal * capGb : baseVal) * 0.3, 2), Ship = 0,
                Total = Math.Round((isRam ? baseVal * capGb : baseVal) * 0.3, 2),
                Seller = "new_seller_2026", Url = "https://www.ebay.com/", Condition = "Used",
                Flag = "untested; sold as-is; seller has 0 feedback; price well below market median",
                CapacityGb = capGb, Sticks = isRam ? sticks : null,
                SpeedMt = isRam ? ramSpeed : null,
                PerGb = isRam || s.Kind == PartKind.Drive ? Math.Round((isRam ? baseVal * capGb : baseVal) * 0.3 / capGb, 3) : null,
            });
            db.InsertSnapshots(runId, s.Id, DateTime.UtcNow, rows);

            // History: one point per day (past days get random-walk values), and the
            // newest point mirrors the snapshots so the grid and details pane agree.
            for (int d = days; d >= 0; d--)
            {
                var day = DateTime.UtcNow.Date.AddDays(-d);
                var histRun = HistoryRun(db, day);
                foreach (var hour in new[] { 12 })
                {
                    var ts = day.AddHours(hour);
                    if (ts > DateTime.UtcNow) continue;   // never seed future points
                    var val = baseVal * Math.Exp(trend * (days - d)) * (1 + (Rnd.NextDouble() - 0.5) * 0.05);
                    var low1 = rows[0];
                    var useSnapshots = d == 0;
                    db.InsertPricePoint(histRun, new Core.PricePoint
                    {
                        RunId = histRun, ModelId = s.Id, Ts = ts,
                        AvgLow3 = useSnapshots
                            ? (isRam ? Math.Round(rows.Average(r => r.Total / capGb), 3) : Math.Round(rows.Average(r => r.Total), 2))
                            : Math.Round(val, isRam ? 3 : 2),
                        Low1Price = useSnapshots ? low1.Price : Math.Round((isRam ? val * capGb : val) * 0.92, 2),
                        Low1Ship = useSnapshots ? low1.Ship : Math.Round((isRam ? val * capGb : val) * 0.08, 2),
                        Low1Total = useSnapshots ? low1.Total : Math.Round(isRam ? val * capGb : val, 2),
                        Low1ItemId = useSnapshots ? low1.ItemId : $"demo{Rnd.Next(10000000, 99999999)}",
                        Low1Title = useSnapshots ? low1.Title
                            : isRam ? DemoRamTitle(s)
                            : isCooler ? demoCooler[0].Item2
                            : isCase ? demoCase[0].Item2
                            : isMonitor ? demoMon[0].Item2
                            : DemoDriveTitle(s),
                        Low1Url = "https://www.ebay.com/", Low1Seller = DemoSeller(), Low1Condition = "Used",
                        Low1PerGb = isRam ? Math.Round(val, 3) : null,
                        AvgLow3Total = !isRam ? null : Math.Round(useSnapshots
                            ? rows.Average(r => r.Total)
                            : val * capGb * 1.05, 2),
                        ListingsFound = 10 + Rnd.Next(30), ListingsValid = 4 + Rnd.Next(6),
                    });
                }
            }
        }
        Core.Log.Info($"Demo mode: seeded {PartsCatalog.All.Count} part series (RAM + drives).");
        SeedLaptopHistory(db, runId);
    }

    /// <summary>v6.1.2: seeds the gaming-laptop series (demo mode) - laptops live
    /// in LaptopCatalog, not PartsCatalog, so they were never seeded and the
    /// demo laptop list/graph stayed empty.</summary>
    public static void SeedLaptopHistory(Core.Db db, long runId = 0)
    {
        var days = 21;
        foreach (var s in Core.LaptopCatalog.AllSeries)
        {
            var model = Core.LaptopCatalog.Find(s.Id);
            var trend = (Rnd.NextDouble() - 0.45) * 0.002;
            var rows = new List<Core.ListingSnapshotRow>();
            for (int i = 0; i < 3; i++)
            {
                var (basePrice, title, attrs) = model != null
                    ? DemoLaptop(model, i)
                    : DemoLaptopGeneric(s, i);
                var total = Math.Round(basePrice * (1 + i * 0.06), 2);
                var price = Math.Round(total * 0.92, 2);
                rows.Add(new Core.ListingSnapshotRow
                {
                    ModelId = s.Id, Ts = DateTime.UtcNow, Rank = i + 1,
                    ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                    Title = title,
                    Price = price, Ship = Math.Round(total - price, 2), Total = total,
                    Seller = DemoSeller(), Url = "https://www.ebay.com/", Condition = "Used",
                    Attrs = attrs,
                });
            }
            db.InsertSnapshots(runId, s.Id, DateTime.UtcNow, rows);
            for (int d = days; d >= 0; d--)
            {
                var day = DateTime.UtcNow.Date.AddDays(-d);
                var histRun = HistoryRun(db, day);
                var ts = day.AddHours(12);
                if (ts > DateTime.UtcNow) continue;
                var val = rows[0].Total * Math.Exp(trend * (days - d)) * (1 + (Rnd.NextDouble() - 0.5) * 0.05);
                db.InsertPricePoint(histRun, new Core.PricePoint
                {
                    RunId = histRun, ModelId = s.Id, Ts = ts,
                    AvgLow3 = d == 0 ? Math.Round(rows.Average(r => r.Total), 2) : Math.Round(val, 2),
                    Low1Price = Math.Round(val * 0.92, 2), Low1Ship = Math.Round(val * 0.08, 2),
                    Low1Total = Math.Round(val, 2),
                    Low1ItemId = $"demo{Rnd.Next(10000000, 99999999)}", Low1Title = rows[0].Title,
                    Low1Url = "https://www.ebay.com/", Low1Seller = DemoSeller(), Low1Condition = "Used",
                    ListingsFound = 8 + Rnd.Next(20), ListingsValid = 3 + Rnd.Next(5),
                });
            }
        }
        Core.Log.Info($"Demo mode: seeded {Core.LaptopCatalog.AllSeries.Count} laptop series with price history.");
    }

    /// <summary>Demo listing for a GENERIC laptop series (no catalog model):
    /// a plausible machine from that GPU family.</summary>
    private static (double price, string title, string attrs) DemoLaptopGeneric(PartSeries s, int i)
    {
        // The generic series' CapacityLabel IS the GPU family ("RTX 3060").
        var family = s.CapacityLabel;
        var score = Core.LaptopCatalog.GpuScoreOf(family);
        if (score <= 0) score = 80;
        var brands = new[] { "ASUS TUF", "HP Victus", "Lenovo IdeaPad Gaming 3", "MSI Katana" };
        var price = Math.Round(score * 1.1 + 200 + i * 40, 0);
        return (price,
            $"[demo] {brands[Rnd.Next(brands.Length)]} gaming laptop - {family}, tested",
            $"gpuscore={score:0};ram=16;storage=512");
    }

    /// <summary>Seeds synthetic history for CPU models (demo mode).</summary>
    public static void SeedCpuHistory(Core.Db db, IReadOnlyList<Core.CpuModel> cpus, long runId = 0)
    {
        var days = 21;
        foreach (var m in cpus)
        {
            var baseVal = CpuBasePrice(m);
            var trend = (Rnd.NextDouble() - 0.45) * 0.002;
            var rows = new List<Core.ListingSnapshotRow>();
            for (int i = 0; i < 3; i++)
            {
                var total = Math.Round(baseVal * (1 + i * 0.05), 2);
                rows.Add(new Core.ListingSnapshotRow
                {
                    ModelId = m.Id, Ts = DateTime.UtcNow, Rank = i + 1,
                    ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                    Title = DemoCpuTitle(m), Price = Math.Round(total * 0.92, 2),
                    Ship = Math.Round(total * 0.08, 2), Total = total,
                    Seller = DemoSeller(), Url = "https://www.ebay.com/", Condition = "Used",
                });
            }
            db.InsertSnapshots(runId, m.Id, DateTime.UtcNow, rows);
            for (int d = days; d >= 0; d--)
            {
                var day = DateTime.UtcNow.Date.AddDays(-d);
                var histRun = HistoryRun(db, day);
                for (int h = 0; h < 1; h++)
                {
                    var ts = day.AddHours(12);
                    if (ts > DateTime.UtcNow) continue;
                    var val = baseVal * Math.Exp(trend * (days - d)) * (1 + (Rnd.NextDouble() - 0.5) * 0.05);
                    db.InsertPricePoint(histRun, new Core.PricePoint
                    {
                        RunId = histRun, ModelId = m.Id, Ts = ts,
                        AvgLow3 = Math.Round(val, 2), Low1Price = Math.Round(val * 0.92, 2),
                        Low1Ship = Math.Round(val * 0.08, 2), Low1Total = Math.Round(val, 2),
                        Low1ItemId = $"demo{Rnd.Next(10000000, 99999999)}", Low1Title = DemoCpuTitle(m),
                        Low1Url = "https://www.ebay.com/", Low1Seller = DemoSeller(), Low1Condition = "Used",
                        ListingsFound = 20 + Rnd.Next(30), ListingsValid = 3 + Rnd.Next(6),
                    });
                }
            }
        }
        Core.Log.Info($"Demo mode: seeded {cpus.Count} CPU models with price history.");
    }

    /// <summary>Simulates a CPU scan without network access (demo mode only).</summary>
    public static (int ok, int empty, int err) SimulateCpuScan(Core.Db db, IReadOnlyList<Core.CpuModel> cpus)
    {
        int ok = 0, empty = 0;
        var runId = db.BeginRun("demo cpu scan");
        var now = DateTime.UtcNow;
        foreach (var m in cpus)
        {
            var count = 2 + Rnd.Next(4);
            var totals = Enumerable.Range(0, count)
                .Select(i => CpuBasePrice(m) * (1 + i * 0.05 + Rnd.NextDouble() * 0.03))
                .OrderBy(x => x).ToList();
            var top = totals.Take(3).ToList();
            db.InsertPricePoint(runId, new Core.PricePoint
            {
                RunId = runId, ModelId = m.Id, Ts = now,
                AvgLow3 = Math.Round(top.Average(), 2),
                Low1Price = Math.Round(top[0] * 0.92, 2), Low1Ship = Math.Round(top[0] * 0.08, 2),
                Low1Total = Math.Round(top[0], 2),
                Low1ItemId = $"demo{Rnd.Next(10000000, 99999999)}", Low1Title = DemoCpuTitle(m),
                Low1Url = "https://www.ebay.com/", Low1Seller = DemoSeller(), Low1Condition = "Used",
                ListingsFound = 30, ListingsValid = count,
            });
            ok++;
        }
        db.FinishRun(runId, ok, 0, empty, "demo cpus");
        Core.Log.Info($"Demo CPU scan finished: {ok} models updated.");
        return (ok, empty, 0);
    }

    /// <summary>Simulates a parts scan without network access (demo mode only).</summary>
    /// <summary>Simulates a RAM GROUP scan (v2.2 demo): each (family x per-stick GB)
    /// group "finds" a few of its fine series (a real search finds a handful of kit
    /// configs per stick size) and seeds a fresh price point + snapshots for them.</summary>
    public static (int ok, int empty, int err) SimulateRamGroupScan(Core.Db db, IReadOnlyList<RamScanGroup> groups)
    {
        int ok = 0, empty = 0;
        var runId = db.BeginRun("demo ram scan");
        var now = DateTime.UtcNow;
        foreach (var g in groups)
        {
            // 2-4 of the group's series get listings this scan (market coverage varies).
            var found = g.Series.OrderBy(_ => Rnd.Next()).Take(2 + Rnd.Next(3)).ToList();
            foreach (var s in found)
            {
                var baseVal = RamBasePerGb(s);
                var count = 2 + Rnd.Next(4);
                var totals = Enumerable.Range(0, count)
                    .Select(i => baseVal * s.CapacityGb * (1 + i * 0.05 + Rnd.NextDouble() * 0.03))
                    .OrderBy(x => x)
                    .ToList();
                var top = totals.Take(3).ToList();
                var low1 = top[0];
                var rows = totals.Take(3).Select((t, i) => new Core.ListingSnapshotRow
                {
                    ModelId = s.Id, Ts = now, Rank = i + 1,
                    ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                    Title = DemoRamTitle(s),
                    Price = Math.Round(t * 0.92, 2), Ship = Math.Round(t * 0.08, 2), Total = Math.Round(t, 2),
                    Seller = DemoSeller(), Url = "https://www.ebay.com/", Condition = "Used",
                    LotCount = s.Sticks, CapacityGb = s.CapacityGb, Sticks = s.Sticks, SpeedMt = RepSpeed(s),
                    PerGb = Math.Round(t / s.CapacityGb, 3),
                }).ToList();
                db.InsertSnapshots(runId, s.Id, now, rows);
                db.InsertPricePoint(runId, new Core.PricePoint
                {
                    RunId = runId, ModelId = s.Id, Ts = now,
                    AvgLow3 = Math.Round(top.Average(t => t / s.CapacityGb), 3),
                    Low1Price = Math.Round(low1 * 0.92, 2), Low1Ship = Math.Round(low1 * 0.08, 2),
                    Low1Total = Math.Round(low1, 2),
                    Low1ItemId = $"demo{Rnd.Next(10000000, 99999999)}", Low1Title = DemoRamTitle(s),
                    Low1Url = "https://www.ebay.com/", Low1Seller = DemoSeller(), Low1Condition = "Used",
                    ListingsFound = 20 + Rnd.Next(40), ListingsValid = count,
                    Low1PerGb = Math.Round(low1 / s.CapacityGb, 3),
                    AvgLow3Total = Math.Round(top.Average(), 2),
                });
            }
            if (found.Count == 0) empty++;
            else ok++;
        }
        db.FinishRun(runId, ok, 0, empty, "demo ram groups");
        return (ok, empty, 0);
    }

    public static (int ok, int empty, int err) SimulatePartsScan(Core.Db db, IReadOnlyList<PartSeries> series)
    {
        int ok = 0, empty = 0;
        var runId = db.BeginRun("demo parts scan");
        var now = DateTime.UtcNow;
        foreach (var s in series)
        {
            var isRam = s.Kind == PartKind.Ram;
            var isMobo = s.Kind == PartKind.Motherboard;
            var baseVal = isRam ? RamBasePerGb(s) : s.Kind == PartKind.Psu ? PsuBasePrice(s)
                : isMobo ? MoboBasePrice(s) : DriveBasePrice(s);
            // v5.0: kit composition is a listing attribute - give the demo listings a
            // plausible 2-stick shape for the common capacities.
            var demoSticks = s.CapacityGb is 16 or 32 or 64 ? 2 : 1;
            var (capGb, sticks, ramSpeed) = isRam ? ((double)s.CapacityGb, demoSticks, RepSpeed(s)) : ((double)s.CapacityGb, 1, 0);
            var count = 2 + Rnd.Next(4);
            var totals = Enumerable.Range(0, count)
                .Select(i => (isRam ? baseVal * capGb : baseVal) * (1 + i * 0.05 + Rnd.NextDouble() * 0.03))
                .OrderBy(x => x)
                .ToList();
            var top = totals.Take(3).ToList();
            var low1 = top[0];
            db.InsertPricePoint(runId, new Core.PricePoint
            {
                RunId = runId, ModelId = s.Id, Ts = now,
                AvgLow3 = isRam ? Math.Round(top.Average(), 3) : Math.Round(top.Average(), 2),
                Low1Price = Math.Round(low1 * 0.92, 2), Low1Ship = Math.Round(low1 * 0.08, 2),
                Low1Total = Math.Round(low1, 2),
                Low1ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                Low1Title = isRam ? DemoRamTitle(s)
                    : s.Kind == PartKind.Psu ? DemoPsuTitle(s)
                    : isMobo ? DemoMoboTitle(s, "ATX")
                    : DemoDriveTitle(s),
                Low1Url = "https://www.ebay.com/", Low1Seller = DemoSeller(), Low1Condition = "Used",
                ListingsFound = 40, ListingsValid = count,
                Low1PerGb = Math.Round(low1 / capGb, 3),
                AvgLow3Total = isRam ? Math.Round(top.Average(), 2) : null,
            });
            ok++;
        }
        db.FinishRun(runId, ok, 0, empty, "demo parts");
        Core.Log.Info($"Demo parts scan finished: {ok} series updated.");
        return (ok, empty, 0);
    }

    private static double CpuBasePrice(Core.CpuModel m) =>
        Math.Max(9.0, Math.Pow(m.PassmarkMulti / 900.0, 1.35)) * (m.Brand == "Intel" ? 1.06 : 0.97);

    private static string DemoCpuTitle(Core.CpuModel m) =>
        $"[demo] {m.Brand} {m.Name.Replace("Intel ", "").Replace("AMD ", "")} CPU Processor {m.Socket} - tested working";

    private static double BasePrice(Core.GpuModel m) =>
        Math.Max(25.0, m.MsrpUsd * (m.ReleaseYear >= 2022 ? 0.75 : 0.52) * (1 - 0.10 * Rnd.NextDouble()));

    private static string DemoTitle(GpuModel m) =>
        $"[demo] {m.Brand} {m.Name} - tested working" + (Rnd.NextDouble() < 0.3 ? ", pulled from gaming rig" : "");

    private static string DemoSeller() =>
        new[] { "gpudeals99", "tech_recycle_nh", "silicon_salvage", "pc_parts_pro", "upgradecycle" }[Rnd.Next(5)];

    /// <summary>Simulates a full scan without network access (demo mode only).</summary>
    public static (int ok, int empty, int err) SimulateScan(Core.Db db, Core.GpuCatalog catalog,
        IReadOnlyList<GpuModel> models)
    {
        int ok = 0, empty = 0;
        var runId = db.BeginRun("demo scan");
        var now = DateTime.UtcNow;
        foreach (var m in models)
        {
            var count = Rnd.Next(1, 7);
            if (count < 2 && Rnd.NextDouble() < 0.5) { count = 0; }
            if (count == 0) { empty++; continue; }
            var basePrice = BasePrice(m);
            var listings = Enumerable.Range(0, count)
                .Select(i => new Core.ListingCandidate
                {
                    ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                    Title = DemoTitle(m),
                    Price = (decimal)Math.Round(basePrice * (1 + i * 0.012 + Rnd.NextDouble() * 0.02), 2),
                    Shipping = (decimal)(Rnd.NextDouble() < 0.4 ? 0 : Math.Round(8 + Rnd.NextDouble() * 12, 2)),
                    Currency = "USD",
                    Condition = "Used",
                    Seller = DemoSeller(),
                    Url = "https://www.ebay.com/",
                })
                .OrderBy(l => l.Total)
                .ToList();
            var top = listings.Take(3).ToList();
            var low1 = top[0];
            db.InsertPricePoint(runId, new Core.PricePoint
            {
                RunId = runId,
                ModelId = m.Id,
                Ts = now,
                AvgLow3 = Math.Round(top.Average(l => (double)l.Total), 2),
                Low1Price = (double)low1.Price,
                Low1Ship = (double)low1.Shipping,
                Low1Total = (double)low1.Total,
                Low1ItemId = low1.ItemId,
                Low1Title = low1.Title,
                Low1Url = low1.Url,
                Low1Seller = low1.Seller,
                Low1Condition = low1.Condition,
                ListingsFound = listings.Count,
                ListingsValid = listings.Count,
            });
            var rows = listings.Take(5).Select((l, i) => new Core.ListingSnapshotRow
            {
                ModelId = m.Id, Ts = now, Rank = i + 1, ItemId = l.ItemId, Title = l.Title,
                Price = (double)l.Price, Ship = (double)l.Shipping, Total = (double)l.Total,
                Seller = l.Seller, Url = l.Url, Condition = l.Condition,
            }).ToList();
            // One suspicious "too good to be true" listing per model to demo the review queue.
            rows.Add(new Core.ListingSnapshotRow
            {
                ModelId = m.Id, Ts = now, Rank = 101, ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                Title = DemoTitle(m) + " - UNTESTED pull",
                Price = Math.Round(basePrice * 0.28, 2), Ship = 0,
                Total = Math.Round(basePrice * 0.28, 2),
                Seller = "new_seller_2026", Url = "https://www.ebay.com/", Condition = "Used",
                Flag = "untested; sold as-is; seller has 0 feedback; price well below market median",
            });
            if (Rnd.NextDouble() < 0.45)
            {
                rows.Add(new Core.ListingSnapshotRow
                {
                    ModelId = m.Id, Ts = now, Rank = 102, ItemId = $"demo{Rnd.Next(10000000, 99999999)}",
                    Title = DemoTitle(m) + " - calculated shipping",
                    Price = Math.Round(basePrice * 0.55, 2), Ship = -1,
                    Total = Math.Round(basePrice * 0.55, 2),
                    Seller = DemoSeller(), Url = "https://www.ebay.com/", Condition = "Used",
                    Flag = "shipping cost not exposed by eBay API - excluded from stats (click to check)",
                });
            }
            db.InsertSnapshots(runId, m.Id, now, rows);
            ok++;
        }
        db.FinishRun(runId, ok, 0, empty, "demo");
        Core.Log.Info($"Demo scan finished: {ok} models updated, {empty} empty.");
        return (ok, empty, 0);
    }
}
