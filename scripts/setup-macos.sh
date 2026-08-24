#!/usr/bin/env bash
# Cài đặt các phụ thuộc cho Bind.Ingestion trên macOS (Apple Silicon).
# Usage: bash scripts/setup-macos.sh
set -euo pipefail

echo "==> Kiểm tra Homebrew"
if ! command -v brew >/dev/null 2>&1; then
  echo "Chưa có Homebrew. Cài tại https://brew.sh rồi chạy lại." >&2
  exit 1
fi

echo "==> Cài Pandoc (DOCX/RTF/ODT/EPUB/HTML -> Markdown)"
brew list pandoc >/dev/null 2>&1 || brew install pandoc

echo "==> Cài Tesseract + gói tiếng Việt (OCR cho PDF scan)"
brew list tesseract >/dev/null 2>&1 || brew install tesseract
brew list tesseract-lang >/dev/null 2>&1 || brew install tesseract-lang   # gồm vie, eng

echo "==> (Tuỳ chọn) Poppler — hỗ trợ raster hoá PDF khi cần OCR toàn trang"
brew list poppler >/dev/null 2>&1 || brew install poppler || true

echo "==> Cài Ollama (chạy LLM local qua Metal)"
if ! command -v ollama >/dev/null 2>&1; then
  brew install ollama || brew install --cask ollama
fi

echo "==> Khởi động Ollama và tải model cho máy 16GB (Qwen3-8B, ~5GB)"
echo "    (14B ~9GB cũng chạy được nhưng sát RAM; 4B nhẹ hơn nếu cần)"
# Chạy server nền nếu chưa chạy
if ! curl -s http://localhost:11434/api/tags >/dev/null 2>&1; then
  echo "    -> mở một terminal khác và chạy: ollama serve"
fi
ollama pull qwen3:8b || echo "Bỏ qua pull (chạy 'ollama pull qwen3:8b' sau)."

echo "==> Tải model embeddings cho Graph-RAG (bge-m3 ~1.2GB, đa ngôn ngữ / tiếng Việt tốt)"
ollama pull bge-m3 || echo "Bỏ qua pull (chạy 'ollama pull bge-m3' sau)."

echo "==> (Tuỳ chọn) Docling CLI — xử lý PDF chất lượng cao (layout/bảng/công thức/ảnh)"
if command -v pipx >/dev/null 2>&1; then
  pipx install docling || echo "Bỏ qua cài Docling (chạy 'pipx install docling' sau)."
else
  echo "    Cần pipx (hoặc pip install docling). Nếu bỏ qua, pipeline tự fallback về PdfPig in-process."
fi

echo "==> Kiểm tra .NET 8 SDK"
if ! command -v dotnet >/dev/null 2>&1 && [ ! -x "$HOME/.dotnet/dotnet" ]; then
  echo "Chưa có .NET 8 SDK. Cài: curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0"
fi

echo "==> Xong. Thử: dotnet run --project src/Bind.Ingestion.Cli -- <thư-mục-tài-liệu> -o out"
