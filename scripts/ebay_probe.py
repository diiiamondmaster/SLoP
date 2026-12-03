"""Minimal eBay Browse API probe - reproduces the exact v3.0 GPU request that 400s,
then isolates which piece eBay rejects. ~7 API calls total, per owner's 'minimum usage'.

Credentials are read from the EBAY_APP_ID / EBAY_CERT_ID environment variables -
NEVER hardcode keys into a committed script (GitHub push protection will block it).

Usage: EBAY_APP_ID=... EBAY_CERT_ID=... python3 ebay_probe.py
"""
import json
import os
import sys
import urllib.parse
import urllib.request
import urllib.error

APP_ID = os.environ.get("EBAY_APP_ID", "")
CERT_ID = os.environ.get("EBAY_CERT_ID", "")
if not APP_ID or not CERT_ID:
    sys.exit("Set EBAY_APP_ID and EBAY_CERT_ID environment variables first "
             "(free keys: docs/SETUP.md).")
BASE = "https://api.ebay.com"

GPU_EXCLUSIONS = ("broken,bricked,faulty,defective,untested,dead,died,artifacts,"
                  "reball,reflow,gutted,skeleton,spares,repairable,salvage,scrap,"
                  "cracked,bent,read,bracket,backplate,waterblock,shroud,riser,"
                  "laptop,notebook,mxm,empty,keychain")
FULL_FILTER = "conditionIds:{3000|4000|5000|6000},buyingOptions:{FIXED_PRICE},price:[30],priceCurrency:USD,itemLocationCountry:US"
USED_FILTER = "conditionIds:{3000},buyingOptions:{FIXED_PRICE},price:[30],priceCurrency:USD,itemLocationCountry:US"


def get_token():
    import base64
    basic = base64.b64encode(f"{APP_ID}:{CERT_ID}".encode()).decode()
    body = urllib.parse.urlencode({"grant_type": "client_credentials",
                                   "scope": "https://api.ebay.com/oauth/api_scope"}).encode()
    req = urllib.request.Request(f"{BASE}/identity/v1/oauth2/token", data=body)
    req.add_header("Authorization", f"Basic {basic}")
    req.add_header("Content-Type", "application/x-www-form-urlencoded")
    with urllib.request.urlopen(req) as resp:
        return json.loads(resp.read())["access_token"]


def search(token, q, flt=None, category_ids=None, limit=5):
    """Exactly mirrors C# SearchWithFilterAsync URL construction."""
    url = f"{BASE}/buy/browse/v1/item_summary/search?q={urllib.parse.quote(q, safe='')}"
    if flt:
        url += f"&filter={urllib.parse.quote(flt, safe='')}"
    if category_ids:
        url += f"&category_ids={category_ids}"
    url += f"&sort=price&limit={limit}&offset=0"
    req = urllib.request.Request(url)
    req.add_header("Authorization", f"Bearer {token}")
    req.add_header("X-EBAY-C-MARKETPLACE-ID", "EBAY_US")
    req.add_header("X-EBAY-C-ENDUSERCTX", "contextualLocation=country=US,zip=10001")
    try:
        with urllib.request.urlopen(req) as resp:
            data = json.loads(resp.read())
            total = data.get("total", "?")
            n = len(data.get("itemSummaries", []))
            first = data.get("itemSummaries", [{}])[0].get("title", "")[:60]
            return f"200 OK  total={total} got={n}  '{first}'"
    except urllib.error.HTTPError as e:
        body = e.read().decode(errors="replace")
        try:
            errs = json.loads(body).get("errors", [])
            msgs = "; ".join(f"[{x.get('errorId')}] {x.get('message')} params={x.get('parameter')}"
                            for x in errs)
        except Exception:
            msgs = body[:200]
        return f"{e.code} ERR  {msgs[:400]}"


def main():
    print("== getting token (1 call) ==")
    token = get_token()
    print("token OK\n")

    q_v3 = f"GeForce RTX 3050 8GB -({GPU_EXCLUSIONS})"

    tests = [
        ("T1 reproduce v3.0 exact (q ops + full filter + category_ids)",
         q_v3, FULL_FILTER, 27386),
        ("T2 same filter+category, PLAIN q (isolates q operators)",
         "GeForce RTX 3050 8GB", FULL_FILTER, 27386),
        ("T3 single-token negation q, minimal filter, no category",
         "RTX 3050 -broken", "conditionIds:{3000},buyingOptions:{FIXED_PRICE}", None),
        ("T4 negation GROUP q, minimal filter, no category",
         f"RTX 3050 -({GPU_EXCLUSIONS})", "conditionIds:{3000},buyingOptions:{FIXED_PRICE}", None),
        ("T5 RAM OR-group q syntax + RAM category",
         "(3000,3200,3600) 8GB DDR4 RAM", USED_FILTER, 170083),
        ("T6 quotes-exact + AND/NOT boolean style q",
         'RTX 3050 NOT broken', USED_FILTER, 27386),
    ]
    for i, (name, q, flt, cat) in enumerate(tests, start=2):
        print(f"== {name} ==")
        print(f"   q = {q[:80]}{'...' if len(q) > 80 else ''}")
        print(f"   -> {search(token, q, flt, cat)}\n")


if __name__ == "__main__":
    main()
