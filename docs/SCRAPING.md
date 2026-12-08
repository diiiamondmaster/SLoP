# Local store scraping (v7.4)

SLoP can read Newegg and AliExpress locally and feed the listings into the same
series, price history, deals and wizard as the eBay scan. No cloud service, no
paid API key: the browser work happens on the machine running SLoP.

## What is scraped

| Source | Categories | Method |
| --- | --- | --- |
| Newegg | cases, monitors, motherboards, CPU coolers, case fans, Wi-Fi adapters | category pages through the local browser |
| AliExpress | motherboards, CPU coolers, Wi-Fi adapters, fans | official Affiliate API |

The Newegg adapter extracts the product title, URL, Newegg item number, current
price, shipping label ("Free Shipping" -> 0, "$ 5.99" -> 5.99, anything else ->
unknown), brand and the item-info block (CPU socket, chipset, M.2, form
factor...). The AliExpress adapter extracts title, sale price, product URL,
image, shop name and product id.

## Setup

### Newegg

1. Settings -> **Local store scraping** -> tick **Scrape Newegg**.
2. Leave **Browser executable** empty. The app ships its own Chromium build in
   `chromium/chrome-win/chrome.exe` and uses it automatically.
3. Click **Scrape now**.

The browser runs headful but off-screen with a persistent profile. That profile
keeps the Cloudflare clearance cookie: the first page may show the challenge,
the browser solves it, and every later category and run reuses the cookie. On
Linux with no X display the adapter starts a private Xvfb on `:99` when Xvfb is
installed. There is no Edge dependency and no first-run browser download.

The adapter still reports a block honestly if Cloudflare refuses the connection
repeatedly (for example a datacenter IP with a bad reputation). In that case the
status line says so instead of inventing listings.

### AliExpress

1. Create a free AliExpress affiliate account and an app in the AliExpress Open
   Platform.
2. Copy the **app key**, **app secret** and **tracking id** into Settings ->
   **Local store scraping**.
3. Tick **Scrape AliExpress** and click **Scrape now**.

The HTML site has a slider CAPTCHA on every datacenter request, so the adapter
uses the official Affiliate API. The request signature is the documented
HMAC-MD5 over the sorted parameters, wrapped with the app secret on both sides.

## What lands in the database

- `listing_snapshots.source` is `ebay` (default), `newegg` or `aliexpress`.
- The parts list shows the source as a badge on the second spec line.
- Local listings are NEW items. They run through the same `PartListingFilter`
  junk gates with `AllowNewCondition` enabled, then are appended to the same
  series. They never overwrite eBay rows.
- A price point is written per series from the three cheapest local listings
  with a known shipping cost. Unknown-shipping rows stay visible but do not
  anchor the stats.

## Limits and troubleshooting

- **Newegg blocked**: the log says "Newegg blocked page ... Cloudflare
  challenge". Retry later, use a home connection, or set a real browser path.
  Do not use a datacenter proxy expecting it to work for free.
- **AliExpress "credentials not set"**: the three fields are empty. The
  affiliate API is the only free structured route; the HTML site's slider
  cannot be solved unattended without a paid CAPTCHA service.
- **No shipping on AliExpress**: the affiliate API does not return shipping.
  Those listings are stored with unknown shipping and do not enter the clean
  price stats. A future shipping probe can fill it.
- **Browser missing**: set the full path to Chrome/Edge in Settings. On Linux
  dev boxes, point it at the Playwright Chromium binary.
- **Rate limits**: the timer runs every 12 hours. Newegg's Cloudflare and
  AliExpress's affiliate quota both dislike frequent hits.

## Architecture

- `Core/Scraping/ScrapedListing.cs` - the source-agnostic listing record.
- `Core/Scraping/NeweggScraper.cs` - Playwright browser + HtmlAgilityPack parser.
- `Core/Scraping/AliExpressClient.cs` - affiliate API client and signature.
- `Core/Scraping/SeriesMapper.cs` - maps a scraped listing to a tracked series.
- `Core/Scraping/LocalScrapeService.cs` - runs the targets, filters, records.
- `Views/PartsListPage` - the new **Wi-Fi & fans** page and source badges.

The adapter interface is deliberately small. Adding Amazon later means one
`ScrapeResult SearchAsync(...)` implementation plus a mapper; the recording,
filtering and UI plumbing are shared.
