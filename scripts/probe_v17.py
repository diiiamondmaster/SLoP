#!/usr/bin/env python3
"""Live eBay Browse API probe for v1.7 planning.

Answers, with real data:
  1. Multi-variation listings: does search expose itemGroupType/itemGroupId,
     and does get_items_by_item_group return per-variant prices?
  2. Shipping coverage: how many search results lack shippingOptions.shippingCost?
  3. Laptop GPUs in "RTX 3080 Ti" style searches: what titles/categories appear?
  4. French Canadian listings: condition strings, category paths.
  5. RAM: SO-DIMM contamination in desktop queries, kit phrasings.
  6. HDD rpm tokens, PSU / CPU / motherboard query shapes.

Usage: python3 probe_v17.py <mode> [args]
"""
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


def search(q, price_floor=0, limit=100, offset=0, enduser=True):
    filters = ["conditionIds:{3000|4000|5000|6000}", "buyingOptions:{FIXED_PRICE}"]
    if price_floor > 0:
        filters.append(f"price:[{price_floor}]")
        filters.append("priceCurrency:USD")
    url = (f"/buy/browse/v1/item_summary/search?q={urllib.parse.quote(q)}"
           f"&filter={urllib.parse.quote(','.join(filters))}"
           f"&sort=price&limit={limit}&offset={offset}")
    hdr = {"X-EBAY-C-ENDUSERCTX": "contextualLocation=country=US,zip=10001"} if enduser else {}
    return api(url, hdr)


def brief(it):
    keep = {}
    for k in ("itemId", "title", "condition", "conditionId", "itemGroupType",
              "primaryItemGroup", "itemEndDate", "shippingOptions", "categories",
              "itemLocation", "price", "seller", "buyingOptions"):
        if k in it:
            v = it[k]
            if k == "categories":
                v = [c.get("categoryName") for c in v]
            if k == "shippingOptions" and v:
                v = [{"cost": o.get("shippingCost", {}).get("value") if isinstance(o.get("shippingCost"), dict) else None,
                      "type": o.get("shippingCostType")} for o in v]
            if k == "itemLocation":
                v = {kk: v.get(kk) for kk in ("country", "postalCode")}
            if k == "seller":
                v = {kk: v.get(kk) for kk in ("username", "feedbackScore", "feedbackPercentage")}
            if k == "primaryItemGroup":
                v = {kk: v.get(kk) for kk in ("itemGroupId", "itemGroupType")}
            keep[k] = v
    return keep


def main():
    get_token()
    mode = sys.argv[1] if len(sys.argv) > 1 else "all"

    if mode in ("all", "laptop"):
        print("=" * 30, "LAPTOP GPU PROBE: 'RTX 3080 Ti'", "=" * 30)
        res = search("RTX 3080 Ti", 100)
        items = res.get("itemSummaries", [])
        print(f"total: {res.get('total')}, returned {len(items)}")
        laptops = [i for i in items if any(w in i["title"].lower() for w in
                   ("laptop", "notebook", "mobile", "alienware", "rog", "razer", "blade", "omen", "legion",
                    "predator", "helios", "zephyrus", "katana", "nitro", "clevo", "ge76", "gs66", "gp66",
                    "strix scar", "g15", "g16", "x15", "x17", "m15", "m17", "scar 15"))]
        print(f"laptop-ish titles: {len(laptops)}")
        for i in laptops[:12]:
            b = brief(i)
            print(json.dumps({"t": b["title"][:90], "cond": b.get("condition"),
                              "cat": b.get("categories"), "loc": b.get("itemLocation")}, ensure_ascii=False))
        # Which would the current GPU filter reject? dump all titles for corpus use
        with open("/tmp/3080ti_titles.json", "w") as f:
            json.dump([{"t": i["title"], "cat": [c.get("categoryName") for c in i.get("categories", [])],
                       "cond": i.get("condition"), "condId": i.get("conditionId"),
                       "price": i.get("price", {}).get("value")} for i in items], f, indent=1)
        print("full corpus -> /tmp/3080ti_titles.json")

    if mode in ("all", "ship"):
        print("=" * 30, "SHIPPING COVERAGE", "=" * 30)
        for q in ("RTX 3070", "DDR4 32GB", "2TB hard drive"):
            res = search(q, 20)
            items = res.get("itemSummaries", [])
            have = sum(1 for i in items if any(
                isinstance(o.get("shippingCost"), dict) and o["shippingCost"].get("value") is not None
                for o in i.get("shippingOptions", [])))
            n = len(items)
            print(f"{q!r}: {have}/{n} with shippingCost in search response")
            # check getItem for the ones lacking it
            lacking = [i for i in items if not any(
                isinstance(o.get("shippingCost"), dict) and o["shippingCost"].get("value") is not None
                for o in i.get("shippingOptions", []))]
            fixed = 0
            for i in lacking[:6]:
                det = api("/buy/browse/v1/item/" + urllib.parse.quote(i["itemId"]))
                so = det.get("shippingOptions", [])
                got = any(isinstance(o.get("shippingCost"), dict) and o["shippingCost"].get("value") is not None
                          for o in so)
                fixed += got
                print(f"  no-ship in search: {i['title'][:60]!r} -> getItem shipping: {got} "
                      f"({[o.get('shippingCost') for o in so]})")
            print(f"  of {len(lacking)} lacking, {fixed} recovered via getItem (sampled 6)")

    if mode in ("all", "var"):
        print("=" * 30, "VARIATION LISTINGS (RAM)", "=" * 30)
        res = search("DDR4 16GB", 10)
        items = res.get("itemSummaries", [])
        seen_group = None
        for i in items:
            pig = i.get("primaryItemGroup") or {}
            print(f"group={pig.get('itemGroupType')} id={pig.get('itemGroupId')} | {i['title'][:70]}")
            if pig.get("itemGroupType") and seen_group is None:
                seen_group = pig.get("itemGroupId")
        if seen_group:
            print("--- get_items_by_item_group ---")
            grp = api("/buy/browse/v1/item/get_items_by_item_group?item_group_ids="
                      + urllib.parse.quote(seen_group))
            for it in grp.get("items", [])[:20]:
                print(json.dumps({"id": it.get("itemId"), "title": it.get("title", "")[:60],
                                  "price": it.get("price", {}).get("value"),
                                  "ship": [o.get("shippingCost", {}).get("value") for o in it.get("shippingOptions", [])],
                                  "aspects": {a.get("name"): a.get("value") for a in it.get("localizedAspects", [])[:8]}},
                                 ensure_ascii=False))

    if mode in ("all", "ca"):
        print("=" * 30, "FRENCH / CANADIAN LISTINGS", "=" * 30)
        res = search("RTX 3070", 40)
        items = res.get("itemSummaries", [])
        ca = [i for i in items if (i.get("itemLocation") or {}).get("country") == "CA"]
        print(f"CA listings: {len(ca)} of {len(items)}")
        for i in ca[:8]:
            b = brief(i)
            print(json.dumps({"t": b["title"][:80], "cond": b.get("condition"),
                              "cats": b.get("categories"),
                              "price": b.get("price"), "ship": b.get("shippingOptions")},
                             ensure_ascii=False))

    if mode in ("all", "psu"):
        print("=" * 30, "PSU QUERIES", "=" * 30)
        for q in ("Corsair 650W power supply", "650W PSU", "EVGA 750W"):
            res = search(q, 12)
            items = res.get("itemSummaries", [])
            print(f"--- {q!r}: {len(items)}")
            for i in items[:12]:
                b = brief(i)
                print(json.dumps({"t": b["title"][:95], "cat": (b.get("categories") or ["?"])[0],
                                  "cond": b.get("condition")}, ensure_ascii=False))

    if mode in ("all", "cpu"):
        print("=" * 30, "CPU QUERIES", "=" * 30)
        for q in ("i7-2600K", "Ryzen 5 3600", "Xeon E5-2680 v3", "i5-12400F"):
            res = search(q, 10)
            items = res.get("itemSummaries", [])
            print(f"--- {q!r}: {len(items)}")
            for i in items[:10]:
                b = brief(i)
                print(json.dumps({"t": b["title"][:95], "cat": (b.get("categories") or ["?"])[0],
                                  "cond": b.get("condition")}, ensure_ascii=False))

    if mode in ("all", "mobo"):
        print("=" * 30, "MOTHERBOARD QUERIES", "=" * 30)
        for q in ("LGA 1700 motherboard", "AM4 motherboard ATX", "LGA 1200 motherboard"):
            res = search(q, 10)
            items = res.get("itemSummaries", [])
            print(f"--- {q!r}: {len(items)}")
            for i in items[:8]:
                b = brief(i)
                print(json.dumps({"t": b["title"][:95], "cat": (b.get("categories") or ["?"])[0],
                                  "cond": b.get("condition")}, ensure_ascii=False))
            # aspects of first item
            if items:
                det = api("/buy/browse/v1/item/" + urllib.parse.quote(items[0]["itemId"]))
                print("  aspects:", json.dumps({a.get("name"): a.get("value")
                      for a in det.get("localizedAspects", [])}, ensure_ascii=False)[:400])

    if mode in ("all", "hdd"):
        print("=" * 30, "HDD RPM TOKENS", "=" * 30)
        res = search("2TB hard drive", 15)
        for i in res.get("itemSummaries", [])[:15]:
            print(json.dumps({"t": i["title"][:90], "cond": i.get("condition")}, ensure_ascii=False))

    if mode in ("all", "ram"):
        print("=" * 30, "RAM QUERIES (sodimm contamination)", "=" * 30)
        for q in ("DDR4 32GB", "DDR5 16GB", "DDR4 SODIMM 16GB"):
            res = search(q, 30)
            items = res.get("itemSummaries", [])
            lap = [i for i in items if any(w in i["title"].lower() for w in
                    ("sodimm", "so-dimm", "so dimm", "laptop", "notebook", "260-pin", "262-pin", "204-pin"))]
            print(f"--- {q!r}: {len(items)} results, {len(lap)} laptop-ish")
            for i in items[:14]:
                print(json.dumps({"t": i["title"][:95], "cond": i.get("condition")}, ensure_ascii=False))


if __name__ == "__main__":
    main()
