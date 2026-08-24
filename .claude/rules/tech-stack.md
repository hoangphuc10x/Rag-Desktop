# Rule: Nền tảng & lựa chọn công nghệ

Stack chính thức của dự án. Khi thêm/đổi công nghệ phải cân nhắc bảng này và triết lý graceful degradation.

| Thành phần | Công nghệ | Ghi chú |
|---|---|---|
| Runtime "bộ não" | **.NET 8** (net8.0, SDK 8.0.400) | cross-platform, xem [global.json](../../global.json) |
| PDF → Markdown | **Docling CLI** (`pip install docling`) | chất lượng cao (layout/bảng/công thức/ảnh); fallback **PdfPig** in-process |
| DOCX → MD | **Pandoc** | qua subprocess |
| Excel/CSV | extractor riêng (XlsxExtractor) | `.doc/.xls` cũ **không** hỗ trợ trực tiếp |
| OCR | **Tesseract CLI** (+ `vie`) | optional, cho ảnh trong PDF scan |
| Vector store | **SQLite + sqlite-vec** | 1 file `rag.db`, không cần server; fallback cosine C# |
| Embeddings | **Ollama `bge-m3`** (1024d) | đa ngữ, tốt cho tiếng Việt; hoặc Gemini `gemini-embedding-001` (truncate MRL về 768d) |
| Chat/metadata/trả lời | Local (Ollama/LM Studio, OpenAI-compat) **hoặc** Cloud (Anthropic SDK / OpenAI / Gemini) | chọn qua `--provider` hoặc Settings |
| Desktop shell | **Photino** + Kestrel | |
| UI | **React 18 + Vite 5 + TypeScript**, `marked` để render MD | web/ |
| Test | **xUnit** | tests/ |
| Auto-update | **Velopack** + GitHub Actions | [.github/workflows/release.yml](../../.github/workflows/release.yml) |
