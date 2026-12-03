"""Probe round 3 - FINAL verification: the exact query shapes v3.0.1 sends.
GPU (30 stacked negations + model name), PSU (23-brand positive OR group + stacked
negations), RAM (fast-bucket OR group + stacked negations). All with the full filter
chain + category_ids, exactly as EbayClient builds them. 4 API calls total."""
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

GPU_EX = ("broken bricked faulty defective untested dead died artifacts reball reflow "
          "gutted skeleton spares repairable salvage scrap cracked bent read bracket "
          "backplate waterblock shroud riser laptop notebook mxm empty keychain").split()
RAM_EX = ("lot wholesale assorted broken faulty untested bricked dead spares salvage "
          "keychain").split()
PSU_EX = ("lot wholesale broken faulty untested dead read tester spares salvage "
          "keychain").split()
BRANDS = ("Corsair EVGA Seasonic Thermaltake Antec Rosewill Silverstone FSP Enermax "
          "ASUS MSI Gigabyte NZXT Deepcool Cougar Phanteks Coolermaster Bequiet "
          "Superflower Lianli Bitfenix Arctic").split()


def stacked(tokens, budget=320):
    return "".join(" -" + t for t in tokens)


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
            titles = [i.get("title", "")[:45] for i in data.get("itemSummaries", [])[:3]]
            return f"200 OK  total={data.get('total', '?')}  len(q)={len(q)}\n        e.g. {titles}"
    except urllib.error.HTTPError as e:
        body = e.read().decode(errors="replace")
        try:
            errs = json.loads(body).get("errors", [])
            msgs = "; ".join(f"[{x.get('errorId')}] {x.get('message')}" for x in errs)
        except Exception:
            msgs = body[:150]
        return f"{e.code} ERR  {msgs[:220]}"


FULL = "conditionIds:{3000|4000|5000|6000},buyingOptions:{FIXED_PRICE},price:[30],priceCurrency:USD,itemLocationCountry:US"

if __name__ == "__main__":
    print("token (1 call)")
    tok = get_token()
    gpu_q = "GeForce RTX 3050 8GB" + stacked(GPU_EX)
    print(f"\n== GPU exact v3.0.1 query ({len(gpu_q)} chars) ==")
    print("   " + search(tok, gpu_q, FULL, 27386))
    psu_q = f"({','.join(BRANDS)}) 650W ATX power supply" + stacked(PSU_EX)
    print(f"\n== PSU exact (23-brand OR group, {len(psu_q)} chars) ==")
    print("   " + search(tok, psu_q, FULL, 42017))
    ram_q = "(3000,3200,3600,4000) 8GB DDR4 RAM" + stacked(RAM_EX)
    print(f"\n== RAM fast-bucket gap exact ({len(ram_q)} chars) ==")
    print("   " + search(tok, ram_q, FULL, 170083))
