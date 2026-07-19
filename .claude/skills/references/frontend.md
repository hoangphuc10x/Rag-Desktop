# Frontend: Chia nhỏ Component để tái sử dụng

Áp dụng cho mọi framework FE (React, Vue, Angular, Svelte, Flutter widget...). Khái niệm giữ nguyên, chỉ khác cú pháp.

## Cấu trúc thư mục gợi ý

```
features/order-list/
├── OrderList.tsx              # container: gọi data, quản lý state, không chứa nhiều JSX phức tạp
├── components/
│   ├── OrderCard.tsx          # presentational: chỉ nhận props, render UI, không tự gọi API
│   ├── OrderStatusBadge.tsx   # UI nhỏ, tái sử dụng được ở nhiều nơi khác
│   └── OrderFilterBar.tsx
├── hooks/ (hoặc composables/)
│   └── useOrders.ts           # logic gọi API, xử lý state, tách khỏi UI
└── types.ts                   # định nghĩa type/interface dùng chung trong feature
```

Component dùng chung toàn app (không thuộc riêng feature nào) → đặt ở `components/ui/` hoặc `components/shared/` (Button, Input, Modal, Table...).

## Nguyên tắc phân loại component

| Loại | Vai trò | Ví dụ |
|---|---|---|
| **Container / Smart component** | Gọi API, quản lý state, xử lý logic, truyền data xuống qua props | `OrderListPage`, `useOrders()` |
| **Presentational / Dumb component** | Chỉ nhận props → render UI, không biết data đến từ đâu | `OrderCard`, `Button`, `Avatar` |
| **Shared/UI component** | Tái sử dụng toàn app, không chứa business logic của feature nào | `Button`, `Modal`, `Input`, `Badge` |

**Quy tắc vàng**: nếu 1 component vừa gọi API vừa render UI phức tạp (>100 dòng JSX) → tách logic ra custom hook/composable, giữ component chỉ lo render.

## Áp dụng SOLID cho frontend

- **S**: 1 component chỉ render đúng 1 phần UI có ý nghĩa rõ ràng. Component đặt tên được bằng 1 danh từ cụ thể (`OrderCard`) chứ không phải mơ hồ (`Section2`).
- **O**: mở rộng UI (thêm biến thể mới) qua **props** (`variant`, `size`) thay vì sửa trực tiếp logic bên trong component gốc mỗi lần có yêu cầu mới.
- **L**: các component cùng implement 1 "hợp đồng" props (vd mọi `*Input` đều nhận `value`, `onChange`, `error`) phải dùng thay thế nhau được trong form mà không phá logic cha.
- **I**: đừng bắt component nhận 1 props interface khổng lồ chứa nhiều field không dùng tới — tách props theo nhóm chức năng, dùng composition (children/slots) thay vì nhồi thêm props boolean (`showHeader`, `showFooter`, `showX`...).
- **D**: component cha không nên biết chi tiết cách con fetch data — con nhận callback/props từ cha, hoặc dùng hook riêng độc lập; tránh component con tự import service API cụ thể nếu có thể inject qua props/context.

## Ví dụ minh họa (pseudo-code, không gắn framework cụ thể)

```
// hooks/useOrders.ts — tách toàn bộ logic gọi API + state ra khỏi UI
function useOrders(filter) {
  const [orders, setOrders] = useState([])
  const [loading, setLoading] = useState(true)

  useEffect(() => {
    orderService.list(filter).then(setOrders).finally(() => setLoading(false))
  }, [filter])

  return { orders, loading }
}

// OrderList.tsx — container: chỉ điều phối, không chứa UI chi tiết
function OrderList() {
  const [filter, setFilter] = useState(defaultFilter)
  const { orders, loading } = useOrders(filter)

  if (loading) return <Spinner />

  return (
    <>
      <OrderFilterBar filter={filter} onChange={setFilter} />
      {orders.map(o => <OrderCard key={o.id} order={o} />)}
    </>
  )
}

// components/OrderCard.tsx — presentational: chỉ nhận props, render, tái dùng được
function OrderCard({ order }) {
  return (
    <div className="card">
      <span>{order.customerName}</span>
      <OrderStatusBadge status={order.status} />
    </div>
  )
}
```

## Checklist trước khi hoàn thành 1 frontend feature

- [ ] Không có component nào vừa gọi API vừa chứa >100 dòng JSX
- [ ] UI lặp lại ≥ 2 chỗ đã được tách thành component/shared component
- [ ] Logic gọi API/xử lý state đã tách ra hook/composable riêng, không nằm thẳng trong component render
- [ ] Props interface không có quá nhiều field không liên quan nhau (dấu hiệu cần tách component)
- [ ] Component con không hardcode gọi thẳng 1 service cụ thể nếu có thể nhận qua props/context để dễ test/tái dùng
- [ ] Tên file/component rõ nghĩa, phản ánh đúng trách nhiệm
