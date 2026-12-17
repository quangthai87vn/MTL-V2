# Hóa đơn bán hàng A4 · Bàn giao và cập nhật

## PDF do máy chủ dựng

Trong hộp thoại in hóa đơn bán hàng, chọn **Xem PDF A4** để xem mẫu trên máy chủ. Chọn **In tại cửa hàng → A4** để gửi thẳng đến máy Windows đã ghép nối. Có thể thao tác từ xa nếu điện thoại và máy tại cửa hàng cùng có Internet, dịch vụ đang chạy và máy in sẵn sàng. AirPrint và in trực tiếp từ trình duyệt vẫn có mẫu riêng. Bill, tem, sửa chữa và thu hàng giữ cách in cũ.

1. Cập nhật API và Web trước. Image API cài Liberation Sans. Máy Windows cũ tiếp tục nhận định dạng cũ trong thời gian chuyển đổi.
2. Nâng cấp một lần trên Windows 10 từ bản 2004 hoặc Windows 11 x64. Chờ hết lệnh in, sao lưu thư mục cài đặt vào chỗ chỉ quản trị viên truy cập được. Tải bộ cài ở **Cấu hình → Máy in**, giải nén, chạy `Kiem-tra.cmd` rồi `Cai-dat.cmd` với quyền quản trị. Giữ khóa và cấu hình ba máy in. Kiểm tra kết nối và in thử. Nếu cần quay về phiên bản trước, khôi phục dịch vụ Windows trước khi hạ phiên bản API.
3. Các lần đổi bố cục tiếp theo chỉ cần sửa `src/MTL.Api/Printing/SaleRenderer.cs`, kiểm thử và triển khai API. Giữ hợp đồng PDF A4 dọc, tối đa 40 trang và 8 MiB. Windows đọc từng trang ở 300 dpi và gửi qua driver, không cần cài trình xem PDF.

Lệnh lưu bản chụp dữ liệu tại lúc gửi trong hàng đợi mã hóa. Khi máy đã ghép nối nhận lệnh với `acceptsPdfA4`, API dựng PDF ngoài khóa hàng đợi rồi trả qua HTTPS. PDF không lưu trong lịch sử. Bản xem trước dùng dữ liệu tại thời điểm mở, yêu cầu quyền đọc hóa đơn và không tạo lệnh in. Nếu sửa hóa đơn, hãy mở lại bản xem trước.

Trạng thái đã chuyển cho Windows chỉ xác nhận Windows đã nhận lệnh. Kiểm tra hàng đợi và máy in trước khi gửi lại nếu bị mất kết nối.

## Hồ sơ bàn giao trước khi chuyển sang PDF máy chủ

Các mã băm, đường dẫn trình vẽ Windows và hướng dẫn phát hành bên dưới thuộc bản cũ.

Mẫu mới chỉ áp dụng cho hóa đơn bán hàng khổ A4. Web/PWA và dịch vụ Windows dùng chung dữ liệu hiển thị từ API. Bản in lấy logo của đúng doanh nghiệp, giữ số liệu đã ghi nhận và giữ từng ưu đãi khi chưa có dữ liệu xác định quan hệ giữa chúng. Không cần đổi cấu hình nghiệp vụ hoặc chạy migration cho thay đổi này.

## Bản thử trong thư mục `output/pdf`

- `MTL-A4-Web-PWA.pdf` được xuất từ hộp thoại in trên trình duyệt.
- `MTL-A4-Print-Service.pdf` chứa ảnh trang 300 dpi do trình vẽ của dịch vụ Windows tạo sau khi đọc lệnh in.
- `MTL-A4-Don-sac.pdf` gồm bản xám của Web và dịch vụ theo thứ tự đó.
- `MTL-A4-Tinh-huong.pdf` gồm các cặp đặt cọc (trang 1–2), hoàn tiền (3–4), quà tặng 0 đ (5–6) và hóa đơn 21 mặt hàng không giảm giá (Web 7–11, dịch vụ 12–16).

Các mẫu dùng dữ liệu thử, chưa qua máy in vật lý. Logo thử lấy từ mẫu tham chiếu. Ứng dụng dùng logo cấu hình. Nếu logo không hợp lệ hoặc khiến lệnh in vượt 128.000 byte, hệ thống vẫn giữ tên cửa hàng và nội dung hóa đơn. Nếu lệnh vẫn quá lớn sau khi bỏ logo, dùng In A4 từ trình duyệt để giữ đủ dữ liệu.

## Cập nhật sau khi duyệt mẫu

1. Lưu phiên bản API, Web và bộ cài Windows đang hoạt động để có thể quay lại. Phát hành API trước rồi Web từ cùng một bản mã nguồn theo quy trình hiện có, dùng `deploy/api.Dockerfile` và `deploy/web.Dockerfile`. Khi dựng API, cần có `tools/MTL.PrintAgent/SaleA4.cs` trong ngữ cảnh dựng. Mở lại PWA và kiểm tra bản xem trước A4. Dịch vụ cũ vẫn có thể in theo các dòng văn bản cũ. Phải cập nhật cả dịch vụ để có bố cục mới tại cửa hàng.
2. Dùng bộ cài `artifacts/MTL-Print-Agent-Service-win-x64.zip`. Muốn đóng gói lại, chạy `.\tools\MTL.PrintService\Package.ps1` tại thư mục MTL.V2 trên Windows. Script dựng bản Release x64, chạy kiểm thử ngoại tuyến và tạo ZIP. SHA-256 của ZIP bàn giao lần này là `291E23AB88793451588E84757552921134C0F7FA325953842D668E2C4500DB62`. Tệp đóng gói lại có thể có mã băm khác.
3. Trên máy Windows đang chạy MTLPrintAgent, tạm ngừng gửi lệnh. Chờ hết hàng đợi trên web và Windows. Ghi lại ba máy đang chọn. Sao lưu thư mục `C:\Program Files\MTL Print Agent` vào nơi chỉ quản trị viên truy cập được trên cùng máy. Giữ đủ `MTL.PrintService.exe`, `libSkiaSharp.dll`, `printers.json` và `device.bin`. Khóa được bảo vệ theo máy. Không chia sẻ tệp khóa hay sao chép sang máy khác.
4. Giải nén ZIP vào thư mục mới. Chạy **Kiem-tra.cmd** để kiểm tra driver và khổ giấy. Nhấp phải **Cai-dat.cmd** và chọn **Run as administrator**. Kiểm tra đúng HP LaserJet MFP M130nw cho A4, POS80 cho bill 80 mm và XP-420B cho tem 50 × 30 mm. Nếu đúng, nhập **OK**. Bộ cài tự dừng dịch vụ, cập nhật chương trình, ghi lại danh sách máy in, khởi động lại và giữ khóa hiện hữu. Nếu máy đang ghép mà lại hỏi khóa, bỏ qua và kiểm tra bản sao trước khi tiếp tục.
5. **Không chạy Go-cai-dat.cmd** vì thao tác gỡ sẽ xóa cấu hình và khóa. Không chạy Ghep-noi.cmd hay tạo khóa mới khi cập nhật tại chỗ.
6. Chạy **Trang-thai.cmd** với quyền quản trị. Kiểm tra cả ba máy và trạng thái kết nối tại [Cấu hình máy in](https://admin.mtl.vn/settings?tab=print). Mở một hóa đơn bán hàng đã lưu, chọn **In tại cửa hàng → A4**. Nút in thử chung chỉ kiểm tra kết nối, không xác nhận được bố cục hóa đơn.
7. Đối chiếu cùng phiếu qua **AirPrint / Trình duyệt → In A4**. Chọn A4 dọc, 100%, tắt đầu và chân trang mặc định, không cộng lề ngoài. Kiểm tra độ rõ của chữ xám, lề, chữ ký, số trang và quét mã trên giấy để mở đúng hóa đơn. In kiểm tra một bill và một tem. Phông, vùng in của driver và độ tương phản trên giấy có thể làm hai bản khác nhẹ.

## Quay lại bản trước

Chờ hết lệnh in. Chạy **Cai-dat.cmd** của bộ cài trước với quyền quản trị trên cùng máy, xác nhận đúng ba máy, giữ nguyên khóa và kiểm tra lại trạng thái. Nếu cần khôi phục cấu hình hoặc khóa từ bản sao, dừng dịch vụ trước, phục hồi vào thư mục cũ trên chính máy đó với quyền truy cập được bảo vệ rồi khởi động lại. Nếu sự cố thuộc bản phát hành ứng dụng, khôi phục đồng bộ Web và API về hai bản đã lưu. Dịch vụ mới vẫn đọc được lệnh cũ qua `Lines`.

## Kết quả kiểm tra tại máy phát triển

- 149/149 kiểm thử .NET đạt với PostgreSQL tạm. 38/38 kiểm thử Web đạt. Build Web, Print Agent, Print Service, kiểm tra ESLint cho phần Web thay đổi và kiểm thử ngoại tuyến khi đóng gói đều đạt.
- Đã kiểm tra giao diện in bằng Chromium/Edge và WebKit mô phỏng màn hình 390 px. Các trường hợp gồm in lại, logo thiếu, lỗi và lớn, tên dài, tiếng Việt, bảo hành, nhiều trang và các trạng thái thanh toán. Đã kiểm tra hồi quy bill, tem, phiếu sửa chữa và thu hàng.
- Giá 2.990.000 đ giảm 200.000 đ còn 2.790.000 đ. Thu đủ còn 0 đ. Thu 1.000.000 đ còn 1.790.000 đ. Mẫu có quà 0 đ vừa một trang, mẫu 21 mặt hàng dùng năm trang ở cả hai đường in.
- ZXing đọc đúng `HD20261216-002` trên cả bốn trang thử màu và đơn sắc khi kết xuất ở 300 dpi. Cần kiểm tra thêm trên iPhone thật và bản in giấy tại cửa hàng. Chưa phát hành lên máy chủ hoặc cài dịch vụ tại cửa hàng.

## Tệp triển khai và kiểm thử

- API và đóng gói
  - `deploy/api.Dockerfile`
  - `src/MTL.Api/MTL.Api.csproj`
  - `src/MTL.Api/Controllers/PrintController.cs`
  - `src/MTL.Api/Controllers/SalesController.cs`
  - `src/MTL.Api/Printing/PrintForms.cs`
  - `src/MTL.Api/Printing/PrintSpool.cs`
  - `src/MTL.Api/Printing/SalePrintModel.cs`
- Web và PWA
  - `src/MTL.Web/src/components/InvoicePrintDialog.tsx`
  - `src/MTL.Web/src/components/SaleA4Print.tsx`
  - `src/MTL.Web/src/components/saleA4.css`
- Hợp đồng lệnh in và dịch vụ Windows
  - `tools/MTL.PrintAgent/Barcode.cs`
  - `tools/MTL.PrintAgent/PrintClient.cs`
  - `tools/MTL.PrintAgent/SaleA4.cs`
  - `tools/MTL.PrintService/MTL.PrintService.csproj`
  - `tools/MTL.PrintService/Printer.cs`
  - `tools/MTL.PrintService/Raster.cs`
  - `tools/MTL.PrintService/SaleRenderer.cs`
- Kiểm thử
  - `src/MTL.Web/tests/saleA4.browser.mjs`
  - `tests/MTL.Infrastructure.Tests/SalePrintTests.cs`
  - `tools/MTL.PrintService/SelfTest.cs`
