#!/usr/bin/env bash
# Build, sign, verify, tag and publish a Cove Helper release.
# Usage: scripts/release.sh 0.3.0 [notes-file]        (official: latest release)
#        scripts/release.sh 0.3.0-beta.2 [notes-file] (beta: prerelease, never 'latest')
# Needs: dotnet SDK, openssl, curl, python3; signing key at $SIGN_KEY; GitHub token in /opt/data/.env.
set -euo pipefail

VER="${1:?usage: release.sh X.Y.Z [notes-file]}"
NOTES_FILE="${2:-}"
[[ "$VER" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-beta\.[0-9]+)?$ ]] || { echo "version must be X.Y.Z or X.Y.Z-beta.N" >&2; exit 1; }
TAG="v$VER"
if [[ "$VER" == *-beta.* ]]; then PRERELEASE=true; MAKE_LATEST=false; TITLE="Cove Helper $TAG (beta)"
else PRERELEASE=false; MAKE_LATEST=true; TITLE="Cove Helper $TAG"; fi
REPO_SLUG="J0n4e/cove-helper"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SCRATCH="${SCRATCH:-/opt/data/cache/scratch}"
SIGN_KEY="${SIGN_KEY:-/opt/data/secrets/cove_helper_update_rsa.pem}"
PUB_KEY="${PUB_KEY:-$SCRATCH/emby-pause-keeper/cove_helper_update_pub.pem}"
OUT="$ROOT/dist/$TAG"

export DOTNET_ROOT="$SCRATCH/dotnet" PATH="$SCRATCH/dotnet:$PATH" NUGET_PACKAGES="$SCRATCH/nuget" \
       DOTNET_CLI_HOME="$SCRATCH" DOTNET_NOLOGO=1 DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1

cd "$ROOT"
grep -q "<Version>$VER</Version>" CoveHelper/CoveHelper.csproj || { echo "csproj Version is not $VER" >&2; exit 1; }
grep -q "<InformationalVersion>$VER</InformationalVersion>" CoveHelper/CoveHelper.csproj || { echo "csproj InformationalVersion is not $VER" >&2; exit 1; }
grep -q "<AssemblyVersion>${VER%%-*}.0</AssemblyVersion>" CoveHelper/CoveHelper.csproj || { echo "csproj AssemblyVersion is not ${VER%%-*}.0" >&2; exit 1; }
[ -z "$(git status --porcelain)" ] || { echo "working tree not clean; commit first" >&2; exit 1; }

# Token (never printed, never stored in git config)
T="$(grep -E '^(GITHUB_TOKEN|GH_TOKEN)=' /opt/data/.env | head -n1 | cut -d= -f2- | tr -d '"'"'"' \r')"
[ -n "$T" ] || { echo "no GITHUB_TOKEN/GH_TOKEN in /opt/data/.env" >&2; exit 1; }
AUTH_B64="$(printf 'x-access-token:%s' "$T" | base64 -w0)"

echo "== build"
rm -rf CoveHelper/bin CoveHelper/obj
dotnet build CoveHelper/CoveHelper.csproj -c Release -nologo -v q
mkdir -p "$OUT"
cp CoveHelper/bin/Release/netstandard2.0/CoveHelper.dll "$OUT/CoveHelper.dll"

echo "== sign + verify"
openssl dgst -sha256 -sign "$SIGN_KEY" -out "$OUT/CoveHelper.dll.sig" "$OUT/CoveHelper.dll"
openssl dgst -sha256 -verify "$PUB_KEY" -signature "$OUT/CoveHelper.dll.sig" "$OUT/CoveHelper.dll"
sha256sum "$OUT/CoveHelper.dll"

echo "== tag + push"
git rev-parse "$TAG" >/dev/null 2>&1 || git tag -a "$TAG" -m "Cove Helper $TAG"
git -c credential.helper= -c "http.extraheader=Authorization: Basic $AUTH_B64" push origin HEAD:main "$TAG"

echo "== release"
if [ -n "$NOTES_FILE" ]; then NOTES="$(cat "$NOTES_FILE")"; else NOTES="Cove Helper $TAG. Install: see README. Existing installs update themselves."; fi
BODY="$(TAG="$TAG" TITLE="$TITLE" NOTES="$NOTES" PRE="$PRERELEASE" LATEST="$MAKE_LATEST" python3 -c 'import json,os;e=os.environ;print(json.dumps({"tag_name":e["TAG"],"name":e["TITLE"],"body":e["NOTES"],"prerelease":e["PRE"]=="true","make_latest":e["LATEST"]}))')"
echo "release: $TITLE (prerelease=$PRERELEASE, make_latest=$MAKE_LATEST)"
API=(-sS -H "Authorization: Bearer $T" -H "Accept: application/vnd.github+json" -H "X-GitHub-Api-Version: 2022-11-28")
RESP="$(curl "${API[@]}" -X POST "https://api.github.com/repos/$REPO_SLUG/releases" -d "$BODY")"
RID="$(printf '%s' "$RESP" | python3 -c 'import json,sys;print(json.load(sys.stdin).get("id",""))')"
[ -n "$RID" ] || { echo "release creation failed: $(printf '%s' "$RESP" | head -c 400)" >&2; exit 1; }
for f in CoveHelper.dll CoveHelper.dll.sig; do
  curl "${API[@]}" -o /dev/null -w "upload $f: %{http_code}\n" -H "Content-Type: application/octet-stream" \
    --data-binary "@$OUT/$f" "https://uploads.github.com/repos/$REPO_SLUG/releases/$RID/assets?name=$f"
done
printf '%s' "$RESP" | python3 -c 'import json,sys;print(json.load(sys.stdin)["html_url"])'
