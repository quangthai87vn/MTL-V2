# In bill trước, bổ sung liên hệ sau

## Dùng tại quầy

1. Vào **Hóa đơn** trên `/sales` hoặc PWA đã cài. Khi tạo phiếu, tích **Khách lẻ · Bổ sung SĐT sau** hoặc **Nhận máy trước · Bổ sung SĐT sau**. Tên gợi nhớ chỉ thuộc phiếu. Có thể nhận máy chưa báo giá. Không dùng số giả.
2. Chọn **Lưu & in phiếu**, kiểm tra bản xem trước bill 80 mm rồi in. Nếu máy in lỗi, mở lại phiếu đã lưu để in lại, tránh lập thêm phiếu.
3. Lọc **Chưa có SĐT** trong **Trạng thái khác** trên PC hoặc **Bộ lọc hóa đơn → Lọc nhanh** trên điện thoại. Mở chi tiết, tiến độ hoặc trả máy, chọn **Bổ sung SĐT**. Nhập số điện thoại vào ô tìm khách. Tìm đúng hồ sơ hoặc xác nhận tạo mới rồi **Lưu liên hệ**. Nếu trùng số, đối chiếu tên và mã khách trước khi chọn. Nếu đã có người sửa, mở lại phiếu.
4. Lúc giao, chọn **Quét bill** cạnh ô tìm kiếm. Đầu đọc USB/Bluetooth ở chế độ bàn phím HID cần gửi Enter sau mã. Có thể nhập tay, chọn ảnh hoặc bấm **Dùng camera** trên HTTPS. Giữ mã nằm ngang trong khung. Mã chỉ dùng để tra cứu. Phiếu phải thuộc công ty đang đăng nhập và người dùng phải được xem hóa đơn. Đầu đọc chỉ nhập vào ô đang có tiêu điểm.
5. Với máy chờ nhận, kiểm tra model, serial, phụ kiện, người nhận và tiền đã thu. Chọn từng máy nếu có nhiều máy. Bổ sung SĐT trước khi giao hoặc xác minh theo quy trình cửa hàng và tích xác nhận ngoại lệ. Thao tác này được ghi nhật ký khi bàn giao. Chọn phương thức thanh toán rồi nhấn xác nhận. Nếu mất kết nối, hãy xem lại trạng thái trước khi thử tiếp.
6. Phiếu đặt cọc vẫn theo quy tắc cũ. Muốn ghi nợ khi giao, trả góp hoặc dùng voucher phải có liên hệ hợp lệ và đủ quyền. Thông báo nội bộ tiếp tục theo cấu hình. Không gửi Zalo OA cho khách chưa có số.

## Kỹ thuật và phân quyền

- Không cần migration. Cột CustomerId và CustomerPhone cho phép null. Bản chưa định danh chỉ lưu tên hiển thị trong phiếu. Khóa duy nhất của số phiếu là cặp CompanyId và Number. Trạng thái thiếu liên hệ dựa trên số điện thoại trống, không phụ thuộc trạng thái sửa chữa hay thanh toán.
- Tạo qua API bán hàng hiện có với `deferContact=true`, tên và số có thể là chuỗi trống, bỏ ID và dữ liệu liên hệ cũ. Dùng lại Idempotency-Key khi gửi lại đúng yêu cầu. Giữ chế độ Financial Core hiện hành.
- `PATCH /api/sales/{id}/contact` nhận token phiên bản, phone và một trong hai lựa chọn customerId hoặc createNew kèm name. Cần sales.read, customers.read và quyền sửa phiếu theo InvoiceEditPolicy. Tạo khách cần customers.manage. Kiểm tra lại liên hệ, trạng thái và token dưới khóa giao dịch. Có nhật ký AttachContact. Không phát hành lại hóa đơn, xuất kho hay ghi thu lần nữa. Cộng phần mua hợp lệ vào thống kê CRM khi liên kết lần đầu.
- Giao máy vẫn qua API bàn giao hiện có. Ngoại lệ thiếu số cần quyền bàn giao, token hiện tại và recipientVerified. Nhật ký PickupWithoutPhone ghi nhân viên, máy và phiếu. Hệ thống không dùng mã bill để cấp quyền. Tra cứu qua /api/print/lookup theo phạm vi công ty. Mô hình phiếu hiện tại không có khóa chi nhánh riêng.
- BillRenderer v2 dựng Code 128 B từ số do server cấp. Mã cũ dài hơn 16 ký tự hoặc ngoài ASCII in được giữ số dạng chữ. Độ cao vạch 104 px ở 203 dpi, lề trắng ít nhất 10 module. Mã tem R: được tra cứu theo quy ước cũ. Không cần đổi tem, A4 hoặc bill thu hàng.
- Trạm Windows hỗ trợ BillPng và báo chiều cao khổ in hợp lệ sẽ dùng ảnh máy chủ. Trước khi cập nhật thực tế, kiểm tra xem trước có mã. Nếu trạm cũ còn dùng bố cục cục bộ, chờ hết hàng đợi, dùng gói MTL.PrintService hiện hành, chạy Kiem-tra.cmd rồi Cai-dat.cmd với quyền quản trị và giữ khóa ghép nối, ba máy in. Xem tools/MTL.PrintService/HUONG-DAN.txt. Không chạy song song bản Startup. In ở tỷ lệ 100% và kiểm tra mép giấy.

## Nhập số điện thoại và tiếp nhận từ văn bản

Nhân viên nhập số hoặc tìm khách có sẵn. Web/PWA và nhóm Zalo hỗ trợ tiếp nhận bằng văn bản. Máy chủ đã bỏ các đường nhận ảnh SĐT, âm thanh và lệnh thoại kể cả khi cấu hình cũ còn bật. Quét mã bill, ảnh máy và đọc căn cước của Thu hàng hoạt động độc lập.

## Kiểm thử lại

Dùng PostgreSQL **riêng, có thể xóa**, tên database chứa test, cấu hình MTL_TEST_CONNECTION_STRING. Bộ kiểm thử tạo lại dữ liệu. Không dùng chuỗi kết nối vận hành. Trong PowerShell tại MTL.V2, sau khi cài phụ thuộc dự án và Playwright cùng Chromium hoặc cấu hình CHROMIUM là đường dẫn Chrome, chạy

```powershell
$env:MTL_BILL_TEST_OUTPUT = Join-Path (Get-Location) 'artifacts/bills'
dotnet build MTL.V2.slnx
dotnet test MTL.V2.slnx --no-build
dotnet run --project tools/MTL.PrintService -- --self-test artifacts/print-offline
Set-Location src/MTL.Web
npm run build
npm run lint
node --test tests/*.test.mjs
node tests/billContact.browser.mjs
```

Dùng thư mục bill trống cho lần đầu. Bài kiểm thử Chrome chặn kết nối ngoài, dùng API giả lập và giải mã trực tiếp các PNG do .NET xuất. Kết quả này tách biệt với kiểm thử API trên PostgreSQL và bản in giấy thực tế.

## Nâng cấp và quay lại

Khi được phê duyệt, cập nhật API trước, Web/PWA sau. Đóng bản xem trước cũ và mở lại. Giữ đường dẫn /mobile/#/sales. Đối chiếu tài khoản nhân viên và quản trị, in một ca thử trên POS80, quét bằng đầu đọc và iPhone/Android. Kiểm tra hóa đơn đã giao, mất mạng, trả từng máy, nhập số bằng tay và tải lại ứng dụng đã cài.

Nếu cần quay lại bản cũ, dừng tạo mới, xử lý hàng đợi in, rà soát phiếu chưa có SĐT. Nên đưa Web về bản trước trước tiên và giữ API tương thích cho các phiếu còn thiếu số. Bản cũ có thể từ chối sửa các phiếu này. Chỉ hạ API khi có phương án xử lý các phiếu đang mở. Giữ nguyên CSDL, không xóa lịch sử hay tự điền số. Không đổi chế độ tài chính.
