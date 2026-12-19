# Đồng bộ nền WooCommerce

## Lưu trữ và phân quyền

Giữ ASP.NET Core, EF Core, PostgreSQL, React và Compose. Không cần thêm bảng hay hàng đợi ngoài. SyncJobs lưu Type WooCatalogV2, người yêu cầu, công ty, trạng thái chuỗi, thời điểm, bộ đếm và lỗi. DetailsJson lưu WooBatch gồm chiều, chế độ, danh sách mục tiêu và phiên bản, số lượng, mã truy vết, lỗi có thời điểm, trang, phiên bản Woo đã xử lý và thời điểm đã đọc. Chỉ trả tóm tắt ra danh sách. Kích thước bản ghi tăng theo số sản phẩm, cần theo dõi TOAST/WAL và độ trễ truy vấn khi có nhiều lịch sử.

POST /api/integrations/woocommerce/sync/products?mode=quick hoặc full đòi quyền woocommerce.manage. POST /api/products/bulk dùng quyền quản lý sản phẩm cho push, publish và draft. Thao tác thùng rác giữ luồng cũ. Kiểm tra kết nối được bật và đã cấu hình. Tạo hàng đợi thành công mới trả 202 và JobId. Xác thực từ xa thực hiện trong worker.

Khóa duy nhất hiện có trên CompanyId và ExternalId giữ một tác vụ danh mục hoạt động trong công ty bằng giá trị woo:catalog:active. Tác vụ kết thúc giải phóng khóa này. Mỗi API chạy một BackgroundService, thăm dò sau 2 giây. Bỏ bộ lọc tenant chỉ để tìm việc, sau đó tạo AppDbContext gắn công ty và người yêu cầu. Dùng khóa phiên PostgreSQL theo JobId và cập nhật có điều kiện theo AttemptCount. Mạch báo sống 8 giây, mốc nhận lại 45 giây. Tác vụ đã mất lease nhưng phiên cũ còn giữ khóa phải chờ phiên đó kết thúc.

## Luồng xử lý

- Queued → Running, có thể qua Retrying. Kết thúc Succeeded, PartiallySucceeded, Failed hoặc CancelRequested → Cancelled.
- GET tối đa 100 sản phẩm/trang, context=edit, thứ tự ID, chống cache. Đọc X-WP-Total và X-WP-TotalPages nếu có. Tiến trình lấy số thêm, cập nhật, bỏ qua và lỗi chia tổng. Sao lưu là chỉ số con. Không biết tổng thì hiển thị trạng thái chờ. Tên hiện tại là SKU đang gửi hoặc Woo ID cuối lô đã đọc.
- Không giữ transaction khi gọi mạng. Ghi trang và checkpoint cùng transaction. Khi khởi động lại đọc lại từ trang 1, đối chiếu Woo ID và date_modified_gmt để tránh xử lý trùng. Nếu phát hiện phiên bản đã xử lý đổi, trang lặp hoặc tổng không khớp, báo lỗi và yêu cầu đối chiếu mới. Phân trang REST không cung cấp ảnh chụp nhất quán toàn website.
- Mốc nhanh lấy đầu lượt full hoặc quick thành công gần nhất trừ 5 phút. Gửi modified_after theo GMT. Thiếu mốc chạy full. Nếu Woo trả 400 ở trang đầu có lọc ngày thì thử đọc toàn bộ một lần. Không dùng mốc của tác vụ lỗi, dừng hoặc chỉ chạy lại sản phẩm chọn.
- GET gặp 429, 502, 503, 504 hoặc lỗi mạng thử thêm tối đa 2 lần. Đợi tăng dần với jitter và Retry-After. Nếu thời gian yêu cầu vượt 3 phút, dừng thử tự động. Không lặp POST. Mỗi mục đẩy hàng loạt lưu phiên bản do người dùng chọn, kiểm tra lại trước khi ghi, xác minh GET rồi cập nhật kết quả. Ghi lên website và ghi DB không phải giao dịch phân tán. Khi ngắt đột ngột cần đối chiếu nếu có xung đột.
- Dừng bằng POST /api/woo-jobs/{id}/cancel. Giữ các lô đã commit. Tiếp tục tạo JobId mới, kiểm tra lại dữ liệu. Chọn lỗi dùng POST /api/woo-jobs/{id}/retry với indices là vị trí trong danh sách lỗi, chỉ lấy include Woo ID hoặc ID nội bộ được chọn.
- SignalR báo WooChanged cho người yêu cầu. Client đọc lại API đã xác thực. Khi mất kết nối, thay trang hoặc có nhiều replica, polling bù cho sự kiện bị bỏ lỡ.
