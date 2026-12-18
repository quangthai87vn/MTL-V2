# Báo cáo điều hành cửa hàng · P0 và P1

Cơ sở đối chiếu là nhánh main tại `5adb191` và hai tệp đề xuất, bản mẫu HTML trong `docs/Bao cao dieu hanh`. Bản này chạy cục bộ. Chưa đối chiếu sổ thật hoặc cập nhật máy chủ.

## Cách dùng

- Trên PWA, mở biểu đồ ở đầu trang hoặc vào Hóa đơn → Bộ lọc → Doanh thu hôm nay → ô doanh thu. Quay lại để tiếp tục trên màn hình trước. Bốn tab nghiệp vụ được giữ nguyên.
- Web mở `/reports`, PWA mở `/mobile/#/reports`. Tổng quan mặc định là hôm nay. Chọn từng số, nguồn tiền, cột biểu đồ hoặc cảnh báo để xem chi tiết. Chọn **Các lần thu** để xem cả những lần thu ngoài kỳ của cùng phiếu. Chọn **Xem phiếu** để mở bản xem nhanh.
- Trên Web, **Phân tích theo kỳ và lọc nâng cao** giữ bộ lọc nghiệp vụ, người lập, nguồn, tài khoản, so sánh kỳ, in và Excel. Lọc theo tài khoản ở đây chọn toàn bộ giá trị các phiếu bàn giao có nguồn đó. Cột thu chỉ tính khoản nhận từ nguồn đã chọn. Để truy từ số tiền ngân hàng đến lần thu cụ thể, vào **Tiền về từng nguồn**.
- **Đối soát** cho nhập số thực đếm hoặc sao kê ở từng quỹ đủ dữ liệu. Chênh lệch bằng thực đếm trừ dự kiến. Có thể xuất bảng thử trong phiên. Rời trang hoặc đổi kỳ sẽ xóa số vừa nhập. Đối chiếu tiền mặt thủ công vẫn có trong mục thu gọn.

## Chỉ số và phạm vi

Múi giờ Asia/Ho_Chi_Minh. Kỳ gồm đầu ngày đầu đến trước đầu ngày kế tiếp ngày cuối. Ngày hiện tại dừng ở thời điểm truy vấn, kỳ so sánh dừng cùng giờ. Kỳ gốc bằng 0 hiển thị “Chưa có kỳ đối chiếu”. Chứng từ và giao dịch dùng bộ lọc công ty hiện hành của DbContext. Không thay đổi dữ liệu lịch sử, quy tắc ghi sổ hoặc tồn kho.

Mọi báo cáo cần `reports.read`. Cột quyền dưới đây ghi quyền bổ sung. Quản trị là vai trò Administrator. Dashboard và tóm tắt Hóa đơn có chính sách quyền riêng sẵn có.

| Chỉ số | Nguồn, mốc ngày và trạng thái | Đảo, ngoại lệ | Quyền bổ sung |
|---|---|---|---|
| Giá trị bàn giao | SalesInvoice.TotalAmount sau giảm, theo DeliveredAtUtc, một lần mỗi phiếu. Bán Delivered, sửa Delivered hoặc Returned | Bỏ lưu trữ, hủy, bán trả lại. Trừ phiếu giảm trừ đã ghi của sửa trả lại, đảo giảm trừ theo dấu. Thiếu ngày giao dùng ngày lập và đánh dấu | Chi tiết cần sales.read |
| Doanh thu theo sự kiện | RevenueEvent.RevenueDateUtc, Posted và Reversed. Dashboard từ đầu tháng VN tới hiện tại | Giữ gốc, trừ Reversal đúng ngày đảo một lần. Không suy ra phân bổ từng máy | Dashboard dùng dashboard.read, điều hành cần quản trị |
| Thu theo phiếu | Phân bổ bán hàng Posted và thanh toán không thất bại, theo PaidAtUtc. Lịch dự kiến tách riêng | Đảo thu trừ theo EffectiveAtUtc. Đã thu lũy kế trên phiếu có thể khác thu trong kỳ | Tóm tắt Hóa đơn dùng sales.read. Phân tích giữ quyền báo cáo cũ, ẩn số và chủ tài khoản với người không quản trị |
| Thực thu, thực chi, ròng | Sổ FinancialLedgerEntry VND Posted theo EffectiveAtUtc, bỏ OpeningBalance. Phân nhóm theo quỹ và lần nhận. Ròng bằng thu trừ chi | Chi gồm hoàn tiền, đảo điều chỉnh phía gốc. Bỏ cả hai vế chuyển nội bộ. Cảnh báo khoản chưa xác minh. Chế độ cũ chỉ có thanh toán bán, sửa và mua | Quản trị, xem lịch sử phiếu cần thêm sales.read |
| Số dư dự kiến | OpeningBalance cộng biến động đã xác minh từ LedgerStartAtUtc tới trước kỳ, cộng biến động đã xác minh trong kỳ | Bao gồm chuyển quỹ, ghi rõ thiếu số đầu kỳ. Không chốt quỹ | Quản trị |
| Dư nợ | Hóa đơn đã giao, phân bổ, giảm trừ, xóa nợ, bù trừ, hoàn vượt thanh toán theo mốc hiệu lực. Tách cuối kỳ, sau giao hiện tại và chờ thu trước giao | Tính theo dấu chứng từ đảo. Thu sau kỳ không giảm nợ cuối kỳ. Quá hạn theo PaymentDueDateUtc, tuổi nợ theo ngày lập | Quản trị |
| Sửa chữa | RepairOrder theo từng ReceivedAtUtc, CompletedAtUtc, DeliveredAtUtc. Đếm trả theo máy Delivered hoặc Returned | Hàng đợi bỏ máy hủy, đã trả. Sửa 3 ngày từ lúc bắt đầu hoặc nhận. Chờ nhận 48 giờ theo lịch sử trạng thái hoặc hoàn thành. Một máy có thể ở nhiều nhóm nhưng tổng theo ID duy nhất | Cảnh báo, xem phiếu và gọi cần sales.read |
| Tồn lâu | Serial InStock hoặc Reserved từ 90 ngày theo PurchasedAtUtc | Hiện tại, thiếu ngày mua không đoán tuổi tồn | Cảnh báo cần products.read |
| Thu hàng | Phiếu Completed theo ReceivedAtUtc. Tiền chi theo phân bổ đến cuối kỳ, có bù trừ và xóa nợ | Trừ khoản đảo. Không ước tính lãi theo tên máy. Khi thiếu sổ, đánh dấu chưa xác minh | Quản trị |

## API và kiểm thử

Kết quả bản cục bộ ngày 18/12/2026 đạt 193/193 kiểm thử .NET, trong đó có 8 ca mới, và 69/69 kiểm thử Node. Build .NET và Web/PWA thành công. ESLint đạt trên các tệp TypeScript và kịch bản trình duyệt đã thay đổi. Chrome và WebKit đều đạt ở bốn kích thước.

`GET /api/reports/executive` nhận from, to. Dùng now của tổng quan làm asOf cho chi tiết trong hai giờ, thêm detail, page, size và source, bucket hoặc invoice khi cần. Tổng và số dòng tính trên toàn bộ tập đã lọc trước khi phân trang. Trình xuất kiểm tra số dòng, trùng ID và tổng. Phản hồi báo cáo không lưu trong cache HTTP. Thời điểm asOf cố định giới hạn thời gian, không đóng băng các chỉnh sửa hồi tố.

- PostgreSQL tạm, kiểm thử dịch vụ và controller bằng dữ liệu cô lập. Phiếu 9.790.000 ₫ nhận cọc ngân hàng 8.000.000 ₫, hôm sau nhận tiền mặt 1.790.000 ₫ và bàn giao. Lọc ngân hàng ngày cọc ra 8.000.000 ₫, bàn giao ngày đó bằng 0. Hai trang thu cộng đúng tổng.
- Doanh thu 10 triệu đảo cùng ngày còn 0. Đảo qua tháng cho +10 triệu và −10 triệu theo giờ Việt Nam. Kiểm tra 23:59, 00:00, 06:59 và mốc tương lai. Khoản đảo thu 1 triệu cho −1 triệu ngày đảo. Thu 1 triệu rồi hoàn 300.000 ₫ cho ròng 700.000 ₫. Đối chiếu cả bốn chỉ số với chi tiết một dòng mỗi trang.
- Chuyển 500.000 ₫ làm một quỹ giảm và quỹ kia tăng cùng số, thu và chi đối ngoại bằng 0. Phiếu 1 triệu giảm 100.000 ₫, xóa 50.000 ₫ và bù 150.000 ₫ còn 700.000 ₫ cuối ngày. Thu sau kỳ 300.000 ₫ còn 400.000 ₫ đúng với FinancialPositionReader. Phiếu thu mua 200.000 ₫ bù 150.000 ₫ còn phải trả 50.000 ₫.
- Hai máy nhận từ tháng trước, mỗi ngày trả một máy, cả phiếu chỉ hoàn tất một lần. Hai máy có bốn lượt cảnh báo vẫn tính hai máy. Kiểm tra công ty khác và tài khoản thiếu quyền.
- Từ `src/MTL.Web`, chạy `npm run build`, `node --test tests/*.test.mjs`, `node tests/executiveReport.browser.mjs` và thêm tham số `webkit` cho WebKit. Cần Playwright và trình duyệt tương ứng. Kịch bản dùng dữ liệu giả lập riêng, chặn gửi yêu cầu ra ngoài. Ảnh lưu tại `artifacts/exec-report`. Kiểm tra bề rộng 320, 390, 430 và 1366 px, bốn tab, mạng chậm, rỗng, lỗi 500 và thử lại, quay lại bộ lọc và vị trí cuộn, đối soát khớp và thiếu 50.000 ₫. Kiểm tra nội dung trước khi in và tệp Excel, chưa in giấy.
- Chỉ chạy các kiểm thử tích hợp .NET trên cơ sở dữ liệu dùng một lần vì bộ kiểm thử khởi tạo lại dữ liệu. Không trỏ MTL_TEST_CONNECTION_STRING vào kho dữ liệu thật.

## Tệp liên quan

- `src/MTL.Api/Controllers/` gồm `DashboardController.cs`, `SalesController.cs`, `ReportsController.cs`, `ReportsController.Panels.cs`, `ReportsController.Finance.cs`, `ReportsController.Repairs.cs`, `ReportsController.Executive.cs`, `ReportsController.Positions.cs`.
- `src/MTL.Web/src/` gồm `pages/ReportsPage.tsx`, `pages/SalesPage.tsx`, `components/ExecutiveReport.tsx`, `components/ReportPanels.tsx`, `components/PageHeader.tsx`, `mobile/MobileApp.tsx`, `executive.css`.
- `tests/MTL.Infrastructure.Tests/ExecutiveReportTests.cs`, `src/MTL.Web/tests/executiveReport.browser.mjs` và tài liệu này.

## Giới hạn và quyết định trước P2

1. Chọn cách ghi nhận doanh thu từng máy hoặc khi trả hết. Hiện báo cáo tách số máy trả khỏi giá trị phiếu hoàn tất, giữ nguyên dịch vụ ghi nhận.
2. Cần liên kết dòng thu mua với serial, chi phí tân trang và dòng bán để xác định thời gian quay vòng, lãi theo máy. Cần quy tắc cho giá vốn thiếu và phân bổ chi phí dịch vụ trước khi công bố lợi nhuận ròng.
3. Cần quyết định quyền chốt, mở lại, người chịu trách nhiệm, thời điểm, lý do lệch, lịch sử thay đổi. Số dư quá khứ sử dụng trạng thái chứng từ hiện có và mốc hiệu lực, chưa có ảnh chụp bất biến theo kỳ.
4. Chốt cách tính hiệu suất theo kỹ thuật viên từng máy và điều kiện nhắc bảo dưỡng. Giao dịch gộp nhiều phiếu có thể hiển thị nhiều mã, không tự gán toàn bộ cho một phiếu. Phần giải thích chênh lệch chỉ nêu các thành phần có liên kết.
5. Cần đo thời gian đáp ứng với dữ liệu thật trước khi mở rộng kỳ lớn. API phân trang kết quả nhưng còn tổng hợp trong bộ nhớ ở máy chủ. Chưa kiểm tra thiết bị iPhone thật, kết nối ngân hàng hoặc số liệu cửa hàng.
