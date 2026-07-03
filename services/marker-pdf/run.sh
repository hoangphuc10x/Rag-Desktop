#!/usr/bin/env bash
# Dựng venv Python 3.10 và chạy Marker PDF service.
#   bash services/marker-pdf/run.sh              # tự chọn device (cuda > mps > cpu)
#   TORCH_DEVICE=cuda bash services/marker-pdf/run.sh
#   PORT=8100 bash services/marker-pdf/run.sh
set -euo pipefail
cd "$(dirname "$0")"

PY="${PYTHON:-python3.10}"
if ! command -v "$PY" >/dev/null 2>&1; then
  echo "Cần Python 3.10 (đặt biến PYTHON trỏ tới binary nếu tên khác). Marker yêu cầu >=3.10." >&2
  exit 1
fi

if [ ! -d .venv ]; then
  echo "==> Tạo venv (.venv) bằng $PY"
  "$PY" -m venv .venv
fi
# shellcheck disable=SC1091
source .venv/bin/activate

echo "==> Cài phụ thuộc (lần đầu sẽ tải torch/marker khá lớn)…"
pip install --upgrade pip >/dev/null
pip install -r requirements.txt

PORT="${PORT:-8100}"
echo "==> Chạy Marker service tại http://localhost:${PORT}  (device=${TORCH_DEVICE:-auto})"
exec uvicorn app:app --host 0.0.0.0 --port "$PORT"
