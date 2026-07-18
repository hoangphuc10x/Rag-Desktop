# Rule: Tổng quan dự án

Mục đích cốt lõi, tính năng và cách dùng của app. Đọc trước tiên để nắm bản chất hệ thống.

## App này là gì

**Bind (RAG-DESKTOP)** là một **hệ thống RAG chạy trên desktop (offline-first)**, giải quyết hai bài toán liền mạch:

1. **Ingestion (Nạp tài liệu):** biến tài liệu thô — chủ yếu **PDF**, ngoài ra **Word / Excel / CSV / HTML / Markdown / text** — thành **Markdown sạch, thân thiện với AI**, kèm **YAML frontmatter** (metadata: title, summary, tags, entities, language, sha256, page/word count, model đã dùng…). Ảnh nhúng được tách ra thư mục `_assets/`.

2. **Graph-RAG (Hỏi–đáp có trích dẫn):** trong lúc ingest, mỗi tài liệu được **chunk → LLM trích entities/relations → embed → lưu vào SQLite**, dựng nên một **knowledge graph nhẹ (LightRAG)** + vector index. Khi người dùng hỏi bằng ngôn ngữ tự nhiên: `câu hỏi → embed → vector search → mở rộng 1–2 hop trên graph → LLM trả lời kèm trích dẫn nguồn [n]`.

## Tính năng phái sinh

Hai tính năng đọc thẳng file `.md` có cấu trúc (không dùng chunk phẳng):
- **Summarize:** tóm tắt cả tài liệu hoặc một chương/mục cụ thể (map-reduce khi dài).
- **Find web sources:** truy nguồn gốc thông tin trên Internet (chỉ khi dùng model có web grounding — Gemini + Google Search).

## Triết lý xuyên suốt

**Graceful degradation.** Thiếu Docling → fallback PdfPig. Thiếu sqlite-vec → cosine trong C#. Thiếu AI/embeddings/OCR → vẫn ingest được Markdown, chỉ giảm tính năng. **Không bao giờ để một dependency vắng mặt làm sập cả pipeline.** (Chi tiết ràng buộc phát triển: xem [RULE.md](../../RULE.md).)

## Đối tượng người dùng

Cá nhân/nhóm nhỏ xử lý tài liệu nội bộ (cả tài liệu **tiếng Việt và tiếng Anh**), ưu tiên chạy **local, miễn phí, không rò rỉ dữ liệu**.

## Hai cách dùng

- **Desktop app:** cửa sổ native = **Photino** (WKWebView trên Mac) + UI **React/Vite** + backend **.NET Kestrel** gọi thẳng pipeline. Kéo-thả tài liệu để ingest, tab Q&A để hỏi. Tự cập nhật qua **Velopack + GitHub Releases**.
- **CLI:** `bind-ingest <path>` để ingest, `bind-ingest ask "..."` để hỏi.

Cả hai chạy trên **macOS (Apple Silicon)** và **Windows**.
