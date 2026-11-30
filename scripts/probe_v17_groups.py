#!/usr/bin/env python3
"""Probe 2: find multi-variation listings and inspect raw response keys."""
import base64
import json
import sys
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
    # 1. Raw keys of one summary
    res = search("DDR5 32GB", 5)
    items = res.get("itemSummaries", [])
    if items:
        print("summary keys:", sorted(items[0].keys()))
        # any key containing 'group'?
        print("group-ish keys:", [k for k in items[0] if "group" in k.lower()])

    # 2. Hunt for variation listings across several queries
    for q in ("DDR5 32GB kit", "32GB DDR4 kit", "1TB NVMe SSD", "512GB NVMe Gen4",
              "Corsair Vengeance DDR5", "Samsung 980 Pro"):
        res = search(q, 0, 60)
        items = res.get("itemSummaries", [])
        multi = [i for i in items if (i.get("primaryItemGroup") or {}).get("itemGroupId")]
        slashy = [i for i in items if "/" in i["title"] and any(
            w in i["title"] for w in ("GB", "TB"))]
        print(f"\n=== {q!r}: {len(items)} items, {len(multi)} with primaryItemGroup, "
              f"{len(slashy)} slash-capacity titles")
        for i in multi[:4]:
            pig = i["primaryItemGroup"]
            print(f"  GROUP {pig.get('itemGroupType')} {pig.get('itemGroupId')} | "
                  f"{i['title'][:70]} | ${i.get('price', {}).get('value')}")
        for i in slashy[:5]:
            print(f"  slash: {i['title'][:85]}")
        # try expanding the first real group found
        if multi:
            gid = multi[0]["primaryItemGroup"]["itemGroupId"]
            try:
                grp = api("/buy/browse/v1/item/get_items_by_item_group?item_group_ids="
                          + urllib.parse.quote(gid))
                gi = grp.get("items", [])
                print(f"  -> get_items_by_item_group({gid[:24]}...): {len(gi)} variant items")
                for v in gi[:8]:
                    print("    ", json.dumps({
                        "id": v.get("itemId", "")[:22], "price": v.get("price", {}).get("value"),
                        "ship": [o.get("shippingCost", {}).get("value") for o in v.get("shippingOptions", [])],
                        "aspects": {a.get("name"): a.get("value") for a in v.get("localizedAspects", [])[:10]},
                        "url": v.get("itemWebUrl", "")[:40]}, ensure_ascii=False))
            except Exception as e:
                print("  -> group expand failed:", e)


if __name__ == "__main__":
    main()
