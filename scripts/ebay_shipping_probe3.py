"""Shipping probe stage C (v3.2 research):
(a) does adding deliveryPostalCode (required with deliveryCountry) exclude the
    local-pickup-only listing? (b) what do estimatedAvailabilities/shippingOptions
    look like for shippable listings (free shipping + paid shipping)?
1 token + 1 search + 2 item calls. Keys via env vars only."""
import json
import sys
import os
import urllib.parse
import urllib.request
import urllib.error

APP_ID = os.environ.get("EBAY_APP_ID", "")
CERT_ID = os.environ.get("EBAY_CERT_ID", "")
if not APP_ID or not CERT_ID:
    sys.exit("Set EBAY_APP_ID and EBAY_CERT_ID environment variables first.")
BASE = "https://api.ebay.com"


def get_token():
    import base64
    basic = base64.b64encode(f"{APP_ID}:{CERT_ID}".encode()).decode()
    body = urllib.parse.urlencode(
        {"grant_type": "client_credentials",
         "scope": "https://api.ebay.com/oauth/api_scope"}).encode()
    req = urllib.request.Request(f"{BASE}/identity/v1/oauth2/token", data=body)
    req.add_header("Authorization", f"Basic {basic}")
    req.add_header("Content-Type", "application/x-www-form-urlencoded")
    with urllib.request.urlopen(req) as resp:
        return json.loads(resp.read())["access_token"]


def search(token, q, flt, category_ids, limit=50):
    url = f"{BASE}/buy/browse/v1/item_summary/search?q={urllib.parse.quote(q, safe='')}"
    url += f"&filter={urllib.parse.quote(flt, safe='')}"
    url += f"&category_ids={category_ids}"
    url += f"&sort=price&limit={limit}&offset=0"
    req = urllib.request.Request(url)
    req.add_header("Authorization", f"Bearer {token}")
    req.add_header("X-EBAY-C-MARKETPLACE-ID", "EBAY_US")
    req.add_header("X-EBAY-C-ENDUSERCTX", "contextualLocation=country=US,zip=10001")
    with urllib.request.urlopen(req) as resp:
        return json.loads(resp.read())


def get_item(token, item_id):
    url = f"{BASE}/buy/browse/v1/item/{urllib.parse.quote(item_id, safe='')}"
    req = urllib.request.Request(url)
    req.add_header("Authorization", f"Bearer {token}")
    req.add_header("X-EBAY-C-MARKETPLACE-ID", "EBAY_US")
    req.add_header("X-EBAY-C-ENDUSERCTX", "contextualLocation=country=US,zip=10001")
    with urllib.request.urlopen(req) as resp:
        return json.loads(resp.read())


BASE_FILTER = ("conditionIds:{3000|4000|5000|6000},buyingOptions:{FIXED_PRICE},"
               "price:[4],priceCurrency:USD")


def main():
    q = "Kingston 16GB PC4-2133P"
    token = get_token()

    # (a) deliveryPostalCode test
    flt = BASE_FILTER + ",deliveryCountry:US,deliveryPostalCode:10001"
    try:
        data = search(token, q, flt, 170083)
        items = data.get("itemSummaries", [])
        present = any("206744296463" in (i.get("itemId") or "") for i in items)
        print(f"(a) search WITH deliveryCountry:US,deliveryPostalCode:10001 -> "
              f"HTTP 200, total={data.get('total')}, pickup-only present: {present}")
        # Full raw summary of the pickup-only listing + one shippable one.
        for want in ("206744296463", "366830925936", "168793112283"):
            for it in items:
                if want in (it.get("itemId") or ""):
                    print(f"\n--- FULL SUMMARY {want} ---")
                    print(json.dumps(it, indent=1)[:2000])
                    break
            else:
                print(f"\n--- SUMMARY {want} not in results ---")
    except urllib.error.HTTPError as e:
        print(f"(a) HTTP {e.code}: {e.read().decode(errors='replace')[:300]}")

    # (b) single-item shapes
    for item_id in ("v1|366830925936|0", "v1|168793112283|0"):
        try:
            it = get_item(token, item_id)
            print(f"\n===== get_item {item_id} =====")
            print("title:", it.get("title", "")[:70])
            print("shippingOptions:", json.dumps(it.get("shippingOptions"), indent=1)[:800])
            print("estimatedAvailabilities:",
                  json.dumps(it.get("estimatedAvailabilities"), indent=1)[:800])
        except urllib.error.HTTPError as e:
            print(f"get_item {item_id} HTTP {e.code}: {e.read().decode(errors='replace')[:200]}")


if __name__ == "__main__":
    main()
