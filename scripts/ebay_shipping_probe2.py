"""Shipping probe stage B (v3.2 research): does filter=deliveryCountry:US exclude
local-pickup-only listings from item_summary/search, and what does the summary
shippingOptions look like for (a) local-pickup-only items and (b) shippable ones?
1 token + 2 searches. Keys via env vars only."""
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
    try:
        with urllib.request.urlopen(req) as resp:
            return 200, json.loads(resp.read())
    except urllib.error.HTTPError as e:
        body = e.read().decode(errors="replace")
        try:
            errs = json.loads(body).get("errors", [])
            msgs = "; ".join(f"[{x.get('errorId')}] {x.get('message')}" for x in errs)
        except Exception:
            msgs = body[:200]
        return e.code, msgs


BASE_FILTER = ("conditionIds:{3000|4000|5000|6000},buyingOptions:{FIXED_PRICE},"
               "price:[4],priceCurrency:USD")
DELIVERY = "deliveryCountry:US"


def summarize(tag, code, data):
    print(f"\n===== {tag} (HTTP {code}) =====")
    if code != 200:
        print(str(data)[:300])
        return
    items = data.get("itemSummaries", [])
    print(f"total={data.get('total', '?')}  returned={len(items)}")
    for it in items[:12]:
        ship = it.get("shippingOptions")
        avail = it.get("estimatedAvailabilities")
        print(f"- {it['itemId']} | {it.get('title', '')[:60]}")
        if ship is not None:
            print(f"    shippingOptions: {json.dumps(ship)[:220]}")
        else:
            print("    shippingOptions: <absent>")
        if avail is not None:
            print(f"    estAvail: {json.dumps(avail)[:180]}")
        else:
            print("    estimatedAvailabilities: <absent>")
    return items


def main():
    q = "Kingston 16GB PC4-2133P"
    token = get_token()
    code, data = search(token, q, BASE_FILTER, 170083)
    items_before = summarize(f"WITHOUT delivery filter | q={q!r}", code, data)
    found_before = any("206744296463" in (i.get("itemId") or "") for i in (items_before or []))
    print(f"\n>>> owner-reported local-pickup listing present WITHOUT filter: {found_before}")

    code2, data2 = search(token, q, BASE_FILTER + "," + DELIVERY, 170083)
    items_after = summarize(f"WITH deliveryCountry:US | q={q!r}", code2, data2)
    found_after = any("206744296463" in (i.get("itemId") or "") for i in (items_after or []))
    print(f"\n>>> owner-reported local-pickup listing present WITH filter: {found_after}")


if __name__ == "__main__":
    main()
