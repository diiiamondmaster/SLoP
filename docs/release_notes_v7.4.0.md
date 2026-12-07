# v7.4.0 - local store scraping (Newegg + AliExpress) and the RAM fix

Released 2026-12-08.

## The RAM bug is fixed

The build wizard's half-capacity RAM fallback tried DDR3, DDR4 and DDR5 in a
fixed order regardless of the CPU. That is how an X99 Xeon (DDR4) could end up
with a DDR3 Reg ECC kit in the build. The fallback now only tries the CPU's
allowed memory families, and a regression test locks it in.

## Local store scraping

New settings card: **Settings -> Local store scraping (Newegg / AliExpress)**.

### Newegg (cases, monitors, motherboards, CPU coolers, case fans, Wi-Fi adapters)

- Reads Newegg category pages with the local browser (the installed Edge on
  Windows, or an explicit Chrome/Edge path). Newegg blocks plain HTTP with
  Cloudflare; a real browser on a residential connection is the free/local way
  through.
- Extracts title, product URL, Newegg item number, current price, shipping
  ("Free Shipping" -> 0, "$ 5.99" -> 5.99, anything else -> unknown), brand,
  and the item-info block (CPU socket, chipset, M.2, form factor, ...).
- Retries each page with a fresh browser context and reports a blocked page
  instead of parsing the challenge as a result.
- Maps each listing with the same parsers the eBay pipeline uses: case form
  factor/side panel, monitor size/resolution/refresh, motherboard socket,
  cooler class/size, Wi-Fi USB vs PCIe, 120mm vs 140mm fan.

### AliExpress (motherboards, CPU coolers, Wi-Fi adapters, fans)

- Uses the official **AliExpress Affiliate API**
  (`aliexpress.affiliate.product.query`). The HTML site greets every
  datacenter request with a slider CAPTCHA; the affiliate API is the free,
  structured route. It needs a free AliExpress affiliate account and the app
  key, app secret and tracking id - one-time setup, no per-scan action.
- The request uses the documented HMAC-MD5 signature (sorted parameters,
  secret on both sides, upper-case hex).

### Integration

- New `source` column on `listing_snapshots` (default `ebay`). Local rows carry
  `newegg` / `aliexpress`, and the parts list shows a **NEWEGG** /
  **ALIEXPRESS** badge on the second spec line.
- New **Wi-Fi & fans** navigation entry with four series: USB Wi-Fi adapter,
  PCIe Wi-Fi adapter, 120mm case fan, 140mm case fan. The list page filters by
  series and uses the same price/backup columns as the other parts.
- Local listings are NEW items, so the local scrape runs the same
  `PartListingFilter` junk gates with `AllowNewCondition` on. They never
  overwrite eBay rows; they are appended to the same series price history with
  their source badge.
- A **Scrape now** button and a 12-hour timer (armed when either source is
  enabled) so the stores refresh without manual clicks.

## Honest limits

- **Newegg** is behind Cloudflare. From a datacenter IP the category page often
  returns the challenge; the adapter retries and reports the block. On a home
  connection with Edge it normally loads. There is no free, reliable way to
  guarantee a Cloudflare pass from a datacenter IP without a paid proxy or
  CAPTCHA service.
- **AliExpress** cannot be scraped unattended from HTML: the slider CAPTCHA is
  mandatory. The affiliate API is the free path; without credentials the
  adapter reports "credentials not set" rather than pretending to work.
- Neither source exposes shipping as reliably as eBay's item endpoint. Newegg
  category cards carry a shipping label; AliExpress affiliate results do not
  include shipping, so those rows are stored with unknown shipping and stay
  out of the clean price statistics until a shipping probe is added.

## Tests

1,959 tests pass (was 1,952): Newegg category parsing (real saved cards),
price/shipping parsing, series mapping for every requested category, the
accessory filter, the AliExpress signature, and a full local-scrape-to-database
recording test with a source badge.
