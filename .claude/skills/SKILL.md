---
name: solid-code-architecture
description: Enforces SOLID principles and modular file organization when writing or refactoring code. ALWAYS use this skill when writing backend code (split into controller/service/repository layers instead of one fat file) or frontend code (split into small, reusable components instead of one giant component). Trigger this whenever the user asks to "viết API", "tạo controller/service", "viết component", "refactor code", "tổ chức lại project", "chia nhỏ file", or any request to add a new feature/endpoint/screen — even if the user doesn't explicitly mention SOLID, clean architecture, or modular design. This skill is stack-agnostic and applies regardless of language/framework (Node.js, Java, Python, PHP, .NET / React, Vue, Angular, Flutter...).
---

# Solid Code Architecture

Skill này ép Claude viết code theo kiến trúc phân lớp (backend) và component hóa (frontend), tuân theo SOLID, thay vì nhét mọi thứ vào 1 file.

## Nguyên tắc cốt lõi (áp dụng cho MỌI stack)

1. **Single Responsibility** — mỗi file/class/function chỉ làm đúng 1 việc, có đúng 1 lý do để thay đổi.
2. **Separation of Concerns** — logic nghiệp vụ, logic truy cập dữ liệu, và logic trình bày (UI) không được trộn lẫn trong cùng 1 file.
3. **Reusability trước, duplication sau** — nếu 1 đoạn logic/UI lặp lại ≥ 2 lần, phải tách thành hàm/component dùng chung.
4. **Depend on abstraction** — các layer cấp cao (controller, component cha) không được biết chi tiết triển khai của layer cấp thấp (DB, API cụ thể) — inject qua interface/service/hook.
5. **Nhỏ và nông** — nếu 1 file vượt quá ~150-200 dòng logic thực (không tính import/comment), đó là dấu hiệu cần tách.

## Quy trình khi nhận task viết code

1. **Xác định loại task**: backend feature, frontend feature, hay cả hai (fullstack).
2. **Đọc cấu trúc project hiện tại trước** (dùng Glob/Read) để biết convention đặt tên, cấu trúc thư mục đã có — không tự ý bịa cấu trúc mới nếu project đã có pattern riêng.
3. Nếu là **backend** → đọc `references/backend.md` để biết cách chia layer.
4. Nếu là **frontend** → đọc `references/frontend.md` để biết cách chia component.
5. Viết code theo cấu trúc đã chia, **giải thích ngắn gọn lý do tách file** khi trình bày cho user (ví dụ: "tách riêng `user.repository.ts` vì logic truy vấn DB không nên nằm trong service").
6. Trước khi kết thúc, tự rà lại checklist SOLID ở cuối mỗi file reference tương ứng.

## Khi nào ĐƯỢC PHÉP gộp file (ngoại lệ)

Không phải lúc nào cũng chia nhỏ tối đa — tránh over-engineering:
- Prototype/POC/script dùng 1 lần → không cần chia layer đầy đủ.
- Component/function thực sự chỉ dùng ở đúng 1 nơi, không có khả năng tái sử dụng, và rất ngắn (<30 dòng) → có thể giữ inline.
- Khi user yêu cầu rõ "viết nhanh 1 file thôi, không cần chia".

Nếu không chắc, ưu tiên chia theo layer — dễ tách sau này hơn là dọn dẹp 1 file khổng lồ.

## Tham khảo chi tiết

- `references/backend.md` — cách chia Controller / Service / Repository / DTO, áp SOLID cho backend
- `references/frontend.md` — cách chia Component (Container/Presentational), custom hook/composable, áp SOLID cho frontend
