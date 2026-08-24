# Rule: Tầm nhìn sản phẩm, trạng thái & hướng phát triển

Định hướng dài hạn để mọi quyết định kỹ thuật bám theo, cùng bối cảnh những gì đang làm dở và các hướng mở rộng đã có sẵn abstraction.

## Tầm nhìn sản phẩm

Hướng tới một **app desktop dễ dùng cho người làm học thuật** (sinh viên, nghiên cứu sinh, nhà nghiên cứu), giúp họ:

- **Đọc – hiểu tài liệu PDF** nhanh và tiện: tóm tắt cả tài liệu hoặc từng chương/mục, hỏi–đáp bằng ngôn ngữ tự nhiên có trích dẫn.
- **Truy nguồn tài liệu**: tìm nguồn gốc trên web của thông tin để trích dẫn và kiểm chứng học thuật.
- **Chọn linh hoạt AI local hoặc AI key miễn phí**: chạy hoàn toàn offline (Ollama) để riêng tư & không tốn phí, hoặc dùng API key miễn phí (ví dụ Gemini free) khi cần chất lượng cao / web grounding — **người dùng tự chọn, không bắt buộc trả phí**.

Mọi tính năng mới nên đo bằng câu hỏi: *"Điều này có giúp một người học thuật đọc-hiểu tài liệu PDF hoặc truy nguồn dễ hơn không, mà vẫn giữ được lựa chọn local/miễn phí?"* Ưu tiên **tiện lợi, riêng tư, chi phí bằng 0 cho đường dùng cơ bản** (xem thêm nguyên tắc trong [RULE.md](../../RULE.md)).

## Đang có (thay đổi gần đây / chưa commit)

- **Bỏ knowledge graph (Graph-RAG → RAG thuần vector).** Trước đây mỗi chunk được LLM trích entities/relations (`GraphExtractor`) rồi dựng graph trong `rag.db` để mở rộng 1–2 hop lúc truy vấn. Đã gỡ bỏ: đối tượng dùng là hàng nghìn tài liệu học thuật phần lớn không liên quan nhau, có thể bị xoá bất kỳ lúc nào, nên chi phí (một lượt gọi LLM tuần tự mỗi chunk lúc ingest — bước chậm nhất, kèm rác bookkeeping khi xoá tài liệu do entity/relation bị nhiều doc chia sẻ) không đáng so với lợi ích (graph chỉ hữu ích khi nhiều tài liệu thật sự chia sẻ entity). Vector search theo chunk (embed câu hỏi → cosine top-k → LLM trả lời kèm trích dẫn) đã đủ cho mục tiêu hỏi–đáp nhanh trên tài liệu — xem [project-overview.md](project-overview.md) và [architecture.md](architecture.md). `RagIndexer`/`RagRetriever` thay thế `GraphRagIndexer`/`GraphRagRetriever`; `RagOptions.Retrieval` thay `RagOptions.Graph`.
- Tính năng **summarize**: `SummaryService`, `MarkdownOutline`, `DocsLibrary`.
- Tính năng **find web sources**: `WebSourceFinder`, `IGroundedChatModel`.
- **Cài đặt AI provider trong UI** (Local·Ollama ⇄ Cloud·Gemini free key) + hướng dẫn lấy Gemini API key: `UserSettings`/`SettingsStore`, `/api/setup`, `SettingsPanel`/`GuideDrawer` — chi tiết ở [ui-ux.md](ui-ux.md#cài-đặt-ai-provider-đã-có).

## Hướng tới (chưa làm)

- **Hoàn thiện redesign UI kiểu NotebookLM**: layout 3 vùng (Nguồn/Chat/Studio) + xuất nội dung AI + xem lại tài liệu đã có — **đã xong**. Còn thiếu: xoá tài liệu kèm cascade embedding, xem file gốc (PDF/Word) cạnh Markdown — xem backlog chi tiết ở [ui-ux.md](ui-ux.md).
- **Reranker** cho retrieval.
- **Florence-2 image captioning** — `IImageCaptioner` đã có interface, chưa có impl mạnh.
- **OCR full-page** qua poppler (hiện chỉ OCR ảnh nhúng trong PDF).
- **Embed GGUF trực tiếp** bằng **LLamaSharp** cho bản Windows — chỉ cần thêm `IChatModel` mới + đăng ký ở `ChatModelFactory`, phần còn lại của pipeline không đổi.

> Khi bắt đầu một task, luôn đối chiếu [README.md](../../README.md) + code thực tế trước khi giả định.
