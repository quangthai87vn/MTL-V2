# MTL V2

Hệ thống quản trị mới cho MỸ THO LAPTOP, được xây dựng độc lập với `APP.MTL` và đồng bộ sản phẩm hai chiều với WooCommerce tại `mytholaptop.vn`.

## Công nghệ

- ASP.NET Core 10 LTS + EF Core 10 cho API và nghiệp vụ.
- React + TypeScript + Vite cho giao diện quản trị.
- PostgreSQL 18 cho dữ liệu hệ thống.
- ASP.NET Core Identity, cookie HttpOnly và permission-based authorization.
- Docker Compose cho môi trường phát triển và triển khai một máy chủ.

## Cấu trúc

```text
src/
  MTL.Domain/          Mô hình và quy tắc nghiệp vụ
  MTL.Infrastructure/  EF Core, Identity, WooCommerce, bảo mật
  MTL.Api/             HTTP API, auth, controllers
  MTL.Web/             React admin portal
tests/
docs/
deploy/
```

## Chạy bằng Docker

1. Sao chép `.env.example` thành `.env` và thay toàn bộ mật khẩu mẫu.
2. Chạy `docker compose up --build`.
3. Mở `http://localhost:8080`.

Tài khoản quản trị đầu tiên được tạo từ `MTL_ADMIN_EMAIL` và `MTL_ADMIN_PASSWORD`. Không commit file `.env`.

## Nguyên tắc dữ liệu WooCommerce

- PostgreSQL là nguồn dữ liệu nghiệp vụ nội bộ: giá vốn, tồn kho, serial, hóa đơn và lịch sử.
- WooCommerce là kênh bán hàng/hiển thị website.
- Mỗi sản phẩm có liên kết Woo ID, phiên bản cập nhật và trạng thái đồng bộ.
- Webhook cập nhật nhanh; tác vụ đối soát định kỳ sửa các lần webhook bị mất.
- Ghi đồng bộ có idempotency, retry và log lỗi; xung đột không được ghi đè âm thầm.

Xem [kiến trúc](docs/ARCHITECTURE.md), [mô hình dữ liệu](docs/DATA_MODEL.md), [triển khai](docs/DEPLOYMENT.md), [migrate từ hệ thống cũ](docs/MIGRATION_FROM_V1.md) và [lộ trình](docs/ROADMAP.md).


## Cập nhật ngày 07/12/2026

- Trong **Sản phẩm**, bấm trạng thái kho, giá bán hoặc ngày xuất bản trên thẻ hay danh sách để sửa nhanh. Có thể chọn nhiều sản phẩm để đổi trạng thái kho. Với sản phẩm quản lý theo số lượng, cập nhật qua nghiệp vụ kho.
- Ngày xuất bản dùng giờ Việt Nam. Ảnh hết hàng được làm mờ, nhãn kho vẫn rõ. Dùng bộ lọc nhanh để tìm hàng hết, bản nháp và lỗi đồng bộ.
- Với sản phẩm liên kết, thao tác lưu gửi thay đổi sang WooCommerce và đọc lại để đối chiếu. Nếu có cảnh báo, kiểm tra giá trị trên Woo trước khi đồng bộ lại. Bản local có thể kết nối website thật.
- Trong **Bán hàng**, dùng bộ lọc để tra cứu phiếu đã hủy, trả hàng hoặc lưu trữ. Lưu trữ giữ lịch sử phiếu và không hoàn tiền hay đảo giao dịch.

