# Marker PDF service

Chuyển **PDF → Markdown chất lượng cao** (layout, bảng, công thức, ảnh) bằng
[`marker-pdf`](https://github.com/VikParuchuri/marker), phục vụ pipeline ingestion
của RAG-DESKTOP qua HTTP. Chạy tách biệt với .NET để tận dụng **GPU** và Python 3.10.

## Chạy

### GPU box (khuyến nghị) — Docker
```bash
docker build -t bind-marker services/marker-pdf
docker run --gpus all -p 8100:8100 bind-marker
```

### Máy local (venv)
```bash
bash services/marker-pdf/run.sh          # tự chọn cuda > mps > cpu
# ép device:
TORCH_DEVICE=cuda bash services/marker-pdf/run.sh
TORCH_DEVICE=mps  bash services/marker-pdf/run.sh   # Apple Silicon
```
Cần **Python 3.10+**. Lần đầu tải torch + model của Marker khá lớn (vài GB).

## API

- `GET /health` → `{ status, device, cuda_available, model_loaded, load_error }`
- `POST /convert` — multipart, field `file` là PDF → `{ markdown, images, metadata }`
  ```bash
  curl -F file=@sample.pdf http://localhost:8100/convert | jq '.metadata'
  ```
- `POST /convert-path` — `{ "path": "/abs/đường-dẫn.pdf" }` (chỉ khi service thấy được file trên cùng máy).

`images` là map `{ "tên-file": "<base64 PNG>" }` — .NET ghi ra thư mục `<slug>_assets/`
và rewrite tham chiếu trong Markdown.

## Cấu hình (env)

| Biến | Mặc định | Ý nghĩa |
|------|----------|---------|
| `TORCH_DEVICE` | auto (`cuda`>`mps`>`cpu`) | Thiết bị chạy model |
| `PORT` | `8100` | Cổng HTTP |

## Ghi chú
- Model nạp **một lần** lúc khởi động; conversion chạy tuần tự (một GPU) trong thread riêng.
- Phía .NET (`MarkerPdfExtractor`) mặc định gọi service này cho `.pdf`; nếu service
  không chạy, tự **fallback** về bộ trích PdfPig in-process (đặt `Marker:FallbackToPdfPig`).
