# Xuất Excel và sao lưu MTL.V2

## Dùng Excel

Trong Sản phẩm, Thu hàng hoặc Hóa đơn, chọn **Xuất Excel**. Trên điện thoại mở dấu ba chấm ở thanh tìm kiếm. Tab Tất cả của Hóa đơn cho chọn cả hai loại hoặc riêng từng loại. Báo giá nằm ngoài phạm vi. Chọn **Kèm chi tiết** để đối chiếu mã phiếu với hàng hóa, dịch vụ, máy và giao dịch. Chọn **Tạo file** rồi bấm thông báo tải xuống. File lưu tạm 20 phút sau khi tạo. Chỉ người tạo tải được.

- POST /api/exports/preview để đếm và POST /api/exports để xếp hàng. JSON gồm kind (products, trade, sales, repair, both, quotes), scope (filtered, selected, all), filters theo danh sách, details, ids nếu có chọn và confirm khi bỏ lọc. GET /api/exports/{id} trả trạng thái. GET /api/exports/{id}?download=true trả tệp. GET /api/trade-ins/counts lấy số lượng và tổng theo trạng thái, tìm kiếm và khoảng ngày thu.
- Kiểm tra lại vai trò, công ty và quyền từ Identity. Dùng products.read, tradeins.read hoặc sales.read. SĐT cần customers.read, serial cần inventory.read, giá vốn cần cả finance.read và products.manage. Chỉ Administrator có tùy chọn bỏ lọc toàn bộ. Không thêm quyền mặc định. Dòng đã chọn dùng tập ID riêng, tối đa 5.000, từ chối cả yêu cầu nếu có ID ngoài phạm vi. Cả công ty và quyền vẫn áp dụng khi bỏ lọc.
- Đếm trước chỉ là dự kiến. File lấy snapshot PostgreSQL Repeatable Read tại lúc bắt đầu job, từng lô 400. Lọc theo ngày chứng từ. Ngày giao dịch thực tế nằm riêng. Số liệu theo giờ Việt Nam. Cọc đã nằm trong số đã thu, gồm các lần thu khi chưa bàn giao. Đọc cột trạng thái trước khi cộng số tiền. Giá trị thu mua khác tiền thực chi. Cột cấu hình lấy từ trường cấu hình và phụ kiện của từng món, không lấy ghi chú riêng trên đầu phiếu. Không nhập thông tin bí mật vào mô tả món hoặc yêu cầu sửa chữa. Hoàn tiền ưu tiên liên kết phiếu giảm trừ, nếu thiếu thì chỉ gán khi giao dịch gốc liên kết duy nhất một hóa đơn.
- Job Excel chạy trong tiến trình API, tối đa 3 yêu cầu đang chờ hoặc chạy mỗi tài khoản, 80 mục kể cả file chưa hết hạn, timeout 6 phút. Giữ cùng một API instance cho cả phiên. Khi restart, tạo lại job. Thư mục tạm riêng của tiến trình ở vùng temp ngoài webroot. Nên dùng tmpfs có hạn mức hoặc chính sách dọn temp khi dừng container. Dữ liệu văn bản ghi bằng inlineStr. Không có công thức do người dùng cung cấp.

## Chuẩn bị worker sao lưu

Đây là hướng dẫn vận hành sau khi duyệt. Lịch mặc định tắt. Không có migration cho database nghiệp vụ. Worker khởi tạo SQLite history.sqlite trong kho riêng cho cấu hình, tác vụ, audit và danh sách ảnh. Không chạy hai worker dùng hai kho độc lập cho cùng một cơ sở dữ liệu.

1. Chạy cùng cụm PostgreSQL 18 với API. Dùng compose.prod.yml cùng compose.backup.yml. Đọc volume repair-photos và thư mục backups/postgres ở chế độ chỉ đọc. Cấp quyền đọc cho UID 1654 trên hai nơi này kể cả thư mục cha. Kiểm tra các file cũ và quyền thực tế trước khi bật. Không mount Docker socket. Worker không mở cổng host. Chỉ cho API và các dịch vụ tin cậy vào mạng nội bộ này.
2. Tạo thư mục trống bền vững riêng bên ngoài source, ví dụ /srv/mtl-backup, chủ UID/GID 1654, mode 0700. Phải hỗ trợ khóa file, SQLite, đổi tên nguyên tử trên cùng filesystem. Tránh volume đồng bộ đám mây làm kho đang chạy. Chừa tối thiểu bốn lần kích thước DB cộng ảnh, thêm 256 MiB và dung lượng cho các bản giữ lại. Kiểm tra cả dung lượng thật trên host.
3. Sinh khóa 32 byte ngẫu nhiên trong thư mục quản trị ngoài kho. Không chạy lại lệnh sinh khóa trên file cũ. Cất một bản ngoại tuyến có kiểm soát. Dùng một bí mật khác cho API với worker. Ví dụ trên Linux, tại máy đã được duyệt, với quyền quản trị và đường dẫn mới.

~~~sh
umask 077
install -d -m 0700 -o 1654 -g 1654 /srv/mtl-backup
install -d -m 0700 /etc/mtl-backup
test ! -e /etc/mtl-backup/bundle.key && openssl rand -out /etc/mtl-backup/bundle.key 32
chown 1654:1654 /etc/mtl-backup/bundle.key
chmod 0400 /etc/mtl-backup/bundle.key
~~~

4. Lưu biến qua hệ quản lý bí mật của máy chủ. Không in giá trị vào log, Git hay tài liệu bàn giao.

| Biến | Nội dung |
|---|---|
| MTL_BACKUP_DIR | Đường dẫn kho trên host. Tách khỏi BACKUP_DIR của script hiện có |
| BACKUP_KEY_FILE | Đường dẫn file khóa nhị phân ở trên, mount chỉ đọc ở /run/secrets/bundle |
| BACKUP_SECRET | Bí mật ngẫu nhiên tối thiểu 32 ký tự, dùng riêng cho X-Backup. API nhận Backup__Secret và Backup__Url từ overlay |
| BACKUP_PGUSER, BACKUP_PGPASSWORD | Tài khoản riêng có CONNECT, USAGE và quyền đọc toàn bộ bảng, sequence và đối tượng cần dump. Cấp cả cho bảng mới theo owner. Kiểm tra RLS và pg_dump đầy đủ trên staging |
| POSTGRES_DB | Tên DB từ compose hiện tại |
| BACKUP_APP_VERSION | SHA hoặc mã phát hành của API đang chạy, cập nhật cùng mỗi bản |
| BACKUP_OPERATOR_ID | Nếu DB có nhiều công ty, bắt buộc chỉ định đúng GUID quản trị hệ thống được nhận dữ liệu tất cả công ty. Nếu chỉ một công ty, dùng Administrator có settings.manage |
| DUMP_TIMEOUT, JOB_TIMEOUT, RESERVE_BYTES | Tùy chọn trong môi trường worker, mặc định 1.500 giây, 2.100 giây, 268435456 byte |

5. Chỉ khi đã phê duyệt, thiết lập IMAGE_TAG trỏ đến bản đã kiểm thử. Kiểm tra cấu hình bằng docker compose -f compose.prod.yml -f compose.backup.yml config --quiet. Build worker với cùng hai file và lệnh build backup. Cập nhật api, web và backup cùng đợt theo quy trình của cửa hàng. Giữ overlay qua các lần cập nhật. Giữ nguyên luồng sao lưu trước cập nhật, rollback, Drive và Financial Core.
6. Trong **Cấu hình → Sao lưu dữ liệu**, kiểm tra nơi lưu, dung lượng, chạy thủ công, tải và thử phục hồi ở máy riêng. Sau đó bật lịch, chọn hằng ngày 02:00 giờ Việt Nam hoặc thứ hai hằng tuần, giữ 14 bản tự động, nhập lại mật khẩu rồi lưu. Có thể chọn UTC. Trình duyệt có thể đóng. Theo dõi thời gian thành công và dung lượng. Lịch chỉ tạo bản trên máy chủ. Sao chép thêm file .mtlb sang kho ngoài máy chủ, kiểm tra độc lập và giữ khóa ở nơi khác.

## Kiểm soát và lỗi

- GET /api/backups yêu cầu Administrator và settings.manage. POST /api/backups/run, /schedule và /{id}/authorize-download kiểm tra lại mật khẩu đăng nhập của chính tài khoản quản trị. POST /api/backups/{id}/download nhận mã dùng một lần qua biểu mẫu có CSRF. Mã có hiệu lực 90 giây trên một tiến trình API, gắn với tài khoản, công ty, phiên, dấu bảo mật và tệp. Nếu API khởi động lại hoặc mã đã dùng, cần xác nhận lại. Hộp thoại đóng khi trình duyệt bắt đầu tải. Kiểm tra tiến độ trong trình duyệt và đối chiếu SHA-256 khi hoàn tất. Tải file chỉ qua UUID do máy chủ cấp, no-store và Content-Disposition attachment. API truyền luồng, worker đối chiếu SHA-256 trước khi gửi. Cho phép thời gian kiểm tra file lớn ở reverse proxy. Không bật Cache Assets cho API. Giới hạn API tới worker bằng mạng nội bộ, không đưa bí mật vào URL.
- SQLite chỉ cho một tác vụ hoạt động, kiểm soát thêm bằng khóa hệ điều hành trên volume. Bấm lặp trong lúc xử lý hoặc 15 giây đầu của bản vừa xong sẽ dùng lại tác vụ. Khi lỡ nhiều kỳ chỉ chạy bù một lần, khi restart đưa job gián đoạn về hàng đợi. Chỉ dọn bản Auto cũ sau Auto mới thành công. Bản thủ công và trước cập nhật theo chính sách riêng. Danh sách các .dump cũ chỉ hiện thông tin, chưa được kiểm chứng và không mở đường dẫn tải tệp thô. Audit tại bảng audit ghi thời gian Unix, thao tác, định danh và mã job. Sao lưu cả history.sqlite bằng cơ chế backup SQLite riêng nếu cần giữ lịch sử khi mất máy.
- KEY hoặc BACKUP_CONFIG cần kiểm tra quyền đọc và độ dài khóa. SNAPSHOT, DUMP kiểm tra quyền PostgreSQL, phiên bản client, schema và mạng. PHOTOS kiểm tra mount, quyền, cấu trúc tên, liên kết máy và ảnh đã thấy trước đó. Đối chiếu tệp ngoài DB trước khi xử lý, không tự xóa tệp lạ. SPACE kiểm tra dung lượng. TIMEOUT kiểm tra thời gian và giới hạn. VERIFY hoặc CHECKSUM cần cách ly tệp và thử bản tốt khác. Theo dõi trạng thái trong mục sao lưu và log container. Phân biệt đã kiểm tra tệp với đã chạy phục hồi.
- Ảnh sửa chữa là file .bin mã hóa theo công ty, phiếu, máy và ô ảnh. Snapshot danh sách file được đối chiếu với RepairOrders và danh mục ảnh đã sao lưu, kiểm tra thay đổi trong lúc đóng gói. Hệ thống cũ không có bảng kê từng ô. Một ảnh đã mất trước lần kiểm kê đầu tiên không thể suy ra chỉ từ dữ liệu máy. Nên kiểm kê lần đầu ngoài giờ ghi phiếu. Ảnh CCCD và dữ liệu căn cước nằm trong PostgreSQL, cần khóa tương ứng để đọc lại.
- Khóa Data Protection của ứng dụng ở /keys, khóa CCCD liên quan, voice-secrets ở /app/voice-secrets, biến bí mật vận hành, khóa chính của gói và các khóa bảo vệ key ring phải lưu và thử riêng. Gói không kèm tệp .env hay khóa rời. Không hủy khóa cũ khi còn giữ gói mã hóa bằng khóa đó.

## Phục hồi trên máy biệt lập

1. Chọn đúng .mtlb và SHA-256 từ lịch sử, đối chiếu với bản ghi độc lập. Dùng máy cách ly, volume tạm mã hóa với quyền riêng, PostgreSQL 18 trống và python 3.11+ có cryptography. Không cấu hình Woo, Zalo, email, in từ xa, webhook, lịch nền hoặc thông tin kết nối cửa hàng. Chặn mạng ra ngoài. Không khởi động API trước khi xác nhận cách ly.
2. Khôi phục đúng khóa gói từ nơi giữ riêng, kiểm tra file đủ 32 byte. Đặt BACKUP_KEY_FILE trỏ tới khóa, chỉ tài khoản khôi phục được đọc. Dùng script đi kèm với đúng phiên bản. Đường dẫn đích phải chưa tồn tại. Script xác minh checksum, AES-256-GCM, manifest, từng kích thước, SHA-256 và đường dẫn trước khi giải nén.

~~~sh
umask 077
export BACKUP_KEY_FILE=/secure/restore/bundle.key
python3 tools/backup/package.py /secure/restore/MTL_SNAPSHOT.mtlb "$EXPECTED_SHA256" /secure/restore/unpacked
pg_restore --list /secure/restore/unpacked/database.dump
createdb -h 127.0.0.1 -p 55490 mtl_isolated_restore_test
pg_restore --exit-on-error --no-owner --no-privileges -h 127.0.0.1 -p 55490 -d mtl_isolated_restore_test /secure/restore/unpacked/database.dump
psql -X -v ON_ERROR_STOP=1 -h 127.0.0.1 -p 55490 -d mtl_isolated_restore_test -f tests/excel/compare.sql
~~~

3. Kiểm tra manifest.json, schema, số lượng từng loại chứng từ, số máy, số sản phẩm, tổng tiền và phân bổ thu chi theo mốc tương ứng. Đặt repair-photos theo cấu trúc cũ, phục hồi key ring Data Protection với application name MTL.V2 và các khóa phụ thuộc. Thử đọc ảnh mẫu, kiểm tra CCCD nếu có dữ liệu thử. Cất biên bản kiểm thử ngoài máy chủ. Không dùng --clean hoặc trỏ các lệnh vào DB đang vận hành.
4. Rollback phần mềm bằng cách tắt lịch, chờ job kết thúc, dừng worker, triển khai lại API và Web bằng tag đã duyệt trước đó, bỏ overlay sao lưu. Giữ nguyên kho, khóa và dữ liệu. Không cần hạ schema nghiệp vụ. Không tự phục hồi database để rollback giao diện.

## Thư viện và kiểm thử

XLSX dùng System.IO.Compression, XML và các thư viện chuẩn .NET 10 theo giấy phép MIT. Worker dùng PostgreSQL 18, Python 3.11, SQLite, psycopg 3 (LGPL-3), cryptography (Apache theo gói Debian) và tzdata. openpyxl chỉ dùng kiểm thử. Không thêm package vào frontend hay đổi phiên bản cơ sở dữ liệu.

Dùng cụm test mới theo tests/quotes/run.ps1, môi trường thử quotes_web_test cổng 55832, API 55833, mật khẩu ngẫu nhiên và profile giả. Chỉ chạy trên cụm dùng một lần. Chạy tests/quotes/three-forms.cjs trước fixture.sql và tách thư mục ảnh test khỏi dữ liệu cũ. Các script Playwright trong tests/excel dùng QUOTE_TEST_OUTPUT, QUOTE_PSQL và CHROMIUM. Chạy check.cjs files, backup.cjs schedule, đợi kỳ tự động, backup.cjs download, thử phục hồi, sau đó security.cjs files, audit.py, ui.cjs after, flows.cjs flows và pwa.cjs. Các file ảnh đối chiếu trước dùng bản Web ban đầu trong artifacts/excel/before-dist. Dùng python tests/excel/faults.py cho kiểm thử lỗi với psycopg và cryptography. Test backup dùng API trỏ tới worker riêng của cụm test. Không dùng cấu hình đang vận hành.

## Tự động chuyển bản đã kiểm tra lên Google Drive

- Chạy worker bằng cả hai file Compose, đặt BACKUP_DRIVE_UPLOAD=1 trong .env. Tại Cấu hình chọn lịch hằng ngày, 02:00, Asia/Ho_Chi_Minh. Lịch chạy theo giờ của worker. Cron trên host kiểm tra hàng đợi mỗi phút sau khi có gói hợp lệ, dùng cùng khóa chống chạy trùng với mtl-intake-drive. OAuth của rclone chỉ có trên host. Nếu chưa có token, chạy scripts/Connect-IntakeDrive.ps1 trên Windows và xác nhận tài khoản của cửa hàng. Xem docs/INTAKE_GOOGLE_DRIVE.md cho kho lưu kiểu cũ.
- Máy chủ phải có ~/.local/bin/rclone, Google Drive remote mtlintake, python3-cryptography, Docker Compose và bộ khóa phục hồi đã xác minh. Đối chiếu dấu vân tay khóa công khai với bản lưu ngoại tuyến. Bọc khóa 32 byte bằng khóa công khai tại lúc cấp khóa. Chỉ tạo một lần cho mỗi khóa và giữ đúng cặp tệp. Đừng đổi khóa nếu chưa cất bản phục hồi cho các gói cũ.

~~~bash
umask 077
cd ~/.config/mtl-v2
sha256sum --check --status intake-recovery.sha256
test ! -e bundle.key.oaep && openssl pkeyutl -encrypt -pubin -inkey intake-recovery.pub.pem -pkeyopt rsa_padding_mode:oaep -pkeyopt rsa_oaep_md:sha256 -in "$BACKUP_KEY_FILE" -out bundle.key.oaep
sha256sum bundle.key.oaep > bundle-key.sha256
~~~

Trong crontab của người triển khai, từ đường dẫn phù hợp với máy chủ, đặt một dòng như sau.

~~~
* * * * * /bin/bash "$HOME/MTL-V2/MTL.V2/scripts/backup-bundles-drive.sh" >> "$HOME/MTL-V2/MTL.V2/backups/intake/bundles-drive.log" 2>&1
~~~

Chỉ chuyển gói tự động hoặc gói kiểm tra được quản trị máy chủ chọn rõ ràng bằng lệnh docker compose -f compose.prod.yml -f compose.backup.yml exec -T backup python3 -B drive.py request ID. Gói đang chờ sẽ được thử lại trong khi còn lưu ở máy chủ. Khi gặp sự cố kéo dài, chủ động tăng số lượng bản giữ lại và theo dõi dung lượng. Sau xác minh đọc lại SHA-256 của từng tệp, trong lịch sử xuất hiện dòng Google Drive. Đích là thư mục MTL.V2 - Sao luu tu dong/Bundles/ID. Số lượng lưu trong cấu hình chỉ áp dụng cho các bản tự động cục bộ. Theo dõi hạn mức Drive riêng, script không xóa các bản trên Drive.

Để phục hồi ngoại tuyến, tải cả thư mục ID và chạy sha256sum -c SHA256SUMS. Với khóa riêng của cửa hàng tại máy biệt lập, giải bọc bundle.key.oaep theo hướng dẫn RSA-OAEP SHA-256 trong docs/INTAKE_GOOGLE_DRIVE.md, đổi đầu vào thành bundle.key.oaep và trỏ BACKUP_KEY_FILE tới đầu ra nhị phân dài 32 byte. Giải gói data.mtlb theo mục phục hồi. Giữ nguyên tên tệp .jwe theo SHA-256 để đối chiếu khi giải mã bằng scripts/Restore-Keyring.ps1 trong thư mục biệt lập theo hướng dẫn của công cụ. Bảo quản voice secrets và tệp cấu hình riêng, không tải những tệp đó lên Drive cùng gói này. Để dừng chuyển gói, chỉ gỡ dòng cron backup-bundles-drive.sh, giữ nguyên kho và khóa.


## Báo giá

- Danh sách và Excel chỉ lấy phiên bản hiện tại của mỗi báo giá. Bộ lọc ngày lập bao gồm hai đầu mốc. Hạn lọc đến hết ngày được chọn. Trạng thái hết hạn tính theo giờ nghiệp vụ như khi xem chi tiết.
- Thẻ thống kê và số trên tab áp dụng các điều kiện ngoài trạng thái. Dòng tổng cuối bảng áp dụng cả trạng thái và tính trên mọi trang. Giá trị còn hiệu lực gồm nháp, phát hành, đã gửi và đã chốt còn hạn. Chỉ số này không phải doanh thu.
- File tổng hợp dùng trường tên khách hàng hoặc công ty trên phiếu, kèm người liên hệ nếu có. Tổng giảm gồm giảm từng dòng, giảm trên phiếu và ưu đãi. Chi tiết ghi riêng giảm từng dòng. Cần quyền đọc khách hàng để xuất số điện thoại và quyền đọc bán hàng để xuất mã hóa đơn.
- Trên cụm thử biệt lập như trên, chạy `node tests/excel/quotes.cjs` rồi `python tests/excel/verify_quotes.py` với openpyxl. Bài thử tạo 27 báo giá mẫu và kiểm tra cả ba phạm vi xuất. Không chạy trên dữ liệu thật.
