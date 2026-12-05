#!/bin/bash
# v6.1.2 publish: build win-x64 self-contained, zip, push, swap release.
set -euo pipefail
cd "$(dirname "$0")/.."

export DOTNET_ROOT=/home/z/.dotnet
export PATH="$DOTNET_ROOT:$PATH"

echo "== build Release win-x64 =="
dotnet publish src/GPUScout/GPUScout.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true -p:PublishReadyToRun=true \
  -o publish/v612 2>&1 | tail -2

echo "== zip =="
rm -rf /tmp/gpuscout-v612-zip && mkdir -p /tmp/gpuscout-v612-zip
cp publish/v612/GPUScout.exe /tmp/gpuscout-v612-zip/
cat > /tmp/gpuscout-v612-zip/launcher.bat <<'EOF'
@echo off
cd /d "%~dp0"
start "" GPUScout.exe
EOF
unix2dos /tmp/gpuscout-v612-zip/launcher.bat 2>/dev/null || python3 -c "
import io
p='/tmp/gpuscout-v612-zip/launcher.bat'
d=io.open(p,'r',newline='').read().replace('\n','\r\n')
io.open(p,'w',newline='').write(d)"
cd /tmp/gpuscout-v612-zip && rm -f /home/z/my-project/download/GPUScout-v6.1.2-win-x64.zip
zip -q -r /home/z/my-project/download/GPUScout-v6.1.2-win-x64.zip GPUScout.exe launcher.bat
unzip -l /home/z/my-project/download/GPUScout-v6.1.2-win-x64.zip

echo "== git commit + push =="
git add -A
git -c user.name="diiiamondmaster" -c user.email="diiiamondmaster@users.noreply.github.com" \
  commit -m "v6.1.2: all categories refresh, what-if answers, Xeon-aware ECC gating, platform-matched coolers, live-only wizard" || true
git tag v6.1.2
TOKEN=$(rg -o "ghp_[A-Za-z0-9]+" /home/z/my-project/upload/folder/cbf7dc46/GITHUB-REPO-INSTRUCTIONS.md | head -1)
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

NOTES=$(python3 - <<'PYEOF'
import json
notes = open('docs/release_notes_v6.1.2.md').read()
print(json.dumps({
    "tag_name": "v6.1.2",
    "name": "v6.1.2 - every page shows its data, the wizard stays compatible",
    "body": notes,
})[:10])
PYEOF
)
# create release via JSON file (notes are long)
python3 - <<PYEOF
import json, urllib.request
notes = open('docs/release_notes_v6.1.2.md').read()
token = "$TOKEN".strip()
data = json.dumps({
    "tag_name": "v6.1.2",
    "name": "v6.1.2 - every page shows its data, the wizard stays compatible",
    "body": notes,
}).encode()
req = urllib.request.Request(
    "https://api.github.com/repos/diiiamondmaster/gpuscout/releases",
    data=data, headers={"Authorization": "Bearer " + token, "Content-Type": "application/json"}, method="POST")
r = json.load(urllib.request.urlopen(req))
print("release id:", r["id"])
PYEOF
