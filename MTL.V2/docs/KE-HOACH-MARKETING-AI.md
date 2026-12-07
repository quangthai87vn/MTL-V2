# MỸ THO LAPTOP · Kế hoạch Marketing AI
Ngày lập 07/12/2026 · Business OS · Bản đầu chạy trên localhost:8080/marketing

## Mục tiêu và phạm vi
Dùng dữ liệu sản phẩm, bán hàng, tồn kho và dịch vụ để chọn đề tài, soạn kịch bản, dựng video dọc, duyệt, phân phối và đo hiệu quả. Mỗi ngày hướng đến một video. Khởi đầu ở chế độ bán tự động. Người phụ trách kiểm chứng nội dung và Admin duyệt trước khi đăng. Chưa cấp quyền chi tiền, đăng bài hoặc gửi dữ liệu ra ngoài.

Business OS quản lý chi nhánh, quyền, chiến dịch, lịch, phê duyệt, nhật ký và báo cáo. Máy tại cửa hàng chạy Ollama, xử lý giọng đọc và dựng phim. Giữ Dashboard và thư viện video gốc. Dùng mã nguồn ổn định để nhập lại an toàn, bảo toàn nguồn và các gói chờ duyệt.

## Lộ trình và nghiệm thu

| Giai đoạn | Dự kiến | Phạm vi và điều kiện nghiệm thu |
|---|---|---|
| 1. Quản lý | 3–5 ngày | Menu, tổng quan, tạo và sửa chiến dịch, tạm dừng, lưu trữ, ý tưởng, lịch tháng/tuần/ngày, phân quyền xem và quản lý, nhật ký. Nhập lại lịch và danh mục video không tạo bản trùng. |
| 2. Sáng tạo | 4–6 ngày | Đề xuất dựa trên danh mục, tồn, doanh số và dịch vụ. Mở từ sản phẩm hoặc phiếu sửa, lập lịch 30 ngày, so trùng chủ đề, tạo và sửa kịch bản, ba tiêu đề, caption, hashtag, CTA. Lỗi AI phải giữ bản nháp. |
| 3. Studio | 5–10 ngày | Máy dựng nhận việc qua HTTPS, lưu hàng đợi và phiên bản, xem thử, kiểm tra trước khi giao MP4, SRT, thumbnail, nội dung mạng xã hội, báo cáo QA. Khi máy tắt giữ công việc. |
| 4. Xuất bản | 4–7 ngày | Liên kết tài khoản qua API chính thức, quản lý quyền và hạn dùng, lịch đăng, duyệt, kiểm tra giá và hàng trước giờ đăng, chống đăng trùng, lưu kết quả và lỗi. |
| 5. Đo lường | 4–7 ngày | Thống kê theo kênh, chiến dịch và video. Liên kết đơn qua UTM, QR, mã ưu đãi và nguồn ghi nhận. Đề xuất tuần sau từ dữ liệu thực. |

Ước tính tổng 20–35 ngày, chưa gồm thời gian bên thứ ba xét quyền. Kiểm thử local trước khi đưa từng phần lên máy chủ. Sao lưu trước khi đổi cấu trúc dữ liệu. Không ghi ngược vào kho, thanh toán, hóa đơn.

## Lịch biên tập
Phân bổ thử 30 video mỗi tháng gồm 9 kiến thức, 6 review, 6 ca sửa thực tế, 3 tư vấn mua, 3 khuyến mãi, 2 hậu trường, 1 giải đáp. Điều chỉnh theo tư liệu và tình trạng kho.

| Ngày | Đề tài minh họa | Giây |
|---|---|---|
| Thứ hai | 5 dấu hiệu cần vệ sinh máy | 60 |
| Thứ ba | Review Dell Latitude 7320 | 60 |
| Thứ tư | Ca sửa máy mất nguồn | 90 |
| Thứ năm | RAM 8 GB và 16 GB | 60 |
| Thứ sáu | Laptop cho sinh viên | 90 |
| Thứ bảy | Máy vừa về | 45 |
| Chủ nhật | Hậu trường cửa hàng | 60 |

Ưu tiên hàng mới, bán chạy, tồn lâu có bằng chứng nhập kho, dịch vụ thường gặp. Không suy diễn tuổi tồn từ ngày tạo SKU. Tạm dừng quảng bá hết hàng, rà soát giá cũ, xác nhận tình trạng, bảo hành và số liệu thử nghiệm. Chỉ dùng tư liệu có quyền sử dụng. Loại tên, số điện thoại, serial, màn hình và tài liệu khách trước khi chuyển cho AI. Chỉ công khai hình ảnh khách khi có sự đồng ý phù hợp.

## Sản xuất và phân phối
Duyệt lời thoại và kế hoạch cảnh. Thử phát âm model, tạo giọng Việt bằng VieNeu-TTS, căn phụ đề theo lời thật, kiểm tra bằng Whisper. Dùng HyperFrames, GSAP, FFmpeg và NVENC khi đã thử thành công. Xem trước 8–15 giây. Mẫu kiến thức, sản phẩm, review, ca sửa, trước/sau, so sánh, khuyến mãi, mẹo nhanh và thương hiệu. Đỏ, trắng, đen, logo đúng tỷ lệ, giữ vùng an toàn. Video 1080×1920, 30 fps, H.264, AAC 48 kHz, mặc định 90 giây, 6–8 giây cuối dành cho liên hệ. Duyệt kỹ thuật và duyệt xuất bản riêng.

Ưu tiên Facebook Reels, TikTok, YouTube Shorts rồi Instagram, WooCommerce, Zalo OA. Mỗi kênh có lịch, nội dung, thumbnail, liên kết và trạng thái riêng. Tách chế độ thủ công, bán tự động và tự động theo quyền. Chặn trùng theo video, phiên bản và tài khoản. Đặt hạn mức AI trước khi dùng dịch vụ trả phí.

## Dữ liệu và hiệu quả
Giai đoạn đầu quản lý chiến dịch, mục nội dung, tham chiếu nguồn, lịch, bản thảo và lịch sử. Giai đoạn sau bổ sung kho media, template, job, bản xuất, phê duyệt, tài khoản, bài đăng, số liệu, nguồn đơn và quy tắc tự động. Không lưu khóa truy cập trong nội dung. Theo dõi lượt xem, tiếp cận, thời gian xem, tỷ lệ xem hết, tương tác, click, khách tiềm năng, đơn, doanh thu, lãi gộp đủ giá vốn và chi phí. Phân biệt nguồn tự khai và nguồn có liên kết xác minh. Dữ liệu chưa kết nối hiển thị chưa có số liệu.

## Hướng dẫn bản thử nghiệm giai đoạn 1 và 2

1. Mở [Marketing AI](http://localhost:8080/marketing) và đăng nhập lại nếu phiên cũ thiếu quyền. Admin và Manager có hai quyền mặc định. Cấp marketing.read để xem, thêm marketing.manage để chỉnh sửa, nhập và gọi AI.
2. Tạo chiến dịch với mục tiêu, đối tượng, kênh và ngày bắt đầu. Chọn chiến dịch trước khi lập lịch. Các mục tạm dừng hoặc lưu trữ cần kích hoạt lại để biên tập.
3. Trong Ý tưởng, kiểm tra tín hiệu tồn kho, số lượng đã giao và loại dịch vụ 30 ngày. Nút lấp lánh từ sản phẩm và nút Tạo nội dung AI từ phiếu sửa mở tab mới với nguồn đã lưu. Chỉ lấy tên loại dịch vụ trên phiếu sửa. Chưa xử lý hình ảnh hoặc video.
4. Trong Lịch nội dung, chọn ngày bắt đầu. Lập lịch 30 ngày dùng quy tắc và đề tài mẫu. Đề xuất lịch bằng AI bổ sung chủ đề từ Ollama. Xem danh sách trước khi xác nhận. Có thể ít hơn 30 mục khi đã có lịch hoặc thiếu chủ đề mới. So trùng bằng tiêu đề chuẩn hóa, chưa so theo nghĩa.
5. Mở một mục để tạo kịch bản và nội dung mạng xã hội. Kiểm tra lại thông tin và lưu. AI chỉ tạo bản nháp. Nhật ký hiển thị 100 thay đổi gần nhất.
6. Khởi động Ollama trên máy dựng trước khi dùng AI. Mặc định qwen3:8b, cổng 11434 qua host.docker.internal từ Docker, 127.0.0.1 khi chạy trực tiếp. Cấu hình Marketing__Model và Marketing__Endpoint dành cho dịch vụ nội bộ. Không mở cổng ra Internet.
7. Từ MTL.V2 chạy `node tools/export-marketing.mjs` để tạo lại `data/marketing-import.json` từ E:/Codex/EditVideo. Dùng Nhập lịch cũ để chọn file và xác nhận. Bản nhập lưu tham chiếu gói và trạng thái kỹ thuật, không sao chép MP4, không đồng bộ hai chiều. Gói đã dựng được đưa vào Chờ duyệt. Nếu đã nhập sẽ bỏ qua, kể cả khi bản gốc thay đổi.

## Giai đoạn 3 · Video Studio local

- Mở Marketing AI → Video Studio hoặc Mở Video Studio trong nội dung đã lưu. Chọn mục của chiến dịch đang hoạt động. Quyền xem cho phép xem các phiên bản cùng công ty. Quyền quản lý cho phép xếp việc dựng.
- Chọn mẫu Kiến thức, Tư vấn chọn máy hoặc Góc kỹ thuật. Kiểm tra tiêu đề và tách lời đọc khỏi chỉ dẫn cảnh. Sửa phụ đề trước rồi chỉnh cách đọc nếu cần. Studio chưa tự hiểu chỉ dẫn hình ảnh trong kịch bản.
- Dựng thử tạo mẫu từ tối đa 4 câu đầu. Xem video và nghe thử, kiểm tra tất cả lời thoại. Chỉ xác nhận nếu đồng ý. Khi thay đổi lời thoại, tiêu đề, mẫu hoặc bản gốc cần dựng thử lại. Bản đầy đủ giữ giọng các câu đã tạo, thêm 7 giây liên hệ. Thời lượng theo lời đọc, tối đa 180 giây. Chưa có nhạc nền hoặc chèn cảnh quay của khách.
- Mỗi lần gửi lưu một thư mục phiên bản trong data/video-studio theo công ty và mã việc. Bản chưa gửi chỉ ở trên trình duyệt. Hàng đợi lưu trên đĩa kể cả khi máy dựng tắt. Khi công việc đang xử lý bị ngắt, lần khởi động tiếp theo đánh dấu lỗi để người dùng dựng bản mới. Không tự đăng. Lấy MP4, SRT, thumbnail, social.txt và report.json từ phiên bản hoàn tất. Luôn kiểm tra bằng mắt và tai trước khi sử dụng.
- Máy dựng Windows dùng thư mục chung với API Docker preview, không mở thêm cổng mạng. Ánh xạ ./data/video-studio:/studio và Studio__Directory=/studio. Chạy từ MTL.V2 bằng PowerShell với lệnh `./tools/VideoStudio/start.ps1` sau khi khởi động lại Windows. Kiểm tra tín hiệu heartbeat và worker.pid trong data/video-studio. Không chạy hai worker cùng thư mục. Xem render.log trong từng phiên bản khi lỗi.
- Phụ thuộc bản cài sẵn E:/Codex/EditVideo/mtl-video-production-demo (.venv-tts, GSAP), kỹ năng mtl-video-production trong hồ sơ Windows, HyperFrames 0.8.179 trong cache npm, CUDA, Node, Python, FFmpeg và FFprobe. Chỉ dùng template và tài nguyên tin cậy. Chưa triển khai hàng đợi qua HTTPS tới máy chủ từ xa. Không đưa thư mục dữ liệu vào git.
