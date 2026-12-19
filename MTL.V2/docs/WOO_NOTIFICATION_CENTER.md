# Chuông thông báo trên Web và PWA

Chuông đặt cạnh tài khoản, hiển thị số tác vụ chạy và số thông báo cá nhân chưa đọc. Mở mục Đang xử lý, Chưa đọc hoặc Lịch sử thông báo. Chọn chi tiết để xem TraceId và lỗi. Mở Lịch sử đồng bộ từ chuông, Sản phẩm hoặc Cấu hình WooCommerce. Lọc ngày, trạng thái, người thực hiện, chiều, mã lỗi và SKU hoặc Woo ID. Phân trang 50 dòng.

Thông báo cá nhân dùng GET /api/woo-jobs, POST /api/woo-jobs/read?id={id} và POST /api/woo-jobs/read. ReadAt lưu trong PostgreSQL theo chủ tác vụ và công ty, có hiệu lực sau lần lấy dữ liệu kế tiếp. Tác vụ đang chạy và mốc thành công là thông tin chung của công ty. Người có quyền quản lý Woo xem được lịch sử công ty. Người chỉ quản lý sản phẩm xem được chi tiết các tác vụ của mình. Chỉ chủ tác vụ dừng được tác vụ đó.

Chọn các dòng lỗi có mã định danh hợp lệ rồi xác nhận chiều trước khi gửi. Dòng thiếu định danh phải sửa tại nguồn. Mở MTL khi đã xác định sản phẩm và có quyền, mở Woo theo liên kết HTTPS. Xuất Excel gồm SKU, mã Woo, mã lỗi, lý do, thời điểm và TraceId.

Chuông theo dõi xuyên trang. Sự kiện chỉ mang JobId. Polling mỗi 2 giây khi có việc và 15 giây khi rảnh. Toast thành công tự ẩn sau 5 giây. Đóng toast không đánh dấu đã đọc. Khóa trình duyệt theo công ty, người dùng và tác vụ tránh lặp toast. Nếu xóa bộ nhớ trình duyệt, thông báo chưa đọc có thể hiện lại. Không xin quyền thông báo hệ điều hành.

Khung Sheet, Summary, danh sách, hành động đánh dấu đọc và cơ chế làm mới của WooCenter có thể dùng làm mẫu cho module khác. Phiên bản này chỉ đăng ký nguồn WooCatalogV2.
