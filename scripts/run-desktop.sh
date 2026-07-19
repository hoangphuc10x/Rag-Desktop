#!/usr/bin/env bash
# Build (nếu cần) và mở app desktop BIND. Thêm --server để chạy không mở cửa sổ (dùng trình duyệt).
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:/opt/homebrew/bin:$PATH"

if [ ! -f src/Bind.Ingestion.Desktop/wwwroot/index.html ]; then
  echo "==> Chưa có giao diện web, đang build (React/Vite)…"
  ( cd web && npm install --no-audit --no-fund && npm run build )
fi

echo "==> Mở BIND desktop…"
exec dotnet run --project src/Bind.Ingestion.Desktop -c Release -- "$@"
