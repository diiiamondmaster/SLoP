# v7.4.3 - a real self-contained Newegg scraper, and the llama-server leak

Released 2026-12-08.

v7.4.2/v7.4.3 also kill orphaned llama-server processes from earlier builds on startup.

## The llama-server process leak

Five copies of llama-server could be left running because startup, a Settings
save and the background reviewer all called `StartConfiguredAsync` at the same
time. Each caller passed the `IsReady` check before any of them had started a
server, then each started its own process. `AiEngine` now serializes startup
with a semaphore and re-checks readiness inside it, so exactly one text server
and one vision server can ever run.

## The Newegg scraper now actually works from a normal install

v7.4 depended on Edge being installed and still hit Cloudflare. v7.4.1 bundles
its own Chromium and uses a **persistent, headful, off-screen browser profile**:

- the Chromium build ships in the app folder (`chromium/chrome-win/chrome.exe`),
  so there is no Edge dependency and no first-run browser download;
- the browser runs headful but off-screen (`--window-position=-32000,-32000`),
  with the automation flags removed and `navigator.webdriver` hidden;
- one persistent profile under the app data folder keeps the Cloudflare
  clearance cookie. The first page may show the challenge; the browser solves
  it, and every later category and every later run reuses the cookie;
- on Linux with no X display the adapter starts a private Xvfb on `:99` when
  Xvfb is installed, so the same headful path works there too;
- the adapter retries a blocked page with a reload and a fresh navigation, and
  reports a block instead of parsing the challenge as a result.

Live verification from this sandbox: all six Newegg categories loaded and
parsed - cases 12, monitors 36, motherboards 12, CPU coolers 12, case fans 36,
Wi-Fi adapters 36 - with no user action and no Edge.

## The adapter seam for future stores

`ISiteAdapter` is the new extension point: one `SearchAsync(target)` per store.
Newegg and AliExpress are registered adapters; the scrape service handles
scheduling, series mapping, filtering and recording. Adding Amazon or another
store later is one adapter plus a target list, not a rewrite.

## Fixes

- Case titles that mention "fans" no longer get mapped as case fans; a case fan
  must be the product (case fan / fan hub / fan pack), not an included part.
- Motherboards with Wi-Fi in the title map to the board, not to a Wi-Fi adapter.
- The local scrape disposes its browser after the run instead of leaving it
  alive.
- The AliExpress affiliate path stays as an optional source; it is not required
  for Newegg.

## Tests

1,959 tests pass. The Newegg parser and series mapper are covered by saved real
category cards and by mapping tests for every requested category.

## v7.4.4 - crash fix and integration audit

- Fixed the crash when opening **Wi-Fi & fans**: the page is both the list and
  the chart control, so the List/Chart segment toggle set both buttons checked
  and its handlers recursed through `ShowView`/`UpdateViewToggle`. The toggle is
  now hidden for categories without a separate chart page, and the toggle update
  is re-entrancy guarded.
- The four accessory series are **local-store only** now. They were briefly
  included in the eBay non-drive target list, which would have spent eBay quota
  on Newegg category ids. They are excluded from the eBay scan, the scheduler and
  the priority planner.
- Newegg cards marked **OUT OF STOCK / SOLD OUT** are skipped; **Open Box** and
  **Refurbished** titles are stored with the matching condition instead of "New".
- If the persistent Chromium profile is locked by a crashed earlier run, the
  scraper clears it once and retries before reporting a block.
- The local scraper is disposed on application shutdown so its browser cannot
  outlive the app.
- 1,961 tests pass, including a regression test for the accessory catalog and
  the Newegg stock/condition parser.
