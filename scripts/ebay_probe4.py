"""Probe round 4 - PSU brand chunking + remaining query shapes.
Tests: 12-brand chunk, 11-brand chunk, DDR5 6-token fast-bucket OR group,
x79 mobo query with the NEW+used condition filter. 1 token + 4 searches."""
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

PSU_EX = ("lot wholesale broken faulty untested dead read tester spares salvage "
          "keychain").split()
RAM_EX = ("lot wholesale assorted broken faulty untested bricked dead spares salvage "
          "keychain").split()
MOBO_EX = ("broken bent faulty untested dead read bracket backplate spares salvage "
           "combo keychain").split()
BRANDS = ("Corsair EVGA Seasonic Thermaltake Antec Rosewill Silverstone FSP Enermax "
          "ASUS MSI Gigabyte NZXT Deepcool Cougar Phanteks Coolermaster Bequiet "
          "Superflower Lianli Bitfenix Arctic").split()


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


def search(token, q, flt, category_ids):
    url = f"{BASE}/buy/browse/v1/item_summary/search?q={urllib.parse.quote(q, safe='')}"
    url += f"&filter={urllib.parse.quote(flt, safe='')}&category_ids={category_ids}"
    url += "&sort=price&limit=3&offset=0"
    req = urllib.request.Request(url)
    req.add_header("Authorization", f"Bearer {token}")
    req.add_header("X-EBAY-C-MARKETPLACE-ID", "EBAY_US")
    req.add_header("X-EBAY-C-ENDUSERCTX", "contextualLocation=country=US,zip=10001")
    try:
        with urllib.request.urlopen(req) as resp:
            data = json.loads(resp.read())
            titles = [i.get("title", "")[:40] for i in data.get("itemSummaries", [])[:3]]
            return f"200 OK  total={data.get('total', '?')}  len={len(q)}  {titles}"
    except urllib.error.HTTPError as e:
        body = e.read().decode(errors="replace")
        try:
            errs = json.loads(body).get("errors", [])
            msgs = "; ".join(f"[{x.get('errorId')}] {x.get('message')}" for x in errs)
        except Exception:
            msgs = body[:150]
        return f"{e.code} ERR  {msgs[:200]}"


def neg(tokens):
    return "".join(" -" + t for t in tokens)


FULL = "conditionIds:{3000|4000|5000|6000},buyingOptions:{FIXED_PRICE},price:[30],priceCurrency:USD,itemLocationCountry:US"
NEWPLUS = "conditionIds:{1000|1500|3000|4000|5000|6000},buyingOptions:{FIXED_PRICE},price:[28],priceCurrency:USD,itemLocationCountry:US"

if __name__ == "__main__":
    print("token (1 call)")
    tok = get_token()
    q1 = f"({','.join(BRANDS[:12])}) 650W ATX power supply" + neg(PSU_EX)
    print(f"\n== PSU chunk A (12 brands, {len(q1)} chars) ==")
    print("   " + search(tok, q1, FULL, 42017))
    q2 = f"({','.join(BRANDS[12:])}) 650W ATX power supply" + neg(PSU_EX)
    print(f"\n== PSU chunk B (11 brands, {len(q2)} chars) ==")
    print("   " + search(tok, q2, FULL, 42017))
    q3 = "(6000,6400,6800,7200,7600,8000) 8GB DDR5 RAM" + neg(RAM_EX)
    print(f"\n== RAM DDR5 fast-bucket gap (6-token OR, {len(q3)} chars) ==")
    print("   " + search(tok, q3, FULL, 170083))
    q4 = "X79 motherboard" + neg(MOBO_EX)
    print(f"\n== x79 mobo with NEW+used conditions ({len(q4)} chars) ==")
    print("   " + search(tok, q4, NEWPLUS, 1244))
