# Kết quả kiểm thử ngày 19/12/2026

Môi trường Windows, .NET 10, PostgreSQL 18 riêng tại loopback, Woo giả lập trong bộ kiểm thử và máy chủ HTTP nội bộ. Không kết nối Woo thật để ghi thử, không chạy trên dữ liệu cửa hàng.

| Kiểm tra | Kết quả |
|---|---|
| dotnet build MTL.V2.slnx -c Release --no-restore | Thành công, 0 lỗi, 0 cảnh báo |
| dotnet test MTL.V2.slnx -c Release --no-restore | 279 đạt, 0 lỗi, 0 bỏ qua. Domain 3, Application 7, Infrastructure 269 |
| npm run build | TypeScript và Vite đạt |
| ESLint trực tiếp các file TS và TSX thuộc thay đổi | Mã thoát 0 |
| npm run lint toàn Web | 3 lỗi no-irregular-whitespace tại VideoStudio.tsx dòng 200, 210, 246 và 1 cảnh báo react-refresh dòng 15. File có thay đổi sẵn trước phần Woo, giữ nguyên |
| Playwright luồng lỗi và biên tập | 3/3 kích thước 1366, 390, 320 px |
| Playwright tác vụ nền | 4/4 kích thước 1366, 820, 390, 320 px |

VSTest cảnh báo về biến VSTEST_ARTIFACTS_DIRECTORY, có dùng thư mục tạm. Không dùng số ca chạy lại để cộng thêm vào tổng. Đã sửa kiểm tra phản hồi kiểu chuỗi do proxy, lỗi ESLint tại WooCenter và nút đồng bộ quá hẹp trên điện thoại.

Đã thử phản hồi HTTP 400, 401, 403, 429, 500, 502, 503, 504, mất kết nối, timeout, phản hồi thiếu trường, giá không hợp lệ, trùng SKU, khôi phục xóa mềm, nhiều ảnh, HTML tiếng Việt, shortcode Flatsome và sai khác màu. Bao gồm lưu rồi xác minh, 200 nhưng sai dữ liệu, mất phản hồi tạo mới, xung đột, sửa nhanh và giữ cảnh báo khi mở lại.

Chạy lại bằng MTL_TEST_CONNECTION_STRING trỏ tới PostgreSQL trống riêng cho test và MTL_WOO_METRICS trỏ file ghi kết quả. Không cấp thông tin production. Tại src/MTL.Web chạy npm ci, npm run build, npm run lint. Từ MTL.V2 đặt MTL_WEB là đường dẫn tuyệt đối tới src/MTL.Web, MTL_SHOTS là thư mục ảnh, CHROMIUM là tệp trình duyệt, cung cấp Playwright qua NODE_PATH. Chạy node src/MTL.Web/tests/wooSync.browser.cjs một lượt mặc định và một lượt với WOO_JOBS=1.

[Đo tải và khôi phục](WOO_BACKGROUND_JOB_TEST_RESULTS.md). Ảnh trong artifacts/woo19/shots là ảnh chụp giao diện thật với dữ liệu giả lập. live-progress-1366.png dùng API và PostgreSQL thật cục bộ. Các ảnh kịch bản còn lại dùng phản hồi API kiểm soát trong Playwright.

Chưa thử trên iPhone vật lý, reverse proxy và plugin/cache của cửa hàng, dữ liệu #24794 thật hoặc một lần triển khai Docker production. Không kết luận đã hết lỗi đặc thù trên website thật.
