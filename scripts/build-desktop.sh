#!/usr/bin/env bash
# Build the entire desktop app: React/Vite UI -> wwwroot, then build .NET (Release).
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:/opt/homebrew/bin:$PATH"

echo "==> Build web UI (React/Vite) -> src/Bind.Ingestion.Desktop/wwwroot"
( cd web && npm install --no-audit --no-fund && npm run build )

echo "==> Build .NET (Release)"
dotnet build Bind.Ingestion.sln -c Release

echo "Done. Run: bash scripts/run-desktop.sh"
