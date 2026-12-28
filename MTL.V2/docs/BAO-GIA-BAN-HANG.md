# Báo giá bán hàng trong MTL.V2

## Q0 · Phạm vi và an toàn

Đối chiếu nhánh gốc 3c46384, AGENTS.md, tài liệu tài chính, các route bán hàng, quyền, migration và bốn tài liệu tham chiếu. Mã gốc đã có luồng bán, bàn giao, quyền giao nợ và hai chế độ ghi tiền. Chỉ dẫn lịch sử trong AGENTS.md về việc phê duyệt chuyển đổi và tình trạng triển khai trong IMPLEMENTATION_STATUS.md thuộc các thời điểm khác nhau. Giá trị mặc định trong compose không chứng minh chế độ máy chủ. Giữ nguyên cấu hình và sổ tài chính. Kiểm tra trước khi tách mã bằng bộ kiểm thử có sẵn (377 backend và 70 web).

Báo giá độc lập với hóa đơn, phiếu sửa chữa và trạng thái đơn hàng. Hai cờ phía API mặc định tắt. GET /api/quotes/options trả về quyền và khả năng hiện có của phiên đăng nhập. Chỉ đề xuất Chờ giao khi gateway báo IsFinancialCoreWriter. Không thay đổi writer để dùng báo giá.

## Q1 · Dữ liệu và giao diện

Migration 20261222150000_SalesQuotes bổ sung Quotes, QuoteVersions, QuoteEvents và QuoteConversions. Dòng hàng, dịch vụ, quà, ưu đãi, bên bán và thông tin khách nằm trong JSONB của phiên bản, giữ thứ tự thay vì tách bảng con. PDF phát hành được lưu theo phiên bản. Cần tính dung lượng PDF khi lập kế hoạch sao lưu PostgreSQL. Bản nháp sửa theo token. Thay đổi bản đã phát hành cần phiên bản mới và khách chốt lại. Nhân bản tạo báo giá gốc mới.

- Desktop vào Bán hàng → Báo giá. Trên PWA vào Hóa đơn → Báo giá hoặc dấu + → Lập báo giá. Có thể bắt đầu từ các sản phẩm được chọn. Lịch sử khách có mục riêng cho báo giá liên kết.
- Bước 1 · Chọn KHÁCH LẺ để báo giá nhanh hoặc tra số điện thoại và chọn đúng hồ sơ. Có thể ghi tên công ty chưa có số điện thoại. Chọn KHÁCH LẺ sẽ xóa thông tin khách khỏi biểu mẫu và giữ giỏ. Chỉ tạo khách hàng khi chủ động chọn thêm hồ sơ.
- Bước 2 · Tìm sản phẩm, chọn nhiều, quét mã hoặc thêm dịch vụ. Ảnh hiển thị trên màn hình. Khi mở lại, API /api/quotes/product-images tải ảnh theo lô và kiểm tra quyền xem sản phẩm. Hàng chưa đủ tồn vẫn có thể báo giá. Hệ thống kiểm lại khi lập hóa đơn.
- Bảo hành mặc định do /api/quotes/options cung cấp. Phiên bản này chưa có trường chính sách bảo hành chuẩn trong danh mục nên hàng hóa dùng 3 tháng và dịch vụ nhập tay dùng Không BH. Có thể chọn hoặc nhập riêng từng dòng. Hóa đơn giữ giá trị của bản đã chốt.
- Bước 3 · Kiểm tra khách, giỏ, ưu đãi, ngày hiệu lực và điều kiện giao hàng. Dùng Sửa để quay về từng nhóm. Bản nháp mở thẳng bước kiểm tra khi sửa. Bản nhân đôi và phiên bản mới bắt đầu từ bước khách hàng.
- Xem trước A4 lưu nháp. In và tải xuống không tự đánh dấu đã gửi. Khi khách đồng ý, ghi nhận đúng bản. Trước lúc chuyển, các thao tác báo giá không giữ hàng, tiêu voucher, thu tiền, tạo công nợ, xuất kho hay ghi doanh thu.
- API dùng /api/quotes, /api/quotes/calculate, /api/quotes/{id}, /revisions, /status/{target} và /api/print/quotes/{id}/revisions/{revisionId}/a4.pdf. PDF chỉ dành cho người có quyền trong công ty, hỗ trợ in trình duyệt. Chưa tích hợp in báo giá qua Print Agent hoặc bill nhiệt.

Bản V2 giữ nguyên schema và cờ tính năng hiện có. Cờ IsWalkIn và thông tin người lập, địa chỉ, email bên bán nằm trong JSONB. Mặc định bản cũ là báo giá đích danh. Bản phát hành tiếp tục dùng nguyên dữ liệu PDF đã lưu. Bộ dựng A4 thử ba bố cục theo chiều cao thực trước khi tách trang.

### Xóa và khôi phục

- Người có quyền xem và quản lý báo giá chọn **⋯ → Xóa báo giá** trong danh sách hoặc **Thêm → Xóa báo giá** trên bản mới nhất. Kiểm tra mã, khách và số tiền trước khi xác nhận. Muốn ghi nhận khách từ chối hoặc hủy giao dịch, dùng trạng thái tương ứng để phiếu vẫn có trong danh sách.
- **Thùng rác → Khôi phục** trả lại đúng mã, phiên bản và trạng thái trước khi xóa. Hạn báo giá vẫn tính theo ngày ban đầu. Báo giá đã chuyển thành hóa đơn không thể xóa, kể cả khi hóa đơn đã hủy.
- API dùng POST `/api/quotes/{id}/status/Deleted` và `/api/quotes/{id}/status/Restored` với `revisionId` và `token`. Cả hai thao tác khóa dòng, đổi token, ghi nhân viên và thời điểm vào lịch sử. Danh sách mặc định, số liệu, Excel, PDF và chuyển hóa đơn loại trừ báo giá trong thùng rác. Mã đã cấp không dùng lại. Không cần migration.

## Q2 · Chuyển bán

Với báo giá khách lẻ, chọn khách thật hoặc chủ động thêm hồ sơ trong màn hình chuyển. Cần có tên và số điện thoại hợp lệ. API so sánh tên, số và thời điểm cập nhật với hồ sơ đã khóa trong công ty. Nếu có thay đổi, chọn lại trước khi xác nhận. Hồ sơ được gắn lên hóa đơn, bản báo giá gốc vẫn là khách lẻ.

POST /api/quotes/{id}/conversion-preview chỉ đọc. Xác minh hồ sơ khách, không ghi đè người liên hệ. Nếu cần tạo khách, dùng quy trình tạo khách có sẵn. Xem lại giá, tồn khả dụng, liên kết SKU, hạn và khuyến mãi. Giữ giá khác danh mục cần quyền, đối chiếu giá và lý do. Nếu thay đổi nội dung chào bán, lập bản mới.

POST /api/quotes/{id}/convert dùng Idempotency-Key, token và mã phiên bản. Kiểm tra quyền trước khi trả kết quả cũ. Yêu cầu gửi lại cùng khóa và cùng nội dung trả lại hóa đơn đã tạo. Khác nội dung hoặc đã chuyển bằng khóa khác sẽ bị chặn. Giao dịch dùng chung luồng tạo hóa đơn bán, khóa báo giá và phiên bản, kiểm tra lại ưu đãi và tồn, lưu liên kết duy nhất theo công ty và báo giá gốc. Lỗi trước khi hoàn tất sẽ hoàn tác cả chốt nhanh. Nếu in lỗi, mở lại hóa đơn để in. Hủy hóa đơn không mở lại quyền chuyển báo giá gốc.

Chờ giao dùng Confirmed, mặc định chưa thu, không giữ hàng. Chọn serial khi bàn giao. Giao ngay cần thao tác rõ ràng, xác nhận tiền thực thu hoặc đủ điều kiện giao nợ. Với Legacy, chỉ cho giao ngay khi đáp ứng nghiệp vụ hiện hành. Không chuyển hàng bắt buộc serial qua đường giao ngay thiếu bước chọn serial.

## Cập nhật cơ sở dữ liệu thử và bật tính năng

1. Chỉ dùng môi trường kiểm thử độc lập. Sao lưu và thử khôi phục trước khi nâng cấp. Kiểm tra lịch sử EF. DatabaseInitializer chạy MigrateAsync lúc khởi động API, kể cả khi hai cờ tắt. Chỉ khởi động sau khi đã trỏ đúng database thử. Không chạy seed của tests/quotes trên dữ liệu cửa hàng.
2. Nếu cần duyệt SQL riêng, từ MTL.V2 chạy lệnh dưới đây với cấu hình kết nối thử và dotnet-ef 10. Mốc đầu yêu cầu đã có VoiceIntake. Nếu phiên bản cũ hơn, xem lại toàn bộ migration trung gian.

~~~powershell
dotnet build MTL.V2.slnx
dotnet ef migrations script 20261219152000_VoiceIntake 20261222150000_SalesQuotes --idempotent --project src/MTL.Infrastructure --startup-project src/MTL.Api --output artifacts/SalesQuotes.sql
~~~

3. Truyền các biến vào tiến trình API hoặc environment của dịch vụ trong compose, rồi khởi động lại API. Dùng cùng phiên bản Web và API.

~~~ini
Quotes__Enabled=true
Quotes__Conversion=false
Quotes__Days=7
~~~

Với compose.prod.yml, các biến tương ứng trong tệp .env là MTL_QUOTES_ENABLED, MTL_QUOTES_CONVERSION và MTL_QUOTES_DAYS. Tạo lại container API để áp dụng.

4. Trong Nhân viên cấp quotes.read để xem và in, quotes.manage để lập và chốt. Cấp customers.read và products.read để tra cứu, quyền tạo khách nếu cần. Đăng nhập lại. Kiểm tra phát hành và in trước. Hạn mặc định 7 ngày lịch gồm ngày lập.
5. Khi sẵn sàng thử chuyển, đặt Quotes__Conversion=true rồi khởi động lại API. Cấp quotes.convert, sales.read, sales.manage, customers.read, products.read, inventory.read. Chốt nhanh cần cả quotes.manage. Chỉ cấp quotes.price cho người được duyệt giá. Thu tiền cần finance.payments.post. Giao hàng cần quyền tương ứng theo chính sách sales.orders.deliver và inventory.manage, giao nợ cần sales.orders.deliver_with_debt. Kiểm tra options.later, quyền và tài khoản thu theo cấu hình hiện có.
6. Muốn tắt chuyển, đặt Quotes__Conversion=false. Muốn ẩn cả mô-đun, đặt thêm Quotes__Enabled=false. Khởi động lại API và tải lại ứng dụng. Giữ nguyên bảng, PDF và lịch sử.

## Tái hiện kiểm thử

Dùng .NET 10, Node và npm, PowerShell 7, PostgreSQL 18, Python 3, Playwright cho Node và Chromium. Để chạy browser cần module playwright có thể nạp từ Node, đặt NODE_PATH nếu cài riêng và CHROMIUM tới file thực thi. Cài pypdfium2 và Pillow trong Python để kiểm PDF. Chạy từ MTL.V2.

~~~powershell
dotnet build MTL.V2.slnx --no-restore
# MTL_TEST_CONNECTION_STRING phải trỏ đến database PostgreSQL thử dùng riêng, tên kết thúc bằng _test.
dotnet test MTL.V2.slnx --no-restore -c Release
Push-Location src/MTL.Web
npm ci
npm run build
node --test tests/*.test.mjs
npm run lint
Pop-Location
pwsh -NoProfile -File tests/quotes/run.ps1 -Browser
# Thay đường dẫn bằng thư mục Output của lệnh trên.
python -X utf8 tests/quotes/verify_pdf.py "artifacts/quotes-<GUID>"
~~~

Trên máy mới chạy dotnet restore trước. Script run.ps1 khởi tạo cluster riêng và hai API thử trên loopback, cổng 55832–55834, rồi dừng khi kết thúc. Dùng -PgBin nếu vị trí PostgreSQL khác. Hai cấu hình tài chính chỉ áp dụng trong tiến trình thử. Thư mục Output có mật khẩu ngẫu nhiên, khóa thử và cluster, không phân phối hay đưa vào Git.

## Đối chiếu nghiệm thu

Cả 24 kịch bản API và PostgreSQL đã chạy đạt trong môi trường thử. Giới hạn của từng nhóm được ghi bên dưới.

| Ca | Nội dung đã kiểm tra |
|---|---|
| 01 | Khách chưa có hồ sơ, lập và in |
| 02 | Sửa hai lần, token cũ và lịch sử |
| 03 | Hết hạn lúc xác nhận |
| 04 | Đổi tên hoặc thay giá sản phẩm, quyền duyệt |
| 05 | Liên kết SKU và tồn khả dụng khi cộng nhiều dòng |
| 06 | Hai nhân viên chuyển đồng thời, thử lại cùng khóa, xung đột nội dung |
| 07 | Khách trùng điện thoại hoặc sai công ty |
| 08 | Báo có voucher, tranh lượt cuối với bán trực tiếp |
| 09 | Chờ giao hàng có serial |
| 10 | Legacy không hỗ trợ giao sau |
| 11 | 20 triệu, thu 2 triệu rồi thu 18 triệu và giao ngày khác, chỉ ghi doanh thu một lần |
| 12 | Giao còn nợ, kiểm tra hạn, lý do và quyền |
| 13 | Gây lỗi ràng buộc khi lưu liên kết và kiểm tra hoàn tác |
| 14 | Mô phỏng lỗi máy in phía máy khách sau khi lấy PDF, lấy lại PDF và kiểm tra không lập trùng |
| 15 | Hủy hóa đơn, giữ liên kết, không chuyển lại. Chưa thử hoàn hàng thực tế |
| 16 | A4 tiếng Việt 1, 10 và 30 dòng cấu hình dài, tương ứng 1, 2 và 3 trang. Kiểm tra tiêu đề, thứ tự và tổng chỉ ở cuối |
| 17 | Truy cập trái công ty vào chi tiết, xem trước và PDF |
| 18 | Bán trực tiếp song song với chuyển báo giá, kiểm thử hồi quy bằng bộ test có sẵn. Không gọi Zalo thật |
| 19 | Hủy chốt nhanh, thiếu quyền, kết hợp lỗi giao dịch ở ca 13 |
| 20 | Thu đủ trước, giao sau, không thu trùng |
| 21 | Nháp, phát hành, sự kiện gửi, thay đổi dữ liệu danh mục cục bộ mô phỏng Woo. Không đồng bộ Woo thật |
| 22 | Chuyển sang khách lẻ, bỏ thông tin cũ, mặc định bảo hành với trường thiếu, null hoặc trắng. Kiểm tra quyền và đọc phiên bản không có cờ |
| 23 | Chuyển sang khách thật, chặn sai công ty hoặc hồ sơ thay đổi. Gửi lại đúng khóa và so sánh PDF từng byte |
| 24 | Mẫu 10 máy trên 1 trang, tổng 107.000.000 đ. Thử thêm hàng hết kho, tiền lớn, điều kiện dài và một dòng trải qua 5 trang |

Backend Release đạt 377/377. Build Web gồm TypeScript và Vite đạt, test Web đạt 70/70. ESLint phần thay đổi đạt. Lint toàn Web còn 3 lỗi no-control-regex trong src/lib/reportExport.ts dòng 8, 14, 113 ngoài phạm vi. Kiểm tra ở 1440, 360, 390 và 430 px trên bản build, API thật cục bộ và dữ liệu giả. Mặc định dùng Chromium. Đặt Q_ENGINE=webkit để chạy lại bằng WebKit, tùy chọn WEBKIT để chỉ định đường dẫn thực thi và Q_WIDTHS để giới hạn chiều rộng theo danh sách cách nhau bằng dấu phẩy. Kịch bản kiểm tra ảnh tem Code 128, phiên bản, nhân bản và đủ 10 sản phẩm chạy tại 390 và 1440 px. Không kiểm tra thiết bị vật lý, cache service worker khi nâng cấp, máy in giấy hoặc dịch vụ bên ngoài.

## Chủ cửa hàng có thể thử lại

Trên máy thử, lập báo giá 2 laptop giá 9.790.000 đ, 2 chuột giá 150.000 đ, 2 túi giá 180.000 đ và giảm đơn 240.000 đ. Đối chiếu 20.000.000 đ trên màn hình, A4 và bản chốt. Thử sửa bản phát hành và in lại bản cũ. Xác nhận đúng khách ở bản mới. Khi Chờ giao khả dụng, chọn thu thực tế 2.000.000 đ. Mở hóa đơn và kiểm tra còn 18.000.000 đ, mã báo giá và số phiên bản. Thử mở cùng báo giá ở cửa sổ thứ hai và kiểm tra chỉ có một hóa đơn. Bàn giao với serial và kiểm tra phần thu còn lại bằng dữ liệu thử.
