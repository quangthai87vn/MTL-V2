# Vì sao thao tác Lấy từ Woo có thể chỉ báo lỗi chung

Đối chiếu nền 4d48407 ngày 19/12/2026 với mã vừa tích hợp. Chưa có log và TraceId của lần lỗi trên cửa hàng. Các cơ chế dưới đây đã được xác định qua mã và tái hiện bằng Woo giả lập. Chưa thể quy một yêu cầu cụ thể trên production cho một nguyên nhân duy nhất.

| Vị trí | Rủi ro trước đây | Cách kiểm chứng và thay đổi |
|---|---|---|
| WooCommerceController.PullProducts và WooProductSyncService | Bắt ngoại lệ không bao hết lỗi Woo, mạng, JSON và DbUpdateException. Tải danh mục có thể hỏng trước khi ghi kết quả tác vụ. | Lưu tác vụ trước I/O. Ánh xạ lỗi ở biên API và worker, trả thông báo tiếng Việt với TraceId. |
| WooProductPull và AppDbContext | Ràng buộc dữ liệu của một dòng có thể hủy cả trang. Kiểm tra ảnh và danh mục bị gỡ theo từng bản ghi gây nhiều lượt truy vấn. | Nạp quan hệ theo tập, kiểm tra dữ liệu và chia đôi lô lỗi cục bộ. Ca 2.104 dòng có hai lỗi vẫn ghi được 2.102 dòng. |
| Danh sách và màn hình sửa | Proxy có thể trả HTML, ProblemDetails hoặc phản hồi không đủ trường. HTTP 2xx chưa xác nhận trạng thái Woo. | Kiểm tra kiểu dữ liệu trước khi đọc JobId, phân biệt đã nhận, đã lưu MTL và đã xác minh. Kiểm thử 500, 504, mất mạng và phản hồi 200 sai nội dung. |
| Đồng bộ hai chiều | Bỏ qua vô thời hạn bản Failed hoặc ghi đè bản vừa sửa. Mất phản hồi POST có thể tạo trùng. | Bảo vệ bản đang sửa, lưu bản sao trước khi kéo, lưu ý định tạo và kiểm tra liên kết trước khi gửi lại. |
| Mô tả | WordPress có thể thay đổi HTML, thuộc tính ảnh và CSS. | So sánh cấu trúc, chuẩn hóa cách đặt khoảng trắng của khai báo CSS đơn giản. Mất thuộc tính màu, khác nội dung, shortcode, liên kết hoặc ảnh vẫn báo sai lệch. |

Mã Woo #24794 chưa được truy cập trên website thật trong lần này. Không dùng HTML minh họa để kết luận bản gốc giống dữ liệu trên website. Khi điều tra cần đối chiếu bản MTL, bản chuẩn bị gửi và GET context=edit cùng thời điểm.
