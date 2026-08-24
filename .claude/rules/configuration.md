# Rule: Cấu hình & contract dữ liệu

Nơi đọc cấu hình và các contract phải giữ ổn định.

## Nguồn cấu hình

- **CLI:** [src/Bind.Ingestion.Cli/appsettings.json](../../src/Bind.Ingestion.Cli/appsettings.json) — section `Ai` (`Provider`, `Model`) và `Rag` (`Embeddings.Dimensions`, `SqliteVecPath`, `Retrieval`…).
- **Desktop:** lựa chọn Local/Cloud lưu ở `~/Library/Application Support/BIND/settings.json` (giữ qua update).
- **API keys** đọc từ env khi không có trong config: `ANTHROPIC_API_KEY`, `OPENAI_API_KEY`, `GEMINI_API_KEY`. **Không hard-code, không log key.**
- **Đường vector search:** đặt native binary `vec0.{dylib,dll,so}` cạnh app hoặc trỏ `Rag:SqliteVecPath` / `SQLITE_VEC_PATH`.

## Bẫy quan trọng: số chiều embedding

`bge-m3` = **1024d**, Gemini `gemini-embedding-001` = **768d** (model gốc mặc định 3072d, app chủ động truncate về 768d qua tham số `dimensions` trong request OpenAI-compat — xem `OpenAiCompatibleEmbeddingModel` trong [IEmbeddingModel.cs](../../src/Bind.Rag/Embeddings/IEmbeddingModel.cs)). Đổi model embedding (kể cả chuyển Local↔Cloud) là **đổi số chiều → phải clear index & re-ingest**. **Không bao giờ trộn vector khác chiều trong cùng `rag.db`.**

**Lịch sử:** model Gemini cũ `text-embedding-004` đã bị Google khai tử 2026-01-14, và model chat `gemini-2.0-flash` bị khai tử 2026-03-31 — nếu thấy lỗi 404 khi gọi Gemini, khả năng cao là đang dùng model id đã hết hạn (kiểm tra lại [ai.google.dev/api/models](https://ai.google.dev/api/models) để lấy id hiện hành thay vì tin tưởng các hằng số cứng trong code mãi mãi đúng).

## Contract output (giữ ổn định, cân nhắc tương thích ngược)

Mỗi tài liệu → một `<slug>.md` = **YAML frontmatter + body Markdown**; ảnh nhúng ở `<slug>_assets/`; tùy chọn `<slug>.chunks.json`. Đổi schema frontmatter phải cân nhắc dữ liệu đã ingest trước đó.
