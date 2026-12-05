#!/bin/bash
# v6.1.2 publish (part 2): git push + release swap + asset upload.
set -euo pipefail
REPO=/home/z/my-project/work/gpuscout
cd "$REPO"

TOKEN=$(rg -o "ghp_[A-Za-z0-9]+" /home/z/my-project/upload/folder/cbf7dc46/GITHUB-REPO-INSTRUCTIONS.md | head -1)

echo "== git commit + push =="
git add -A
git -c user.name="diiiamondmaster" -c user.email="diiiamondmaster@users.noreply.github.com" \
  commit -m "v6.1.2: all categories refresh, what-if answers, Xeon-aware ECC gating, platform-matched coolers, live-only wizard" || true
git tag v6.1.2 2>/dev/null || true
git -c "http.extraheader=AUTHORIZATION: basic $(printf "x-access-token:$TOKEN" | base64 -w0)" \
  push https://github.com/diiiamondmaster/gpuscout.git main:main --tags

echo "== swap release =="
OLD_ID=$(curl -s -H "Authorization: Bearer $TOKEN" https://api.github.com/repos/diiiamondmaster/gpuscout/releases | python3 -c "import json,sys; rs=json.load(sys.stdin); print(rs[0]['id'] if rs else '')")
OLD_TAG=$(curl -s -H "Authorization: Bearer $TOKEN" https://api.github.com/repos/diiiamondmaster/gpuscout/releases | python3 -c "import json,sys; rs=json.load(sys.stdin); print(rs[0]['tag_name'] if rs else '')")
if [ -n "$OLD_ID" ]; then
  echo "deleting old release $OLD_TAG ($OLD_ID)"
  curl -s -X DELETE -H "Authorization: Bearer $TOKEN" "https://api.github.com/repos/diiiamondmaster/gpuscout/releases/$OLD_ID"
  curl -s -X DELETE -H "Authorization: Bearer $TOKEN" "https://api.github.com/repos/diiiamondmaster/gpuscout/git/refs/tags/$OLD_TAG"
fi

echo "== create release + upload asset =="
RELEASE_ID=$(python3 - <<PYEOF
import json, urllib.request
notes = open('docs/release_notes_v6.1.2.md').read()
data = json.dumps({
    "tag_name": "v6.1.2",
    "name": "v6.1.2 - every page shows its data, the wizard stays compatible",
    "body": notes,
}).encode()
req = urllib.request.Request(
    "https://api.github.com/repos/diiiamondmaster/gpuscout/releases",
    data=data, headers={"Authorization": "Bearer $TOKEN", "Content-Type": "application/json"}, method="POST")
r = json.load(urllib.request.urlopen(req))
print(r["id"])
PYEOF
)
echo "release id: $RELEASE_ID"
curl -sL -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/zip" \
  --data-binary @/home/z/my-project/download/GPUScout-v6.1.2-win-x64.zip \
  "https://uploads.github.com/repos/diiiamondmaster/gpuscout/releases/$RELEASE_ID/assets?name=GPUScout-v6.1.2-win-x64.zip" \
  | python3 -c "import json,sys; a=json.load(sys.stdin); print('asset:', a.get('name'), a.get('size'), a.get('state'), a.get('browser_download_url'))"
