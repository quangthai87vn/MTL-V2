# Vận hành worker

Thực hiện cùng [quy trình cập nhật Web và API](WOO_SYNC_DEPLOYMENT.md). Không cài worker trên máy nhân viên. Không thay đổi MTL Print Agent, Redis hoặc thiết lập tài chính.

- Kiểm tra PostgreSQL có chỉ mục duy nhất trên cặp CompanyId, ExternalId khi ExternalId khác null và trường Status nhận chuỗi dài 30. Worker cần kết nối giữ nguyên phiên cho advisory lock. Không dùng transaction pooling cho kết nối này.
- Bảo đảm khóa Data Protection cũ vẫn đọc được cấu hình Woo. Kiểm tra các API dùng cùng cơ sở dữ liệu và khóa, đồng hồ chuẩn UTC. Nginx và reverse proxy phía ngoài cần chuyển tiếp /api/woo-progress, Upgrade, Connection và cookie. Cấu hình kèm theo đặt proxy_read_timeout 120 giây. Đồng bộ toàn bộ không cần giữ HTTP mở.
- Mỗi instance có một worker. Với nhiều replica chưa có backplane SignalR, tiến trình trên replica khác được cập nhật nhờ polling. Theo dõi lượng truy vấn nếu nhiều nhân viên mở Web.
- Kiểm tra trạng thái bằng truy vấn chỉ đọc dưới đây. Dữ liệu chi tiết chứa SKU và định danh nội bộ, không đưa bản ghi thô ra ngoài.

```sql
SELECT "Id", "CompanyId", "Status", "AttemptCount", "ProcessedCount",
       "FailedCount", "UpdatedAtUtc", "CompletedAtUtc"
FROM "SyncJobs"
WHERE "Type" = 'WooCatalogV2'
ORDER BY "CreatedAtUtc" DESC LIMIT 20;
```

Nếu mạch báo sống dừng, kiểm tra API, kết nối PostgreSQL và phiên giữ khóa. Không đổi trạng thái bằng SQL. Sau khi khởi động lại chờ ít nhất 45 giây và lượt quét tiếp theo. Nếu API còn hoạt động, ưu tiên nút dừng của người đã tạo. Kiểm tra sản phẩm lỗi, mốc thành công, lịch sử và quyền giữa hai tài khoản trên staging trước khi mở lại cho nhân viên. Không bật song song API cũ và mới trong lúc đồng bộ.

Có thể dùng [truy vấn chẩn đoán](WOO_SYNC_DIAGNOSTIC.sql) trong phiên chỉ đọc riêng. Thay UUID toàn số 0 bằng mã công ty cần kiểm tra. Đã kiểm tra truy vấn trên PostgreSQL cục bộ với tác vụ WooCatalogV2.
