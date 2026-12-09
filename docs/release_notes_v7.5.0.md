# v7.5.0 - web stores on their own clock, live scraper preview, manual AliExpress scraping

Released 2026-12-08.

## The web stores run on their own schedule

Newegg and AliExpress are read by the app's own browser, not through a
quota-limited API, so they no longer share the eBay timer. They now run on a
**time-based schedule of their own**: every 15 minutes to 12 hours (30 minutes
by default), set in **Settings -> Web store scraping** or with the toggle on the
Scan page's "Web stores" card. The card shows the state, the next pass and the
last pass ("1,204 listings, 812 mapped, 392 rejected, 61 series updated in 6m
12s"), and "Scrape web stores now" starts one immediately. A series that already
has a fresh price point from the last six hours is skipped, so frequent passes
add detail without repeating work.

## The browser is off the taskbar, with a live preview

The scraper's browser window no longer appears on the taskbar. It runs
off-screen, and the page it is reading is shown instead:

- a small live **preview on the Scan page**, refreshed about once a second while
  a pass runs;
- a **floating preview window** ("Pop out preview") that stays next to the main
  window and has no taskbar button. It opens by itself when a pass starts;
  closing it turns the automatic pop-out off.

## Cases are split correctly

The side panel and the board size of a case now come from its **product
specification**, not from the title. Most store titles never say "tempered
glass", which is why the earlier release filed almost every case into the window
series and left the no-window series empty. The no-window series
(`case-atx-solid`, `case-matx-solid`) now receive real listings.

## More detail on store listings

Every store listing now records shipping, fans included, side panel, board fit,
fan size, lighting, pack size, paste grams and W/mK tier, Wi-Fi standard and speed.
The listings drawer shows them, and its order is **cheapest first by price +
shipping**; listings whose shipping is unknown are marked "?ship" and sorted
after the ones with a known total.

## Shipping to your zip code

Newegg shipping is quoted for the **zip code in Settings**: the scraper sets the
store's ship-to location to it once per pass and reads the shipping line shown
for that location. Each stored row keeps the zip code it was quoted for, which is
the ground work for region-based shipping lists. A listing with no readable
shipping is stored as unknown and is never used as a series' best price.

## AliExpress is scraped directly

The affiliate API keys are gone. AliExpress is read through the same built-in
browser (its search result pages) and now supplies:

- **fans** (120 mm and 140 mm) - moved here from Newegg, as asked;
- **Wi-Fi adapters** (USB and PCIe) - moved here from Newegg;
- **thermal paste**, sorted by **syringe size in grams** (the main metric:
  1 g, 2 g, 4 g, 8 g, 15 g, 30 g, 60 g and up, plus a size-not-stated row)
  and by **W/mK tier** as the second dimension: under 3 (covers ~2 W/mK
  silicone), 3-8, 8-12, 12-30, liquid metal, unrated. Every size x tier row
  is its own filterable series with its own search, so both metrics can be
  filtered and directly searched. A title naming several sizes
  ("1/4/8/15/30g") is a pick-list: it lands in the smallest size's row (the
  shown price is that variant) and is flagged;
- **zip ties**, **PSU cable extensions**, **RAM heatsinks**;
- **ARGB controllers with a remote**;
- CPU coolers and motherboards, as before.

Wherever a product comes in ARGB and non-ARGB versions (fans, cable extensions,
RAM heatsinks) there are **separate ARGB and non-ARGB series and separate
searches**. A fan that says only "RGB" is a 12 V lamp ring and is filed as
non-ARGB.

AliExpress cards often show a first-order "New shoppers" price. SLoP records the
regular price (shown price plus the new-shopper saving) and keeps the
promotional price as a detail.

## Known limits

- Newegg's product pages and its ship-to picker could not be reached from the
  build machine this release was made on, so that part of the scraper is written
  defensively (several page layouts are recognised, and a page it cannot read is
  reported rather than guessed). If a case shows "board size not stated", its
  specification was not readable.
- AliExpress product pages sit behind a CAPTCHA; only search result pages are
  read. Shipping on AliExpress is the free-shipping or United States price
  shown on the card, not a zip-level quote.
- "m/mk" was read as thermal conductivity in W/mK (confirmed by the owner).
  Paste is now also split by syringe size in grams, the main metric.

## Install

Download `SLoP-v7.5.0-win-x64.zip`, extract it and run `SLoP.exe`. The package
includes the Chromium build the scraper uses; nothing else needs to be installed.
