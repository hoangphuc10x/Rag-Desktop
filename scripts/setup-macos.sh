#!/usr/bin/env bash
# Install dependencies for Bind.Ingestion on macOS (Apple Silicon).
# Usage: bash scripts/setup-macos.sh
set -euo pipefail

echo "==> Checking Homebrew"
if ! command -v brew >/dev/null 2>&1; then
  echo "Homebrew not found. Install it at https://brew.sh then run again." >&2
  exit 1
fi

echo "==> Installing Pandoc (DOCX/RTF/ODT/EPUB/HTML -> Markdown)"
brew list pandoc >/dev/null 2>&1 || brew install pandoc

echo "==> Installing Tesseract + Vietnamese pack (OCR for scanned PDFs)"
brew list tesseract >/dev/null 2>&1 || brew install tesseract
brew list tesseract-lang >/dev/null 2>&1 || brew install tesseract-lang   # includes vie, eng

echo "==> (Optional) Poppler — supports rasterizing PDFs for full-page OCR"
brew list poppler >/dev/null 2>&1 || brew install poppler || true

echo "==> Installing Ollama (run LLMs locally via Metal)"
if ! command -v ollama >/dev/null 2>&1; then
  brew install ollama || brew install --cask ollama
fi

echo "==> Starting Ollama and pulling the default chat model (Qwen2.5-3B, ~1.9GB — light, personal use)"
echo "    (bump to qwen2.5:7b / qwen3:8b later for higher quality if you have the RAM)"
# Start the server in the background if it isn't already running
if ! curl -s http://localhost:11434/api/tags >/dev/null 2>&1; then
  echo "    -> open another terminal and run: ollama serve"
fi
ollama pull qwen2.5:3b || echo "Skipping pull (run 'ollama pull qwen2.5:3b' later)."

echo "==> Pulling the embeddings model for Graph-RAG (bge-m3 ~1.2GB, multilingual / good for Vietnamese)"
ollama pull bge-m3 || echo "Skipping pull (run 'ollama pull bge-m3' later)."

echo "==> Installing Docling (high-quality PDF -> Markdown CLI)"
if ! command -v docling >/dev/null 2>&1; then
  command -v pipx >/dev/null 2>&1 || brew install pipx || true
  if command -v pipx >/dev/null 2>&1; then
    pipx install docling || echo "Skipping docling install (run 'pipx install docling' later)."
  else
    pip3 install --user docling || echo "Skipping docling install (run 'pip3 install --user docling' later)."
  fi
  echo "    First conversion downloads Docling's layout/OCR models (hundreds of MB)."
  echo "    If Docling is missing, the pipeline falls back to PdfPig in-process automatically."
fi

echo "==> Checking .NET 8 SDK"
if ! command -v dotnet >/dev/null 2>&1 && [ ! -x "$HOME/.dotnet/dotnet" ]; then
  echo "No .NET 8 SDK found. Install: curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0"
fi

echo "==> Done. Try: dotnet run --project src/Bind.Ingestion.Cli -- <document-folder> -o out"
