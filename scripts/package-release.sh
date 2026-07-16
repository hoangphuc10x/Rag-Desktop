#!/usr/bin/env bash
# Package the published app with Velopack and publish a GitHub Release — this is the auto-update feed
# the installed app reads (see src/Bind.Ingestion.Desktop/Updater.cs).
#
#   bash scripts/publish.sh                              # produce publish/osx-arm64 first
#   GITHUB_TOKEN=ghp_xxx bash scripts/package-release.sh 1.0.1
#
# GITHUB_TOKEN must be a PAT (or Actions token) with contents:write on the repo.
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:$HOME/.dotnet/tools:/opt/homebrew/bin:$PATH"
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"

VERSION="${1:-}"
[ -z "$VERSION" ] && { echo "Usage: GITHUB_TOKEN=... bash scripts/package-release.sh <version>   (e.g. 1.0.1)"; exit 2; }
: "${GITHUB_TOKEN:?Set GITHUB_TOKEN (GitHub PAT with contents:write)}"

RID="${RID:-osx-arm64}"
PUBDIR="${PUBDIR:-publish/$RID}"
REPO="${REPO:-https://github.com/hoangphuc10x/Rag-Desktop}"
PACK_ID="${PACK_ID:-BindDesktop}"      # stable identity of the update feed — do NOT change once released
MAIN_EXE="${MAIN_EXE:-bind-desktop}"
BUNDLE_ID="${BUNDLE_ID:-com.bind.desktop}"
REL_DIR="${REL_DIR:-releases}"

[ -d "$PUBDIR" ] || { echo "Missing $PUBDIR — run: bash scripts/publish.sh"; exit 1; }
command -v vpk >/dev/null 2>&1 || dotnet tool install -g vpk --version 1.2.0

echo "==> Pull previous releases so deltas can be computed (ok if none exist yet)"
vpk download github --repoUrl "$REPO" --token "$GITHUB_TOKEN" --outputDir "$REL_DIR" || true

echo "==> vpk pack $PACK_ID v$VERSION"
vpk pack \
  --packId "$PACK_ID" \
  --packVersion "$VERSION" \
  --packDir "$PUBDIR" \
  --mainExe "$MAIN_EXE" \
  --packTitle "BIND" \
  --bundleId "$BUNDLE_ID" \
  --outputDir "$REL_DIR"

echo "==> Upload GitHub Release v$VERSION"
vpk upload github \
  --repoUrl "$REPO" \
  --token "$GITHUB_TOKEN" \
  --outputDir "$REL_DIR" \
  --publish true \
  --releaseName "BIND $VERSION" \
  --tag "v$VERSION"

echo "Done. Published release v$VERSION. Installed apps will offer this update on next check."
