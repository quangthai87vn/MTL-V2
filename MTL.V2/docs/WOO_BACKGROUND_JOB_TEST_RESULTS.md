# Bằng chứng chạy nền

## Tải giả lập

Số liệu từ lượt dotnet test toàn solution cuối cùng. Dòng thời gian dùng Stopwatch. CPU là thời gian CPU tiến trình kiểm thử, RAM là đỉnh working set của tiến trình tích lũy, không phải lượng riêng của một job. DB là số DbCommand khởi tạo trên context đã gắn interceptor, gồm các lệnh đọc và ghi EF, không phải số câu SQL riêng lẻ trong mỗi lệnh. HTTP gồm một lần lấy danh mục và các trang sản phẩm. Không bao gồm tải trang UI. Các fixture dùng giao dịch riêng có rollback. Độ trễ mạng và CPU PostgreSQL thực tế không nằm trong số đo CPU này.

| Dòng | Lưu | Lỗi | Thời gian ms | CPU ms | Đỉnh MiB | DB | HTTP |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 2.104 | 2.102 | 2 | 3.497 | 812 | 271 | 188 | 23 |
| 5.000 | 5.000 | 0 | 9.926 | 5.250 | 266 | 413 | 51 |
| 10.000 | 10.000 | 0 | 18.819 | 3.781 | 271 | 813 | 101 |

Ca 2.104 có một dòng thiếu description và một dòng giá âm. PartiallySucceeded ở 100% vì đã xử lý hết, vẫn hiện hai lỗi. Thử chọn đúng một lỗi, GET có include đúng ID, chạy lại thành công. Không cộng lượt retry vào bảng. Các số liệu phụ thuộc tải máy và JIT, không phải cam kết tốc độ production.

## Độ bền và vận hành đồng thời

- Controller và PostgreSQL kiểm tra hai danh tính gửi yêu cầu trùng, chỉ nhận một tác vụ. Người khác không dừng hoặc đánh dấu đã đọc thay chủ tác vụ. Công ty khác không đọc được chi tiết. Hai lần claim cùng ID chỉ một lần thành công.
- Hai trường hợp dừng sau 1/2 trang và gián đoạn worker đều khôi phục được, đạt 50% sau trang đầu và kết thúc 2 sản phẩm duy nhất. Kiểm tra mốc nhanh trừ 5 phút sau thành công. Kiểm tra chỉ GET được thử lại.
- Chạy hai tiến trình API với cùng PostgreSQL thử nghiệm. Một yêu cầu nhận 202 Queued trong 133 ms ở lượt kiểm tra riêng, yêu cầu trùng nhận WOO_JOB_ACTIVE. Chỉ có một chuỗi yêu cầu trang trước khi dừng cả hai tiến trình. Lập hóa đơn bán thử thanh toán tiền mặt 75.000 ₫ khi tác vụ đang chạy. Đăng xuất rồi khởi động lại, chuỗi GET trang 1, 2 bị ngắt, sau đó 1, 2, 3. Kết quả Succeeded, ba sản phẩm duy nhất, một thông báo chưa đọc, chuyển về 0 sau đánh dấu.
- Chạy riêng Chrome với API và PostgreSQL cục bộ, xem tiến trình 1/3, đóng trình duyệt, lập hóa đơn và dừng API. WebSocket localhost bị Chrome chặn với ERR_BLOCKED_BY_LOCAL_NETWORK_ACCESS_CHECKS. SignalR chuyển sang Server-Sent Events và đã quan sát WooChanged trên Chrome. WebSocket qua Nginx thật còn phải kiểm tra.
- Playwright giả lập mất SignalR, ngắt mạng tạm thời, tải lại, chuyển qua Hóa đơn, xem toast, mở lịch sử, chọn dòng, sao chép và tải Excel. API đã được gọi với bộ lọc chiều và mã Woo. Đã kiểm tra toast thành công tự đóng và không lặp khi tải lại tại 390 và 1366 px. Đây là kiểm tra hành vi UI, không phải đo hiệu năng Woo thật.
