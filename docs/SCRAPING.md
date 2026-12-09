# Local store scraping (v7.8)

SLoP reads **Newegg** and **AliExpress** with its own built-in browser and feeds
the listings into the same series, price history, deals and build wizard as the
eBay scan. There is no paid API and no key of any kind.

## Lowest price first

Newegg searches use `Order=1` (the site's Lowest Price sort) and AliExpress uses
`SortType=price_asc`, so the cheapest listings are on the first page. The final
order is still decided locally: every listing is ranked by **item price +
shipping**, packs are compared per piece, and unknown shipping is sorted after
every listing with a known total. Broad searches read two pages so a cheap
listing beyond the first page is not missed.

## Where the scraped products appear

The parts page **Small parts & accessories** lists every accessory series, with
its family in the category picker: Wi-Fi, fans, thermal paste, zip ties, cable
extensions, RAM heatsinks and ARGB controllers. Store listings also appear in the
normal series lists, the price-history charts and the build wizard, marked with a
`NEWEGG` / `ALIEXPRESS` source badge.

## What is scraped, and from where

| Series | Newegg | AliExpress |
| --- | --- | --- |
| Cases (ATX / mATX, window / solid side panel) | yes | - |
| Monitors | yes | - |
| Motherboards | yes | yes |
| CPU coolers (air, 240 / 280 / 360 AIO) | yes | yes |
| Case fans 120 mm and 140 mm, ARGB and non-ARGB | - | yes |
| Wi-Fi adapters (USB dongle, PCIe card) | - | yes |
| ARGB controllers with a remote | - | yes |
| Thermal paste by grams x W/mK tier | one search per grams bucket + liquid metal | yes |
| Zip ties, PSU cable extensions (ARGB and plain), RAM heatsinks (ARGB and plain) | - | yes |

Fans and Wi-Fi adapters moved off Newegg in v7.5: the owner asked for them from
AliExpress only.

## Schedule

The web stores run on their **own time-based schedule**, separate from the eBay
scan. eBay is paced by a daily API quota; the browser has no quota, so the
stores are re-read on a plain timer: **every 15, 30 (default), 60, 120, 240 or
720 minutes**. The choice is in **Settings -> Web store scraping** and on the
Scan page card ("Web stores"), which also shows the state, the next pass and the
result of the last pass. The first pass starts three minutes after launch;
"Scrape web stores now" runs one immediately.

A pass reads every enabled store, stores one set of rows and one price point
per series, and skips a series that already has a point from the last six
hours, so frequent passes add detail without repeating work.

The position in the plan is kept in `web_scrape_state.json`. A pass that is cut
short (the app closed, a security check) continues with the searches that did
not run instead of repeating the first few. A security check that does not
clear holds **that search** over to the end of the pass and then the next pass;
a CAPTCHA or an outright refusal rests the store for 30 minutes (two hours for a
refusal). The saved position stays on the search that was stopped.

## The scraper window and the preview

The browser runs headful but **off-screen and without a taskbar button**. What
it is reading is shown instead:

- a small live **preview on the Scan page** (updated about once a second while
  a pass runs), and
- an optional **floating preview window** ("Pop out preview") that stays next to
  the main window and has no taskbar button. It opens by itself when a pass
  starts; closing it switches the automatic pop-out off, and "Pop out preview"
  brings it back.

Cloudflare's turnstile checkbox is clicked automatically inside its iframe. A
check that needs a person puts the real browser window on screen and waits for
the owner; the same search continues once the content shows.

In **Settings -> Web store scraping** you can also set a different **browser
executable** (leave it empty to use the Chromium build bundled in the app's
`chromium` folder).

## Shipping to your zip code

Set your **zip code** in Settings (the same field the eBay scan uses). For
Newegg, the scraper sets the store's ship-to location to that zip code once per
pass and reads the shipping line shown for it, so the stored shipping cost is
the one for your region. Each stored row keeps the zip code it was quoted for
(`ship_zip`), which is the ground work for region-based shipping lists.

A listing whose shipping cannot be read is stored with an **unknown** shipping
cost: it is flagged "shipping cost unknown", shown with "?ship", sorted after
listings with a known total, and never used as a series' best price, a price
point or a build-wizard pick. AliExpress cards quote free shipping or a
price for the United States; the product pages that would give a zip-level
quote sit behind a CAPTCHA and are not read.

## How listings are sorted into series

A search fixes the product family; the mapper only has to prove that a listing
is that product and name its variant:

- **Cases**: the product specification decides the side panel (window / solid)
  and the largest motherboard that fits, so the no-window series
  (`case-atx-solid`, `case-matx-solid`) receive real listings.
- **Fans, cable extensions, RAM heatsinks**: ARGB and non-ARGB are separate
  series and separate searches. A fan that says only "RGB" is a 12 V lamp ring
  and is filed as non-ARGB.
- **Thermal paste**: by syringe size in grams (the main metric) x thermal
  conductivity tier in W/mK (the second dimension). Sizes: 1 g, 2 g, 4 g, 8 g,
  15 g, 30 g, 60 g and up, plus a "size not stated" row. Tiers: under 3 W/mK
  (covers ~2 W/mK silicone), 3-8, 8-12, 12-30, liquid metal (30 and up), and
  unrated. A title naming several sizes ("1/4/8/15/30g") is a pick-list: it
  lands in the smallest size's row (the shown price is that variant) and is
  flagged "multi-size listing".
- **Wi-Fi**: USB dongles and PCIe cards are separate series; laptop modules
  (M.2, Mini PCI-E) are rejected.
- **ARGB controllers**: addressable-RGB hubs that come with a hand-held remote.

AliExpress cards often show a first-order "New shoppers" price. SLoP records the
regular price (shown price plus the new-shopper saving) and keeps the
promotional figure and the crossed-out list price as details.

In the parts list, open a series' **listings drawer**: store listings are
ordered cheapest first by price + shipping and show the source, the shipping,
the pack size and the scraped details (fans included, side panel, board fit,
fan size, lighting, conductivity, Wi-Fi standard and speed, and so on).

## Troubleshooting

- **Newegg blocked**: the log says the page was blocked (Cloudflare). The pass
  stops for that store and reports it; nothing is invented. Retry later or from
  a residential connection.
- **AliExpress blocked**: a CAPTCHA page ends the AliExpress pass for that run.
- **No listings for a series**: nothing on the store passed the checks. The Scan
  page's last-pass line shows how many listings were mapped and rejected.

## Architecture

- `Core/Scraping/ScrapeBrowser.cs` - the shared off-screen Chromium, the tab
  pool, the preview frames and the AliExpress region cookie.
- `Core/Scraping/NeweggScraper.cs` - Newegg category pages, product
  specifications and ship-to zip handling.
- `Core/Scraping/AliExpressScraper.cs` - AliExpress search pages.
- `Core/Scraping/SeriesMapper.cs` - category-driven mapping onto tracked series.
- `Core/Scraping/LocalScrapeService.cs` - one store pass: searches, detail
  fetch, shipping, ranking, database rows and price points. Store price points
  and snapshots are read by the parts lists, the history charts and the build
  wizard through the all-source queries (`LatestPoints(null)`,
  `PointsAtOrBefore(..., null)`).
- `Core/Scraping/LocalScrapeScheduler.cs` - the time-based schedule.
- `Core/Scraping/ScrapedListing.cs` - the source-agnostic listing record.
