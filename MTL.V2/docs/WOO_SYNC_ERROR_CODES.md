# Tra cứu lỗi WooCommerce

Dùng thời điểm, mã tác vụ, TraceId, SKU và Woo ID nếu có. Không gửi khóa, header Authorization, cookie, nội dung HTML riêng tư hoặc bản ghi DB thô vào yêu cầu hỗ trợ.

| Mã | Cách xử lý |
|---|---|
| WOO_HTTP_400, WOO_HTTP_422 | Kiểm tra trường bắt buộc, SKU, giá và tham số mà máy chủ hỗ trợ. |
| WOO_HTTP_401, WOO_HTTP_403, WOO_FORBIDDEN | Kiểm tra phiên MTL, quyền tài khoản và khóa Woo đọc/ghi. |
| WOO_HTTP_404, WOO_PRODUCT_NOT_FOUND, WOO_NOT_LINKED | Kiểm tra URL REST, thùng rác, Woo ID và liên kết MTL. |
| WOO_HTTP_408, WOO_HTTP_504, WOO_TIMEOUT, WOO_NETWORK | Kiểm tra kết nối, GET đối chiếu và lịch sử trước khi thử lại. |
| WOO_HTTP_429, WOO_HTTP_502, WOO_HTTP_503 | Chờ theo giới hạn. Worker chỉ tự thử lại GET an toàn. |
| WOO_HTTP_500 và WOO_HTTP_<mã khác> | Đối chiếu mã HTTP, nhật ký WordPress, máy chủ và proxy. |
| WOO_SKU_CONFLICT, WOO_DUPLICATE, WOO_DUPLICATE_ID | Kiểm tra chủ SKU, mã Woo, mã liên kết và phân trang. Không gộp tự động hai sản phẩm. |
| WOO_FIELDS_MISMATCH, WOO_DESCRIPTION_CONFLICT, WOO_VERIFY_FAILED, WOO_UNVERIFIED | Mở đối chiếu, kiểm tra nội dung sau xử lý HTML và chọn kiểm tra lại trên Woo. |
| WOO_REMOTE_NEWER, WOO_CONCURRENT_UPDATE | Đọc lại phiên bản mới nhất, so sánh trước khi chọn nguồn. |
| WOO_RECOVERY_REQUIRED, WOO_RECOVERY_CONFLICT | Tìm sản phẩm theo SKU, Woo ID và dấu nhận diện MTL. Không tạo lại thủ công khi chưa kiểm tra kết quả lần trước. |
| WOO_WRITE_ACTIVE, WOO_PENDING_PUSH, WOO_PREVIOUS_FAILURE | Chờ phiên sửa hoặc gửi kết thúc. Kiểm tra lại toàn bộ trường trước khi xác nhận. |
| WOO_PULL_DB, WOO_SAVE_DB | Kiểm tra giới hạn trường, ràng buộc, kết nối và dung lượng PostgreSQL theo TraceId. |
| WOO_INCOMPLETE_PRODUCT, WOO_INVALID_RESPONSE, WOO_FIELD_LIMIT, WOO_PRICE_INVALID | Sửa dữ liệu hoặc bộ lọc REST làm thiếu trường. Chọn lại dòng lỗi. |
| WOO_PAGE_EMPTY, WOO_PAGE_REPEATED, WOO_PAGE_CHANGED | Kiểm tra cache proxy, X-WP-Total và số trang. Chạy lại toàn bộ khi danh sách ổn định. |
| WOO_NOT_CONNECTED, WOOCOMMERCE_NOT_CONFIGURED, WOOCOMMERCE_INVALID_URL, WOOCOMMERCE_CREDENTIALS_UNREADABLE | Kiểm tra HTTPS, cấu hình bật tích hợp và bộ khóa Data Protection đúng môi trường. |
| WOO_INVALID_MODE, WOO_JOB_ACTIVE | Chọn nhanh hoặc toàn bộ. Mở chuông để xem tác vụ hiện tại. |
| WOO_PULL_FAILED, WOO_PUSH_FAILED, WOO_UNKNOWN | Ghi nhận TraceId nếu có, thời điểm và thao tác. Kiểm tra log nội bộ trước khi thử lại. |

Trình duyệt có thể chưa nhận được TraceId nếu mạng hoặc proxy ngắt trước phản hồi API.
