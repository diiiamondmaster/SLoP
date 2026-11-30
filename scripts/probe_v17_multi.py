#!/usr/bin/env python3
"""Probe 3: multi-variation items - getItem keys + get_items_by_item_group expansion."""
import base64
import json
import urllib.parse
import urllib.request

import os
APP_ID = os.environ.get("EBAY_APP_ID", "")
CERT_ID = os.environ.get("EBAY_CERT_ID", "")
BASE = "https://api.ebay.com"
TOKEN = None


def get_token():
    global TOKEN
    req = urllib.request.Request(
        BASE + "/identity/v1/oauth2/token",
        data=urllib.parse.urlencode({"grant_type": "client_credentials",
                                     "scope": "https://api.ebay.com/oauth/api_scope"}).encode(),
        headers={"Content-Type": "application/x-www-form-urlencoded",
                 "Authorization": "Basic " + base64.b64encode(f"{APP_ID}:{CERT_ID}".encode()).decode()},
        method="POST")
    with urllib.request.urlopen(req) as r:
        TOKEN = json.load(r)["access_token"]


def api(path, extra_headers=None):
    req = urllib.request.Request(BASE + path,
                                 headers={"Authorization": "Bearer " + TOKEN,
                                          "X-EBAY-C-MARKETPLACE-ID": "EBAY_US",
                                          **(extra_headers or {})})
    with urllib.request.urlopen(req) as r:
        return json.load(r)


def search(q, price_floor=0, limit=100, offset=0):
    filters = ["conditionIds:{3000|4000|5000|6000}", "buyingOptions:{FIXED_PRICE}"]
    if price_floor > 0:
        filters.append(f"price:[{price_floor}]")
        filters.append("priceCurrency:USD")
    url = (f"/buy/browse/v1/item_summary/search?q={urllib.parse.quote(q)}"
           f"&filter={urllib.parse.quote(','.join(filters))}"
           f"&sort=price&limit={limit}&offset={offset}")
    return api(url, {"X-EBAY-C-ENDUSERCTX": "contextualLocation=country=US,zip=10001"})


def main():
    get_token()

    # find candidate multi-variation titles: multiple capacities or "choose"
    cands = []
    for q in ("M.2 NVMe SSD 128GB 256GB", "DDR4 16GB 32GB", "hard drive 500GB 1TB 2TB"):
        try:
            res = search(q, 0, 40)
        except Exception as e:
            print("search fail", q, e)
            continue
        for i in res.get("itemSummaries", []):
            t = i["title"]
            if t in [c[1] for c in cands]:
                continue
            cands.append((i["itemId"], t, i.get("price", {}).get("value")))
    print(f"candidates: {len(cands)}")

    for item_id, title, price in cands[:6]:
        print("\n" + "=" * 80)
        print(f"ITEM {title[:80]}  ${price}")
        det = api("/buy/browse/v1/item/" + urllib.parse.quote(item_id),
                  {"X-EBAY-C-ENDUSERCTX": "contextualLocation=country=US,zip=10001"})
        keys = sorted(det.keys())
        print("getItem keys:", [k for k in keys if "var" in k.lower() or "group" in k.lower() or "option" in k.lower()] or keys[:40])
        # full response saved
        with open("/tmp/item_" + item_id.split("|")[1] + ".json", "w") as f:
            json.dump(det, f, indent=1)
        # try group expansion with the item's own id (multi-variation roots end in |0)
        try:
            grp = api("/buy/browse/v1/item/get_items_by_item_group?item_group_ids="
                      + urllib.parse.quote(item_id),
                      {"X-EBAY-C-ENDUSERCTX": "contextualLocation=country=US,zip=10001"})
            gi = grp.get("items", [])
            print(f"  group expand -> {len(gi)} items")
            for v in gi[:10]:
                asp = {a.get("name"): a.get("value") for a in v.get("localizedAspects", [])}
                print("   ", json.dumps({
                    "id": v.get("itemId", ""), "price": v.get("price", {}).get("value"),
                    "ship": [o.get("shippingCost", {}).get("value") for o in v.get("shippingOptions", [])],
                    "cap-aspect": {k: vv for k, vv in asp.items() if k in ("Capacity", "Storage Capacity")},
                    "all-aspects-named": list(asp.keys())[:10]}, ensure_ascii=False)[:340])
        except urllib.error.HTTPError as e:
            print("  group expand failed:", e.code, e.read()[:200])


if __name__ == "__main__":
    main()
