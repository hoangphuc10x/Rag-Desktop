# Rule: Định hướng UI/UX (kiểu NotebookLM)

Mục tiêu trải nghiệm cho `web/` (React UI trong desktop app) và backlog triển khai. Đọc file này trước khi sửa `web/src/App.tsx`, `web/src/styles.css`, hoặc thêm endpoint phục vụ UI.

## Nguyên tắc

- **Đơn giản, dễ nhìn kiểu giao diện chat của Claude / NotebookLM**: đây là yêu cầu ưu tiên hàng đầu, không chỉ là "gợi ý phong cách". Nhiều khoảng trắng, ít viền/khung/đường kẻ thừa, typography rõ ràng dễ đọc, bảng màu trung tính dịu mắt, bố cục tập trung vào **nội dung** (đoạn chat, câu trả lời, tài liệu) chứ không phải trang trí UI. Tránh nhồi nhét nhiều nút/badge/panel cùng lúc trên một màn hình — nếu một tuỳ chọn không dùng thường xuyên, giấu vào menu/collapsed thay vì hiện mặc định.
- **Thân thiện kiểu NotebookLM/Claude**: một không gian làm việc duy nhất xoay quanh *nguồn tài liệu ↔ hội thoại/kết quả*, không bắt người dùng nhảy qua nhiều màn hình rời rạc để làm một việc.
- **Ít thao tác nhất có thể** cho mỗi hành động thường dùng (nạp tài liệu, hỏi, tóm tắt, xuất kết quả, xoá tài liệu) — ưu tiên 1 click/1 nút bấm tại chỗ hơn là mở form/điều hướng sang tab khác.
- **Không hy sinh tính năng đã có** để đổi lấy sự đơn giản — mọi tuỳ chọn nâng cao (provider, model, OCR, chunks…) vẫn phải truy cập được, chỉ cần không choán chỗ trung tâm màn hình (đưa vào panel phụ/menu thay vì phơi hết ra ngoài).
- Mọi nội dung do AI sinh ra (câu trả lời chat, tóm tắt, tìm nguồn web) là **sản phẩm của người dùng**. (Từng có nút "Xuất .md / Copy" riêng dưới mỗi turn — đã bỏ theo yêu cầu người dùng vì thừa/rối mắt, xem mục 1 ở Backlog; text trong bong bóng chat vẫn chọn/copy được bằng thao tác chuột chuẩn.)
- Giữ nguyên ngôn ngữ UI tiếng Việt. Từ khi có hệ theme sáng/tối (xem mục "Theme sáng/tối" bên dưới), **cả hai theme đều là chính thức** — không còn "bảng màu dark mặc định duy nhất" nữa; mọi CSS mới phải dùng biến `--bg/--panel/--text/--accent/…` trong `styles.css`, không hard-code hex, để tự hoạt động đúng ở cả 2 theme.

## Bố cục mục tiêu (3 vùng, giống NotebookLM)

```
┌─────────────┬───────────────────────────────┬────────────────┐
│  Nguồn       │        Vùng làm việc chính      │   Studio /      │
│ (Sources)    │  (chat hỏi–đáp / tóm tắt /      │  kết quả xuất   │
│              │   xem tài liệu khi chọn 1 nguồn) │                │
│  - danh sách │                                 │                 │
│    tài liệu  │                                 │                 │
│    đã import │                                 │                 │
│  - mỗi item: │                                 │                 │
│    toggle    │                                 │                 │
│    Markdown  │                                 │                 │
│    ⇄ PDF gốc │                                 │                 │
│  - nút Xoá   │                                 │                 │
└─────────────┴───────────────────────────────┴────────────────┘
```

Đây từng là hướng thay thế cho layout 3-tab cũ (Nạp tài liệu / Hỏi–đáp / Tóm tắt) — **mục 4 đã triển khai**, `App.tsx` không còn khái niệm tab nữa. Thứ tự ưu tiên còn lại nằm ở mục "Backlog" bên dưới; tick khi xong.

## Backlog (triển khai từng cái một)

- [x] ~~1. Xuất nội dung AI sinh ra.~~ **Đã làm rồi bỏ lại** theo yêu cầu người dùng: từng có nút "Xuất .md" + "Copy" (`ExportBar`) dưới mỗi turn, nhưng bị coi là thừa/rối mắt trong thực tế dùng — đã xoá hẳn component `ExportBar`, `exportFilename`, CSS `.exportbar` khỏi `App.tsx`/`styles.css`. Không tái tạo lại trừ khi được yêu cầu rõ ràng.
- [ ] **2. Xoá tài liệu đã import.** Danh sách tài liệu hiện ở panel **Nguồn** (`SourcesPanel`, component `.srcitem`, `docs` từ `/api/docs`) — cần thêm nút Xoá theo từng tài liệu (cạnh nút 👁 "Xem lại" đã có). Xoá phải:
  - xoá `<slug>.md` (+ `<slug>_assets/`, `<slug>.chunks.json` nếu có) khỏi `docs/`;
  - xoá cascade `documents/chunks` liên quan trong `rag.db` (`RagStore` đã có `DeleteDocumentBySourceNoLock` **private** — cần public hoá thành API, ví dụ `DeleteDocumentBySource(string sourcePath)` hoặc theo `docId`, để giải phóng vector/embedding thật sự chứ không chỉ ẩn khỏi UI). Không còn bảng entity/relation (đã bỏ knowledge graph — xem [project-overview.md](project-overview.md)) nên xoá theo doc chỉ còn 2 bảng, không cần dọn "mồ côi" chia sẻ giữa các tài liệu như trước;
  - endpoint mới, ví dụ `POST /api/docs/delete { path }` → trả `RagStats` mới để UI cập nhật ngay (gọi `onIngested`-kiểu callback để `SourcesPanel` tự refresh).
- [ ] **3. Giữ & xem được file gốc (PDF/Word/…) bên cạnh Markdown.** Hiện tại file upload bị ghi vào thư mục temp rồi mất sau khi ingest xong (`Program.cs` `/api/upload` dùng `Path.GetTempPath()`), nên nút 👁 "Xem lại" ở `SourcesPanel` (mở `Drawer` xem Markdown qua `/api/docs/content`, xem mục 4) chỉ xem được Markdown, chưa xem được file gốc. Cần:
  - copy file gốc vào `docs/` cạnh `<slug>.md` (ví dụ `<slug>_source.pdf`) khi ingest;
  - endpoint stream file gốc theo path an toàn (tái dùng kiểu `DocsLibrary.SafePath`, nhưng cho phép đuôi file gốc thay vì chỉ `.md`);
  - thêm toggle "Markdown ⇄ PDF gốc" trong `Drawer` xem tài liệu (đã có sẵn khung raw/rendered toggle ở đó, chỉ cần thêm chế độ thứ 3) — PDF gốc render bằng `<iframe>`/`<embed>`, không cần thư viện ngoài.
- [x] **4. Hợp nhất layout thành workspace 3 vùng kiểu NotebookLM.** `App.tsx` không còn 3 tab — layout hiện tại: `SourcesPanel` (trái, `.sources`) = nạp tài liệu (dropzone gọn + tuỳ chọn nâng cao thu trong `<details>`) + danh sách nguồn; `ChatPane` (giữa, `.askmain`) = một luồng chat **duy nhất**; `StudioPanel` (phải, `.studio`) = Tìm nguồn web + thống kê kho tri thức (tool Tóm tắt tài liệu tường minh đã bỏ khỏi Studio — xem mục "Composer tự nhận diện ý định", giờ tóm tắt tài liệu đã chọn cũng đi qua composer). Hỏi–đáp, tóm tắt, và tìm nguồn web đều đẩy kết quả vào **cùng một mảng `TimelineTurn[]`** ở giữa (kiểu `{kind:'ask'|'summary'|'sources', ...}`, render qua `TimelineItem`) — mọi thao tác đọc như một hội thoại liên tục, đúng cảm giác chat của Claude/NotebookLM thay vì nhảy màn hình. Xem lại một tài liệu đã ingest trước đó dùng endpoint mới `GET /api/docs/content` + `Drawer` bên phải (không che khuất phần còn lại).

## Composer tự nhận diện ý định (đã có)

`ChatPane` (`web/src/App.tsx`) không bắt người dùng phải bấm nút riêng cho tóm tắt/tìm nguồn — ô chat tự hiểu ý định bằng regex Việt/Anh (`SUMMARIZE_RE`, `SOURCE_RE`) khi submit:

- Tin nhắn dài (≥ `PASTE_MIN_LEN` ký tự) + có từ khoá "tóm tắt/summarize" → tóm tắt **chính đoạn văn bản vừa dán** qua `POST /api/summarize-text` (endpoint mới, gọi thẳng `SummaryService.SummarizeAsync(text, headingId: null, ct)` — tái dùng nguyên hàm đã có cho tóm tắt tài liệu, không cần thêm logic mới, vì khi `headingId` null hàm này chỉ strip frontmatter rồi tóm tắt trọn văn bản).
- Có từ khoá tóm tắt nhưng tin nhắn ngắn (không phải đoạn dán) → nếu đang chọn 1 tài liệu ở "Nguồn" thì tóm tắt tài liệu đó (dùng lại `/api/summarize` sẵn có); nếu không, tóm tắt **câu trả lời gần nhất trong timeline** (đúng ý "tóm tắt cái vừa nói").
- Có từ khoá "nguồn/evidence/citation" → tìm nguồn web cho đoạn dán, hoặc nếu không có đoạn dán thì dùng **nội dung turn gần nhất** làm ngữ cảnh (đúng ý "cái này nguồn ở đâu?" tham chiếu tới câu trả lời trước) — tái dùng nguyên `/api/find-sources` vì endpoint này vốn đã nhận text tự do, không cần chọn tài liệu.
- Không khớp từ khoá nào → hỏi–đáp RAG bình thường (`/api/rag/ask`).

Đây là **heuristic phía client** (regex, không gọi LLM để phân loại) — cố ý chọn vậy để giữ nhanh/miễn phí/hoạt động cả khi offline, đúng triết lý graceful degradation của dự án, thay vì thêm một lượt gọi LLM chỉ để định tuyến (tốn thời gian + phụ thuộc model luôn sẵn sàng). Studio giờ chỉ còn tool **Tìm nguồn web** tường minh (Tóm tắt tài liệu tường minh đã bỏ theo yêu cầu người dùng — xem mục 4 ở Backlog; muốn tóm tắt tài liệu đang chọn thì gõ "tóm tắt" vào composer).

Mỗi turn trong timeline giờ có thêm field `label?: string` (caption nhỏ trong bong bóng trả lời, ví dụ "Đã tóm tắt đoạn bạn vừa dán") để người dùng biết composer đã hiểu ý gì — tránh hành vi "ngầm" gây khó hiểu.

**Bug đã sửa nhân tiện:** retriever RAG (nay là `RagRetriever.RetrieveAsync`, `src/Bind.Rag/Query/RagRetriever.cs`, trước đổi tên là `GraphRagRetriever` — xem [project-overview.md](project-overview.md) về việc bỏ knowledge graph) trước đây gọi `IEmbeddingModel.EmbedAsync` không có try/catch — khi Ollama/embedding server không chạy, lỗi kết nối văng thẳng lên và làm `/api/rag/ask` trả 500 thay vì graceful-degrade (vi phạm triết lý cốt lõi của dự án). Đã bọc try/catch trả về `Note` giải thích, kèm test `RagRetrieverTests.Retrieve_degrades_gracefully_when_embedding_call_throws` trong `RagTests.cs`.

## Theme sáng/tối (đã có)

`web/src/styles.css` định nghĩa 2 bộ token màu: **Light là base** (`:root`), **Dark** áp dụng qua `@media (prefers-color-scheme: dark)` (mặc định theo hệ điều hành) — cả hai đều bị override bởi `:root[data-theme="light"|"dark"]` khi người dùng bấm nút chuyển theme (☀/☾ ở topbar, `App.tsx`). Lựa chọn thủ công lưu ở `localStorage['bind-theme']`; `web/index.html` có script inline nhỏ áp `data-theme` **trước khi paint** để không bị nháy sai theme lúc mở app. Không tự đổi theme mặc định — hành vi đúng là "theo hệ điều hành trừ khi người dùng bấm nút", đã chốt với người dùng.

Toàn bộ màu trong `styles.css` phải qua biến (`--bg`, `--panel`, `--panel2`, `--line`, `--text`, `--dim`, `--accent`, `--accent-ink`, `--accent2`, `--ok`, `--err`, `--err-bg/border/text`, `--note-bg/border/text`, `--shadow`) — **không hard-code hex** ở component mới, nếu không sẽ chỉ đúng ở 1 theme. Light dùng accent xanh dương (`#2563eb`), Dark giữ nguyên accent cam (`#e8a13c`) đã có từ trước — cố ý khác nhau, không phải lỗi.

## Redesign kiểu card (đã có)

Theo yêu cầu người dùng dựa trên 1 ảnh mockup tham khảo, các khu vực sau đã chuyển từ list/text phẳng sang **card**:

- **Danh sách tài liệu ở Nguồn** (`.doccard`): icon vuông màu theo **đuôi file gốc** (`.pdf`→đỏ, `.docx`→xanh dương, `.xlsx/.csv`→xanh lá…) + tên + dung lượng + số trang + trạng thái "Đã xử lý". Icon dựa vào field mới `DocInfo.SourceExt` (backend parse `source_file:` trong frontmatter) — **cố ý không dùng** `document_type` vì field đó AI có thể ghi đè thành text tự do ("manual", "report"…), không đáng tin để chọn icon.
- **Empty-state của chat** (`.suggest-grid`/`.suggest-card`): 3 card gợi ý ví dụ có icon + tiêu đề + mô tả, bấm vào là **gửi luôn** (prefill + auto-submit qua `submit(overrideText)`), không chỉ prefill rồi bắt gõ Enter thêm.
- **Studio** (`.tool`, `.statcard`): mỗi tool bọc trong card viền bo tròn, tiêu đề có icon nhỏ (`.tool-icon`); 4 số liệu Kho tri thức mỗi cái là 1 `.statcard` riêng (icon + số) thay vì lưới số trần.
- **Composer**: thêm icon 📎 "Đính kèm tài liệu" — bấm vào kích hoạt **đúng input file đã có** ở `SourcesPanel` qua `forwardRef`/`useImperativeHandle` (`SourcesPanelHandle.triggerUpload()`), không tạo luồng upload riêng để tránh lặp code/bug (đã từng vá bug thư mục lệch — xem lịch sử). Dòng hint "Enter để gửi, Shift+Enter xuống dòng" tách khỏi placeholder, đặt dưới ô nhập.

Backend: `DocInfo` (`DocsLibrary.cs`) giờ có thêm `SourceExt`, `SizeBytes`, `PageCount` — parse trực tiếp từ frontmatter (`source_file:`, `source_bytes:`, `page_count:`) bằng regex nhẹ, cùng cách với `title:` đã làm — không dùng full YAML parser để giữ nhanh cho listing.

## Cài đặt AI provider (đã có)

Nút "⚙ Cài đặt" ở topbar (`web/src/App.tsx`, component `SettingsPanel`) mở một **popover neo góc phải** (không chiếm giữa màn hình, đúng nguyên tắc "tuỳ chọn nâng cao không choán chỗ trung tâm"), cho phép đổi giữa **Local · Ollama** (offline) và **Cloud · Gemini** (nhập API key miễn phí). Trong ô nhập API key có nút **"Hướng dẫn tại đây →"**: bấm vào mở một **drawer trượt từ phải** (`GuideDrawer`, class `.drawer` trong `styles.css`) — cố ý **không có backdrop chặn click**, để người dùng vừa đọc hướng dẫn lấy key ở Google AI Studio vừa dán key/thao tác tiếp ở popover Cài đặt cùng lúc (khi drawer mở, popover tự dịch sang trái bằng class `.settingspop.pushed` để không bị che).

Backend: `UserSettings`/`SettingsStore` (`src/Bind.Ingestion.Desktop/UserSettings.cs`) ghi lựa chọn vào `~/Library/Application Support/BIND/settings.json` (ngoài bundle, sống sót qua update), overlay lên `AiOptions`/`RagOptions` ở đầu `Program.cs` **trước khi** dựng `RagStore`/`askChat`. Endpoint `GET/POST /api/setup` — **không bao giờ trả API key thô về client**, chỉ trả `hasApiKey: bool`. Vì các service (chat/embedding/RAG) chỉ được dựng một lần lúc khởi động, đổi provider **cần khởi động lại app** (`POST /api/setup` trả `restartRequired: true`); nếu đổi model embedding (Local bge-m3 1024d ⇄ Gemini gemini-embedding-001 truncate 768d) thì tự động xoá chỉ mục cũ (`storeReset: true`) để tránh trộn vector khác chiều.

Pattern `.drawer` (trượt phải, không backdrop, có thể mở song song với panel khác) tái dùng được cho các tính năng hướng dẫn/help khác sau này — không cần dựng lại từ đầu.

### Chạy song song Local + Gemini riêng cho Tìm nguồn web (đã có)

Trước đây `WebSourceFinder` (cần model có web grounding) dùng chung `askChat` với chat/embeddings chính — nên ở **Local mode**, tính năng Tìm nguồn web luôn báo "cần Gemini" dù người dùng chỉ muốn Local cho phần hỏi–đáp. Đã tách riêng: khi ở Local mode, `SettingsPanel` cho nhập **thêm một Gemini key độc lập** (không đổi Mode, không cần chuyển hẳn sang Cloud) chỉ để chạy song song cho Tìm nguồn web.

- `UserSettings.GroundingApiKey` (`src/Bind.Ingestion.Desktop/UserSettings.cs`) — độc lập với `ApiKey`/`Mode`, sống sót qua đổi Mode (không bị xoá khi chuyển Local⇄Cloud).
- `Program.cs`: nếu `askChat` chính chưa phải model grounded (tức đang Local mode) và có `GroundingApiKey`, dựng thêm một `GeminiChatModel` riêng chỉ truyền cho `WebSourceFinder` — `askChat` chính (chat/embeddings) không đổi. Nếu đang Cloud mode thì `askChat` đã tự grounded sẵn, bỏ qua key riêng này.
- Sửa kèm một lỗi có sẵn: `POST /api/setup` trước đây coi `ApiKey` để trống là xoá key đã lưu (kể cả khi chỉ đổi model) — `SettingsStore.FromRequest` giờ nhận thêm `prev` để giữ nguyên key cũ khi field để trống, đúng như label UI "để trống nếu không đổi" đã ngụ ý từ trước.
- **Nút "Test kết nối"**: cạnh mọi ô nhập Gemini key (cả key Cloud mode chính lẫn key Tìm nguồn web riêng) — gọi `POST /api/setup/test-gemini` (`{ apiKey?, which: 'main'|'grounding', model? }`), thử một completion nhỏ (giống health-check `askChat` lúc khởi động) rồi trả `{ ok, model? }` hoặc `{ ok:false, error }`, **không lưu gì cả**. Khi `apiKey` bỏ trống, endpoint tự test lại key đã lưu tương ứng với `which` — cho phép test cả key cũ mà không cần dán lại.
- Đổi/gỡ key riêng cho Tìm nguồn web cũng **cần khởi động lại app** để áp dụng (`restartRequired: true`) — nhất quán với hạn chế sẵn có "service dựng một lần lúc khởi động" của toàn bộ Settings, không xây cơ chế hot-swap riêng cho trường hợp này.

## Ghi chú kỹ thuật khi triển khai

- Xuất file dùng cơ chế trình duyệt chuẩn (`URL.createObjectURL` + `<a download>`), **không** cần endpoint backend riêng cho việc tải Markdown/text đã có sẵn ở client.
- Xoá tài liệu là hành động phá huỷ (destructive) → giữ `window.confirm` như `doRagReset()` đang làm ở `AskView`, không xoá âm thầm.
- Khi đổi contract `RagStore` (thêm phương thức xoá công khai), theo [build-test-run.md](build-test-run.md): **thêm test xUnit** (mẫu tương tự các test `RagStore` hiện có trong `tests/Bind.Ingestion.Tests/RagTests.cs`) kiểm chứng xoá đúng doc, không ảnh hưởng doc khác.
- Việc lưu file gốc cạnh `.md` làm tăng dung lượng `docs/` — cân nhắc README/setup nhắc người dùng, và đảm bảo mục 2 (xoá) dọn luôn file gốc này.
