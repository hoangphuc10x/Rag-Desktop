# Rule: Build / Test / Run

Lệnh chuẩn để build, kiểm thử và chạy app. Chạy build + test trước khi coi một thay đổi là hoàn thành.

```bash
dotnet build Bind.Ingestion.sln -c Release
dotnet test  Bind.Ingestion.sln
bash scripts/run-desktop.sh            # mở cửa sổ desktop (tự npm install + build React lần đầu)
bash scripts/run-desktop.sh --server   # chế độ headless, mở URL trên browser
```

## Yêu cầu môi trường

- **.NET 8 SDK** (bắt buộc).
- Để dùng đầy đủ: `ollama serve` + `ollama pull bge-m3` (embeddings).
- Tùy chọn: `pip install docling` (PDF chất lượng cao — thiếu thì tự fallback PdfPig).

## Quy tắc kiểm chứng

- Thêm/sửa logic lõi (extractor, chunker, outline, store) → **thêm test xUnit** trong tests/ (mẫu `MarkdownOutlineTests`).
- Nếu test fail, **nói rõ** — không tuyên bố hoàn thành.
- Thay đổi có bề mặt runtime → **chạy thử thật** luồng bị ảnh hưởng (desktop hoặc CLI), không chỉ dựa vào compile.
