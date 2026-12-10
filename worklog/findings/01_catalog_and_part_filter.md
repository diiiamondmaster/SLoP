# Findings - catalog and part filter (PartsCatalog.cs, PartListingFilter.cs)

Status legend: [ ] open, [x] fixed in this release, [~] decided not to change (reason given), [>] roadmap

## Catalog (PartsCatalog.cs)

| # | Finding | Evidence | Impact | Status |
| --- | --- | --- | --- | --- |
| C1 | HDD buckets stop at 6 TB. Used 8/10/12/14/16/18/20 TB enterprise and NAS drives are the core of the cheap-$/TB market and have no row. | `DriveTypes[0].CapacitiesGb = {500,1000,2000,3000,4000,6000}` | Deals invisible; wizard game storage (up to 16 TB from 4 drives) can only reach 4x6 TB. | [ ] |
| C2 | SATA SSD, M.2 SATA and NVMe stop at 2 TB; 4 TB (mainstream price point now) has no row. 120/128 GB and 240/250 GB land in no bucket or the wrong one. | `CapacitiesGb = {256,512,1000,2000}` for all three | Cheapest $/TB SSD deals invisible. | [ ] |
| C3 | No DDR3 laptop (SO-DIMM) family. DDR3 desktop, DDR4/DDR5 laptop exist. | `RamTypes` has no `ddr3-sodimm` | Old laptops cannot be priced. Low demand. | [ ] |
| C4 | Monitors track only 24-25/27/32" x 1080p/1440p/4K. The 21.5-23" 1080p class (cheapest working panels) and 34" ultrawide have no row. | `MonitorTypeDef.Sizes`, `MonitorBandOf` (1.5" tolerance) | Cheapest monitors and the ultrawide gaming segment are invisible. | [ ] |
| C5 | No 120 mm AIO series (air, 240, 280, 360 only). | `CoolerTypes` | Compact-build coolers lost. | [ ] |
| C6 | Mini-ITX motherboards are rejected on eBay while ITX cases are tracked, so an ITX build can never be solved. | `EvaluateMobo`: `if (p.FormFactor is "MiniITX" or "EATX") return null;` | ITX cases are dead weight in the wizard. | [ ] |
| C7 | `PartKind.Accessory` eBay category ids `573` / `31` are guesses and the eBay accessory path is dormant (scan skips accessories). | `SpecsFor(PartSeries)` | Latent. | [ ] |
| C8 | Paste grid = 7 sizes x 6 tiers + 6 = 48 rows, most of which can never fill (1 g liquid metal, 60 g basic...). | `PasteGrams` x `PasteTiers` | List clutter; rows that always read "no data". | [ ] |
| C9 | Comment on `IsJunkCategory` claims "Computer Components & Parts\|Motherboards is junk", but `"computer components"` is in `GoodCategoryMarkers` and the leaf check accepts the first segment, so that path counts as good. | `IsJunkCategory` | Mis-filed RAM/drives pass the deep category check. | [ ] |

## Part filter (PartListingFilter.cs)

| # | Finding | Evidence | Impact | Status |
| --- | --- | --- | --- | --- |
| P1 | Any title containing the word "read" is flagged "seller asks to read the description", including "Read 3500MB/s" that the junk rule deliberately keeps. | `FinishEvaluation`: `Regex.IsMatch(title, @"\bread\b|\*read\*", O)` | Legit cheap NVMe/SSD listings never count toward the price point. | [ ] |
| P2 | `EvaluateAccessory` (eBay path) only knows Wi-Fi and 120/140 fans; any other accessory series (paste, zip ties, ...) accepts any title containing "fan". | `else { if (!Regex.IsMatch(title, @"\bfan\b", O)) return null; ... }` | Dormant today (eBay skips accessories); wrong the moment it is switched on. | [ ] |
| P3 | Charger series match a listing only within 5 W / 3% of the bucket; 45/60/75/95/100/135/200/240/300 W bricks (incl. every USB-C PD charger) belong to no series. | `EvaluateCharger` | Common chargers invisible; "finish this machine" points at the wrong brick. | [ ] |
| P4 | PSU series match only within 15 W / 3%; 700/800/900/1100/1300/1600 W name-brand units are dropped. | `EvaluatePsu` | Some real units lost; a 750 W bargain cannot serve a 650 W need in the list (wizard may upsize - check). | [ ] |
| P5 | "for Dell/HP/Lenovo" compatibility suffix is only excused for RAM; OEM SSD/HDD pulls with the same suffix stay flagged. | `FinishEvaluation` (`part.Series.Kind == PartKind.Ram && ...`) | Cheap OEM drive pulls never count. | [ ] |
| P6 | `JunkCategoryMarkers` contains bare `"fan"` and `"cpu"` substrings, so categories like "Fancy..." or anything containing them match. | `JunkCategoryMarkers` | Rare false rejects. | [ ] |
| P7 | Cooler evaluation rejects `untested|as-is|for parts|not working` but not "read" marker wording, cracked, bent fins, missing mounting hardware. | `EvaluateCooler` | Possible junk in cooler lists. | [ ] |
| P8 | Monitor evaluation rejects sizes outside 20-45" and returns null silently (no reject reason recorded), so the scan log cannot say why ultrawides/22" panels vanish. | `EvaluateMonitor` | Diagnosability. | [ ] |
| P9 | `AbsoluteBounds(PartKind.Accessory)` = $3-$300 for every accessory; a $250 "zip tie" listing passes sanity. | `AbsoluteBounds` | Weak scam gate for small parts. | [ ] |
| P10 | `PartFilterOptions.MinTotalUsd` = $4 flags but `AbsoluteBounds(Case)` min $10 etc. are inconsistent across kinds. | `FinishEvaluation` | Minor. | [ ] |
