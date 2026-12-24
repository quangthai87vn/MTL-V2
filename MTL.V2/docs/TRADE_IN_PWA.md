# Thu hàng trên PWA · MTL.V2

Xem [hướng dẫn đồng bộ hồ sơ khách hàng](CUSTOMER_PROFILE_SYNC.md) để chọn từng trường, xử lý phiếu đã chi và đối chiếu lại khi hồ sơ thay đổi.

## Thao tác tại quầy

Mở Thu hàng hoặc chọn dấu + → Tạo phiếu thu hàng trên PWA.

1. **Người bán.** Tra số điện thoại, chọn đúng hồ sơ khi trùng. Đổi người bán sẽ bỏ ảnh và thông tin nhận diện của người trước, giữ các dòng hàng.
2. **Chụp căn cước.** Chụp hoặc chọn ảnh từ thư viện. Ứng dụng tìm QR trên cả hai mặt và dùng OCR tiếng Việt khi cần. Chụp lại nếu ảnh lóa hoặc mờ. Mặc định ảnh mới chỉ dùng tạm để đọc. Chỉ chọn lưu ảnh cùng phiếu khi cửa hàng có nhu cầu và được phép lưu.
3. **Kiểm tra thông tin.** Đối chiếu họ tên có dấu, đủ 12 chữ số kể cả số 0 đầu và địa chỉ với thẻ. Chọn giá trị đúng khi nguồn đọc mâu thuẫn. Có thể dừng đọc, chụp lại hoặc nhập tay. Thông tin người bán lưu theo phiếu. Việc cập nhật hồ sơ khách hàng hiện có cần chọn riêng và có quyền.
4. **Hàng hóa.** Nhập từng món, số lượng, đơn vị, giá thu và ghi chú. Kiểm tra tổng cửa hàng cần trả. Phiếu này không tự nhập kho.
5. **Chi trả người bán.** Chọn tiền mặt, chuyển khoản hoặc kết hợp và đúng quỹ/tài khoản VND. Kiểm tra riêng ngày thu và thời điểm thực chi theo giờ Việt Nam. Chọn lưu chưa chi nếu chưa trả tiền. Chỉ xác nhận đã chi sau khi thực trả. Thao tác này ghi sổ, không chuyển tiền qua ngân hàng.

Mở phiếu đã lưu để xem, sửa từng nhóm hoặc duyệt lại năm bước. Hủy chỉnh sửa sẽ bỏ phần đang sửa. In lại A4 hoặc bill 80 không phát sinh chi. Nếu mất mạng khi lưu, thử lại trong cùng màn hình để dùng lại mã yêu cầu. Nếu đã thoát, tra cứu phiếu và đối soát trước khi thao tác tiếp.

## Quy tắc ghi sổ

- Việc ghi chi cần chế độ `FinancialCore:WriteMode=FinancialCore` đang được vận hành và quyền `finance.payments.post`. Chi lùi ngày cần `finance.payments.backdate` và lý do. Không tự đổi chế độ tài chính chỉ để bật PWA.
- Ví dụ thu một máy 6.500.000 ₫, trả tiền mặt 1.500.000 ₫ và chuyển khoản 5.000.000 ₫. Hai khoản chi và phân bổ vào cùng phiếu được lưu trong một giao dịch. Sai nguồn thứ hai phải hoàn tác cả hai. Hệ thống kiểm tra kỳ, nguồn, dư phải trả và phiên bản phiếu khi ghi. Nếu có người khác cập nhật, tải lại trước khi quyết định.
- Tổng thu hàng dựa trên phiếu hoàn tất theo ngày thu. Đối soát thực chi theo bút toán và ngày trả tiền. Phiếu đã chi hoặc có lịch sử tài chính bị khóa các thay đổi ảnh hưởng đến người bán, tổng tiền và xóa. Có thể sửa ghi chú theo quyền. Với phiếu đang xử lý còn dư, chỉ chi phần còn phải trả. Phiếu cũ đã hoàn tất nhưng thiếu lịch sử được đánh dấu chưa đối soát, không tự tạo khoản chi bù.

## Căn cước và hạ tầng

- Quyền truy cập đầy đủ cần đồng thời `tradeins.manage` và `customers.manage`. API đọc riêng `GET /api/trade-ins/{id}/identity` kiểm tra quyền, ghi nhận truy cập và trả về với no-store. Không bật ghi nội dung yêu cầu hay phản hồi có dữ liệu cá nhân tại proxy, APM hoặc API.
- QR dùng BarcodeDetector khi khả dụng, dự phòng ZXing. Tesseract.js chạy trong Web Worker tại thiết bị, dùng mô hình tiếng Việt `4.0.0_best_int`. Không cần dịch vụ OCR bên ngoài hoặc container OCR. Phục vụ cùng nguồn qua HTTPS toàn bộ thư mục dist, gồm `assets/worker.min-*.js`, `assets/tesseract-core-lstm.wasm-*.js` và `assets/ocr-*/vie.traineddata.gz`. Kiểm tra máy chủ không trả trang HTML thay cho tài nguyên, không giải nén nhầm tệp mô hình và chính sách trình duyệt cho phép worker cùng nguồn và WebAssembly.
- Ảnh vào tối đa 20 MB, thu nhỏ cạnh dài còn tối đa 2.000 px. OCR xếp hàng từng ảnh, giới hạn 25 giây mỗi lượt. Tải mô hình lần đầu cần kết nối. Nếu thiếu tài nguyên hoặc quá thời gian, nhân viên có thể nhập tay. Không có bước xác thực thẻ thật hay tự chỉnh phối cảnh.
- Khi chọn lưu, API kiểm tra JPEG, giới hạn 5 triệu điểm ảnh, cạnh tối đa 3.000 px, chuỗi dữ liệu mỗi ảnh tối đa 3,2 triệu ký tự và yêu cầu 8 MB. API mã hóa lại ảnh để loại metadata. Dữ liệu căn cước và ảnh lưu mới trên phiếu được bảo vệ bằng ASP.NET Data Protection. Dữ liệu cũ không tự chuyển đổi hàng loạt. Không đặt thời hạn xóa tự động khi chưa có chính sách lưu giữ của cửa hàng. Xóa mềm phiếu không xóa vật lý ảnh. Trước khi dùng ảnh thật cần xác định thời hạn, người phụ trách và quy trình xóa cả bản sao lưu.

## Phát hành và đường lui

1. Sao lưu PostgreSQL và bộ khóa Data Protection riêng biệt, kiểm tra phục hồi. Giữ cố định `DataProtection:KeysPath` trên ổ bền vững dùng chung cho các bản sao API với tên ứng dụng `MTL.V2`. Giới hạn quyền đọc bộ khóa. Mất khóa có thể làm mất khả năng đọc số và ảnh đã mã hóa.
2. Rà soát migration đang chờ trên bản sao dữ liệu. Áp dụng `20261216153000_TradeInSeller` trước khi chạy API mới. Migration bổ sung sáu cột cho người bán và phiên bản phiếu, đều cho phép null. Phiếu cũ dùng dữ liệu khách hàng khi chưa có bản lưu riêng. Không bỏ qua kiểm tra phiên bản lược đồ của công cụ tài chính.
3. Xuất bản API với thư viện SkiaSharp phù hợp nền tảng, kiểm tra giải mã JPEG trên máy đích. Tại `src/MTL.Web` chạy `npm ci`, `npm run build`, phát hành đồng bộ dist và tài nguyên OCR. Kiểm tra quyền, kỳ mở và quỹ trên môi trường thử.
4. Dùng ảnh tổng hợp có QR ở từng mặt và ảnh không QR, theo dõi mạng để xác nhận không gửi ảnh cho bên ngoài. Thử lưu tạm, sửa, chi kết hợp, thử lại, in lại, kiểm tra sổ và tồn kho trên môi trường thử. Kiểm tra cả camera iPhone, Android, bàn phím và máy in trước khi dùng thật.
5. Nếu cần lùi bản, dừng ghi Thu hàng, đối soát yêu cầu đang xử lý, giữ nguyên cột mới, khóa và sổ. Ưu tiên giữ API có cơ chế khóa và lùi giao diện tương thích sau khi thử trên bản sao. Không chạy API cũ cho phép ghi đè phiếu đã chi, không xóa giao dịch hoặc hạ lược đồ khi đã có dữ liệu mới.

## Bản sao riêng bộ khóa căn cước

API dùng bộ khóa Data Protection hiện có của MTL.V2 ở volume `data-protection-keys` gắn vào `/keys`. Giữ nguyên các khóa hết hạn để đọc dữ liệu cũ. Bản sao lưu tổng hợp `scripts/backup-intake.sh` đã chứa bộ khóa trong `files.tar.gpg`. Xem thêm [cách phục hồi bản tổng hợp](INTAKE_GOOGLE_DRIVE.md).

Trên máy chủ Linux có Python 3.9+ và python3-cryptography, chạy `python3 scripts/backup-keyring.py` bằng tài khoản vận hành. Cần cấu hình khôi phục trong `~/.config/mtl-v2` và đối chiếu khóa công khai với máy phục hồi trước khi cài. Đặt quyền thư mục khóa API 700, tệp XML 600. Lên lịch mỗi giờ vào phút 10 và chạy ngay sau phát hành. Mỗi phiên bản nội dung tạo một tệp JWE riêng trong `backups/keyring`. Chương trình đọc XML trong bộ nhớ, mã hóa AES-256-GCM và bọc khóa từng bản bằng khóa công khai RSA-OAEP-256. Bản trùng nội dung được kiểm tra lại SHA-256. Giữ bản cũ khi đổi cặp khóa khôi phục, không xóa các khóa riêng còn cần.

Sao chép tệp .jwe đã mã hóa sang máy dự phòng bằng SSH, giữ nguyên tên tệp. Không đồng bộ khóa riêng. Lịch trên máy chủ không tự chuyển các bản JWE mới sang Windows. Bản sao ngoài máy chủ theo lịch phụ thuộc kết nối Google Drive của bộ sao lưu tổng hợp. Kiểm tra mốc `backups/intake/.drive/last-success` và nhật ký, không suy ra đã tải lên từ việc có lịch cron.

Trên PowerShell 7.4+ chạy `./scripts/Restore-Keyring.ps1 -Archive <đường-dẫn-tuyệt-đối-tệp.jwe>`. Mặc định chỉ xác thực và giải mã trong bộ nhớ bằng khóa phục hồi Windows. Khi phục hồi thật, dùng thêm `-ExportDirectory` trỏ tới thư mục mới trên ổ cách ly được bảo vệ. Đối chiếu nguồn bản sao và kiểm tra dữ liệu trên môi trường phục hồi trước khi gắn vào API. Không ghi đè volume đang hoạt động.
