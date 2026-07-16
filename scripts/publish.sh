#!/usr/bin/env bash
# Publish the BIND desktop app as a self-contained macOS (Apple Silicon) build.
# The React UI is built into wwwroot first, then the .NET app is published so end users
# do NOT need the .NET runtime installed.
#
#   bash scripts/publish.sh                 # -> publish/osx-arm64
#   RID=osx-x64 bash scripts/publish.sh     # override target runtime
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:/opt/homebrew/bin:$PATH"

RID="${RID:-osx-arm64}"
OUT="${OUT:-publish/$RID}"

echo "==> Build web UI (React/Vite) -> src/Bind.Ingestion.Desktop/wwwroot"
( cd web && npm ci --no-audit --no-fund && npm run build )

echo "==> dotnet publish ($RID, self-contained) -> $OUT"
rm -rf "$OUT"
dotnet publish src/Bind.Ingestion.Desktop -c Release -r "$RID" --self-contained -o "$OUT"

echo "Done. Published to $OUT"
echo "Next: GITHUB_TOKEN=... bash scripts/package-release.sh <version>"
