"""Probe round 2: find the safe way to express MANY exclusions in q.
4 calls. Testing: small group, medium group, 8 stacked singles, ~30 stacked singles."""
import json
import urllib.parse
import urllib.request
import urllib.error

import os, sys
APP_ID = os.environ.get("EBAY_APP_ID", "")
CERT_ID = os.environ.get("EBAY_CERT_ID", "")
if not APP_ID or not CERT_ID:
    sys.exit("Set EBAY_APP_ID and EBAY_CERT_ID environment variables first "
             "(free keys: docs/SETUP.md). Keys are never committed.")
BASE = "https://api.ebay.com"
TOKEN = None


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


def search(q, flt="conditionIds:{3000},buyingOptions:{FIXED_PRICE}"):
    global TOKEN
    if TOKEN is None:
        TOKEN = get_token()
    url = f"{BASE}/buy/browse/v1/item_summary/search?q={urllib.parse.quote(q, safe='')}"
    url += f"&filter={urllib.parse.quote(flt, safe='')}"
    url += "&sort=price&limit=3&offset=0"
    req = urllib.request.Request(url)
    req.add_header("Authorization", f"Bearer {TOKEN}")
    req.add_header("X-EBAY-C-MARKETPLACE-ID", "EBAY_US")
    req.add_header("X-EBAY-C-ENDUSERCTX", "contextualLocation=country=US,zip=10001")
    try:
        with urllib.request.urlopen(req) as resp:
            data = json.loads(resp.read())
            return f"200 OK  total={data.get('total', '?')}  len(q)={len(q)}"
    except urllib.error.HTTPError as e:
        body = e.read().decode(errors="replace")
        try:
            errs = json.loads(body).get("errors", [])
            msgs = "; ".join(f"[{x.get('errorId')}] {x.get('message')}" for x in errs)
        except Exception:
            msgs = body[:150]
        return f"{e.code} ERR  {msgs[:250]}"


TESTS = [
    ("3-token negation group", "RTX 3050 -(broken,faulty,untested)"),
    ("10-token negation group",
     "RTX 3050 -(broken,bricked,faulty,defective,untested,dead,died,artifacts,reball,reflow)"),
    ("8 stacked single negations",
     "RTX 3050 -broken -bricked -faulty -defective -untested -dead -artifacts -reball"),
    ("30 stacked single negations (full GPU list)",
     "RTX 3050 -broken -bricked -faulty -defective -untested -dead -died -artifacts "
     "-reball -reflow -gutted -skeleton -spares -repairable -salvage -scrap -cracked "
     "-bent -read -bracket -backplate -waterblock -shroud -riser -laptop -notebook -mxm "
     "-empty -keychain"),
    ("30 stacked singles + filter price floor",
     "RTX 3050 -broken -bricked -faulty -defective -untested -dead -died -artifacts "
     "-reball -reflow -gutted -skeleton -spares -repairable -salvage -scrap -cracked "
     "-bent -read -bracket -backplate -waterblock -shroud -riser -laptop -notebook -mxm "
     "-empty -keychain"),
]

if __name__ == "__main__":
    for i, (name, q) in enumerate(TESTS, start=1):
        flt = "conditionIds:{3000},buyingOptions:{FIXED_PRICE},price:[30],priceCurrency:USD,itemLocationCountry:US" \
              if i == 5 else "conditionIds:{3000},buyingOptions:{FIXED_PRICE}"
        print(f"== {name} ==")
        print(f"   -> {search(q, flt)}\n")
