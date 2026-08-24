# Rule: Tổng quan dự án

Mục đích cốt lõi, tính năng và cách dùng của app. Đọc trước tiên để nắm bản chất hệ thống.

## App này là gì

**Bind (RAG-DESKTOP)** là một **hệ thống RAG chạy trên desktop (offline-first)**, giải quyết hai bài toán liền mạch:

1. **Ingestion (Nạp tài liệu):** biến tài liệu thô — chủ yếu **PDF**, ngoài ra **Word / Excel / CSV / HTML / Markdown / text** — thành **Markdown sạch, thân thiện với AI**, kèm **YAML frontmatter** (metadata: title, summary, tags, entities, language, sha256, page/word count, model đã dùng…). Ảnh nhúng được tách ra thư mục `_assets/`.

2. **RAG (Hỏi–đáp có trích dẫn):** trong lúc ingest, mỗi tài liệu được **chunk → embed → lưu vào SQLite** làm vector index. Khi người dùng hỏi bằng ngôn ngữ tự nhiên: `câu hỏi → embed → vector search top-k chunk → LLM trả lời kèm trích dẫn nguồn [n]`. Không dựng knowledge graph (entity/relation) — tài liệu học thuật thường không liên quan đến nhau và có thể bị xoá bất kỳ lúc nào, nên phần graph (thêm một lượt gọi LLM tuần tự mỗi chunk, chỉ đáng giá khi có nhiều tài liệu chia sẻ entity) không đáng chi phí; vector search theo từng tài liệu đã đủ cho mục tiêu hỏi–đáp nhanh.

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
