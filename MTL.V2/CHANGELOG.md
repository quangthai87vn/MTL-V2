# Lịch sử thay đổi MTL.V2

## 0.1.61 · 28/12/2026

- Bỏ đọc SĐT từ ảnh và nhận máy bằng giọng nói. Giữ tra cứu, bổ sung SĐT bằng tay, tiếp nhận từ văn bản trên Web/PWA và Zalo, quét mã bill và đọc căn cước khi thu hàng.

## 0.1.49 · 22/12/2026

- Lập, quản lý phiên bản, xem trước và in báo giá A4 trên Web và PWA. Báo giá chưa chuyển không thu tiền hoặc giữ kho.
- Chuyển bản khách đồng ý thành một hóa đơn bán hàng, kiểm tra quyền, tồn, giá và ưu đãi khi xác nhận. Chống tạo trùng khi gửi lại hoặc thao tác đồng thời.

## 0.1.48 · 22/12/2026

- Phân biệt WordPress lọc màu chữ RGB và viền mặc định của ảnh với sai lệch nội dung khi tạo, sửa và xác minh sản phẩm. Giữ mô tả gốc tại MTL và giải thích màu bị lọc khi đối chiếu.

## 0.1.47 · 20/12/2026

- Tra số điện thoại khi nhận máy trên Zalo và PWA. Tạo khách mới cùng phiếu sau xác nhận, điền dịch vụ và giá theo từng máy, hỏi lại nếu thiếu giá.
- Xem nháp rồi nói “Xác nhận in” hoặc gõ IN kèm mã để lưu và in bill 80 mm. Không tự thu tiền.

## 0.1.46 · 20/12/2026

- Dùng tên hiển thị Zalo khi đọc lệnh nhóm, kể cả tên nhiều từ và khoảng trắng trên điện thoại. Giữ yêu cầu duyệt nhân viên và xác nhận bằng mã trước khi in.
- Phân biệt mã đang chờ Bot nhận với liên kết chờ duyệt. Hiển thị hạn dùng mã và trạng thái nhận thoại sau khi lưu.

## 0.1.45 · 20/12/2026

- Sửa phần ghi độ dài dữ liệu WAV để OpenAI nhận đúng âm thanh khi tiếp nhận sửa chữa. Kiểm thử giải mã lại và giữ nguyên mẫu âm thanh cùng thời lượng.
- Phân biệt kiểm tra quyền truy cập model với thử chép lời trong cài đặt MTL AI Assistant.

## 0.1.44 · 20/12/2026

- Quản trị viên có thể kiểm tra, thay và gỡ khóa OpenAI trong MTL AI Assistant. Khóa được mã hóa theo công ty và lưu trong volume riêng của API.
- Thêm chế độ nhận chữ qua nhóm Zalo, hướng dẫn micro bàn phím và lệnh MẪU. Hỗ trợ dấu câu, mã khách tách nhóm và xác nhận in bill bằng mã nháp.

## 0.1.43 · 20/12/2026

- Thêm MTL AI Assistant để tạo nháp tiếp nhận nhiều máy từ ghi âm Web/PWA hoặc tin nhắn chữ, thoại của nhân viên trong nhóm Zalo. Nhân viên xác nhận trước khi lưu phiếu và in bill 80 mm.
- Cấu hình model, kiểm tra kết nối, theo dõi chi phí và giới hạn ngân sách. Khóa OpenAI chỉ đặt trên máy chủ. Các kênh mặc định tắt.

## 0.1.42 · 19/12/2026

- Thêm lịch tổng kết cuối ngày cho nhóm Zalo đã xác nhận. Quản trị viên có thể bật tắt, chọn giờ Việt Nam (mặc định 21:00), xem mẫu và kiểm tra nhật ký.
- Tổng hợp doanh thu, thực thu, công nợ sau giao và số máy tiếp nhận, sửa xong, đã trả khách. Mỗi công ty tạo tối đa một báo cáo tự động trong ngày.

## 0.1.41 · 19/12/2026

- Khi Zalo trả HTTP 200 kèm lỗi 404 Not Found ở getWebhookInfo, quản trị viên có thể xác nhận đăng ký webhook lần đầu. MTL kiểm tra lại Bot, quyền tham gia nhóm và webhook trước khi đăng ký.
- Giữ nguyên webhook của dịch vụ khác. Không tạo mã ghép khi Zalo chưa xác minh webhook thành công.

## 0.1.40 · 19/12/2026

- Thêm tab Zalo Bot dành cho quản trị viên, ghép nhóm bằng mã một lần, gửi thử chủ động và bật riêng bảy loại thông báo nội bộ. Zalo OA vẫn dùng cấu hình và luồng gửi riêng.
- Ghi sự kiện cùng giao dịch PostgreSQL. Worker chạy trong API, kiểm tra nhóm trước khi gửi, giới hạn thử lại và cách ly trường hợp chưa xác minh.
- Bổ sung bộ lọc nội dung, mẫu xem trước, nhật ký và liên kết chi tiết sau đăng nhập. Tên và điện thoại khách mặc định ẩn.
- Thêm migration `20261219093000_StaffBotOutbox`. Khi nâng cấp, giữ volume khóa Data Protection và sao lưu cùng cơ sở dữ liệu. Xem [hướng dẫn vận hành](docs/ZALO-BOT-NOI-BO.md).

CI tính phiên bản Web từ lịch sử main bằng `node MTL.V2/scripts/web-version.mjs`.
