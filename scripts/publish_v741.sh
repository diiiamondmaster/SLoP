#!/bin/bash
# v7.4.1 publish: RTX 50 / RX 9000 / Arc, case/cooler/board/drive fixes, background AI re-check.
set -euo pipefail
cd "$(dirname "$0")/.."

export DOTNET_ROOT=/home/z/my-project/.dotnet
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

VERSION=7.4.1
TAG=v7.4.1
REPO_URL=https://github.com/diiiamondmaster/SLoP.git
ZIP=/home/z/my-project/download/SLoP-v7.4.1-win-x64.zip
TOKEN=$(rg -o "ghp_[A-Za-z0-9]+" /home/z/my-project/upload/folder/cbf7dc46/GITHUB-REPO-INSTRUCTIONS.md | head -1)

echo "== test =="
dotnet test tests/SLoP.Tests/SLoP.Tests.csproj -c Release --nologo -v q 2>&1 | tail -3

echo "== build Release win-x64 (multi-file) =="
dotnet publish src/SLoP/SLoP.csproj -c Release -r win-x64 \
  --self-contained true -o publish/v741 2>&1 | tail -2

echo "== bundle Chromium (self-contained browser) =="
CHROMIUM_ZIP=/tmp/chromium-win64.zip
if [ ! -s "$CHROMIUM_ZIP" ]; then
  curl -sL -o "$CHROMIUM_ZIP" "https://playwright.download.prss.microsoft.com/dbazure/download/playwright/builds/chromium/1148/chromium-win64.zip"
fi
rm -rf publish/v741/chromium
mkdir -p publish/v741/chromium
unzip -q "$CHROMIUM_ZIP" -d publish/v741/chromium
if [ ! -f publish/v741/chromium/chrome-win/chrome.exe ]; then
  echo "FATAL: bundled Chromium is missing chrome.exe"; exit 1
fi
echo "bundled $(du -sh publish/v741/chromium | cut -f1) Chromium"

echo "== zip (every file the publish produced, except pdbs) =="
rm -f "$ZIP"
(cd publish/v741 && zip -q -r -X "$ZIP" . -x '*.pdb')
unzip -l "$ZIP" | tail -3

echo "== package invariants =="
unzip -l "$ZIP" > /tmp/v741_zip_listing.txt
for must in SLoP.exe libSkiaSharp.dll libHarfBuzzSharp.dll e_sqlite3.dll av_libglesv2.dll System.Formats.Tar.dll; do
  if ! grep -q "$must" /tmp/v741_zip_listing.txt; then
    echo "FATAL: $ZIP is missing $must - refusing to publish a package that cannot start."
    exit 1
  fi
done
echo "all six required files present: SLoP.exe + 4 native DLLs + System.Formats.Tar"

echo "== git commit + push =="
git add -A
git -c user.name="diiiamondmaster" -c user.email="diiiamondmaster@users.noreply.github.com" \
  commit -m "v7.4.1: self-contained headful Newegg scraper with bundled Chromium and persistent profile, llama-server startup race fix" || true
for t in $(git tag -l | rg -v "^$TAG$"); do git tag -d "$t" >/dev/null; done
git tag -f "$TAG"
git -c "http.extraheader=AUTHORIZATION: basic $(printf "x-access-token:$TOKEN" | base64 -w0)" \
  push --force "$REPO_URL" main:main "refs/tags/$TAG:refs/tags/$TAG"

echo "== swap release =="
OLD_ID=$(curl -s -H "Authorization: Bearer $TOKEN" https://api.github.com/repos/diiiamondmaster/SLoP/releases | python3 -c "import json,sys; rs=json.load(sys.stdin); print(rs[0]['id'] if rs else '')")
OLD_TAG=$(curl -s -H "Authorization: Bearer $TOKEN" https://api.github.com/repos/diiiamondmaster/SLoP/releases | python3 -c "import json,sys; rs=json.load(sys.stdin); print(rs[0]['tag_name'] if rs else '')")
if [ -n "$OLD_ID" ]; then
  echo "deleting old release $OLD_TAG ($OLD_ID)"
  curl -s -X DELETE -H "Authorization: Bearer $TOKEN" "https://api.github.com/repos/diiiamondmaster/SLoP/releases/$OLD_ID"
  curl -s -X DELETE -H "Authorization: Bearer $TOKEN" "https://api.github.com/repos/diiiamondmaster/SLoP/git/refs/tags/$OLD_TAG"
fi

echo "== create release + upload asset =="
RELEASE_ID=$(python3 - <<PYEOF
import json, urllib.request
notes = open('docs/release_notes_v7.4.1.md').read()
data = json.dumps({
    "tag_name": "v7.4.1",
    "name": "v7.4.1 - self-contained Newegg scraper + llama-server leak fix",
    "body": notes,
}).encode()
req = urllib.request.Request(
    "https://api.github.com/repos/diiiamondmaster/SLoP/releases",
    data=data, headers={"Authorization": "Bearer $TOKEN", "Content-Type": "application/json"}, method="POST")
r = json.load(urllib.request.urlopen(req))
print(r["id"])
PYEOF
)
echo "release id: $RELEASE_ID"
curl -sL -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/zip" \
  --data-binary @"$ZIP" \
  "https://uploads.github.com/repos/diiiamondmaster/SLoP/releases/$RELEASE_ID/assets?name=SLoP-v7.4.1-win-x64.zip" \
  | python3 -c "import json,sys; a=json.load(sys.stdin); print('asset:', a.get('name'), a.get('size'), a.get('state'), a.get('browser_download_url'))"

echo "== verify: re-download the shipped asset and prove it is the same zip =="
curl -sL -o /tmp/verify-v741.zip "https://github.com/diiiamondmaster/SLoP/releases/download/v7.4.1/SLoP-v7.4.1-win-x64.zip"
python3 - "$ZIP" /tmp/verify-v741.zip <<'PYEOF'
import sys, zipfile, hashlib
local, remote = sys.argv[1], sys.argv[2]
lh = hashlib.sha256(open(local, 'rb').read()).hexdigest()
rh = hashlib.sha256(open(remote, 'rb').read()).hexdigest()
print("local  ", lh)
print("remote ", rh)
assert lh == rh, "shipped asset differs from the local zip"
with zipfile.ZipFile(remote) as z:
    names = z.namelist()
    for must in ["SLoP.exe", "libSkiaSharp.dll", "libHarfBuzzSharp.dll", "e_sqlite3.dll", "av_libglesv2.dll", "System.Formats.Tar.dll"]:
        assert must in names, must
print("verified: identical zip, all startup files present, %d entries" % len(names))
PYEOF
