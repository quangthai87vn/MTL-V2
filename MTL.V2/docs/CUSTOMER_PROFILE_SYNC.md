# Đồng bộ hồ sơ khách hàng từ Thu hàng và chứng từ

Nhánh `codex/customer-profile` dựa trên `origin/main` tại `931628dbcff746149330292f0e9b4ae0efbcfe6e`. Thử nghiệm bằng dữ liệu giả, chưa đưa vào vận hành.

## Vì sao phiếu có thông tin nhưng danh bạ thiếu

Desktop gửi trường người bán mà thiếu ý định cập nhật khách. Mobile mặc định bỏ chọn. API ghi bản chụp người bán lên phiếu, chỉ chép một số trường sang khách khi có cờ. Với người mới, ban đầu API chỉ gán tên và số điện thoại. Làm mới danh sách không thể bổ sung các giá trị chưa được ghi.

Các rủi ro khác gồm PUT hồ sơ thiếu trường, nhánh lập và sửa bán hàng, sửa thông tin chứng từ đã ghi sổ và việc coi đổi số là đổi người. Bản sửa tách lưu hồ sơ theo ID khỏi chọn khách, bỏ ghi ngược thông tin liên hệ của khách đã có từ các nhánh bán hàng này. Giữ logic tính tổng giao dịch và ngày mua. Không thay đổi import, tác vụ nền, chuyển báo giá, Zalo hay mẫu in. Công cụ nhập dữ liệu trực tiếp ngoài API không tham gia khóa ứng dụng.

## Xử lý một khách hàng

1. Tìm đúng mã người bán. Nếu trùng số, đối chiếu thông tin để chọn đúng người. Đổi số của cùng người ngay trên hồ sơ. Chỉ dùng **Đổi khách** khi đổi người, xác minh lại thiết bị và ảnh trước khi xác nhận.
2. Mở phiếu Thu hàng, kiểm tra thông tin rồi chọn **Đối chiếu**. Trên điện thoại kiểm tra tại phần xem phiếu. So từng dòng với hồ sơ hiện tại. Dòng vừa gõ hợp lệ có thể được chọn sẵn. Xác nhận kết quả nhận dạng và chọn riêng các trường cần chép. CCCD phải gồm 12 chữ số, giữ nguyên số 0 đầu.
3. Với phiếu mở, chọn **Chọn tất cả** hoặc đánh dấu từng dòng rồi **Lưu phiếu & hồ sơ**. Bỏ chọn hết để **Chỉ lưu phiếu** cho khách đã tồn tại. Người bán mới cần tên và số điện thoại để tạo hồ sơ. Khi chi tiền, kiểm tra cả lựa chọn cập nhật và số tiền trước khi xác nhận.
4. Với phiếu đã khóa, mở xem, đánh dấu các dòng rồi **Cập nhật hồ sơ từ phiếu**. Máy chủ đọc lại bản chụp, không cần chụp thẻ lại khi đã có số hợp lệ. Lệnh riêng này chỉ cập nhật khách. Nếu khác CCCD, sai người, thiếu bản chụp hay không giải mã được, dừng để xác minh tại cửa hàng. Không sửa khóa chứng từ hoặc suy đoán từ phiếu mới nhất.
5. Khi báo phiên bản cũ, đối chiếu lại giá trị mới trước khi lưu. Nếu mất phản hồi, thử lại cùng yêu cầu khi màn hình còn mở. Khi đã đóng, kiểm tra phiếu trong danh sách trước khi lập lại.
6. Tìm lại mã hoặc số mới trong Khách hàng, kiểm tra lịch sử và các trường còn khác. Không gửi ảnh căn cước hay số đầy đủ qua kênh hỗ trợ.

Trong Khách hàng, Hóa đơn, Sửa chữa và Báo giá, **Sửa hồ sơ → Lưu hồ sơ** ghi ngay. Hủy chứng từ sau đó vẫn giữ lần cập nhật này. Hủy trình sửa trước khi lưu sẽ bỏ các thay đổi chưa lưu. Với báo giá khách lẻ, chỉ chọn hồ sơ sau khi xác định đúng người. Thu hàng dùng bảng đối chiếu riêng chung cho hai giao diện để gộp hai lần ghi vào một giao dịch.

## Hợp đồng và quyền

- Quyền sửa hồ sơ là `CustomersManage`. Đồng bộ và xem định danh từ Thu hàng cần thêm `TradeInsManage`. Quyền chi tiền và khóa kỳ vẫn áp dụng như trước. Không cấp thêm quyền.
- `GET /api/customers/{id}/profile` trả hồ sơ có phiên bản, cấm lưu cache. `POST /api/customers/search`, `lookup`, `contacts` nhận từ khóa trong nội dung. Các danh sách và chi tiết thông thường không trả CCCD đầy đủ.
- `POST /api/customers` tạo. `PUT /api/customers/{id}` nhận lệnh cập nhật có `fullName`, `fields`, `expectedVersion`, `source`, `documentId` nếu có và giá trị những trường đã chọn. Tên trường cho phép gồm fullName, phone, address, citizenId, email, birthday, taxCode, notes. Muốn xóa giá trị tùy chọn cần nêu trong cả `fields` và `clearFields`. Không xóa tên hay CCCD bằng giá trị trống.
- `GET /api/trade-ins/customers/{id}/comparison` nhận thêm receiptId và revision khi dùng phiếu cũ. Kết quả có phiên bản và số đã lưu nếu có. Chỉ lưu trong bộ nhớ lúc thao tác. Bảng so sánh che số.
- POST/PUT phiếu giữ nguyên Idempotency-Key, revision và intent. Gửi thêm `updateCustomer` và `customerUpdate` gồm expectedVersion, fields trong nhóm fullName, phone, address, citizenId. Danh sách rỗng giữ nguyên khách cũ. Khi chọn CCCD mới dùng citizenIdSource bằng typed và identityConfirmed bằng true. Với storedReceipt, máy chủ đọc số của đúng người trên phiếu. Không dùng bốn số cuối để cập nhật. Hủy, sửa ghi chú và chi số dư không sửa khách.
- `POST /api/trade-ins/{id}/customer-update` nhận customerId, revision, customerUpdate. Chỉ lấy giá trị từ phiếu đã lưu. `GET /api/trade-ins/customer-discrepancies` thống kê riêng công ty, đếm khách phân biệt theo trường trong missing và conflict, đếm phiếu thiếu bản chụp hoặc không giải mã được trong noSnapshot và unreadable. Không cộng các dòng thành tổng khách. Có nhật ký truy cập, không sửa dữ liệu nghiệp vụ và không có lệnh ghi bù hàng loạt.
- API dùng bộ lọc công ty và khách chưa xóa, khóa giao dịch PostgreSQL theo công ty, phiên bản từ UpdatedAtUtc ở độ phân giải micro giây. Lỗi nhập liệu trả 400, thiếu quyền 403, sai phạm vi có thể trả 404. Xung đột trả 409, ví dụ PROFILE_STALE, PHONE_DUPLICATE, IDENTITY_DUPLICATE, IDENTITY_CONFLICT, SELLER_INVALID. Không gộp hồ sơ trùng cũ.
- Nhật ký CustomerProfile có người, công ty, thời gian, mã khách, nguồn, mã chứng từ nếu có, trường và kết quả thành công. Không đưa giá trị CCCD hay ảnh vào nhật ký. Chưa có nhật ký nghiệp vụ riêng cho mọi lần bị từ chối. Phiếu giữ Data Protection. Cột Customer.CitizenId vẫn là chuỗi theo schema hiện có, không có lớp mã hóa cột mới. Không chép ảnh vào CRM.
- Client cũ vẫn có thể gửi PUT không có phiên bản hoặc updateCustomer kiểu boolean. Không thể phát hiện đầy đủ bản nháp cũ nếu không có phiên bản đầu vào. Cần cập nhật đồng bộ API, Web và PWA trước khi nghiệm thu tại cửa hàng.

## Cập nhật và hoàn tác

Không có migration, chỉ mục mới, chạy bù hoặc thay đổi Financial Core. Trước khi phát hành cần sao lưu DB và bộ khóa hiện có, thử khôi phục trên bản sao, kiểm tra quyền, cập nhật API rồi Web/PWA, tải lại phiên cũ và kiểm tra trên thiết bị thật. Trước khi đối chiếu dữ liệu cũ nên xem thống kê theo công ty trong giờ ít tải vì thao tác đọc các phiếu và giải mã từng số.

Nếu cần hoàn tác, ngừng nhập liệu, trả Web/PWA và API về cùng phiên bản trước đó, tải lại ứng dụng. Không cần hạ schema. Hoàn tác mã không đảo ngược các hồ sơ đã lưu. Đối chiếu từng thay đổi với bản sao và nhật ký rồi sửa có xác nhận, không khôi phục đè cả DB hoặc sửa phiếu đã chốt. Phiếu quá cũ thiếu SellerName có thể vẫn dùng tên hiện tại khi in lại theo cơ chế cũ. Không thể tái tạo chắc chắn tên thời điểm lập khi không có bản chụp.
