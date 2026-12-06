#!/bin/bash
# v6.4.0 publish: build win-x64 self-contained MULTI-FILE package, verify the
# native DLLs are inside the zip, push, swap release.
set -euo pipefail
cd "$(dirname "$0")/.."

export DOTNET_ROOT=/home/z/.dotnet
export PATH="$DOTNET_ROOT:$PATH"

VERSION=6.4.0
TAG=v6.4.0
REPO_URL=https://github.com/diiiamondmaster/SLoP.git
ZIP=/home/z/my-project/download/SLoP-v6.4.0-win-x64.zip

echo "== build Release win-x64 (multi-file) =="
dotnet publish src/SLoP/SLoP.csproj -c Release -r win-x64 \
  --self-contained true -o publish/v640 2>&1 | tail -2

echo "== zip (every file the publish produced, except pdbs) =="
rm -f "$ZIP"
(cd publish/v640 && zip -q -r -X "$ZIP" . -x '*.pdb')
unzip -l "$ZIP" | tail -3

echo "== package invariants =="
unzip -l "$ZIP" > /tmp/v640_zip_listing.txt
for must in SLoP.exe libSkiaSharp.dll libHarfBuzzSharp.dll e_sqlite3.dll av_libglesv2.dll; do
  if ! grep -q "$must" /tmp/v640_zip_listing.txt; then
    echo "FATAL: $ZIP is missing $must - refusing to publish a package that cannot start."
    exit 1
  fi
done
echo "all five required files present: SLoP.exe + 4 native DLLs"

echo "== git commit + push =="
git add -A
git -c user.name="diiiamondmaster" -c user.email="diiiamondmaster@users.noreply.github.com" \
  commit -m "v6.4.0: local-AI tie-breaker (Ollama/OpenAI-compatible), listing thumbnails, kick reasons with undo + digest export, laptop true cost and completion estimates, deal watcher alerts, seller-trust rework (unrated = clean)" || true
git tag -f "$TAG"
TOKEN=$(rg -o "ghp_[A-Za-z0-9]+" /home/z/my-project/upload/folder/cbf7dc46/GITHUB-REPO-INSTRUCTIONS.md | head -1 || true)
git -c "http.extraheader=AUTHORIZATION: basic $(printf "x-access-token:$TOKEN" | base64 -w0)" \
  push "$REPO_URL" main:main --tags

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
notes = open('docs/release_notes_v6.4.0.md').read()
data = json.dumps({
    "tag_name": "v6.4.0",
    "name": "v6.4.0 - AI tie-breaker, thumbnails, kick reasons with undo, true cost",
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
  "https://uploads.github.com/repos/diiiamondmaster/SLoP/releases/$RELEASE_ID/assets?name=SLoP-v6.4.0-win-x64.zip" \
  | python3 -c "import json,sys; a=json.load(sys.stdin); print('asset:', a.get('name'), a.get('size'), a.get('state'), a.get('browser_download_url'))"

echo "== verify: re-download the shipped asset and prove it is the same zip =="
curl -sL -o /tmp/verify-v640.zip "https://github.com/diiiamondmaster/SLoP/releases/download/v6.4.0/SLoP-v6.4.0-win-x64.zip"
python3 - "$ZIP" /tmp/verify-v640.zip <<'PYEOF'
import sys, zipfile, hashlib
local, remote = sys.argv[1], sys.argv[2]
lh = hashlib.sha256(open(local, 'rb').read()).hexdigest()
rh = hashlib.sha256(open(remote, 'rb').read()).hexdigest()
assert lh == rh, f"downloaded asset differs from local zip!\n local {lh}\n remote {rh}"
names = zipfile.ZipFile(remote).namelist()
for must in ("SLoP.exe", "libSkiaSharp.dll", "libHarfBuzzSharp.dll", "e_sqlite3.dll", "av_libglesv2.dll"):
    assert any(n == must for n in names), f"downloaded zip missing {must}"
print("verified: downloaded asset == local zip, sha256", lh[:16], "and all required files present")
PYEOF
echo "publish v6.4.0 complete"
