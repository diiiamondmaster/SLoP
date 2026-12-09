#!/bin/bash
# v7.5.0 publish: web stores on their own schedule, live scraper preview, manual AliExpress scraping.
set -euo pipefail
cd "$(dirname "$0")/.."

export DOTNET_ROOT=/home/z/my-project/.dotnet
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

VERSION=7.5.0
TAG=v7.5.0
OUT=publish/v750
API=https://api.github.com/repos/diiiamondmaster/SLoP
ZIP=/home/z/my-project/download/SLoP-v7.5.0-win-x64.zip
TOKEN=$(grep -ohE 'ghp_[A-Za-z0-9]+' /home/z/my-project/upload/folder/*/GITHUB-REPO-INSTRUCTIONS.md 2>/dev/null | head -1)
[ -n "$TOKEN" ] || { echo "FATAL: upload token not found"; exit 1; }
mkdir -p /home/z/my-project/download
export GH_TOKEN="$TOKEN"

echo "== test =="
dotnet test tests/SLoP.Tests/SLoP.Tests.csproj -c Release --nologo -v q > /tmp/v750_test.log 2>&1 \
  || { tail -30 /tmp/v750_test.log; echo "FATAL: tests failed"; exit 1; }
grep -E "Passed!|Failed!" /tmp/v750_test.log | tail -1 || tail -2 /tmp/v750_test.log

echo "== build Release win-x64 (self-contained) =="
dotnet publish src/SLoP/SLoP.csproj -c Release -r win-x64 --self-contained true -o "$OUT" 2>&1 | tail -2

echo "== bundle Chromium (self-contained browser) =="
CHROMIUM_ZIP=/tmp/chromium-win64.zip
if [ ! -s "$CHROMIUM_ZIP" ]; then
  curl -sL -o "$CHROMIUM_ZIP" "https://playwright.download.prss.microsoft.com/dbazure/download/playwright/builds/chromium/1148/chromium-win64.zip"
fi
rm -rf "$OUT/chromium"
mkdir -p "$OUT/chromium"
unzip -q "$CHROMIUM_ZIP" -d "$OUT/chromium"
[ -f "$OUT/chromium/chrome-win/chrome.exe" ] || { echo "FATAL: bundled Chromium is missing chrome.exe"; exit 1; }
echo "bundled $(du -sh "$OUT/chromium" | cut -f1) Chromium"

echo "== zip (every file the publish produced, except pdbs) =="
rm -f "$ZIP"
(cd "$OUT" && zip -q -r -X "$ZIP" . -x '*.pdb')
unzip -l "$ZIP" > /tmp/v750_zip_listing.txt
tail -1 /tmp/v750_zip_listing.txt
for must in SLoP.exe libSkiaSharp.dll libHarfBuzzSharp.dll e_sqlite3.dll av_libglesv2.dll System.Formats.Tar.dll chromium/chrome-win/chrome.exe; do
  grep -q "$must" /tmp/v750_zip_listing.txt || { echo "FATAL: package is missing $must"; exit 1; }
done
echo "package invariants ok"

echo "== git commit + push =="
git add src tests
git -c user.name="diiiamondmaster" -c user.email="diiiamondmaster@users.noreply.github.com" \
  commit -q -m "v7.5.0: time-based web store schedule, off-screen scraper with live preview, zip-code shipping, spec-driven case split, direct AliExpress scraping (fans, wifi, paste by W/mK, zip ties, cable extensions, RAM heatsinks, ARGB controllers with remote)" || true
git add -A
git -c user.name="diiiamondmaster" -c user.email="diiiamondmaster@users.noreply.github.com" \
  commit -q -m "v7.5.0: release notes, scraping guide, README, publish script" || true
for t in $(git tag -l | grep -v "^$TAG\$"); do git tag -d "$t" >/dev/null; done
git tag -f "$TAG" >/dev/null
git -c "http.extraheader=AUTHORIZATION: basic $(printf "x-access-token:$TOKEN" | base64 -w0)" \
  push --force -q https://github.com/diiiamondmaster/SLoP.git main:main "refs/tags/$TAG:refs/tags/$TAG"
git log --oneline -2

echo "== swap release (keep exactly one) =="
curl -s -H "Authorization: Bearer $TOKEN" "$API/releases?per_page=50" > /tmp/v750_releases.json
for id in $(python3 -c "import json; [print(r['id']) for r in json.load(open('/tmp/v750_releases.json'))]"); do
  echo "deleting old release $id"
  curl -s -X DELETE -H "Authorization: Bearer $TOKEN" "$API/releases/$id" >/dev/null
done
for t in $(python3 -c "import json; [print(r['tag_name']) for r in json.load(open('/tmp/v750_releases.json'))]"); do
  curl -s -X DELETE -H "Authorization: Bearer $TOKEN" "$API/git/refs/tags/$t" >/dev/null
done

echo "== create release + upload asset =="
RELEASE_ID=$(python3 - "$TAG" <<'PYEOF'
import json, sys, urllib.request
notes = open('docs/release_notes_v7.5.0.md', encoding='utf-8').read()
data = json.dumps({
    "tag_name": sys.argv[1],
    "name": "v7.5.0 - web stores on their own schedule, live scraper preview, direct AliExpress scraping",
    "body": notes,
}).encode()
req = urllib.request.Request(
    "https://api.github.com/repos/diiiamondmaster/SLoP/releases",
    data=data, headers={"Authorization": "Bearer " + __import__('os').environ['GH_TOKEN'],
                        "Content-Type": "application/json"}, method="POST")
print(json.load(urllib.request.urlopen(req))["id"])
PYEOF
)
echo "release id: $RELEASE_ID"
curl -sL -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/zip" \
  --data-binary @"$ZIP" "https://uploads.github.com/repos/diiiamondmaster/SLoP/releases/$RELEASE_ID/assets?name=SLoP-v7.5.0-win-x64.zip" \
  | python3 -c "import json,sys; a=json.load(sys.stdin); print('asset:', a.get('name'), a.get('size'), a.get('state'))"

echo "== verify: re-download the shipped asset and prove it is the same zip =="
rm -f /tmp/verify-v750.zip
for i in 1 2 3 4 5 6; do
  curl -sL -o /tmp/verify-v750.zip "https://github.com/diiiamondmaster/SLoP/releases/download/$TAG/SLoP-v7.5.0-win-x64.zip" && break
  sleep 10
done
GH_TOKEN="$TOKEN" python3 - "$ZIP" /tmp/verify-v750.zip <<'PYEOF'
import hashlib, json, os, sys, urllib.request, zipfile
local, remote = sys.argv[1], sys.argv[2]
lh = hashlib.sha256(open(local, 'rb').read()).hexdigest()
rh = hashlib.sha256(open(remote, 'rb').read()).hexdigest()
print("local  ", lh)
print("remote ", rh)
assert lh == rh, "shipped asset differs from the local zip"
with zipfile.ZipFile(remote) as z:
    names = z.namelist()
    for must in ["SLoP.exe", "libSkiaSharp.dll", "libHarfBuzzSharp.dll", "e_sqlite3.dll", "av_libglesv2.dll",
                 "System.Formats.Tar.dll", "chromium/chrome-win/chrome.exe"]:
        assert must in names, must
req = urllib.request.Request("https://api.github.com/repos/diiiamondmaster/SLoP/releases",
                             headers={"Authorization": "Bearer " + os.environ["GH_TOKEN"]})
rels = json.load(urllib.request.urlopen(req))
print("live releases:", [(r["tag_name"], [a["name"] for a in r["assets"]]) for r in rels])
assert len(rels) == 1 and rels[0]["tag_name"] == "v7.5.0", "expected exactly one release, v7.5.0"
print("verified: identical zip, all startup files present, %d entries, one live release" % len(names))
PYEOF
echo "PUBLISH OK"
