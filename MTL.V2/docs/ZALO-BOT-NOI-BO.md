# Zalo Bot nội bộ · Mỹ Tho Laptop

Chức năng mặc định tắt. Dùng Bot đã có trong nhóm **Mỹ Tho Laptop**. Chỉ tài khoản có vai trò Administrator và quyền `settings.manage` được truy cập cấu hình, mẫu và nhật ký. Trên Web mở **Cấu hình → Zalo Bot**, trên PWA mở tài khoản rồi chọn **Cấu hình Zalo Bot**. Tab Zalo OA hoạt động riêng.

## Kết nối lần đầu

1. Mở [Cấu hình Zalo Bot](https://admin.mtl.vn/settings?tab=bot) sau khi nâng cấp. Lấy Token trong [Bot Creator](https://docs.zaloplatforms.com/docs/BOT/create_bot). Chỉ dán vào ô Bot Token trên trang HTTPS của cửa hàng. Bấm **Kiểm tra kết nối**. Để trống ô khi kiểm tra lại Token đã lưu.
2. Đối chiếu tên, ID, gói và quyền vào nhóm theo [getMe](https://docs.zaloplatforms.com/docs/BOT/apis/getMe). Nếu quyền vào nhóm bị tắt, kiểm tra tư cách Bot và quyền trong Bot Creator trước.
3. Bấm **Kết nối nhóm**. MTL kiểm tra [webhook hiện tại](https://docs.zaloplatforms.com/docs/BOT/apis/getWebhookInfo), từ chối ghi đè URL của hệ thống khác và [đăng ký webhook](https://docs.zaloplatforms.com/docs/BOT/apis/setWebhook) của MTL. Không chạy [getUpdates](https://docs.zaloplatforms.com/docs/BOT/apis/getUpdates) song song với webhook.
   Nếu Zalo trả HTTP 200 kèm lỗi 404 Not Found ở getWebhookInfo, MTL sẽ hỏi trước khi đăng ký lần đầu. Chỉ đồng ý nếu đã xác nhận Bot không phục vụ webhook khác. Nếu chưa rõ, chọn Hủy để giữ nguyên. MTL đọc lại quyền và địa chỉ webhook trước khi đăng ký. Lỗi HTTP 404 hoặc lỗi 404 khi gọi setWebhook không được bỏ qua. Chỉ sau khi Zalo xác minh địa chỉ thành công, MTL mới cấp mã ghép nhóm.
4. Trong **nhóm hiện hữu**, gõ @, chọn đúng Bot từ danh sách Zalo rồi gửi mã MTL gồm 6 chữ số đang hiển thị. Mã chỉ dùng một lần trong 5 phút. Để trang cấu hình mở hoặc quay lại trang khi đã gửi. Khi tải lại trước lúc gửi, có thể tạo mã mới để vô hiệu hóa mã cũ.
5. MTL chỉ nhận [sự kiện tin văn bản](https://docs.zaloplatforms.com/docs/BOT/webhook) có giá trị bí mật đúng trong header, mã khớp và `message.chat.chat_type=GROUP`. ID lấy từ `message.chat.id`. Nếu Zalo không cung cấp tên nhóm thì tên hiển thị là nhãn quản trị viên đặt. Kiểm tra Chat ID, tên nhóm và thời điểm gửi mã. Chọn **Bỏ qua** nếu nhận nhầm. Không chia sẻ mã ghép với người khác.
6. **Xác nhận nhóm**. Đợi khi không có ai nhắc Bot rồi bấm **Gửi tin thử nghiệm**. Worker gọi [sendMessage](https://docs.zaloplatforms.com/docs/BOT/apis/sendMessage) độc lập, chỉ gửi tên nhóm và tên Bot kèm lời xác nhận. Trạng thái Sent chỉ cho biết Zalo trả về `ok=true` cùng `message_id`. Hãy kiểm tra trực tiếp tin thử hiện đúng nhóm. Nếu chưa thấy, không bật gửi tự động.
7. Bật **Gửi thông báo tự động**, chọn các nghiệp vụ và nội dung, xem trước rồi **Lưu cấu hình**. Chỉ xác nhận khi đã thấy tin đúng nhóm. Có thể tắt từng loại hoặc toàn bộ ngay trên trang này. Không cần mở trình duyệt để Worker gửi.
8. Muốn đổi nhóm, **Ngắt kết nối** rồi ghép và thử lại. Lệnh ngắt chỉ tháo liên kết trong MTL. Nó giữ webhook và Token đã mã hóa cho lần kết nối sau. Nếu ngừng hẳn hãy thu hồi Token và kiểm tra webhook trong hệ thống quản lý Bot. Tắt loại tin, ngắt nhóm hoặc đổi Token có thể hủy tin đang chờ. Yêu cầu đã đến Zalo không thể thu hồi bằng thao tác này.

## Phạm vi và hạn mức

[Gói Basic](https://bot.zaloplatforms.com/) công bố 3.000 tin mỗi tháng, tương tác 3 nhóm ở giai đoạn Beta. MTL cấu hình một nhóm đích cho mỗi công ty. [Hướng dẫn nhóm](https://docs.zaloplatforms.com/docs/BOT/best-practices/build-bot-interaction-with-group) mô tả nhận sự kiện khi được nhắc tên hoặc trả lời và dùng chat.id để phản hồi. Tài liệu không bảo đảm quyền gửi chủ động lâu dài cho từng Bot Basic. Việc nhận được mã ghép chưa chứng minh quyền này. Không có cơ chế gửi qua tài khoản cá nhân dự phòng.

Các bộ đếm theo giờ Việt Nam dựa vào nhật ký MTL, gồm cả tin thử. Số đếm tháng không phải hạn mức còn lại của Zalo. Không thể dùng nó để suy ra các tin do ứng dụng khác gửi. Tin dài được thu gọn phần liệt kê để giữ tổng tiền và liên kết trong giới hạn 2.000 ký tự.

| Sự kiện | Khi nào gửi |
| --- | --- |
| Bán hàng | Lập phiếu chính thức hoặc xác nhận nháp. Thu lúc lập đã nằm trong tin bán hàng. |
| Tiếp nhận | Lưu phiếu sửa chữa, gồm các thiết bị, yêu cầu, phụ kiện và hẹn trả nếu có. |
| Sửa xong | Chuyển máy sang chờ nhận, có thể theo từng đợt. |
| Trả máy | Mỗi lần bàn giao, kèm số máy còn giữ, tiền cọc trong số đã thu, thu đợt này và dư nợ tính theo cả phiếu. |
| Thu tiền | Khoản thu bổ sung riêng. Ngày ghi nhận thu và ngày lập phiếu hiển thị riêng. Khoản hẹn thu chưa thực hiện không tính vào số đã thu. |
| Sửa phiếu và điều chỉnh thanh toán | Cập nhật hóa đơn hoặc phiếu sửa chữa, hẹn trả, tiến độ, ghi chú, điều chỉnh quản trị hay khoản thu. Bật mặc định khi nhóm đã ghép và được phép nhận tin tự động. Có thể tắt riêng trong Cấu hình → Zalo Bot. |
| Hủy | Hủy phiếu đã lập, không gửi lý do nội bộ. |
| Thu hàng | Khi phiếu hoàn tất. Không gửi phiếu đang nhập, thông tin căn cước hay địa chỉ. |

Không quét lại phiếu cũ khi bật. Xem, in lại hoặc lưu bản nháp không tạo tin. Tin chỉnh sửa chỉ nêu nhóm thay đổi, mã phiếu, thời gian, nhân viên, số tiền và liên kết theo cấu hình. Tin này không chứa nội dung ghi chú, lý do, tên khách, điện thoại hay chứng từ định danh. Điều chỉnh nguồn tiền không được báo thành thu mới. Mẫu xem trước dùng dữ liệu minh họa. Với tin tạo phiếu, tên và điện thoại mặc định tắt, khi mở điện thoại nên giữ chế độ che. Dữ liệu nhạy cảm chỉ được nhập ở trường chuyên dụng, không nhập mật khẩu hoặc giấy tờ vào tên hàng, yêu cầu sửa hay phụ kiện. Bộ lọc từ khóa không thể nhận ra mọi bí mật trong văn bản tự do. Liên kết phiếu đòi hỏi đăng nhập và quyền đọc tương ứng.

## Tổng kết cuối ngày

Trong **Cấu hình → Zalo Bot**, kiểm tra đúng nhóm nhận và bật **Gửi thông báo tự động**. Bật riêng **Gửi tổng kết hằng ngày**, chọn giờ Việt Nam (mặc định 21:00), xem mẫu rồi lưu. Lịch mặc định tắt, cần bật lại sau khi ghép nhóm mới. Cấu hình **Số tiền** chi phối cả ba chỉ số tiền. Khi tắt, báo cáo chỉ gồm số máy. Báo cáo không chứa tên, số điện thoại hay chi tiết phiếu.

- Doanh thu theo sự kiện ghi nhận trong ngày, trừ bút toán đảo. Thực thu theo giao dịch thu bán hàng và sửa chữa, gồm cọc, thu nợ và các khoản đảo thu theo thời điểm hiệu lực.
- Công nợ phải thu là số dư của tất cả phiếu đã giao đến thời điểm chốt, gồm nợ cũ. Khoản tạm tính trước giao không cộng vào đây.
- Đếm từng máy theo thời điểm nhận, hoàn tất và bàn giao. Một máy có thể xuất hiện ở nhiều chỉ số trong ngày. Máy ngừng sửa không tính là sửa xong.
- Kỳ tính từ 00:00 đến trước giờ hẹn trong ngày, kể cả khi API khởi động lại và lập báo cáo trễ. Nên đặt giờ sau khi cửa hàng ngừng giao dịch. Nếu bật sau giờ hẹn, lịch mới bắt đầu ngày hôm sau. Mỗi công ty có tối đa một báo cáo tự động mỗi ngày. Không tạo bù ngày cũ.
- Xem **Nhật ký gửi tin → Tổng kết cuối ngày** để đối chiếu. Tắt lịch sẽ hủy tin tổng kết đang chờ. Gửi lại thủ công dùng bản đã chốt, cần kiểm tra nhóm trước để tránh trùng.

## Vận hành và xử lý sự cố

Sự kiện được ghi cùng giao dịch lưu phiếu vào BotMessages, với khóa duy nhất theo công ty và sự kiện. BotWorker trong API đọc sau commit, khóa từng bản tin PostgreSQL bằng SKIP LOCKED. Trong cùng một phiếu và nhóm, tin trước chưa được xử lý xong sẽ giữ các tin sau. Chỉ gửi tới nhóm đã xác nhận ở thời điểm tạo. Sau khi đổi nhóm không phát lại tồn cũ sang nhóm mới.

- Pending và Processing là đang chờ hoặc đang gửi. RetryScheduled là lỗi tạm thời có thể thử lại an toàn. Tự thử sau 15, 30, 60 giây, tối đa 4 lần tính cả lần đầu.
- Mất phản hồi, thiếu message_id hoặc tác vụ đang gửi quá 2 phút sau khi API gián đoạn sẽ vào Unverified. Không tự động gửi lại. Vào **Nhật ký gửi tin**, lọc theo ngày, mã phiếu, nghiệp vụ hoặc trạng thái, mở **Chi tiết** và kiểm tra nhóm. Chỉ **Gửi lại** khi chắc chắn tin chưa tới. Nếu đã nhận, chọn **Hủy tin** để ngừng xử lý và cho phép tin tiếp theo chạy. Gửi lại thủ công có thể trùng nếu Zalo đã nhận.
- Failed cần xử lý nguyên nhân và thử lại thủ công hoặc hủy. Mã 401 yêu cầu kiểm tra Token, 410 cần kiểm tra nhóm, 422 cần kiểm tra quyền gửi chủ động, 429 cần chờ hạn mức được cấp lại. Các lỗi này dừng gửi tự động. Sau khi khắc phục hãy kiểm tra kết nối, gửi thử và bật lại. 423 là nội dung bị từ chối. Xem [bảng lỗi Zalo](https://docs.zaloplatforms.com/docs/BOT/error_code).
- Khi không thấy nhóm, kiểm tra mã còn hạn, chọn Bot thật bằng @, HTTPS, chuyển tiếp header và kết quả xác minh webhook. Không đưa URL gọi API có Token, nội dung request, khóa hoặc thông tin nhóm vào log dịch vụ hay hệ thống giám sát.

## Docker và rollback

1. Chạy kiểm thử trên PostgreSQL dành riêng cho test. Các bài kiểm thử có thể xóa và dựng lại cơ sở dữ liệu chỉ định. Không đặt MTL_TEST_CONNECTION_STRING trỏ vào máy chủ chính thức.
2. Ghi lại IMAGE_TAG hiện hành hoặc digest API và Web. Sao lưu PostgreSQL cùng volume `data-protection-keys` gắn ở `/keys`, giữ riêng bản sao mã hóa có quyền truy cập hạn chế. Mọi replica API phải chia sẻ khóa và tên ứng dụng MTL.V2. Mất khóa sẽ không đọc được Token và nội dung hàng đợi.
3. Sau khi CI phát hành cả hai image, đặt IMAGE_TAG trong cấu hình triển khai thành `sha-<SHA đầy đủ của commit mới>`. Giữ các biến bí mật của máy chủ. Không cần biến Bot Token trong Compose. Từ thư mục có compose.prod.yml và .env của môi trường đích, chạy

```sh
docker compose -f compose.prod.yml config --quiet
docker compose -f compose.prod.yml pull api web
docker compose -f compose.prod.yml up -d --no-deps api
docker compose -f compose.prod.yml ps api
docker compose -f compose.prod.yml exec -T api curl -fsS http://localhost:8080/api/health
docker compose -f compose.prod.yml up -d --no-deps web
docker compose -f compose.prod.yml ps api web
```

4. API tự chạy migration `20261219093000_StaffBotOutbox` trước khi phục vụ. Chỉ thêm StaffBots và BotMessages cùng các chỉ mục. Đợi API healthy rồi cập nhật Web. Giữ proxy HTTPS admin.mtl.vn qua Web tới API, cho phép POST tới `/api/staff-bot/webhook/<hook>` và chuyển nguyên header `X-Bot-Api-Secret-Token`. Cần kết nối đi HTTPS đến bot-api.zaloplatforms.com. Không mở cổng cơ sở dữ liệu ra ngoài.
5. Xác minh đăng nhập, quyền, mẫu, trạng thái mặc định tắt và luồng Zalo OA. Chỉ gửi tin thật theo các bước kết nối đã nêu khi người phụ trách yêu cầu.
6. Nếu gặp sự cố, tắt gửi tự động, kiểm tra tin đang xử lý, đổi IMAGE_TAG về phiên bản trước và chạy lại lệnh pull, up và kiểm tra sức khỏe cho hai dịch vụ. Giữ nguyên hai bảng bổ sung, bản sao dữ liệu và volume khóa. Không dùng down -v hoặc chạy Down của migration trong rollback thông thường vì Down xóa nhật ký và cấu hình. Khi nâng lại, kiểm tra tồn đọng trước khi bật. Nếu API bị dừng đột ngột khi đang bật, cần cô lập kết nối đi tới Zalo và rà soát hàng đợi trước khi khôi phục dịch vụ gửi.
