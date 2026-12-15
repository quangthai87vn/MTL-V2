# PHIẾU TIẾP NHẬN TRÊN PWA

Áp dụng cho phiếu sửa chữa tạo mới trên PWA. Bán hàng, sao chép phiếu, sửa phiếu đã lưu và biểu mẫu web thông thường giữ giao diện cũ.

| Trường hiện có | Bước | Dữ liệu và quy tắc |
| --- | --- | --- |
| Điện thoại, tên, hồ sơ | 1 | `customerId, customerName, customerPhone, customerEmail, customerAddress, customerNotes`. Chọn đúng hồ sơ. Khách mới đi cùng yêu cầu tạo phiếu, không ghi khi chuyển bước. |
| Model, serial, yêu cầu, phụ kiện, tình trạng | 2 | `repairs[].deviceModel, serialNumber, customerRequest, accessories, deviceCondition`. Khóa máy ổn định, gợi ý theo khách. |
| Ngày lập, hẹn trả, ghi chú | 2 | `invoiceDateUtc, expectedReturnAtUtc, notes, printNotes`. Nội dung nội bộ không in. |
| Cọc, nguồn tiền, ngày thực nhận | 2 và xác nhận | `settlementMode, payments[]`. Dùng khối thanh toán và kiểm tra hiện có, mặc định PayLater. Kiểm tra mức thu lần cuối sau khi chọn dịch vụ, hàng và ưu đãi. |
| Loại, ghi chú, bảo hành, giá dịch vụ | 3 | `repairs[].serviceTypeIds, services, estimatedCost`. Chọn loại không tự tính phí, không bắt buộc. |
| Hàng, dịch vụ thủ công, khuyến mãi, voucher | 4 | `lines[], discounts[]` thuộc phiếu. Tái sử dụng giỏ hàng, tính và xác minh ưu đãi ở máy chủ. |
| Ảnh lúc nhận | 5 | Chưa có trường ảnh sửa chữa. Kho riêng theo công ty, phiếu và máy. Chỉ tải sau khi lưu thành công. |
| Mã phiếu, người lập, trạng thái, in | Xác nhận | Máy chủ cấp mã, ghi người lập và tiếp nhận. In theo ID đã lưu, không in khi chuyển bước. |

## Luồng và lưu trữ

- Màn hình cũ dùng chung một form cho bán hàng, sửa chữa và chỉnh sửa phiếu. `SalesInvoiceDialog` tiếp tục quản lý khách, lịch sử máy, giá, ưu đãi, thanh toán, kiểm tra và tạo yêu cầu. Chỉ mở luồng 5 bước khi tạo mới phiếu Repair từ PWA. Mỗi máy có UUID độc lập cả khi trùng model. Lựa chọn nhanh và phần gõ thêm được ghép vào các trường văn bản cũ khi lưu.
- Dữ liệu đang nhập nằm trong bộ nhớ của màn hình. Đổi bước, quay lại hoặc sửa từ bảng xác nhận giữ nguyên bản nháp. Tải lại trang, đóng hẳn PWA hoặc hệ điều hành dừng ứng dụng có thể làm mất dữ liệu chưa gửi.
- Dùng `POST /api/sales` với một khóa yêu cầu cho lần lưu. Khi chưa rõ kết quả, tra cứu `GET /api/sales/intake-result` trước khi thử lại bằng đúng khóa và nội dung cũ. Bản dùng bộ ghi tài chính cũ tận dụng bảng chống trùng hiện có trong cùng giao dịch. Bản dùng bộ ghi mới giữ cơ chế cũ. Việc in và thử lại ảnh chỉ dùng ID đã lưu.
- Kho media Woo dành cho nội dung công khai, ảnh Thu hàng gắn với hồ sơ khác. Ảnh sửa chữa dùng API riêng `/api/sales/{invoiceId}/intake-photos`, giới hạn quyền đọc và ghi, mã hóa bằng ASP.NET Data Protection theo công ty, phiếu, máy và vị trí ảnh. Xem lại tại phần thông tin từng máy trong chi tiết phiếu PWA.
- Tối đa 6 ảnh/máy, mỗi tệp đầu vào tối đa 20 MiB. Nén thành JPEG cạnh dài tối đa 1.600 px, tối đa khoảng 2,4 MB sau nén. HEIC/HEIF tùy khả năng giải mã của thiết bị. Nếu có ảnh lỗi, giữ phiếu và chỉ thử lại phần thiếu. Khi rời màn hình sau khi bỏ ảnh lỗi, ảnh chưa gửi không thể khôi phục.
- Compose gắn volume `repair-photos` tại `/app/repair-photos` và `data-protection-keys` tại `/keys`. Không cần migration mới. Giữ cả hai volume qua mỗi lần nâng cấp. Không xóa ảnh gốc khi xoay vòng các bản sao.

## Vận hành sao lưu trên Debian

Dùng tài khoản vận hành Compose, Bash, GnuPG 2, Docker Compose và cron. Tạo một lần khóa ngẫu nhiên bằng `openssl rand -hex 32` ghi thẳng vào `~/.config/mtl-v2/intake-backup.key` với quyền 600, thư mục riêng quyền 700. Không thay khóa đang dùng. Giữ thêm bản khóa ở nơi bảo mật tách biệt với máy chủ. Không đưa khóa vào Git, log, thư mục sao lưu hoặc gói hỗ trợ.

- Chạy `bash scripts/backup-intake.sh` hằng ngày lúc 02:15 theo giờ máy chủ (Việt Nam). Dùng đường dẫn tuyệt đối trong crontab của người vận hành. Ghi nhật ký vào `backups/intake/backup.log`. Kiểm tra nhật ký và độ mới của bộ sao lưu hằng ngày.
- Bản sao tại `backups/intake/YYYYMMDD-HHMMSS/` (UTC) gồm `db.dump.gpg`, `files.tar.gpg` và `SHA256SUMS`. PostgreSQL được sao lưu trước, sau đó là ảnh đã ghi xong và các khóa Data Protection. Có thể có ảnh mới hơn thời điểm chụp dữ liệu. Việc ghi ảnh chưa hoàn tất trên điện thoại không thuộc bản sao.
- Script kiểm tra SHA-256, giải mã, đọc toàn bộ PostgreSQL bằng pg_restore và duyệt tar. Chỉ công bố bộ đã kiểm tra, dọn bộ hằng ngày từ 14 ngày tuổi sau khi có bộ mới hợp lệ. Tùy chọn `--before-first-deploy` dành riêng cho lần đầu khi chưa gắn volume ảnh, giữ bộ `pre-*` riêng.
- Kiểm tra lại bằng `bash scripts/backup-intake.sh --verify YYYYMMDD-HHMMSS`. Các bộ trên cùng máy chủ chưa bảo vệ được khi mất cả máy. Sao chép nguyên bộ mã hóa sang nơi lưu ngoài máy chủ được phê duyệt khi có đích.
- Khôi phục thử trong môi trường cách ly. Giải mã bằng `gpg --batch --pinentry-mode loopback --passphrase-file "$HOME/.config/mtl-v2/intake-backup.key" --decrypt` với từng tệp. Chuyển luồng dump vào pg_restore trong cơ sở dữ liệu trống, giải nén tar vào thư mục riêng, giữ đúng đường dẫn và quyền của tài khoản API. Gắn lại cả hai volume từ cùng bộ, dùng cùng cấu hình ứng dụng, đối chiếu mã phiếu, mã máy, số ảnh và khả năng đọc ảnh trước khi chuyển hệ thống. Không khôi phục đè lên dịch vụ đang hoạt động.

## Danh sách tệp

Đường dẫn tính từ thư mục MTL.V2. Các tệp kiểm thử tạm, nhật ký và ảnh nằm trong `artifacts/`.

| Nhóm | Tệp |
| --- | --- |
| PWA trong `src/MTL.Web/src/mobile/` | `RepairIntake.tsx`, `IntakeCustomer.tsx`, `IntakePhotos.tsx`, `intakeDraft.ts`, `repairIntake.css`, `Orders.tsx` |
| Biểu mẫu trong `src/MTL.Web/src/components/` | `SalesInvoiceDialog.tsx`, `TradeInDialog.tsx` |
| Dùng chung trong `src/MTL.Web/src/lib/` | `compressImage.ts`, `useDebouncedSearch.ts` |
| API trong `src/MTL.Api/Controllers/` | `SalesController.cs`, `SalesController.Intake.cs`, `RepairPhotosController.cs` |
| Cấu hình | `scripts/backup-intake.sh`, `deploy/api.Dockerfile`, `compose.prod.yml`, `docker-compose.yml`, `.gitignore`, `.dockerignore` |
| Kiểm thử | `src/MTL.Web/tests/intakeDraft.test.mjs`, `tests/MTL.Infrastructure.Tests/FinancialServicesPostgresTests.cs` |
| Bàn giao | `docs/REPAIR_INTAKE_PWA.md` |

## Kết quả kiểm thử

| Lệnh hoặc môi trường | Kết quả |
| --- | --- |
| `dotnet build src/MTL.Api --no-restore -o artifacts/intake-api` | Đạt, 0 lỗi, 0 cảnh báo. |
| `npm run build` trong `src/MTL.Web` | Đạt cả TypeScript và Vite. |
| `node --test tests/*.test.mjs` trong `src/MTL.Web` | 23/23 đạt. |
| `dotnet test tests/MTL.Infrastructure.Tests --no-restore` với bộ lọc bên dưới | 18/18 đạt. Dùng PostgreSQL thử nghiệm tách biệt, đã dừng. Kiểm tra cả hai chế độ ghi, quyền thêm khách, khách trùng, mã máy, ảnh, thanh toán, trả máy và hàng đợi in. |
| `npm run lint` | Toàn dự án còn 6 lỗi trong VideoStudio.tsx và reportExport.ts, 2 cảnh báo trong RepairPickupDialog.tsx và VideoStudio.tsx. ESLint riêng cho các tệp TypeScript/TSX thay đổi đạt. |
| Playwright với WebKit, dữ liệu API mô phỏng | 360 × 780, 390 × 844, 430 × 932 px. Kiểm tra cả khi vùng nhìn còn 410 px chiều cao. Ô nhập và nút tiếp tục vẫn thấy được. Mở lại giao diện cũ ở 1.440 × 940 px và thêm hàng khi bán trực tiếp trên PWA. |
| So sánh cùng dữ liệu giữa Desktop và PWA | 200.000 ₫ dịch vụ máy + 780.000 ₫ sản phẩm + 20.000 ₫ dịch vụ thủ công. Giảm 10% và voucher 50.000 ₫ còn 850.000 ₫. Cọc 100.000 ₫, còn thu 750.000 ₫ ở cả hai. |

Bộ lọc .NET dùng với cơ sở dữ liệu thử nghiệm riêng, có thể bị tạo lại trong quá trình kiểm thử.

```text
--filter "FullyQualifiedName~RepairIntake|FullyQualifiedName~SalesCustomerSelectionTests|FullyQualifiedName~PromotionValueTests|FullyQualifiedName~SalesApi_|FullyQualifiedName~PrintSpool"
```

Đã thử lỗi tìm khách, khách cũ và mới, Back hệ thống, hủy bỏ bản nháp, chưa báo giá, đổi khách, voucher sai, thêm và xóa hai máy cùng model, phóng to và xóa ảnh, hủy hộp chụp, ảnh hỏng, gửi lại ảnh, phản hồi lưu bị mất, lỗi 400, bấm lưu liên tiếp, hủy in và in lại. Với hai máy, sửa máy đầu rồi gửi lệnh A4 mô phỏng dùng đúng ID phiếu, hai ảnh đúng máy. Các bài kiểm tra trình duyệt dùng phản hồi API mô phỏng. Kiểm thử controller với PostgreSQL thực hiện riêng. Chưa thử camera, hộp quyền, bàn phím iOS hay bản in giấy trên thiết bị thật.

Ảnh 5 bước và bảng xác nhận chỉ có trên máy phát triển trong `artifacts/phieu-tiep-nhan-pwa.html`.
