# MTL.V2 System Recovery

## 1. Mục tiêu và giới hạn

Trung tâm khôi phục cho phép `Administrator` chuyển **API và Web** về một release GitHub đã xác minh. Chức năng này không được phép:

- restore PostgreSQL;
- hạ hoặc xóa migration;
- xóa volume;
- sửa số dư, payment, ledger hoặc dữ liệu nghiệp vụ;
- chọn tag tùy ý từ giao diện.

Database backup được tạo trước khi đổi image. Restore database là quy trình thủ công, tách biệt, chỉ thực hiện sau khi quản trị viên duyệt một kế hoạch phục hồi dữ liệu cụ thể.

## 2. Release an toàn hiện tại

| Thuộc tính | Giá trị |
| --- | --- |
| Commit | `ad193706b1985b8264402f38ca53e3fc1a17bd5a` |
| Commit title | `feat: add CRM customer filters` |
| GitHub branch | `main` |
| CI | `Source validation` run `46389580100`, kết quả `success` |
| API image | `ghcr.io/quangthai87vn/mtl-v2-api:sha-ad193706b1985b8264402f38ca53e3fc1a17bd5a` |
| API manifest digest | `sha256:433f0ccf60770eb229eb91ef3cc1e45572c8dc410733cab2de4c7327cf31b258` |
| API runtime digest (linux/amd64) | `sha256:d639a484fbbaa8052d1051052485fe7f78c71559753440a95a7fe0366bcf9e12` |
| Web image | `ghcr.io/quangthai87vn/mtl-v2-web:sha-ad193706b1985b8264402f38ca53e3fc1a17bd5a` |
| Web manifest digest | `sha256:57c1046ea29e23dc6a41ab095b4b91b422892029a982f43fecc40f1ba900c46c` |
| Web runtime digest (linux/amd64) | `sha256:2e248bee1921f1c0fc20c7e9ced639971a123003f90640c2d5a00fb865c2f073` |
| Migration cao nhất đã smoke-test | `20261202051944_AddFinancialCoreFoundation` |

GitHub hiện không có release tag bất biến riêng. Vì vậy manifest khôi phục dùng đồng thời commit SHA, image tag SHA và registry manifest digest. Recovery Agent từ chối image nếu digest sau khi pull không đúng manifest.

Ngày 03/12/2026, hai image trên đã được khởi động thử thành công với database rehearsal có additive Financial Core schema; API báo database ready và Web trả HTTP 200.

Manifest máy đọc nằm tại `deploy/releases/safe-2026-11-30-ad193706.json`.

## 3. Quy tắc tương thích bắt buộc

Release `ad193706` chỉ là đường quay lui hợp lệ khi:

1. migration hiện tại không mới hơn mốc đã smoke-test;
2. chưa có giao dịch do Financial Core writer tạo;
3. dữ liệu canonical chỉ gồm backfill P03 đã xác minh;
4. PostgreSQL đang chạy và có thể tạo custom-format dump;
5. API và Web hiện tại đang chạy để agent tạo local fallback image chính xác.

Agent chặn release cũ nếu phát hiện bản ghi writer qua `IdempotencyRequests`, payment không mang correlation `P03:*`, transfer, revenue event, refund, credit note, write-off, document offset, finance receivable hoặc finance disbursement.

Sau khi `FinancialCore:WriteMode=FinancialCore` đã nhận giao dịch thật, phải tạo một **release an toàn mới có khả năng đọc và bảo toàn Financial Core**. Không được gỡ chốt để ép chạy `ad193706`.

## 4. Kiến trúc

```text
Administrator UI
      │ cookie + CSRF + Administrator role
      ▼
MTL.Api /api/system-recovery
      │ shared secret, Docker network nội bộ
      ▼
MTL.RecoveryAgent ── read-only preflight ── PostgreSQL container
      │
      ├── pg_dump -> backups/postgres
      ├── pull API/Web SHA images
      ├── verify GHCR digests
      ├── switch API/Web only
      └── health failure -> exact local pre-switch image aliases
```

Recovery Agent có Docker socket vì phải thay container. Bề mặt tấn công được thu hẹp bằng các điều kiện:

- không publish port ra host;
- API gọi bằng shared secret;
- release phải tồn tại trong thư mục manifest read-only;
- tag phải có dạng `sha-<40 hex>`;
- script không nhận tên service hoặc câu lệnh tùy ý;
- chỉ chạy `docker compose up ... api web`, không chạy trên `postgres` hoặc volume;
- trạng thái và lịch sử gần nhất lưu tại `recovery-state/`, yêu cầu được ghi vào `AuditLogs`.

## 5. Cài đặt an toàn trên production

Chưa bật thao tác thật ngay khi triển khai.

1. Sinh secret dài, ngẫu nhiên và thêm vào `.env`:

   ```dotenv
   MTL_RECOVERY_AGENT_KEY=<ít nhất 32 byte ngẫu nhiên>
   MTL_RECOVERY_EXECUTION_ENABLED=false
   ```

2. Deploy bằng commit SHA bất biến:

   ```sh
   ./scripts/deploy-prod.sh sha-<commit-40-ký-tự>
   ```

3. Đăng nhập bằng `Administrator`, mở `Cấu hình > Khôi phục an toàn` và xác minh:

   - agent healthy;
   - migration được đọc đúng;
   - số bản ghi Financial Core writer bằng 0;
   - release/digest trùng bảng ở mục 2;
   - nút quay lui đang bị khóa vì execution chưa bật.

4. Chạy backup thủ công và kiểm tra file dump có kích thước hợp lý:

   ```sh
   ./scripts/backup-postgres.sh
   ls -lh backups/postgres/
   ```

5. Chỉ sau checklist trên, đổi `MTL_RECOVERY_EXECUTION_ENABLED=true` và restart riêng agent:

   ```sh
   docker compose --env-file .env -f compose.prod.yml up -d --no-deps recovery-agent
   ```

Không cần restart PostgreSQL để bật agent.

## 6. Luồng thao tác UI

1. Mở `Cấu hình > Khôi phục an toàn`.
2. Đọc toàn bộ preflight; nút chỉ sáng khi không có blocker.
3. Bấm `Quay về bản an toàn`.
4. Nhập lý do tối thiểu 20 ký tự.
5. Nhập chính xác chuỗi xác nhận hiển thị.
6. Agent tạo backup, ghim image hiện tại thành fallback cục bộ, pull image mục tiêu, kiểm digest, thay API/Web và chờ health.
7. Nếu health thất bại, agent tự chạy lại hai image đã ghim trước thao tác.

Khi quay về release cũ thành công, trang Recovery Center có thể không còn trong UI cũ. Muốn triển khai tiến lại, dùng `deploy-prod.sh` với release SHA mới đã duyệt.

## 7. Checklist trước additive migration/backfill production

- [ ] Recovery Agent đã deploy ở chế độ khóa và hiển thị healthy.
- [ ] Release `ad193706` hiển thị đúng commit, image và digest.
- [ ] Preflight tương thích, canonical writer count bằng 0.
- [ ] Backup mới đã được tạo và thử restore trên bản sao cô lập.
- [ ] `recovery-state/` và `backups/postgres/` còn đủ dung lượng.
- [ ] Có cửa sổ bảo trì và người chịu trách nhiệm quyết định rollback.
- [ ] Chưa bật Financial Core writer.
- [ ] Chỉ sau đó mới cấp phê duyệt riêng cho additive migration/backfill production.
