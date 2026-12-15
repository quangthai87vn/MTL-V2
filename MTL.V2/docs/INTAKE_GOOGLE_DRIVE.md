# Sao lưu MTL.V2 lên Google Drive

## Vận hành

Máy chủ tạo bộ mã hóa lúc 02:15 (giờ Việt Nam) bằng `scripts/backup-intake.sh`. Đặt `scripts/backup-intake-drive.sh` ở `~/.local/bin/mtl-intake-drive` với quyền 700, cùng thư mục với rclone. Lịch của tài khoản vận hành chạy công cụ vào phút 40 các giờ 02, 06, 10, 14, 18 và 22. Nhật ký nằm ở `~/MTL-V2/MTL.V2/backups/intake/drive.log`. Không gắn dữ liệu Drive vào container Web hay API.

Chạy `scripts/Connect-IntakeDrive.cmd` trên Windows với OpenSSH, PowerShell 7 và cấu hình SSH `mtl-prod`. Đăng nhập Google trong trình duyệt. Giữ cửa sổ mở tới khi xác minh thành công. Phạm vi OAuth là `drive.file`. Tệp token `~/.config/mtl-v2/google-drive.conf` thuộc tài khoản vận hành với quyền 600. Không đặt token, khóa giải mã hoặc tệp riêng trong kho Git. Khi đổi tài khoản cần kiểm tra lại đích và đối chiếu các bộ cũ trước khi đặt lại trạng thái.

Từng bộ trong thư mục riêng `MTL.V2 - Sao luu tu dong` có tên mốc UTC. Uploader kiểm tra SHA-256 trước khi tải, ghi bảng kiểm cuối cùng rồi đọc lại và đối chiếu từng tệp. Kiểm tra thủ công bằng `~/.local/bin/mtl-intake-drive --audit`. Mốc UTC hoàn tất nằm tại `backups/intake/.drive/last-success`. Đối chiếu mốc với bản sao cục bộ gần nhất. Có thể chạy lại cùng lệnh để gửi các bộ thiếu trong khoảng còn giữ trên máy chủ.

Sau khi xác minh bộ mới nhất, uploader chỉ chuyển sang Thùng rác các bộ tự động do nó xác minh từ 14 ngày trước, đã hết thời gian giữ cục bộ và còn khớp bảng kiểm. Không tự dọn bản sao đầu tiên hoặc các bộ dự phòng do Windows tải. Theo dõi dung lượng trống và trạng thái công việc. Bản sao lưu qua Windows phụ thuộc vào máy Windows và kết nối Codex, dùng trong khi chờ quyền trực tiếp của máy chủ.

## Khôi phục

- Khóa RSA riêng nằm tại `%LOCALAPPDATA%\MTL.V2\Recovery\intake-recovery.pem` trên máy Windows. Giữ thêm bản ngoại tuyến ở nơi an toàn. Nếu mất cả khóa này và khóa GPG trên máy chủ, không thể giải mã bộ sao lưu. Máy chủ dùng khóa công khai để bọc khóa GPG bằng RSA-OAEP SHA-256. Nếu đổi khóa hãy lưu cặp cũ và mới tương ứng từng giai đoạn.
- Chọn một bộ đã xác minh, tải xuống máy cách ly. Nếu tệp được chia theo hậu tố `.partNNN`, ghép theo thứ tự tăng dần. Với bộ đầu tiên, ghép đủ 3 phần trước khi kiểm tra SHA-256. Với bộ Windows dự phòng, bảng kiểm ghi mã băm của các phần riêng. Bộ máy chủ trực tiếp là tệp liền.
- Từ thư mục riêng quyền 700 trên phân vùng an toàn, dùng các lệnh dưới đây. Đặt khóa riêng ở đường dẫn riêng, không ghi mật khẩu ra màn hình.

```bash
umask 077
sha256sum -c SHA256SUMS
openssl pkeyutl -decrypt -inkey /secure/intake-recovery.pem -pkeyopt rsa_padding_mode:oaep -pkeyopt rsa_oaep_md:sha256 -in intake-backup.key.oaep -out /secure/restore-passphrase
gpg --batch --pinentry-mode loopback --passphrase-file /secure/restore-passphrase --output db.dump --decrypt db.dump.gpg
gpg --batch --pinentry-mode loopback --passphrase-file /secure/restore-passphrase --output files.tar --decrypt files.tar.gpg
pg_restore --list db.dump >/dev/null
mkdir restored
tar -xf files.tar -C restored
```

Khôi phục cơ sở dữ liệu trống bằng PostgreSQL 18, gắn `restored/keys` tại `/keys` và `restored/app/repair-photos` tại `/app/repair-photos` với quyền tài khoản API. Kiểm tra khả năng đọc phiếu và ảnh trước khi dùng. Không khôi phục đè lên dữ liệu đang hoạt động.
