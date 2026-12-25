# MTL.V2 · Hóa đơn và tiếp nhận sửa chữa trên một đường dẫn

Bản duyệt nội bộ trên nhánh `codex/mobile-first-sales`, nền `f8a2ceb`. Chưa phát hành. Chỉ sửa trong `MTL.V2/`. Không sửa APP.MTL, API, schema, Financial Core, máy in, Bot, cấu hình cửa hàng hoặc dữ liệu thật. Các con số và khách hàng trên ảnh thuộc CSDL thử nghiệm.

## Thay đổi

- Hai đầu vào Vite trước đây khởi động Web và Mobile riêng. Nay cả hai nạp chung App, phiên và router. Trình duyệt dùng `/sales`. Icon cũ khởi chạy ở `/mobile/` trong chế độ standalone dùng HashRouter tương thích ngay trong phạm vi cũ. Mỗi lần chạy chỉ có một router. Link ngoài ứng dụng dùng đường dẫn chuẩn.
- Xác thực, kiểm tra quyền, đặt lại CSRF và cache truy vấn theo công ty và người dùng nằm trên phần thay đổi bố cục. Chuyển trang sau đăng nhập qua danh sách đích hợp lệ. Mở lại trang từ bfcache kiểm tra lại phiên. Tìm kiếm có debounce và hủy truy vấn cũ. Từ khóa, trang và vị trí quay lại được giữ tạm trong cache phiên. Dùng lại tùy chọn cột, sắp xếp và bộ lọc có sẵn.
- Dưới 768 px dùng thẻ và 4 tab nếu đủ quyền. Cửa sổ cảm ứng thấp tối đa 500 px vẫn là giao diện điện thoại. Tablet 768–1023 px dùng thanh biểu tượng và hàng thu gọn. Từ 1024 px dùng bảng. Màn hình nhập có hai cột khi đủ chỗ và ba cột từ khoảng 1320 px. Bố cục thay đổi bằng matchMedia, Grid và truy vấn kích thước vùng chứa.
- Bán hàng 3 bước và tiếp nhận 6 bước dùng lại SalesInvoiceDialog, SaleWizard, RepairIntake, dữ liệu khách, thiết bị, ảnh, dòng hàng, số tiền, điều kiện lưu và API. Không đặt key theo độ rộng. Giữ các đường xử lý cũ cho chứng từ có cờ nghiệp vụ cũ. Chức năng tạo, sửa, chỉnh tiền và trả máy vẫn phụ thuộc quyền và trạng thái phiếu.
- Chặn bấm liên tiếp khi trả máy, giữ khóa yêu cầu nếu nội dung giống nhau, đọc lại phiếu khi lỗi và tránh chọn nhầm máy còn lại. Thu thêm gặp lỗi truyền hoặc xung đột thì yêu cầu kiểm tra số dư. Nếu phiên bản hoặc số dư đã thay đổi phải mở lại phiếu. Không tự gửi lại giao dịch khi có mạng. Ghi sổ, tồn kho, doanh thu, đối soát và outbox do server hiện tại xử lý.
- Manifest giữ tên, icon và id `/mobile/`. Đích mở mới là `/sales`, scope manifest `/`. Hai URL worker dùng chung xử lý mất mạng. Chỉ bắt GET điều hướng cùng origin đến trang ứng dụng. Không lưu hóa đơn, token, ảnh hay phản hồi API trong Cache Storage. Bản nháp trong bộ nhớ chịu được đổi bố cục, không hứa khôi phục khi máy xóa tiến trình, tải lại cưỡng bức hoặc hết phiên.
- Không đóng gói demo vào Web. Đã đối chiếu README, prompt, KIEM-THU, bản HTML và mã nguồn demo. Bản prompt ngoài và trong gói giống nhau. Dữ liệu và mã kiểm thử chỉ nằm trong bộ thử hoặc thư mục artifacts.

## Tệp theo nhóm

Các đường dẫn sau tính từ `MTL.V2/`. Danh sách từng tệp có trong files.txt của gói bàn giao.

| Nhóm | Tệp |
|---|---|
| Phục vụ Web và PWA | deploy/nginx.conf, src/MTL.Web/index.html, src/MTL.Web/public/sw.js, src/MTL.Web/public/mobile/sw.js, src/MTL.Web/public/mobile/manifest.webmanifest |
| Khởi động và phiên, dưới src/MTL.Web/src | main.tsx, App.tsx, auth/AuthProvider.tsx, lib/api.ts, pages/LoginPage.tsx, pages/ChangePasswordPage.tsx, components/AppShell.tsx |
| Điều hướng và bố cục, dưới src/MTL.Web/src/mobile | main.tsx, MobileApp.tsx, routes.ts, layout.ts, adaptive.css, HeaderActions.tsx, useWizardBack.ts |
| Hóa đơn và báo cáo, dưới src/MTL.Web/src | pages/SalesPage.tsx, pages/ReportsPage.tsx, mobile/Orders.tsx, mobile/invoiceAction.ts, mobile/SaleWizard.tsx, mobile/RepairIntake.tsx |
| Thành phần, dưới src/MTL.Web/src/components | SalesInvoiceDialog.tsx, SalesInvoiceDetailsDialog.tsx, InvoiceCollection.tsx, RepairPickupDialog.tsx, PastRepairDialog.tsx, ReportPanels.tsx, VoicePanel.tsx |
| Kiểm thử và tài liệu | src/MTL.Web/tests/mobile.test.mjs, tests/quotes/adaptive.cjs, tests/quotes/payments.cjs, tests/quotes/run.ps1, docs/MOBILE_FIRST_SALES.md |

## Kết quả chạy cục bộ

| Lệnh hoặc bộ kiểm tra | Kết quả thực tế |
|---|---|
| Demo · python build.py --check và node --test test-demo.cjs | Kiểm tra bản mẫu và 7/7 ca. Không tính vào kết quả ứng dụng |
| npm run build, npm run lint trong src/MTL.Web | TypeScript và Vite thành công, lint exit 0 |
| node --experimental-strip-types --test tests/*.test.mjs | 79/79 qua |
| dotnet build MTL.V2.slnx -c Release --no-restore -m:1 -p:UseSharedCompilation=false | 0 lỗi, 0 cảnh báo |
| dotnet test MTL.V2.slnx --no-build -m:1 | Debug, 391/391 qua gồm Application 7, Domain 3, Infrastructure 381. Không bỏ qua ca nào |
| pwsh -NoProfile -File tests/quotes/run.ps1 -Browser -Profiles -Payments -Adaptive | Exit 0. PostgreSQL 18 riêng, hai API loopback cho Legacy và Financial Core. 24/24 ca accept.py, trình duyệt báo giá 360/390/430/1440, hồ sơ, thanh toán và đổi bố cục. Báo giá 10 dòng 107 triệu đúng một trang trên 390 và 1440 |
| Playwright trên HTTPS cục bộ, Nginx 1.29 và dist thật | Chromium và WebKit. Hai tab xung đột và mô phỏng mất phản hồi sau khi ghi tiền trên Chromium. Có tệp resize.webm và 18 ảnh. Kiểm tra PWA riêng trên Chromium |

Để chạy lại cần Node tương thích với TypeScript của dự án, npm ci theo lockfile, SDK .NET 10, bản Debug của API cho run.ps1, PostgreSQL, Python và Playwright. Chạy lệnh Web trong src/MTL.Web và các lệnh .NET, PowerShell từ MTL.V2. Dùng môi trường test biệt lập. Không đặt connection string máy thật. Tham số -Adaptive chạy luôn bộ Payments để có dữ liệu mẫu trước khi thử. Bản thử HTTPS dùng chứng chỉ cục bộ, chuyển tiếp /api tới API thử và các trang tĩnh tới Nginx. Không dùng tài khoản vận hành.

Lỗi đã xử lý trong quá trình thử gồm tiêu đề lặp, kết nối Woo khởi tạo lại khi xoay, chọn ngân hàng dài làm tràn cột, định kiểu TypeScript, bộ chọn kiểm thử cũ và mất trạng thái tìm khi quay lại. Một lượt build thiếu bộ nhớ Node. Chạy tuần tự lại thành công. Khi không có tác vụ, Woo kiểm tra danh sách nền sau 15 giây. Test cho phép tối đa một lượt đọc nền trong vòng đổi khổ, vẫn chặn truy vấn lại danh sách hoặc ghi phiếu vì đổi bố cục.

## Nghiệm thu

“Chưa chạy” bao gồm trường hợp mới qua một phần. Cột bằng chứng nêu rõ phần đã kiểm tra và phần còn thiếu. Mọi thao tác PostgreSQL dùng dữ liệu tạo riêng.

| Mã | Trạng thái | Bằng chứng hoặc phần còn thiếu |
|---|---|---|
| R01 | Đạt | Cùng /sales trên 14 kích thước. Một header, một khung điều hướng, không tải lại danh sách do resize |
| R02 | Đạt | /mobile, /mobile/ và /mobile/#/sales về /sales trong trình duyệt. Icon cũ mô phỏng giữ fragment trong scope cũ |
| R03 | Đạt | /mobile/#/sales?detail=GUID sang /sales?detail=GUID. Tải lại và mở chi tiết, kiểm tra Back của lớp thanh toán và wizard |
| R04 | Đạt | Đăng nhập mới, bắt đổi mật khẩu, đến đúng chi tiết. Tài khoản không quyền không hiển thị phiếu, GUID sai bị loại |
| R05 | Đạt | Giữ new=1, id, customer trên /sales/quotes. Tạo, sửa, nhân bản, chọn khách và kiểm thử chuyển đổi qua API |
| R06 | Chưa chạy | Đã thử tạo nhanh, voice=new, Back và reload, mã hàng trong Báo giá, quyền đọc tem qua test. Chưa xác minh camera thật với cả SKU và mã phiếu |
| R07 | Đạt | Kiểm tra ánh xạ /products, /customers, /trade-ins, /reports và /sales?invoice=… từ hash cũ. Quay lại từ Báo cáo giữ từ khóa |
| R08 | Đạt | Thử fragment lạ, đích ngoài origin, GUID sai và tham số không cho phép. Fallback nội bộ |
| P01 | Chưa chạy | Mô phỏng standalone trước và sau thay build cùng origin. Icon cũ giữ /mobile/#/sales?detail=… với /mobile/sw.js, truy cập chuẩn dùng /sw.js. Chưa nâng cấp trên thiết bị đã cài thật |
| P02 | Chưa chạy | Chưa cài mới trên iOS Safari và Chrome Android, thử khóa và mở máy hay đổi tài khoản trên thiết bị thật |
| P03 | Đạt | Trong Chromium mô phỏng icon cũ, đổi build, cập nhật worker với số điện thoại đang nhập, không mất nội dung. Manifest giữ nguyên id |
| P04 | Đạt | Thử mất mạng khi mở liên kết và đang nhập cọc. Ngắt phản hồi sau khi server thu tiền. Đọc lại số dư, chỉ một lần thu. Kiểm tra Thử lại giữ fragment cũ |
| P05 | Chưa chạy | Worker và manifest trả đúng MIME, no-cache, JS thiếu trả 404, Cache Storage rỗng. API và ảnh thử qua môi trường riêng. Chưa kiểm tra WebSocket SignalR xuyên suốt proxy thật |
| P06 | Đạt | Đổi lại bản nền và Nginx cũ trên HTTPS thử, mở thành công /sales và icon /mobile/#/sales. Worker đang hoạt động có thể còn đến khi đóng các cửa sổ |
| B01 | Chưa chạy | Qua hồ sơ, sửa khách, tìm hàng, quét trong báo giá, dòng dịch vụ, chiết khấu, kiểm tra kho và đặt giữ. Chưa chạy trọn ca quét bán hàng kèm serial thật |
| B02 | Đạt | 23.300.000 ₫ gồm 3.300.000 tiền mặt và 20.000.000 MBBank. Dư 0, lịch sử đúng hai phần, lọc mixed và bill đúng. Ngày thực thu được kiểm tra riêng trên sổ PostgreSQL |
| B03 | Đạt | Trả sau không có dòng thu, cọc, thu đủ, kết hợp, sai số dư, tài khoản sai công ty, kỳ bị khóa, vượt mức và chia nguồn sai qua test nghiệp vụ, API và giao diện |
| B04 | Đạt | 1.000.000 ₫, cọc 300.000, Admin sửa thành 400.000 kèm lý do. Gửi lại điều chỉnh cùng khóa. Thu đúng 600.000 qua ngân hàng khi trả. Hai khoản thu, dư 0 |
| B05 | Đạt | Tổng 2.730.000 ₫, đã thu 530.000, đề xuất 2.200.000. Bấm hai lần phát một yêu cầu. Sau khi tải lại không còn nút trả máy |
| B06 | Chưa chạy | Hai máy, phụ kiện, dịch vụ, ảnh máy thứ hai khớp ID lưu trên API. Có test lịch sử, bảo toàn máy, outbox bàn giao từng phần. Chưa ghép xóa và đổi thứ tự, serial, nợ, duyệt và giao từng máy trong cùng một ca UI |
| B07 | Chưa chạy | Đã lưu phiếu chưa báo giá không thu và chạy test hoàn tiền, kiểm soát số dư. Chưa thử liên hoàn bổ sung dịch vụ rồi giảm xuống dưới tiền đã thu trên UI |
| B08 | Đạt | Hai tab cùng số dư. Một tab mất phản hồi sau ghi, tab kia nhận 409. Buộc kiểm tra số dư và mở lại phiếu. Tổng thu cả cọc đúng 1 triệu |
| B09 | Chưa chạy | Admin, nhân viên hạn chế, khác công ty, không quyền, phiếu khóa và lưu trữ đã được kiểm tra. Chưa đi hết các nút bằng tài khoản quản lý riêng |
| B10 | Chưa chạy | Dựng A4 và bill 80 mm khi chờ nhận, sau trả, kiểm tra tiền, một trang và phân trang qua test renderer. Chưa gây lỗi máy in vật lý sau lưu rồi in lại |
| B11 | Đạt | StaffBot_Correction_ReplayKeepsRevenueAndSendsOnlySafeTotals và StaffBot_RealSaleAndPartialRepairWithOutbox trong bộ .NET. Không gửi nhóm thật. Resize không phát lệnh ghi |

## Màn hình và hiệu năng

Đã kiểm tra danh sách và phiếu sửa ở 320×568, 360×800, 390×844, 430×932, 844×390 cảm ứng, 767×920, 768×1024, 860×1180, 1023×860, 1024×850, 1280×720, 1366×768, 1440×900 và 1920×1080. Kiểm tra tràn ngang tại tài liệu và các vùng chính. Chuỗi 390 → 860 → 1366 → 390 cho cả sửa chữa và bán hàng giữ dữ liệu. Máy Lenovo thứ hai giữ ảnh, giá dịch vụ, bước 6 và cọc 100.000 tiền mặt + 200.000 chuyển khoản. Không xem giả lập là kiểm thử bàn phím vật lý, vùng an toàn hay camera thật.

Mỗi ảnh giao diện có tên list, sale hoặc repair kèm chiều rộng và engine. Video resize.webm là phiên Chromium. Các ảnh pickup và bản in trước và sau bàn giao nằm trong thư mục in. Dữ liệu giữa các lượt chạy có thể khác nhau vì mỗi luồng tạo phiếu riêng.

Hai lượt cùng môi trường Chromium 390×844 qua HTTPS cục bộ, cùng phiên thử và API, so bản f8a2ceb qua /mobile/#/sales với bản mới qua /sales. Dùng PerformanceResourceTiming đến khi thẻ đầu tiên hiện, đo tới lúc hiện khung xem nhanh sau bấm. Đây là số đo cục bộ, không phải thời gian tải toàn bộ dữ liệu chi tiết.

| Chỉ tiêu | Trước | Sau |
|---|---|---|
| JS giải nén | 889.222 byte | 579.435 byte |
| Tài nguyên đã tải tại mốc đo | 41 | 50 |
| Thẻ đầu tiên, hai lượt | 969 / 506 ms | 949 / 940 ms |
| Khung xem nhanh, hai lượt | 29 / 51 ms | 45 / 37 ms |

Lượng JS giảm 34,8%. Số tài nguyên tăng 9. Chưa đủ số mẫu để kết luận tốc độ tăng. Cần theo dõi p75 trên mạng di động, số chunk, lỗi tải module, 401/403/409 và WebSocket. Tránh đưa tất cả module quản trị trở lại gói tải đầu.

## Sau khi được duyệt

1. Giữ bản Web, manifest, worker, Nginx và mã hash tài nguyên hiện tại. Dựng staging HTTPS cùng cấu hình proxy. Kiểm tra chính sách scope gốc với các ứng dụng khác trên origin. Không cần migration hoặc đổi cấu hình Financial Core.
2. Cài bản nền trên Android và iOS trước khi nâng cấp staging. Cập nhật đồng bộ dist, Nginx, manifest và hai URL worker. Giữ tài nguyên hash cũ trong thời gian chuyển để các phiên đang mở tải tiếp. Không buộc tải lại hay xóa PWA. Kiểm tra lại cache tại proxy và GET trực tiếp từng URL.
3. Mở từ icon cũ, cài mới, thử khóa/mở, đổi tài khoản, ngoại tuyến, camera, bàn phím, SignalR và in thử tại quầy. Duy trì /mobile/sw.js cho icon cũ. Worker /mobile/ ưu tiên hơn / khi URL nằm dưới /mobile/. Chỉ xem xét dọn đăng ký cũ đúng origin và script sau khi xác nhận không còn máy phụ thuộc.
4. Sau nghiệm thu, phát hành theo nhóm nhỏ. Khi xảy ra lỗi lưu, đối chiếu phiếu và sổ trước khi gửi lại. Nếu cần quay lui, phục hồi đồng bộ dist, Nginx, manifest và worker /mobile/sw.js của bản trước. Tiếp tục phục vụ /sw.js bằng JavaScript tương thích chỉ chuyển tiếp mạng ở scope gốc để các đăng ký đã cài có thể cập nhật, tránh trả HTML. Giữ cả hai lối vào, kiểm tra đăng nhập, mở chi tiết và in. Không xóa hàng loạt cache hay đăng ký, không khôi phục CSDL vì thay đổi này chỉ ở frontend.

## Sửa lỗi cập nhật PWA sau đợt phát hành 0.1.53

- Máy đã cài giữ định danh `/mobile/`. Khi mở `/sales`, ứng dụng cập nhật cả đăng ký MTL cũ nếu có. Khi cài mới chỉ đăng ký đúng một phạm vi. Giữ nguyên phiên, bộ nhớ của ứng dụng và đăng ký khác.
- `/pwa-worker` và `/mobile/pwa-worker` cùng phục vụ một tệp JavaScript. Hai đường dẫn không có đuôi `.js` để tránh quy tắc cache tĩnh của proxy ngoài. `/sw.js` và `/mobile/sw.js` vẫn cần trả đúng mã mới cho trình duyệt đang dùng bản cũ. Đối chiếu cả URL có và không có tham số phiên bản.
- Worker mới tiếp quản các lần mở trang kế tiếp, để trình duyệt tự kết nối khi trực tuyến. Khi thiết bị báo ngoại tuyến, chỉ xử lý các yêu cầu GET điều hướng tới trang MTL. Trang thông báo tự tải lại đúng đích khi có mạng. Không lưu nội dung chứng từ và không phát lại lệnh ghi.
- Mở mới lấy HTML mới. Khi quay lại từ nền, trang danh sách Hóa đơn chưa tương tác kiểm tra thời gian bản dựng qua `/pwa-release`. Nếu có thao tác, đang mở hộp thoại hoặc phiếu, giữ nguyên màn hình đến lần mở kế tiếp. Không ép tải lại khi đổi worker.

### Kiểm tra trước và sau khi phát hành

1. Chạy `npm run build`, `npm run lint` và `node --test tests/*.test.mjs` trong `src/MTL.Web`. Dùng Nginx theo `deploy/nginx.conf` để phục vụ `dist`. Với API giả lập chỉ trả 401 trên localhost, đặt `PWA_TEST_PORT` bằng cổng Web thử. Khi có Playwright, chạy `node tests/pwa/recovery.cjs` và `node tests/pwa/recovery.cjs --webkit` từ `MTL.V2`. Hai lệnh mô phỏng worker cũ bị kẹt và proxy giữ 404. Không chạy ca này với dữ liệu thật.
2. Trên Nginx Proxy Manager, chỉ chỉnh Proxy Host `admin.mtl.vn`. Ghi lại cấu hình cũ, tắt **Cache Assets** của host này nếu đang bật và giữ nguyên địa chỉ chuyển tiếp, HTTPS, WebSockets, ACL và cấu hình API. Đảm bảo các quy tắc tùy chỉnh không lưu cả phản hồi lỗi của worker, manifest, HTML và `/pwa-release`. Giữ cache cho tài nguyên tên có hash theo Nginx Web. Nếu có tầng cache riêng, bỏ qua hoặc làm mới đúng các URL trên của host này kể cả các chuỗi truy vấn, không xóa cache của host khác.
3. Chạy `node tests/pwa/check-deployment.mjs https://admin.mtl.vn` từ `MTL.V2`. Cần mã 200, cùng nội dung worker, đúng MIME, không giữ cache, manifest và thời gian bản dựng hợp lệ. Kiểm tra thêm bằng hồ sơ đã cài từ trước, mở từ biểu tượng, so sánh với mở `/sales` và thử lại lúc có mạng. Nếu worker cũ vẫn hiện thông báo trước khi kịp cập nhật, mở `/sales` trong cùng hồ sơ rồi mở lại liên kết cũ sau khi lưu phiếu dở.
4. Khi quay lui, giữ cấu hình phân phối bốn đường dẫn worker và tệp worker tương thích. Phục hồi HTML cùng các tài nguyên tương ứng, giữ tệp có hash của phiên đang mở. Không trả HTML cho đường dẫn worker, không xóa dữ liệu trình duyệt, không phục hồi cơ sở dữ liệu cho thay đổi Web này.
