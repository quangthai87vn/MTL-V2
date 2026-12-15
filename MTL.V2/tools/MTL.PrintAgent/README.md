# MTL Print Agent cho Windows

**Máy in dùng chung cần chạy trước khi đăng nhập Windows** — Dùng [bản Windows Service x64](../MTL.PrintService/HUONG-DAN.txt).
Để tạo ZIP có sẵn runtime, chạy `./tools/MTL.PrintService/Package.ps1` trên Windows với .NET 10 SDK.
Bản dịch vụ dùng cùng API, chạy bằng LocalService, chỉ nhận ba hàng đợi đã chọn và dùng khóa riêng được bảo vệ trên máy.
Không cài song song hai bản cho cùng công ty. Các bước bên dưới dành cho bản chạy sau khi đăng nhập.

Agent dùng driver Windows của tài khoản đăng nhập. Máy phải bật, chưa ngủ, có Internet và truy cập được https://admin.mtl.vn. Agent chỉ kết nối HTTPS ra ngoài. Không cần chuyển tiếp cổng máy in.

## Vận hành

1. Mở Cấu hình → Máy in trên web. Xem tên máy tính và trạng thái kết nối. Chọn từng hàng đợi rồi lưu trước khi in thử. Các nút In thử có bước xác nhận và sẽ dùng giấy thật.
2. Trong Hóa đơn, chọn In phiếu → In tại cửa hàng → A4 hoặc Bill 80 mm. Khi lập phiếu mới có thể chọn Lưu và in phiếu. Lưu phiếu và gửi lệnh in là hai thao tác độc lập. Nếu in lỗi, mở phiếu đã lưu để in lại.
3. Trong Sản phẩm, chọn sản phẩm → In tem → 50 × 30 mm → In mã vạch tại cửa hàng. Tối đa 100 tem mỗi lệnh. Mã vạch Code 128 B chứa SKU dài 1–12 ký tự ASCII in được. Bên dưới mã vạch là mytholaptop.vn. Nút In tem giá của trình duyệt chỉ in tên, giá và website.
4. Windows cần driver đúng và giấy thật khớp khổ đã chọn. Agent yêu cầu A4 cho máy văn phòng, dùng khổ mặc định trên Windows cho máy bill (vùng in 70–81 mm) và tem một hàng 50 × 30 mm. Chiều dài từng trang bill theo driver. Luôn thử một bản để kiểm tra lề và cắt giấy.

Quyền mặc định yêu cầu quyền xem và quản lý của phân hệ hoặc quản lý cấu hình kèm quyền xem. Quản trị viên có thể mở quyền in hóa đơn cho nhân viên chỉ có quyền xem. Mỗi công ty dùng một máy tính nhận lệnh. Chỉ ánh xạ hàng đợi vật lý tin cậy.

## Cài đặt hoặc đổi máy

Nếu Cấu hình → Máy in đã hiện đúng máy tính và trạng thái Đã kết nối, hãy giữ nguyên khóa. iPhone chỉ cần mở PWA.

### Cài lần đầu từ ZIP trên Windows

1. Cài driver cho các máy in và [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) trên máy tính sẽ nhận lệnh.
2. Giải nén toàn bộ ZIP. Mở PowerShell trong thư mục có Install.ps1 rồi chạy `.\Install.ps1`.
3. Khi chương trình hỏi khóa, mở [Cấu hình → Máy in](https://admin.mtl.vn/settings?tab=print) → Ghép nối máy tính Windows → Tạo khóa kết nối mới. Thao tác này ngắt máy cũ, xóa ánh xạ và hủy lệnh đang chờ. Dán khóa vào lời nhắc ẩn trong PowerShell và nhấn Enter.
4. Chờ trạng thái Đã kết nối, chọn đúng máy A4, bill và tem rồi nhấn Lưu cấu hình. Chỉ nhấn In thử khi đã nạp giấy.

### Dựng từ mã nguồn hoặc thay khóa

Máy cài mới cần .NET 10 Desktop Runtime cho Windows và bộ đã publish, hoặc .NET 10 SDK nếu dựng từ mã nguồn.

- Dựng tại MTL.V2 bằng `dotnet publish tools/MTL.PrintAgent -c Release -o artifacts/agent`.
- Kiểm tra không in giấy bằng `dotnet artifacts/agent/MTL.PrintAgent.dll --preview artifacts/agent-check`.
- Khi ghép máy mới, quản trị viên vào Cấu hình → Máy in → Ghép nối máy tính Windows → Tạo khóa kết nối mới. Thao tác này thay khóa máy cũ, xóa ánh xạ và hủy các lệnh đang chờ. Không chia sẻ khóa qua tin nhắn hoặc đưa khóa vào dòng lệnh.
- Nếu cần thay khóa khi đã cài, chờ các lệnh hoàn tất, đóng MTL.PrintAgent bằng Task Manager. Trong PowerShell dùng `$key = Read-Host -AsSecureString` và dán khóa. Chạy `.\tools\MTL.PrintAgent\Install.ps1 -Published .\artifacts\agent -PairingKey $key`. Khi cài từ gói đã giải nén chạy `.\Install.ps1 -Published . -PairingKey $key`.
- Để nâng cấp và giữ khóa hiện tại, đóng Agent khi không có lệnh rồi chạy trình cài đặt với cùng đường dẫn và bỏ đối số PairingKey.
- Khóa thiết bị lưu bằng DPAPI tại `%LOCALAPPDATA%\MTL.PrintAgent\device.bin`. Xem trạng thái trong `status.txt` cùng thư mục. Shortcut MTL Print Agent trong Startup chạy khi người dùng đăng nhập. Muốn ngừng máy, đóng Agent và bỏ shortcut. Tạo khóa mới trên web để vô hiệu hóa khóa cũ.

## Quét tem khi bán hàng

Trong Hóa đơn → Bán hàng, nhấn Quét mã ở phần Sản phẩm & dịch vụ, cho phép dùng camera và căn một mã vạch nằm ngang trong khung. Có thể dùng cả tem cũ còn dòng WOO bên dưới. Mỗi lượt quét thêm một đơn vị hàng đang bán, còn hàng và khớp chính xác SKU. Muốn thêm sản phẩm nữa, nhấn Quét mã lần nữa. Ảnh được đọc trên thiết bị. Chỉ mã sản phẩm được dùng để tra cứu.

## Hàng đợi

API dùng thư mục print-v1 trong volume DataProtection:KeysPath. Mỗi công ty có khóa băm SHA-256 và tệp hàng đợi bảo vệ bằng ASP.NET Data Protection. Cần duy trì volume và bộ khóa khi đổi container. Đây là thiết kế cho một máy chủ API. Không nhân bản volume đang hoạt động thành một hàng đợi độc lập. Không khôi phục lệnh cũ để in lại.

Agent kiểm tra khoảng 3 giây một lần. Lệnh chờ quá 2 phút hết hạn. Sau khi nhận lệnh, nội dung phiếu được loại khỏi trạng thái lưu bền. Mất xác nhận sau 3 phút sẽ chuyển thành chưa rõ kết quả. Kiểm tra máy và hàng đợi Windows trước khi chủ động in lại. Đã chuyển cho Windows không xác nhận giấy đã in. Hệ thống lưu tối đa 500 mục trong 14 ngày, dọn khi truy cập và hiện 40 mục gần nhất. Không phát sinh thanh toán, giao hàng hay thay đổi tồn kho khi in lại.

Các nút AirPrint / Trình duyệt vẫn sử dụng hộp thoại in trên máy người dùng.
