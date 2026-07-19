# Backend: Chia layer Controller / Service / Repository

Áp dụng cho mọi framework backend (Express, NestJS, Spring, Django, Laravel, .NET...). Tên file/class cụ thể có thể khác theo convention của framework, nhưng **cấu trúc trách nhiệm giữ nguyên**.

## Cấu trúc layer chuẩn

```
feature-name/
├── feature.controller.(ts|js|java|py)   # nhận request, validate input, gọi service, trả response
├── feature.service.(ts|js|java|py)      # chứa business logic / quy tắc nghiệp vụ
├── feature.repository.(ts|js|java|py)   # chỉ chứa truy vấn DB (query, ORM call)
├── feature.dto.(ts|js|java|py)          # định nghĩa shape dữ liệu vào/ra (request/response)
└── feature.module.(ts|js|java|py)       # khai báo/đăng ký dependency (nếu framework yêu cầu, vd NestJS)
```

## Trách nhiệm từng layer

| Layer | Được làm | KHÔNG được làm |
|---|---|---|
| **Controller** | Nhận HTTP request, validate/parse input, gọi đúng service method, format response, xử lý status code | Viết business logic, gọi thẳng DB, xử lý transaction |
| **Service** | Business logic, điều phối nhiều repository, xử lý transaction, validate quy tắc nghiệp vụ (vd: "không cho đặt hàng nếu hết tồn kho") | Biết về HTTP (req/res), viết raw SQL/query trực tiếp |
| **Repository** | Query DB, mapping data model ↔ entity, CRUD thuần | Chứa business logic, gọi service khác |
| **DTO** | Định nghĩa & validate shape dữ liệu | Chứa logic xử lý |

## Áp dụng SOLID cụ thể

- **S (Single Responsibility)**: 1 service chỉ xử lý nghiệp vụ của 1 domain (vd `OrderService` không được xử lý logic của `UserService`). Nếu service > 200 dòng hoặc > 5-6 method không liên quan nhau → tách thêm service con.
- **O (Open/Closed)**: khi thêm loại thanh toán mới, không sửa code cũ trong `PaymentService` — tạo thêm class implement chung 1 interface `PaymentStrategy` (Strategy pattern), rồi đăng ký thêm.
- **L (Liskov Substitution)**: nếu có nhiều implementation của cùng 1 interface (vd `EmailNotifier`, `SmsNotifier` cùng implement `Notifier`), chúng phải hoán đổi cho nhau được mà không phá logic gọi.
- **I (Interface Segregation)**: đừng bắt 1 service implement 1 interface "khổng lồ" chứa method nó không dùng tới — tách interface nhỏ theo nhóm chức năng.
- **D (Dependency Inversion)**: Controller phụ thuộc vào interface của Service (không phụ thuộc implementation cụ thể); Service nhận Repository qua constructor injection (DI), không tự `new Repository()` bên trong — giúp dễ mock khi test.

## Ví dụ minh họa (pseudo-code, không gắn framework cụ thể)

```
// user.controller
class UserController {
  constructor(private userService: UserService) {}

  async getUser(req, res) {
    const dto = UserDto.fromRequest(req)
    const user = await this.userService.getUserById(dto.id)
    return res.json(user)
  }
}

// user.service
class UserService {
  constructor(private userRepo: UserRepository) {}

  async getUserById(id) {
    const user = await this.userRepo.findById(id)
    if (!user) throw new NotFoundError('User not found')
    return user
  }
}

// user.repository
class UserRepository {
  async findById(id) {
    return db.users.findOne({ id })
  }
}
```

## Checklist trước khi hoàn thành 1 backend feature

- [ ] Controller không chứa business logic hay query DB trực tiếp
- [ ] Service không import/dùng thẳng đối tượng request/response của HTTP
- [ ] Repository không chứa if/else nghiệp vụ, chỉ query thuần
- [ ] Input được validate qua DTO, không validate rải rác trong controller
- [ ] Dependency được inject qua constructor/param, không hardcode `new` bên trong logic
- [ ] Mỗi file giữ đúng 1 trách nhiệm — nếu thấy 1 file làm ≥ 2 việc không liên quan, tách ra
