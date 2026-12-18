# Báo cáo điều hành · P2

Bản cục bộ tiếp nối P0 và P1 tại `193be8e`. Dùng chung API báo cáo cho Web và PWA. Mọi thời điểm hiển thị và ngày chốt theo giờ Việt Nam. Lọc, xem, in và xuất không ghi dữ liệu. Không chuyển chế độ tài chính, không nhập kho tự động, không thay đổi cách ghi nhận doanh thu hoặc chốt quỹ.

## Tại quầy

| Nhóm | Cách đọc và thao tác |
|---|---|
| Thu hàng | Chọn **Vòng đời máy thu** → **Gắn serial**. Nhập chính xác serial đã có trong kho của công ty. Mỗi lần gắn một đơn vị, không vượt số lượng trong dòng. Dùng **Sửa liên kết** để bổ sung chi phí hoặc gỡ liên kết sai. |
| Bán hàng | **Bán chạy theo số lượng** và **Xếp hạng lãi gộp** tách hai cách xếp hạng. Kiểm tra **Thiếu giá vốn** trước khi kết luận. |
| Kho hàng | **Tuổi tồn hiện tại** bao gồm máy đang giữ chỗ. Khoảng thời gian chỉ lọc biến động. Chọn **Tồn kho bất thường** để kiểm tra tồn âm, số serial lệch hoặc thiếu dòng bán. |
| Nhân viên | Chọn **Phân công hiện tại** → **Phân công** trên từng máy. Chọn tài khoản đang hoạt động của công ty hoặc để chưa phân công. Xem riêng **Hiệu suất kỹ thuật**, **Theo người lập hóa đơn**, **Theo người thu tiền**. |
| Khách hàng | **Giao dịch từng khách** tách giá trị bán, phiếu sửa gồm vật tư và mua lại theo hồ sơ khách. Chọn chu kỳ **Nhắc bảo dưỡng** để xem máy đến hạn. Không tự động nhắn tin. |

## Quy tắc đối chiếu

- Phiếu thu hoàn tất tính theo ngày thu. Đã trả và còn phải trả của nhóm phiếu này chốt đến cuối kỳ. Thực chi tính theo ngày trả, gồm cả chi cho phiếu trước kỳ. Khoản đảo mang dấu âm ngày hiệu lực, bù trừ và xóa nợ không phải tiền chi. Tách phân bổ chưa xác minh, ghi chú khi thiếu sổ. Số phải trả là kết quả theo chứng từ, cần xác minh phiếu lịch sử thiếu chứng từ trước khi thanh toán.
- Theo dõi máy thu phản ánh trạng thái hiện tại của lô thu trong kỳ, kể cả khi bán sau kỳ. Chỉ tính lãi khi serial đã bán khớp ID sản phẩm và dòng giao hợp lệ, đủ số serial, ngày giao không trước ngày thu, đơn giá thu khớp thành tiền và đã khai phí tân trang. Để trống phí nghĩa là chưa biết. Số 0 nghĩa là xác nhận không tốn phí. Giá bán trước thuế phân bổ theo thành tiền và số serial, trừ đơn giá thu và tân trang. Không cộng chỉ số này vào lãi bán hàng.
- Lãi gộp bán hàng chỉ tính trên phần đủ vốn. Ưu tiên vốn serial dương, dùng giá vốn xuất kho khi không có serial và khớp toàn bộ số lượng. Phân bổ giảm giá theo tỷ trọng thành tiền từng dòng, chia theo thứ tự serial và làm tròn lũy kế. Tỷ lệ đủ vốn tính trên số hóa đơn có đủ tất cả dòng. Phần thiếu vốn có thể vẫn có các máy đủ vốn. Tồn kho tính từng serial có vốn nếu số lượng khớp kho, dùng giá vốn danh mục cho mã không có serial. Không công bố lãi ròng.
- Phân công tách khỏi người thao tác trạng thái. Không tự quy trách nhiệm cho người tạo phiếu hoặc trả máy. Máy cũ thiếu phân công được ghi riêng. Tỷ lệ đúng hẹn tính số máy sửa xong không muộn hơn ngày hẹn trên tổng máy sửa xong có ngày hẹn, loại máy ngừng sửa. Ưu tiên hạn từng máy, sau đó đến hạn phiếu. Giờ sửa tính từ lúc bắt đầu đến lúc xong nếu đủ mốc. Người thu là người xác nhận chứng từ phân bổ, có cột cần đối chiếu.
- Bảo dưỡng do người xem chọn chu kỳ trong phiên, lấy mốc bàn giao bán hoặc trả máy sửa thành công gần nhất đến cuối ngày được chọn, xem cả lịch sử trước đầu kỳ. Loại serial trống, có nhiều chủ trong tập xét, thiếu hồ sơ hoặc số liên hệ. Đây là danh sách gợi ý, chưa xác nhận từng lần bảo dưỡng thực tế.

## Quyền và dữ liệu

Cần `reports.read`. Quản trị viên mới được xem vốn, lãi, chi thu hàng, tiền khách bán cho MTL và tổng hợp người thu. Nhắc bảo dưỡng cần cả `sales.read` và `customers.read`. API không lưu cache HTTP. Bản in và Excel chỉ nhận các cột do máy chủ trả về, không chứa mã thao tác.

Hai lệnh lưu riêng đều cần vai trò Administrator và quyền báo cáo. Liên kết máy cần thêm `tradeins.manage` và `products.read`. Phân công cần `sales.manage` và `sales.read`. Kiểm tra công ty, phiên bản chống ghi đè, khóa dòng thu và ràng buộc serial duy nhất. Thay đổi được lưu qua nhật ký sẵn có. Không có bút toán, thanh toán, thay đổi giá vốn gốc hoặc chuyển trạng thái sửa chữa phát sinh từ hai lệnh này.

## Trước khi phát hành

Phải sao lưu PostgreSQL trước khi áp dụng migration `20261218160000_ReportPerformance`. Migration thêm bảng liên kết, cột phân công có thể để trống, khóa ngoại theo công ty và chỉ mục. Không điền ngược dữ liệu. Kiểm tra danh sách migration chờ để tránh đưa các thay đổi ngoài P2 vào bản cập nhật. Cần cập nhật đồng bộ API và Web/PWA. Chưa áp dụng lên máy chủ chính thức.

Chốt ca vẫn là đối soát trong phiên. Nếu sau này lưu chốt, cần tách quyền chốt và quyền mở lại, ghi người thực hiện, thời điểm, số dư theo quỹ và lý do chênh. Mở lại tạo sự kiện mới, giữ bản chốt trước và lý do.

## Kiểm thử cục bộ ngày 18/12/2026

- Build .NET thành công, không lỗi hoặc cảnh báo biên dịch. 198/198 ca đạt, gồm 3 Domain, 7 Application, 188 Infrastructure. PostgreSQL 18 tạm, có kiểm thử migration, không bỏ qua ca nào.
- 5 ca P2 mới kiểm tra ngày chi khác ngày thu, gắn và gỡ serial, chi phí thiếu, xung đột, chặn vượt số lượng, máy giữ chỗ, tuổi tồn, sai liên kết dòng bán, phân công theo từng máy, quyền và công ty, hai hồ sơ trùng tên và chu kỳ chăm sóc.
- Mẫu ba hóa đơn có 2/3 đủ vốn (66,7%), lãi gộp 3.580.000 ₫, loại 2.350.000 ₫. Máy thu 600.000 ₫, bán thuần 1.000.000 ₫, khi phí chưa rõ không tính lãi, sau xác nhận 50.000 ₫ thì lãi 350.000 ₫.
- Web/PWA build thành công, ESLint các tệp chỉnh sửa đạt, Node 69/69. Chrome và WebKit chạy bản build với API giả lập ở 320, 390, 430, 1366 px. Kiểm tra đổi nhóm, lọc, mở hộp thoại, nội dung yêu cầu lưu, quay lại, mạng chậm, thiếu quyền, dữ liệu in và hai file Excel. Chưa thử trên iPhone vật lý, chưa in giấy, chưa đối chiếu dữ liệu thật.
- Ảnh minh họa và tệp Excel cục bộ nằm trong `artifacts/exec-report`, tên bắt đầu bằng `p2-` hoặc `webkit-p2-`. Số liệu trên ảnh là dữ liệu giả lập. Kiểm thử tính toán thực hiện riêng trên PostgreSQL.
