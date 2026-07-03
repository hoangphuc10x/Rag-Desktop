#!/usr/bin/env bash
# Chạy Marker PDF service (Python 3.10 + GPU). Thin wrapper cho services/marker-pdf/run.sh.
#   bash scripts/run-marker.sh
#   TORCH_DEVICE=cuda PORT=8100 bash scripts/run-marker.sh
set -euo pipefail
cd "$(dirname "$0")/.."
exec bash services/marker-pdf/run.sh "$@"
