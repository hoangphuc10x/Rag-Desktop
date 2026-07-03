#!/usr/bin/env bash
# Build toàn bộ app desktop: giao diện React/Vite -> wwwroot, rồi build .NET (Release).
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:/opt/homebrew/bin:$PATH"

echo "==> Build giao diện web (React/Vite) -> src/Bind.Ingestion.Desktop/wwwroot"
( cd web && npm install --no-audit --no-fund && npm run build )

echo "==> Build .NET (Release)"
dotnet build Bind.Ingestion.sln -c Release

echo "Xong. Chạy: bash scripts/run-desktop.sh"
