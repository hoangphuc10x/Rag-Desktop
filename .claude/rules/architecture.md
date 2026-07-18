# Rule: Kiến trúc & luồng xử lý

Bản đồ solution để định vị code và hai luồng chính. Đọc kỹ trước khi sửa bất kỳ tầng nào.

## Cấu trúc solution

```
src/Bind.Ingestion/            # Thư viện ingestion lõi (cross-platform, KHÔNG phụ thuộc RAG)
  Abstractions/Interfaces.cs   # IDocumentExtractor, IChatModel, IGroundedChatModel,
                               #   IImageCaptioner, IOcrEngine, IMetadataEnricher
  Extraction/                  # DoclingExtractor(CLI→PdfPig) · PdfExtractor · Pandoc · Xlsx · PlainText
                               #   ExtractorSelector (chọn extractor theo đuôi file)
  Ocr/                         # TesseractCliOcrEngine (optional)
  Ai/                          # local(OpenAI-compat) · Anthropic(SDK) · Gemini + ChatModelFactory
  Metadata/                    # HeuristicMetadataEnricher (luôn chạy) + AiMetadataEnricher (khi có AI)
  Markdown/                    # MarkdownRenderer · FrontmatterWriter(YamlDotNet) · MarkdownOutline (TOC/section)
  Chunking/MarkdownChunker.cs  # cắt chunk theo ký tự + overlap
  Pipeline/IngestionPipeline.cs# orchestrator: file → .md (+ .chunks.json)
  Models/                      # IngestionOptions, DocumentModels

src/Bind.Rag/                  # "Bộ não" Graph-RAG (tham chiếu Bind.Ingestion)
  Embeddings/                  # IEmbeddingModel + OpenAiCompatibleEmbeddingModel
  Store/RagStore.cs            # SQLite + sqlite-vec (fallback cosine)
  Indexing/                    # GraphExtractor (LLM triple) + GraphRagIndexer
  Query/                       # GraphRagRetriever · AnswerService · SummaryService · WebSourceFinder
  RagService.cs                # facade: Index + Ask + Stats + Reset

src/Bind.Ingestion.Cli/        # CLI: bind-ingest (+ ask)
src/Bind.Ingestion.Desktop/    # Photino + Kestrel API + React (build vào wwwroot)
  Program.cs                   # định nghĩa các endpoint /api/*
  Runner.cs                    # cầu nối UI ↔ pipeline; ghi .md ra docs/
  DocsLibrary.cs               # liệt kê docs/*.md cho tính năng summarize (+ chống path traversal)
  Updater.cs / UserSettings.cs / Program.cs setup flow
tests/Bind.Ingestion.Tests/    # xUnit: ingestion + RAG store/extractor + MarkdownOutline
web/                           # React UI (App.tsx, api.ts)
scripts/                       # setup-macos.sh, run-desktop.sh, publish.sh, package-release.sh
docs/                          # nơi desktop app ghi .md đã convert
```

## Ranh giới phụ thuộc (bất biến)

- `Bind.Ingestion` là **lõi cross-platform, KHÔNG được phụ thuộc `Bind.Rag`**.
- `Bind.Rag` phụ thuộc `Bind.Ingestion`, **không ngược lại**.
- CLI và Desktop dùng chung facade `RagService` + `IngestionPipeline` — **không nhân bản logic**.

## Luồng Ingest

[IngestionPipeline.IngestFileAsync](../../src/Bind.Ingestion/Pipeline/IngestionPipeline.cs):
```
chọn extractor → extract → heuristic metadata → tách & ghi ảnh (_assets, rewrite ref)
→ render Markdown → (nếu bật AI) AI metadata → ghi <slug>.md (frontmatter + body)
→ (nếu --chunks) ghi .chunks.json
→ (nếu index) chunk → GraphExtractor (entities/relations) → embed → RagStore (SQLite)
```

## Luồng Ask

[RagService](../../src/Bind.Rag/RagService.cs) → AnswerService:
```
embed câu hỏi → vector search chunks + entities → mở rộng 1–2 hop trên graph
→ gom context → LLM trả lời KÈM trích dẫn [n]
```

Khi mở rộng: ưu tiên đọc interface trong [Interfaces.cs](../../src/Bind.Ingestion/Abstractions/Interfaces.cs) để biết ranh giới abstraction.
