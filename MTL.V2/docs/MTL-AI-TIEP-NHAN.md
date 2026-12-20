# MTL AI Assistant · Nhận máy bằng giọng nói

## Phạm vi

Web/PWA và nhóm Zalo dùng cùng quy trình tạo nháp. Mỗi máy có ID và danh sách dịch vụ riêng. MTL tra số điện thoại trong công ty và dùng hồ sơ khớp duy nhất. Nếu chưa có, đọc thêm tên khách. Nhân viên có quyền quản lý khách hàng có thể tạo khách cùng lúc xác nhận phiếu. Không tự ghi đè tên khách cũ. Trường hợp trùng số hoặc sai tên, kiểm tra trên PWA.

Đọc dịch vụ có trong danh mục đang dùng rồi đọc ngay giá của dịch vụ đó. Không có giá mặc định. Nếu thiếu giá, điền trên PWA hoặc trả lời bằng lệnh SỬA. Kiểm tra từng máy, tên dịch vụ và số tiền trên nháp. Khi xác nhận, MTL tạo phiếu ở trạng thái tiếp nhận, chưa thu tiền. Tiền cọc, khoản đã thu và điều chỉnh phức tạp cần kiểm tra trong phiếu 5 bước.

Các cờ tắt mặc định. Không cần thay Print Agent nếu trạm hiện tại đã hỗ trợ bill PNG do máy chủ dựng.

## Chuẩn bị trên bản thử nghiệm

1. Sao lưu PostgreSQL và bộ khóa ASP.NET Data Protection. Kiểm tra thư mục khóa tồn tại bền vững, chỉ tài khoản API đọc được. Migration `20261219152000_VoiceIntake` tạo bảng mới VoiceRecords. API dùng FFmpeg trong image. Khi chạy API trực tiếp, cài FFmpeg và kiểm tra trên PATH của tài khoản dịch vụ.
2. Chủ cửa hàng tạo project riêng tại [OpenAI Platform](https://platform.openai.com/api-keys). Kiểm tra Billing và quyền đọc model, chép lời và Responses của project. Tạo khóa máy chủ, giới hạn quyền phù hợp. Không dán vào Zalo, chat, tệp Git, cấu hình frontend hoặc lệnh có lưu lịch sử.
3. Đăng nhập quản trị viên trên HTTPS. Vào **Cấu hình → MTL AI Assistant → OpenAI API Key**, dán khóa và chọn **Kiểm tra và lưu khóa**. MTL xác thực quyền đọc danh sách model trước khi thay khóa. Không cần chạy PowerShell hay khởi động lại API. Nếu khóa bị từ chối, khóa cũ vẫn được giữ. Lưu khóa riêng với nút lưu tùy chọn kênh.
4. Đăng nhập quản trị viên, vào **Cấu hình → MTL AI Assistant** (đường dẫn `/settings?tab=ai`). Xác minh trạng thái khóa. Kiểm tra model chép và phân tích. Chỉ chọn model project đã được cấp. Đối chiếu giá thực tại [OpenAI Pricing](https://openai.com/api/pricing/) sau mỗi lần đổi model. Đơn giá trong ứng dụng là tham số dự toán, không tự cập nhật.
5. Lưu rồi bấm **Kiểm tra kết nối** để tra khả năng truy cập hai model. Việc này chưa kiểm tra xử lý âm thanh. **Thử nhận dạng** cần quản trị viên chọn một tệp giả và xác nhận dùng API thật. Nút này không lưu phiếu hay gửi lệnh in. Đối chiếu với [Usage](https://platform.openai.com/usage). Không bật thanh toán hay mua tín dụng tự động từ MTL.
6. Bật PWA trước. Kiểm tra bản xem trước, tên máy in bill, quyền người vận hành và trạng thái trạm. Chỉ bật **Cho phép in trực tiếp sau xác nhận** khi muốn bỏ bước xem trước. Bật riêng chữ hoặc thoại Zalo sau khi kiểm tra nhóm và quyền. Dùng trình duyệt HTTPS hoặc localhost để xin quyền micro.

## Quản lý khóa và kênh Zalo

- Khóa công ty ưu tiên hơn biến môi trường `OPENAI_API_KEY`. Lệnh **Gỡ khóa** chỉ xóa khóa lưu qua giao diện. Nếu có khóa máy chủ, MTL quay lại dùng khóa đó. Để thu hồi hoàn toàn, thu hồi khóa tại OpenAI. Để tạm dừng yêu cầu tính phí, đặt ngân sách về 0 và lưu cấu hình.
- API dùng ASP.NET Data Protection theo công ty và lưu bản mã tại volume riêng `voice-secrets` ngoài thư mục web. Khi chạy API trực tiếp, dùng `Voice__SecretsPath` hoặc thư mục dữ liệu ứng dụng của tài khoản chạy dịch vụ. Không lưu khóa vào trình duyệt hoặc cơ sở dữ liệu. Volume này độc lập với bản sao PostgreSQL và bộ khóa bảo vệ. Khi chuyển máy chủ, cần chuyển cả volume và bộ khóa qua kênh bảo mật hoặc nhập khóa mới.
- Để tiết kiệm, vào **Micro bàn phím Zalo → Chọn chỉ nhận chữ trên Zalo → Lưu cấu hình**. Thao tác bật nhận chữ, tắt nhận tệp thoại và giữ nguyên lựa chọn ghi âm trên Web/PWA và quyền in trực tiếp. Có thể bật lại **Nhận thoại Zalo** để dùng song song. Nhắc Bot thật, gõ **NHẬN**, dùng micro trên bàn phím để đọc, xem lại mã khách và tên máy rồi gửi dưới dạng văn bản. Bản chép lời chỉ hiện ở máy người gửi không thay đổi loại sự kiện mà Bot nhận. MTL chỉ bỏ qua phí chép lời khi tin đến là chữ. Phân tích phiếu và lệnh **SỬA** vẫn dùng token.
- Nếu cần nhận tệp thoại, cấu hình `VOICE_CDN_HOSTS` trên máy chủ bằng tên máy chủ CDN đã xác minh, cách nhau bằng dấu phẩy. Không dùng ký tự đại diện, giao thức, đường dẫn, URL ký sẵn hay tên miền lấy từ tin nhắn. Tạo lại container API khi đổi biến môi trường. Sau đó bật **Nhận thoại Zalo**.

## Tại quầy

Chọn **+ → Nhận máy bằng giọng nói** hoặc vào phiếu tiếp nhận mới. Nhập SĐT hoặc mã KH vào ô riêng hoặc đọc từng chữ số khi ghi âm. Âm thanh được gửi tới OpenAI. Chạm Ghi âm, nói rồi Dừng. Có thể dùng ô mô tả nếu không cấp quyền micro. Mẫu giả để thử với hồ sơ thử nghiệm đã có trong công ty

> Nhận khách tên Bảo An, số điện thoại [đọc từng chữ số]. Asus A540L chạy chậm, vệ sinh 150 nghìn, có sạc. Máy thứ hai Lenovo G40-70 loa rè, thay loa 350 nghìn. Hẹn mai 16 giờ.

Nếu bật in trực tiếp, xem lại nháp, bấm **Nói lệnh in** rồi nói “Xác nhận in” và đọc từng chữ số của mã. Hoặc nhập **IN** kèm mã rồi bấm **Gửi**. Lệnh trong lần ghi âm nhận máy không tự chốt phiếu.

Đối chiếu từng máy, phụ kiện, lỗi, ngoại trạng và hẹn trả theo giờ Việt Nam. Chọn Sửa thông tin để tra lại khách, sửa các trường hoặc xác nhận trường cần kiểm tra. Mã KH hoặc số điện thoại tra thêm sau khi nói không cần gọi AI lại. Khách mới cần quyền quản lý khách hàng và xác nhận. Không sửa tên hồ sơ đã có. Dùng **Bổ sung ảnh · Mở phiếu 5 bước** khi cần thêm ảnh, dịch vụ, điều chỉnh số máy, tiền hoặc thông tin thiếu. Sau khi chuyển, nháp nhanh không còn nhận lệnh lưu.

**Lưu và in bill** chốt một phiếu và một ý định in cùng giao dịch. **Lưu không in** không tạo việc in. Khi tắt in trực tiếp, PWA mở xem trước sau khi lưu. Nếu mạng mất lúc lưu, giữ nguyên màn hình, dùng kiểm tra kết quả trước khi tạo phiếu khác. Khi trạm ngoại tuyến, phiếu vẫn tồn tại. Mở phiếu đã lưu để in lại có xác nhận. Nếu trạm đã nhận hoặc trạng thái không rõ, kiểm tra máy trước khi gửi lại. Spooled nghĩa là Windows đã nhận vào hàng đợi.

## Zalo

Dùng webhook Zalo Bot hiện có. Không thay URL và không bật getUpdates song song. Mỗi nhân viên cần tài khoản MTL còn hiệu lực có quyền xem khách, xem và quản lý bán hàng. Nhân viên mở phần liên kết Zalo trên màn hình nhận máy, lấy mã một lần và gửi trong nhóm đã ghép. Quản trị viên đối chiếu người gửi trong nhóm rồi duyệt tại Cấu hình. Có thể thu hồi tại đây. Không ghép bằng tên hiển thị.

| Tin nhắn ví dụ | Kết quả |
|---|---|
| @Bot LIÊN KẾT mã-vừa-nhận | Yêu cầu duyệt trong 5 phút |
| @Bot MẪU | Hướng dẫn gửi bằng micro bàn phím, không gọi OpenAI |
| @Bot NHẬN KH004142 Dell Latitude 5490 mất nguồn, có sạc | Nháp từ chữ |
| @Bot NHẬN | Khi chỉ bật nhận chữ, Bot gửi hướng dẫn. Khi bật nhận thoại, mở phiên 100 giây để trả lời bằng ghi âm |
| SỬA 12345 máy thứ hai không mang sạc | Phân tích lại và đổi mã |
| SỬA 12345 máy 1 vệ sinh 150 nghìn | Điền giá còn thiếu rồi kiểm tra nháp mới và dùng mã mới |
| IN 12345 | Xác nhận và in trực tiếp nếu đủ điều kiện |
| LƯU 12345 | Chỉ lưu |
| HỦY 12345 | Hủy nháp |

Chấp nhận dấu phẩy, dấu hai chấm hoặc xuống dòng sau NHẬN, ví dụ “Nhận: khách mã KH 004 142, Dell 5490 mất nguồn, có sạc”. Kiểm tra các chữ số trước khi gửi. Khi lưu, in hoặc hủy, gõ đúng lệnh và mã 5 số, không kèm dấu câu.

Thay @Bot bằng đề cập Bot thật và 12345 bằng mã đang hiển thị. Trả lời bằng chữ trong 5 phút, đúng nhân viên và nhóm. Nếu nháp có hướng dẫn xác nhận bằng thoại, trả lời bằng một ghi âm riêng trong 100 giây, nói “Xác nhận in” rồi đọc từng chữ số của mã. Nếu đã hết phiên thoại, gõ IN kèm mã khi nháp còn hạn. Nếu thiếu dữ liệu, đăng nhập PWA và tiếp tục từ liên kết khi đã bật chia sẻ liên kết. Sau khi chuyển sang PWA, mã cũ mất hiệu lực. Nếu Zalo không chuyển sự kiện thoại, dùng micro bàn phím gửi chữ hoặc ghi trực tiếp trên PWA. Kiểm tra iPhone và Android với nhóm thử trước khi triển khai. Phiên đối chiếu người gửi, nhóm và thời gian, không dựa vào một trường reply ID chưa xác minh.

## Bảo mật, ngân sách và khôi phục

- Âm thanh gốc phải đi qua OpenAI để chép lời. Ưu tiên mã khách nhập riêng. Không đọc mật khẩu, số thẻ, số căn cước hoặc bí mật vào micro. Backend che các mẫu nhận diện được trước khi gửi chữ phân tích. Không có bộ lọc nào bảo đảm nhận ra toàn bộ tên riêng trong câu tự do.
- Không lưu tệp audio trong kho ảnh. Tệp được giải mã trong bộ nhớ, nghe lại ở trình duyệt trong phiên. Giới hạn 8 MiB và tối đa 60 giây. URL tạm và nội dung sự kiện hợp lệ được bảo vệ bằng Data Protection. Dữ liệu nháp PWA hết hạn 30 phút, Zalo 5 phút. Hủy hoặc chốt xóa nội dung nháp. Số liệu sử dụng và ID giao dịch phục vụ đối soát. Không ghi API key vào cơ sở dữ liệu.
- Ngân sách gợi ý 5 USD mỗi tháng theo giờ Việt Nam, cảnh báo từ 80%. Đặt 0 để ngừng yêu cầu tính phí. Dự toán chép theo thời lượng và phân tích theo token. Nếu không chắc nhà cung cấp đã xử lý, giữ phần dự toán để tránh vượt hạn mức. Mức này không đại diện số dư hay hóa đơn nhà cung cấp.
- Khi có lỗi, tắt cờ từng kênh và dùng biểu mẫu thường. Đối soát phiếu và lệnh in đang chờ trước khi quay về image API/Web trước đó. Giữ bảng bổ sung và khóa bảo vệ để tránh mất lịch sử. Không hạ database hay khôi phục đè hóa đơn đã phát sinh. Nếu nghi lộ khóa, thu hồi khóa trên OpenAI, thay khóa ở đúng nơi đã cấu hình.
