#!/usr/bin/env bash
# Build (if needed) and open the BIND desktop app. Add --server to run without opening a window (use a browser).
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:/opt/homebrew/bin:$PATH"

if [ ! -f src/Bind.Ingestion.Desktop/wwwroot/index.html ]; then
  echo "==> No web UI yet, building (React/Vite)…"
  ( cd web && npm install --no-audit --no-fund && npm run build )
fi

echo "==> Opening BIND desktop…"
exec dotnet run --project src/Bind.Ingestion.Desktop -c Release -- "$@"
