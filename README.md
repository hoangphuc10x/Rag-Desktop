# Bind — RAG-DESKTOP (Graph-RAG)

Hệ **RAG cho desktop**: nạp **PDF / Word / Excel / CSV / HTML / Markdown / text** (chủ yếu **PDF**) →
**Markdown + YAML frontmatter** thân thiện AI, **tự gán metadata**, đồng thời **dựng knowledge graph**
(thực thể + quan hệ) và vector index — rồi **hỏi–đáp** bằng ngôn ngữ tự nhiên, trả lời **kèm trích dẫn nguồn**.

- **.NET 8** là bộ não RAG (điều phối extract, dựng graph, embedding, retrieval, trả lời) — chạy **macOS (Apple Silicon)** lẫn Windows.
- **PDF xử lý bằng service Python riêng** (`services/marker-pdf`): FastAPI + **marker-pdf**, **Python 3.10**, chạy **GPU** — chất lượng cao hơn hẳn (layout, bảng, công thức, ảnh). Nếu service không chạy → tự **fallback** PdfPig in-process.
- **Graph-RAG kiểu nhẹ (LightRAG)**: mỗi chunk được LLM trích (thực thể, quan hệ); truy vấn = vector search → mở rộng 1–2 hop trong đồ thị → LLM trả lời có trích dẫn.
- **Store nhúng**: **SQLite + sqlite-vec** (một file `rag.db`, không cần server). Không có binary sqlite-vec thì tự dùng cosine trong C#.
- **Embeddings**: **Ollama `bge-m3`** (1024d, đa ngôn ngữ / tiếng Việt tốt) qua endpoint OpenAI-compatible.
- **AI trả lời/metadata**: local (Ollama/LM Studio) hoặc cloud (Anthropic SDK, OpenAI, Gemini).
- Suy giảm mượt mà: thiếu Marker/AI/OCR/embeddings vẫn nạp được Markdown; chỉ giới hạn phần truy vấn.

Dùng theo **2 cách**: **app desktop** (kéo–thả nạp tài liệu, tab **Hỏi–đáp**) hoặc **CLI** (`bind-ingest` để nạp, `bind-ingest ask` để hỏi).

## Kiến trúc tổng thể

```
Desktop (Photino + React) / CLI
  ├── Nạp tài liệu:  file → (PDF? → Python Marker) → Markdown → chunk
  │                  → LLM trích thực thể/quan hệ → embed → SQLite (nodes/edges/chunks/vec)
  └── Hỏi–đáp:        câu hỏi → embed → vector search + mở rộng đồ thị → LLM trả lời + trích dẫn
        │ HTTP                                   │ OpenAI-compat (chat + /v1/embeddings)
        ▼                                        ▼
  services/marker-pdf (FastAPI, py3.10, GPU)   Ollama: bge-m3 (embed) · qwen/claude (chat)
```

---

## 0. Chạy app desktop (cửa sổ) — nhanh nhất

App desktop = **Photino** (cửa sổ native, dùng WKWebView trên Mac) + giao diện **React/Vite** + backend **.NET (Kestrel)**
gọi thẳng pipeline Ingestion. Chạy trên **cả macOS lẫn Windows**.

```bash
bash scripts/run-desktop.sh
```

Lần đầu script tự `npm install` + build React vào `wwwroot`, rồi mở cửa sổ **BIND — Ingestion**. Trong app:
1. Dán đường dẫn một **file** hoặc **thư mục** tài liệu (hoặc **kéo–thả** tệp vào ô).
2. Chọn tuỳ chọn: AI on/off, OCR, `.chunks`, nhà cung cấp AI + model.
3. Bấm **Chuyển đổi →**. Xem danh sách kết quả, click từng file để xem Markdown đã render + metadata.

> Không mở được cửa sổ (máy chủ/headless)? Chạy `bash scripts/run-desktop.sh --server` rồi mở URL in ra bằng trình duyệt.

---

## 1. Cài đặt phụ thuộc

```bash
bash scripts/setup-macos.sh
```

Script cài: **pandoc** (DOCX→MD), **tesseract + vie** (OCR), **poppler** (tuỳ chọn), **ollama** + kéo `qwen3:8b`.
Cần **.NET 8 SDK** (`dotnet --version` ≥ 8). Nếu chưa có:

```bash
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0
export PATH="$HOME/.dotnet:$PATH"
```

## 2. Build & test

```bash
dotnet build Bind.Ingestion.sln -c Release
dotnet test  Bind.Ingestion.sln
```

## 3. Chạy

```bash
# Nạp cả một thư mục (đệ quy) → Markdown + lập chỉ mục Graph-RAG (Ollama qwen + bge-m3)
dotnet run --project src/Bind.Ingestion.Cli -- ./tai-lieu -o ./out

# Hỏi–đáp trên corpus đã nạp (dùng cùng --db với thư mục out)
dotnet run --project src/Bind.Ingestion.Cli -- ask "WOHHUP phụ trách phần nào?" --db ./out/rag.db

# Chỉ chuyển đổi, không lập chỉ mục RAG
dotnet run --project src/Bind.Ingestion.Cli -- ./bao-cao.pdf -o ./out --no-index

# Lập chỉ mục vector nhưng bỏ trích thực thể/quan hệ (nhanh hơn, ít gọi LLM)
dotnet run --project src/Bind.Ingestion.Cli -- ./tai-lieu --no-graph

# Dùng Claude cloud để sinh metadata + trích graph
export ANTHROPIC_API_KEY=sk-ant-...
dotnet run --project src/Bind.Ingestion.Cli -- ./tai-lieu --provider anthropic --model claude-opus-4-8
```

> **PDF chất lượng cao:** chạy service Marker trước (GPU, Python 3.10):
> `bash scripts/run-marker.sh`. Không chạy cũng được — pipeline tự fallback PdfPig.
> **Embeddings:** cần `ollama pull bge-m3` và `ollama serve` cho phần lập chỉ mục & hỏi–đáp.

Sau khi build có thể gọi thẳng launcher:
```bash
./src/Bind.Ingestion.Cli/bin/Release/net8.0/bind-ingest ./tai-lieu -o ./out
```

### Tuỳ chọn CLI

| Cờ | Ý nghĩa |
|----|---------|
| `-o, --out <dir>` | Thư mục đầu ra (mặc định `./out`) |
| `--provider <p>` | `local` \| `openai` \| `anthropic` \| `gemini` \| `none` |
| `--model <id>` | Model id (vd `qwen3:8b`, `claude-opus-4-8`, `gpt-4o-mini`, `gemini-2.0-flash`) |
| `--base-url <url>` | Endpoint local (mặc định `http://localhost:11434/v1`) |
| `--no-ai` | Bỏ AI, chỉ heuristic |
| `--ocr` / `--no-ocr` | Bật/tắt OCR cho PDF scan (mặc định bật) |
| `--overwrite` / `--no-overwrite` | Ghi đè hay bỏ qua file đã có (mặc định ghi đè) |
| `--no-recursive` | Không đệ quy thư mục con |
| `--chunks` | Xuất sidecar `.chunks.json` |
| `--no-index` | Chỉ chuyển đổi, không lập chỉ mục Graph-RAG |
| `--no-graph` | Lập chỉ mục vector, bỏ trích thực thể/quan hệ bằng LLM |
| `--db <path>` | File SQLite cho Graph-RAG (mặc định `<out>/rag.db`) |
| `--top-k <n>` | Số chunk truy hồi khi `ask` (mặc định 12) |
| `-v, --verbose` | Log debug |

## 4. Cấu hình (`appsettings.json`)

Nằm trong `src/Bind.Ingestion.Cli/appsettings.json`. Ví dụ đổi sang Claude:

```json
{
  "Ai": { "Provider": "anthropic", "Model": "claude-opus-4-8" }
}
```

> **Chọn model theo máy (Apple M2 Pro, 16GB unified):**
> - `qwen3:8b` (Q4 ~5GB) — **khuyến nghị**, cân bằng chất lượng/RAM.
> - `qwen3:14b` (~9GB) — chạy được nhưng sát RAM, nên tắt bớt app khác.
> - `qwen3:4b` — nhẹ, nhanh, cho máy yếu hoặc khi ưu tiên tốc độ.
>
> **Cloud (metadata rẻ, khối lượng lớn):** Anthropic mặc định `claude-opus-4-8`; nếu cần **rẻ hơn** cho
> hàng nghìn tài liệu, đổi `Model` sang `claude-haiku-4-5-20251001`.

API key đọc từ biến môi trường khi không đặt trong config: `ANTHROPIC_API_KEY`, `OPENAI_API_KEY`, `GEMINI_API_KEY`.

## 5. Định dạng đầu ra

Mỗi file nguồn → một `<slug>.md`:

```markdown
---
title: Kết cấu thép nhà xưởng
summary: Tài liệu mô tả hệ kết cấu thép chính…
document_type: report
language: vi
tags: [kết-cấu, thép, nhà-xưởng]
keywords: [dầm H, bu lông, tải trọng]
entities: [WOHHUP, Nguyễn Văn A]
source_file: ket-cau.pdf
source_sha256: b5cbd1…
page_count: 12
word_count: 3421
ingested_at: 2026-07-01T05:35:35Z
metadata_model: local:qwen3:8b
---

# Nội dung tài liệu ở dạng Markdown…
```

Ảnh nhúng được lưu vào `<slug>_assets/` và tham chiếu bằng `![](…)`. Với `--chunks`, có thêm `<slug>.chunks.json`.

## 6. Kiến trúc

```
src/Bind.Ingestion/            # thư viện lõi ingestion (cross-platform)
  Abstractions/                # IDocumentExtractor, IChatModel, IOcrEngine, IMetadataEnricher
  Extraction/                  # MarkerPdfExtractor(HTTP→Python) · PdfExtractor(PdfPig, fallback) · Pandoc · Xlsx · PlainText
  Ocr/                         # TesseractCliOcrEngine (tuỳ chọn)
  Ai/                          # local(OpenAI-compat) · Anthropic(SDK) · Gemini + ChatModelFactory · MarkerOptions
  Metadata/                    # HeuristicMetadataEnricher + AiMetadataEnricher
  Markdown/                    # MarkdownRenderer + FrontmatterWriter(YamlDotNet)
  Chunking/                    # MarkdownChunker
  Pipeline/                    # IngestionPipeline (điều phối chuyển đổi)
src/Bind.Rag/                  # bộ não Graph-RAG (ref Bind.Ingestion)
  Embeddings/                  # IEmbeddingModel + OpenAiCompatibleEmbeddingModel (Ollama bge-m3)
  Store/                       # RagStore (SQLite + sqlite-vec, fallback cosine C#)
  Indexing/                    # GraphExtractor (LLM triple) + GraphRagIndexer
  Query/                       # GraphRagRetriever + AnswerService
  RagService.cs                # facade: index + ask + stats + reset
src/Bind.Ingestion.Cli/        # CLI: nạp (bind-ingest) + hỏi (bind-ingest ask)
src/Bind.Ingestion.Desktop/    # Photino + Kestrel API (/api/convert, /api/rag/*) + React (web/)
services/marker-pdf/           # service Python (FastAPI + marker-pdf, GPU) cho PDF→Markdown
tests/Bind.Ingestion.Tests/    # xUnit (ingestion + RAG store/extractor/marker)
```

- **Nạp:** extract → heuristic metadata → lưu ảnh & rewrite → render Markdown → AI metadata → ghi `.md` → **chunk → trích thực thể/quan hệ → embed → lưu SQLite**.
- **Hỏi:** embed câu hỏi → vector search chunks + entities → mở rộng đồ thị 1–2 hop → gom ngữ cảnh → LLM trả lời **kèm trích dẫn `[n]`**.

## 7. Nhúng LLM trực tiếp bằng LLamaSharp (cho bản Windows)

Mặc định pipeline dùng endpoint OpenAI-compatible (Ollama) vì trên Mac nó tự chạy Metal, ổn định và dễ đổi model.
Để **nhúng thẳng GGUF vào tiến trình** (đúng stack WOHHUP: LLamaSharp + Vulkan trên Windows / Metal trên Mac),
chỉ cần thêm một lớp hiện thực `IChatModel` mới rồi đăng ký trong `ChatModelFactory` — phần còn lại của pipeline
không đổi:

```csharp
// dotnet add package LLamaSharp ; và backend: LLamaSharp.Backend.Vulkan (Windows) hoặc .Metal (macOS)
public sealed class LlamaSharpChatModel : IChatModel { /* nạp GGUF, StatelessExecutor, sinh text */ }
```

## Ghi chú
- Định dạng nhị phân cũ **`.doc` / `.xls`** không hỗ trợ trực tiếp — hãy lưu lại thành `.docx` / `.xlsx`.
- OCR hiện chạy trên ảnh nhúng của trang PDF; để OCR trang scan toàn ảnh chất lượng cao hơn, cài `poppler`
  (raster hoá) — sẽ bổ sung ở bản sau.
- **sqlite-vec**: nếu có binary native (`vec0.{dylib,dll,so}`) đặt cạnh app hoặc trỏ qua `Rag:SqliteVecPath`/`SQLITE_VEC_PATH`, vector search chạy trong SQLite; nếu không, tự dùng cosine brute-force trong C# (đủ nhanh cho quy mô desktop).
- **Đổi model embeddings**: bge-m3 = **1024 chiều**. Nếu đổi sang `nomic-embed-text` (768) phải sửa `Rag:Embeddings:Dimensions` và **nạp lại** store (`bind-ingest ask`/UI → “Xoá chỉ mục” rồi nạp lại).
- **Chi phí**: trích thực thể/quan hệ gọi LLM mỗi chunk. Corpus lớn nên dùng model local (qwen) hoặc `claude-haiku-4-5-20251001`; hoặc `--no-graph` để chỉ vector.
- Reranker / Florence-2 (caption ảnh) là hướng nâng cấp tiếp theo, chưa nằm trong bản này.
