# Triển khai MTL.V2 trên Debian 12

## Mô hình dữ liệu

PostgreSQL chạy trong container nhưng dữ liệu nằm trong Docker named volume `postgres-data`. Image API/Web có thể thay đổi hoặc bị xóa mà không làm mất dữ liệu trong volume.

Không mở cổng PostgreSQL ra Internet. Chỉ dịch vụ API trong cùng Docker network được truy cập database.

## Chuẩn bị máy chủ

Cho phép user triển khai chạy Docker mà không cần `sudo`:

```bash
sudo usermod -aG docker "$USER"
newgrp docker
docker info >/dev/null && echo "Docker OK"
```

Nhóm `docker` có quyền quản trị máy chủ. Chỉ thêm tài khoản dùng để triển khai, không thêm tài khoản người dùng thông thường.

```bash
sudo mkdir -p /opt/mtl-v2
sudo chown -R "$USER":"$USER" /opt/mtl-v2
git clone git@github.com:quangthai87vn/MTL-V2.git /opt/mtl-v2/source
cd /opt/mtl-v2/source/MTL.V2
cp deploy/production.env.example .env
chmod 600 .env
```

Điền mật khẩu thật vào `.env`. Sau đó tạo **Personal access token (classic)** có quyền `read:packages` và đăng nhập GitHub Container Registry. Không dùng mật khẩu tài khoản GitHub:

```bash
read -rsp "GitHub package token: " GHCR_TOKEN; echo
printf '%s' "$GHCR_TOKEN" | docker login ghcr.io -u quangthai87vn --password-stdin
unset GHCR_TOKEN
```

Thông tin đăng nhập Docker được lưu riêng theo từng user. Vì vậy không đăng nhập bằng `docker login` rồi chạy `sudo ./scripts/deploy-prod.sh`; khi đó lệnh chạy dưới user `root` và không đọc được thông tin đăng nhập của user hiện tại.

Kiểm tra quyền truy cập image trước khi triển khai:

```bash
docker pull ghcr.io/quangthai87vn/mtl-v2-api:main
docker pull ghcr.io/quangthai87vn/mtl-v2-web:main
```

## Triển khai

```bash
cd /opt/mtl-v2/source
git pull --ff-only origin main
cd MTL.V2
chmod +x scripts/*.sh
./scripts/deploy-prod.sh main
```

### Sửa lỗi `unauthorized` khi pull image

Nếu trước đó đã chạy script bằng `sudo`, thực hiện lại bằng đúng user triển khai:

```bash
sudo usermod -aG docker "$USER"
newgrp docker

docker logout ghcr.io || true
read -rsp "GitHub package token: " GHCR_TOKEN; echo
printf '%s' "$GHCR_TOKEN" | docker login ghcr.io -u quangthai87vn --password-stdin
unset GHCR_TOKEN

docker pull ghcr.io/quangthai87vn/mtl-v2-api:main
docker pull ghcr.io/quangthai87vn/mtl-v2-web:main
./scripts/deploy-prod.sh main
```

Nếu vẫn báo `unauthorized`, kiểm tra token là loại classic, có quyền `read:packages`, chưa hết hạn và thuộc tài khoản có quyền truy cập repository/package.

### Sửa lỗi API `unhealthy`

Xem lỗi khởi động API:

```bash
docker compose --env-file .env -f compose.prod.yml ps
docker compose --env-file .env -f compose.prod.yml logs --tail=200 api
```

Lần chạy đầu tiên, nguyên nhân thường gặp là `.env` còn giá trị `CHANGE_ME_` hoặc mật khẩu quản trị không đạt chính sách. `MTL_ADMIN_PASSWORD` phải dài ít nhất 12 ký tự và có chữ hoa, chữ thường, chữ số, ký tự đặc biệt. Sau khi sửa `.env`, chạy lại:

```bash
./scripts/deploy-prod.sh main
```

Không xóa volume PostgreSQL chỉ vì API `unhealthy`. Việc khởi động lại sau khi sửa cấu hình sẽ tiếp tục migration và seed còn thiếu.

## Đăng nhập lần đầu trên localhost

Khi chưa cấu hình domain HTTPS, đặt trong `.env`:

```dotenv
MTL_REQUIRE_HTTPS=false
```

Mặc định web production chỉ bind vào `127.0.0.1`, nên chế độ này chỉ cho phép bootstrap qua trình duyệt ngay trên máy chủ. Sau khi pull image mới, chạy:

```bash
./scripts/deploy-prod.sh main
```

Truy cập `http://localhost:8080`. Tài khoản ban đầu là `MTL_ADMIN_EMAIL` và `MTL_ADMIN_PASSWORD` đã được dùng ở lần API khởi tạo database thành công đầu tiên.

Docker image chỉ chứa mã chương trình, không chứa PostgreSQL local. Muốn giữ dữ liệu máy phát triển phải tạo `pg_dump` ở máy local và khôi phục vào PostgreSQL máy chủ theo quy trình backup/restore riêng.

Để triển khai đúng một commit đã được build:

```bash
./scripts/deploy-prod.sh sha-COMMIT_SHA
```

## Khởi tạo máy chủ bằng toàn bộ dữ liệu local

Quy trình này chỉ dùng khi khởi tạo hoặc chủ động reset máy chủ. Nó thay thế toàn bộ database trên server, bao gồm hóa đơn, khách hàng, sản phẩm, nhân viên, mật khẩu và cấu hình nghiệp vụ. Sau khi hệ thống production đã phát sinh dữ liệu thật, không dùng quy trình này để cập nhật code hằng ngày.

Trên Windows, xuất PostgreSQL local cùng bộ khóa Data Protection dùng để giải mã cấu hình WooCommerce:

```powershell
cd "E:\PROJECT MTL\MTL.V2"
.\scripts\export-local-postgres.ps1
```

Bốn file được tạo trong `backups\transfer`: dump, checksum của dump, gói khóa `*.data-protection-keys.tar.gz` và checksum của gói khóa. Tất cả đều là dữ liệu nhạy cảm và đã được Git bỏ qua; tuyệt đối không commit lên GitHub.

Chuyển dump, gói khóa và hai checksum lên máy chủ:

```powershell
ssh mtl@192.168.1.112 "mkdir -p /opt/mtl-v2/incoming"
scp ".\backups\transfer\mtl-v2-local-YYYYMMDD-HHMMSS.dump*" `
  "mtl@192.168.1.112:/opt/mtl-v2/incoming/"
scp ".\backups\transfer\mtl-v2-local-YYYYMMDD-HHMMSS.data-protection-keys.tar.gz*" `
  "mtl@192.168.1.112:/opt/mtl-v2/incoming/"
```

Sau khi script đã được commit/push, trên Debian cập nhật source rồi chạy khởi tạo:

```bash
cd /opt/mtl-v2/source
git pull --ff-only origin main
cd MTL.V2
chmod +x scripts/*.sh

./scripts/initialize-prod-from-dump.sh \
  /opt/mtl-v2/incoming/mtl-v2-local-YYYYMMDD-HHMMSS.dump \
  main \
  --keys-file /opt/mtl-v2/incoming/mtl-v2-local-YYYYMMDD-HHMMSS.data-protection-keys.tar.gz \
  --confirm-overwrite
```

Script sẽ kiểm tra SHA-256, pull image, khởi động PostgreSQL, kiểm tra định dạng dump, sao lưu database và bộ khóa server hiện tại, dừng API/Web, khôi phục database trong một transaction, nhập thêm bộ khóa tương ứng rồi mới khởi động ứng dụng. Tài khoản đăng nhập sau khi restore là tài khoản nằm trong database local, không phải tài khoản seed mới trong `.env`.

Nếu database đã được khôi phục trước đó nhưng quên chuyển bộ khóa, chỉ cần nhập khóa mà không đụng tới database:

```bash
./scripts/import-data-protection-keys.sh \
  /opt/mtl-v2/incoming/mtl-v2-local-YYYYMMDD-HHMMSS.data-protection-keys.tar.gz \
  --confirm-import
```

Script giữ nguyên các khóa đang có, sao lưu key ring trước khi nhập và khởi động lại API/Web. Không xóa volume `data-protection-keys` trong quá trình cập nhật code thông thường.

## Sao lưu và khôi phục PostgreSQL

Tạo backup thủ công:

```bash
./scripts/backup-postgres.sh
```

Backup được lưu mặc định tại `backups/postgres` và giữ 14 ngày. Nên sao chép backup sang ổ đĩa hoặc máy chủ khác.

Khôi phục một file backup:

```bash
cat backups/postgres/mtl-v2-YYYYMMDD-HHMMSS.dump | \
  docker compose --env-file .env -f compose.prod.yml exec -T postgres \
  sh -c 'pg_restore --clean --if-exists --no-owner --no-privileges --username="$POSTGRES_USER" --dbname="$POSTGRES_DB"'
```

## Reverse proxy

Mặc định web chỉ lắng nghe tại `127.0.0.1:8080`. Nếu Nginx Proxy Manager nằm trên máy khác trong LAN, không sửa trực tiếp file Compose. Đặt địa chỉ LAN cố định của máy chủ trong `.env`, ví dụ:

```dotenv
MTL_BIND_ADDRESS=192.168.1.112
MTL_HTTP_PORT=8080
```

Chạy lại `./scripts/deploy-prod.sh main`, sau đó cấu hình Proxy Host trong Nginx Proxy Manager:

- Scheme: `http`
- Forward Hostname/IP: `192.168.1.112`
- Forward Port: `8080`

Nên đặt DHCP reservation cho `192.168.1.112` và chỉ cho IP của Nginx Proxy Manager truy cập cổng 8080. Không dùng `0.0.0.0` nếu chỉ cần truy cập qua một card mạng LAN.

Sau khi HTTPS hoạt động và reverse proxy gửi `X-Forwarded-Proto: https`, đổi `.env` thành:

```dotenv
MTL_REQUIRE_HTTPS=true
```

Sau đó chạy lại `./scripts/deploy-prod.sh main` để bắt buộc cookie bảo mật và chuyển hướng HTTPS.

## Lưu ý migration

API tự chạy EF Core migration khi khởi động. Script triển khai tạo backup trước khi thay image. Rollback image không tự rollback schema database; migration có thao tác xóa dữ liệu phải có kế hoạch phục hồi riêng.

## Bản phát hành 07/12/2026

1. Xác minh đúng thư mục Compose bằng nhãn com.docker.compose.project.working_dir. Kiểm tra SHA, thay đổi cục bộ và dung lượng. Sao lưu PostgreSQL định dạng custom và kiểm tra danh mục bằng pg_restore -l.
2. Cập nhật main bằng fast-forward. Dùng image API và Web gắn sha đầy đủ, xác minh digest. Chuyển riêng hai dịch vụ bằng scripts/safe-switch-release.sh. Giữ PostgreSQL, recovery-agent, khóa và cấu hình tài chính hiện tại.
3. Kiểm tra health, SHA thực chạy, /sales, /reports và /marketing. Kiểm tra bảng MarketingEntries, lịch sử migrations và quyền hai vai trò. Khi cần quay lại, dùng đúng cặp image trước đó và giữ dữ liệu Marketing đã tạo.
4. Compose sản xuất chưa nối dịch vụ AI và thư mục máy dựng. Không dùng compose preview trên máy chủ. Quản lý chiến dịch, biên tập thủ công và lập lịch theo quy tắc hoạt động độc lập. Chỉ cấu hình Marketing__Endpoint qua mạng riêng đáng tin cậy và Studio__Directory khi có thư mục dùng chung được bảo vệ. Không công khai cổng 11434. Nhập lịch bằng chức năng Nhập lịch cũ nếu cần, không sao chép database local.
