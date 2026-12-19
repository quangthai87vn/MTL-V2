# Cập nhật đồng bộ sản phẩm MTL.V2

Nhánh thử nghiệm codex/woo-background-sync trên nền 4d48407. Đã tích hợp bản vá 18 file và mở rộng worker, cơ sở dữ liệu, giao diện và kiểm thử theo đặc tả bổ sung. Phạm vi là sản phẩm. Không thay nghiệp vụ tài chính, hóa đơn, serial, in và quét. Giữ nguyên các thay đổi báo cáo, marketing, video và WordPress có sẵn trong thư mục làm việc.

## WordPress → MTL

Lấy chủ động ưu tiên phiên bản hợp lệ trên Woo. Đọc context=edit, tránh cache. Nhận diện theo công ty, Woo ID, dấu MTL và SKU. Xung đột chủ sở hữu được tách riêng. Khôi phục bản xóa mềm có liên kết hợp lệ. Không suy ra thao tác xóa từ sự vắng mặt trên một trang.

Kiểm tra trường dữ liệu, độ dài, giá, HTML và ngày GMT. Ánh xạ tên, SKU, slug, mô tả, giá gốc và giá bán hiệu lực, danh mục, ảnh có thứ tự, thương hiệu khi có, thẻ, hiển thị, xuất bản và kho theo các trường MTL hỗ trợ. MTL lưu giá hiệu lực, không bổ sung mô hình lịch khuyến mãi. Không lấy giá vốn hay số dư tài chính từ Woo. Không đặt lại số lượng nội bộ khi Woo không quản lý số lượng.

Trước khi thay phiên bản chưa đồng bộ, ghi WooPullBackup trong AuditLogs gắn công ty, người thực hiện, sản phẩm và TraceId. Bảo vệ phiên chỉnh sửa bằng tín hiệu mỗi 30 giây, hết hiệu lực sau 75 giây kể từ lần báo cuối, kiểm tra thời điểm cập nhật và PendingPush 120 giây. Tranh chấp đồng thời dùng concurrency token. Màn hình đóng có thể phải chờ hết 75 giây trước lượt đồng bộ khác. Giữ đơn vị đã lưu và dữ liệu liên quan.

## MTL → WordPress

Lưu nội bộ trước khi gọi Woo, kiểm tra thay đổi từ xa, lưu ý định tạo trước POST, đối chiếu liên kết khi phản hồi không chắc chắn. Không lấy 200 hay 201 làm bằng chứng đồng bộ. Đọc GET độc lập và so sánh trường đã gửi. Với sửa nhanh chỉ xác minh các trường của thao tác và không xóa lỗi cũ chưa kiểm tra. Khi thất bại giữ dữ liệu đã lưu, trạng thái và lý do có thể tra cứu. Không tự gửi lại lệnh tạo mơ hồ. Thao tác kiểm tra lại trên Woo là đọc đối chiếu.

## Danh sách thay đổi

Các đường dẫn tính từ MTL.V2. Danh sách này chỉ gồm phần Woo, không gồm tài liệu đầu vào, chín báo cáo bàn giao và dữ liệu kiểm thử tạm.

- `deploy/nginx.conf`
- `src/MTL.Api/Controllers/ProductsController.cs`
- `src/MTL.Api/Controllers/WooCommerceController.cs`
- `src/MTL.Api/Controllers/WooJobsController.cs`
- `src/MTL.Api/Controllers/WooSyncErrors.cs`
- `src/MTL.Api/Program.cs`
- `src/MTL.Api/WooWorker.cs`
- `src/MTL.Domain/Integrations/WooCommerceConnection.cs`
- `src/MTL.Infrastructure/Integrations/WooCommerce/WooProductHtml.cs`
- `src/MTL.Infrastructure/Integrations/WooCommerce/WooProductPull.cs`
- `src/MTL.Infrastructure/Integrations/WooCommerce/WooProductSyncService.cs`
- `src/MTL.Infrastructure/Integrations/WooCommerce/WooQueue.cs`
- `src/MTL.Infrastructure/Integrations/WooCommerce/WooSyncIssue.cs`
- `src/MTL.Infrastructure/Persistence/AppDbContext.cs`
- `src/MTL.Web/package-lock.json`
- `src/MTL.Web/package.json`
- `src/MTL.Web/src/components/AppShell.tsx`
- `src/MTL.Web/src/components/ProductEditorDialog.tsx`
- `src/MTL.Web/src/components/QuickProductDialog.tsx`
- `src/MTL.Web/src/components/WooCenter.tsx`
- `src/MTL.Web/src/components/WooDescriptionCheck.tsx`
- `src/MTL.Web/src/components/WooNotice.tsx`
- `src/MTL.Web/src/components/wooCenter.css`
- `src/MTL.Web/src/lib/useWooJobs.ts`
- `src/MTL.Web/src/lib/wooFeedback.ts`
- `src/MTL.Web/src/mobile/MobileApp.tsx`
- `src/MTL.Web/src/pages/ProductsPage.tsx`
- `src/MTL.Web/src/pages/SettingsPage.tsx`
- `src/MTL.Web/src/pages/productCards.css`
- `src/MTL.Web/src/types.ts`
- `src/MTL.Web/tests/wooSync.browser.cjs`
- `tests/MTL.Infrastructure.Tests/ProductUpdateTests.cs`
- `tests/MTL.Infrastructure.Tests/WooBackgroundTests.cs`
- `tests/MTL.Infrastructure.Tests/WooProductCreationTests.cs`
- `tests/MTL.Infrastructure.Tests/WooProductPullTests.cs`
- `tests/MTL.Infrastructure.Tests/WooSyncApiTests.cs`

- `docs/WOO_SYNC_DIAGNOSTIC.sql`

Xem [kiến trúc](WOO_BACKGROUND_JOB_ARCHITECTURE.md), [trung tâm thông báo](WOO_NOTIFICATION_CENTER.md), [mã lỗi](WOO_SYNC_ERROR_CODES.md), [nguyên nhân](WOO_SYNC_ROOT_CAUSE.md), [kiểm thử](WOO_SYNC_TEST_RESULTS.md) và [triển khai](WOO_SYNC_DEPLOYMENT.md).
