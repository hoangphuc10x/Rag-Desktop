# Rule: Tầm nhìn sản phẩm, trạng thái & hướng phát triển

Định hướng dài hạn để mọi quyết định kỹ thuật bám theo, cùng bối cảnh những gì đang làm dở và các hướng mở rộng đã có sẵn abstraction.

## Tầm nhìn sản phẩm

Hướng tới một **app desktop dễ dùng cho người làm học thuật** (sinh viên, nghiên cứu sinh, nhà nghiên cứu), giúp họ:

- **Đọc – hiểu tài liệu PDF** nhanh và tiện: tóm tắt cả tài liệu hoặc từng chương/mục, hỏi–đáp bằng ngôn ngữ tự nhiên có trích dẫn.
- **Truy nguồn tài liệu**: tìm nguồn gốc trên web của thông tin để trích dẫn và kiểm chứng học thuật.
- **Chọn linh hoạt AI local hoặc AI key miễn phí**: chạy hoàn toàn offline (Ollama) để riêng tư & không tốn phí, hoặc dùng API key miễn phí (ví dụ Gemini free) khi cần chất lượng cao / web grounding — **người dùng tự chọn, không bắt buộc trả phí**.

Mọi tính năng mới nên đo bằng câu hỏi: *"Điều này có giúp một người học thuật đọc-hiểu tài liệu PDF hoặc truy nguồn dễ hơn không, mà vẫn giữ được lựa chọn local/miễn phí?"* Ưu tiên **tiện lợi, riêng tư, chi phí bằng 0 cho đường dùng cơ bản** (xem thêm nguyên tắc trong [RULE.md](../../RULE.md)).

## Đang có (thay đổi gần đây / chưa commit)

- Tính năng **summarize**: `SummaryService`, `MarkdownOutline`, `DocsLibrary`.
- Tính năng **find web sources**: `WebSourceFinder`, `IGroundedChatModel`.

## Hướng tới (chưa làm)

- **Reranker** cho retrieval.
- **Florence-2 image captioning** — `IImageCaptioner` đã có interface, chưa có impl mạnh.
- **OCR full-page** qua poppler (hiện chỉ OCR ảnh nhúng trong PDF).
- **Embed GGUF trực tiếp** bằng **LLamaSharp** cho bản Windows — chỉ cần thêm `IChatModel` mới + đăng ký ở `ChatModelFactory`, phần còn lại của pipeline không đổi.

> Khi bắt đầu một task, luôn đối chiếu [README.md](../../README.md) + code thực tế trước khi giả định.
