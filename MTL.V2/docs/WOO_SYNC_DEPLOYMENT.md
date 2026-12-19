# Triển khai bản đồng bộ hai chiều

Đây là hướng dẫn, chưa cập nhật production. Mã nền 4d48407. Gói thay đổi không thêm migration. Bản làm việc có thay đổi khác ngoài Woo. Phải soát diff theo phạm vi trước khi phát hành, nhất là Program.cs, AppShell.tsx và các migration đang có của chức năng khác. DatabaseInitializer chạy MigrateAsync lúc khởi động.

1. Kiểm tra bản sao PostgreSQL và bộ khóa Data Protection có thể khôi phục. Ghi lại tag và digest API, Web đang chạy. Thử trên staging riêng với Woo thử nghiệm.
2. Build và phát hành hai image API, Web cùng tag bất biến từ bản đã kiểm duyệt. Web cần package-lock mới và nginx.conf mới. Không thay image PostgreSQL, recovery-agent hoặc dịch vụ in.
3. Theo [hướng dẫn worker](WOO_BACKGROUND_JOB_DEPLOYMENT.md), đợi hàng đợi rảnh và tạm ngưng thao tác Woo. Dùng đúng project Compose và env hiện hành của máy chủ. Ví dụ trên Linux khi đã khai báo IMAGE_TAG cho hai image mới.

```sh
docker compose -f compose.prod.yml config --quiet
docker compose -f compose.prod.yml pull api web
docker compose -f compose.prod.yml up -d --no-deps api web
docker compose -f compose.prod.yml ps api web
curl -fsS https://admin.mtl.vn/api/health
```

4. Kiểm tra đăng nhập, sản phẩm, trang cấu hình và chuông ở Web và /mobile. Tải lại PWA để lấy bundle mới. Xác nhận 202 có JobId, theo dõi tiến trình, lịch sử và trạng thái đã đọc. Chỉ kiểm tra thay đổi dữ liệu trên staging hoặc trong đợt đồng bộ thực được phép.
5. Nếu cần hoàn tác, ngừng nhận thao tác Woo, chờ tác vụ kết thúc hoặc dừng an toàn. Chọn lại IMAGE_TAG cũ và chạy lại pull, up cho cả API và Web. Không dùng down -v. Giữ nguyên bảng, audit và khóa mã hóa. Rollback image không đảo ngược thay đổi đã ghi lên hai hệ thống. Đối chiếu từng dòng và WooPullBackup trước khi quyết định phục hồi.
