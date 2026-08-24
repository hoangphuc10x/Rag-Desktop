# Rule: API endpoint của desktop backend

Danh sách endpoint do Kestrel phục vụ, định nghĩa trong [Program.cs](../../src/Bind.Ingestion.Desktop/Program.cs). Chỉ phục vụ localhost — không mở rộng bề mặt tấn công không cần thiết.

| Endpoint | Vai trò |
|---|---|
| `GET /api/status` | Trạng thái app / khả dụng của AI, embeddings |
| `POST /api/convert` | Ingest tài liệu theo đường dẫn |
| `POST /api/upload` | Upload file rồi ingest |
| `POST /api/rag/ask` | Hỏi–đáp RAG (vector search + LLM) |
| `GET /api/rag/stats` | Thống kê index |
| `POST /api/rag/reset` | Xóa index (dùng khi đổi số chiều embedding) |
| `GET /api/docs` | Liệt kê docs/*.md |
| `GET /api/docs/outline` | TOC/heading của một tài liệu |
| `POST /api/summarize` | Tóm tắt cả tài liệu hoặc một mục |
| `POST /api/find-sources` | Truy nguồn web (cần model grounding) |
| `GET\|POST /api/setup` | Đọc/ghi lựa chọn Local vs Cloud |
| `GET /api/setup/ollama[/pull]` | Phát hiện Ollama & tải model |
| `GET /api/update/check` · `POST /api/update/apply` | Auto-update (Velopack) |
| `POST /api/reveal` | Mở file trong file manager |
