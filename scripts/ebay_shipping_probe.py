"""Shipping probe (v3.2 research): ground truth for local-pickup-only listings.

Stage A (this script, part 1): fetch the owner-reported local-pickup-only listing
(https://www.ebay.com/itm/206744296463) via the single-item endpoint and dump the
raw shippingOptions / pickup fields. 1 token + 1 item call.
Usage: EBAY_APP_ID=... EBAY_CERT_ID=... python3 ebay_shipping_probe.py <itemId>...
"""
import json
import sys
import os
import urllib.request
import urllib.error
import urllib.parse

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


def get_item(token, item_id):
    url = f"{BASE}/buy/browse/v1/item/{urllib.parse.quote(item_id, safe='')}"
    req = urllib.request.Request(url)
    req.add_header("Authorization", f"Bearer {token}")
    req.add_header("X-EBAY-C-MARKETPLACE-ID", "EBAY_US")
    req.add_header("X-EBAY-C-ENDUSERCTX", "contextualLocation=country=US,zip=10001")
    try:
        with urllib.request.urlopen(req) as resp:
            return json.loads(resp.read())
    except urllib.error.HTTPError as e:
        return {"httpError": e.code, "body": e.read().decode(errors="replace")[:400]}


def main():
    item_ids = sys.argv[1:] or ["206744296463"]
    token = get_token()
    print(f"token: acquired (1 call)")
    for item_id in item_ids:
        data = get_item(token, item_id)
        print(f"\n===== item {item_id} =====")
        if "httpError" in data:
            print(json.dumps(data, indent=1)[:500])
            continue
        # Shipping-relevant fields only (keep the dump small).
        for key in ("itemId", "title", "condition", "conditionId", "itemWebUrl"):
            if key in data:
                print(f"{key}: {data[key]}")
        for key in ("shippingOptions", "shipToLocations", "pickupAtLocationAvailable",
                    "pickupOptions", "deliveryOptions", "returnTerms",
                    "itemLocation", "estimatedAvailabilities"):
            if key in data:
                print(f"--- {key}:")
                print(json.dumps(data[key], indent=1)[:1400])
        keys = sorted(data.keys())
        print(f"\nTOP-LEVEL KEYS: {', '.join(keys)}")


if __name__ == "__main__":
    main()
