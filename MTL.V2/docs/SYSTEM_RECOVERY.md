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
| Commit | `c269bea7d967d2c75b29618ca4eb8da6a58b1ce2` |
| Commit title | `ops: add guarded Financial Core cutover configuration` |
| GitHub branch | `main` |
| CI | `Source validation` run `47496616480`, kết quả `success` |
| API image | `ghcr.io/quangthai87vn/mtl-v2-api:sha-c269bea7d967d2c75b29618ca4eb8da6a58b1ce2` |
| API manifest digest | `sha256:d176fbe299d94c67c2359b6985ba9698e9304fb365de45a2a3be584f447f853c` |
| API runtime digest (linux/amd64) | `sha256:82cf2d9dcf68b2db850e8da60477d2739e5c947bc881e555e2b12bb17b9c9df3` |
| Web image | `ghcr.io/quangthai87vn/mtl-v2-web:sha-c269bea7d967d2c75b29618ca4eb8da6a58b1ce2` |
| Web manifest digest | `sha256:bb1648a30e8e330e704bae119eb4a18d3441ce1d5ce8d430cc54dfd34d596158` |
| Web runtime digest (linux/amd64) | `sha256:5ef341c1111ed2e66d1236e1def498915a9840df79b95b381c4c5cd4f0d1e4b0` |
| Migration cao nhất đã smoke-test | `20261202051944_AddFinancialCoreFoundation` |

GitHub hiện không có release tag bất biến riêng. Vì vậy manifest khôi phục dùng đồng thời commit SHA, image tag SHA và registry manifest digest. Recovery Agent từ chối image nếu digest sau khi pull không đúng manifest.

Ngày 05/12/2026, release này đã qua CI, production deployment dưới Legacy mode, final incremental reconciliation và API/Web health checks. Release hỗ trợ đọc/ghi Financial Core và không hạ schema.

Manifest máy đọc nằm tại `deploy/releases/safe-financial-core-2026-12-05-c269bea.json`.

## 3. Quy tắc tương thích bắt buộc

Release `c269bea` là đường quay lui ứng dụng tương thích Financial Core khi:

1. migration hiện tại không mới hơn mốc đã smoke-test;
2. cấu hình `.env` vẫn giữ nguyên writer/read mode đã được phê duyệt;
3. dữ liệu canonical và toàn bộ Posted transaction được giữ nguyên;
4. PostgreSQL đang chạy và có thể tạo custom-format dump;
5. API và Web hiện tại đang chạy để agent tạo local fallback image chính xác.

Agent vẫn đếm các bản ghi writer để hiển thị bằng chứng, nhưng release này không bị chặn bởi canonical writer data vì chính nó hỗ trợ Financial Core. Recovery chỉ đổi API/Web image; database và cấu hình Financial Core không bị hạ hoặc khôi phục.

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
   - số bản ghi Financial Core writer khớp với dữ liệu đã ghi sổ;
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

## 7. Checklist vận hành sau Financial Core cutover

- [x] Recovery Agent chạy ở chế độ khóa và hiển thị healthy.
- [x] Release `c269bea` hiển thị đúng commit, image và digest.
- [x] Preflight tương thích và canonical writer count được hiển thị đúng sau Core write.
- [x] Backup mới đã được tạo trước writer switch; rehearsal restore đã hoàn tất ở P0.3-B.
- [ ] Tiếp tục giám sát dung lượng `recovery-state/` và `backups/postgres/`.
- [ ] Chỉ quay lại một image tương thích Financial Core; không hạ schema hoặc bật lại Legacy writer.
- [ ] Mọi thao tác Recovery thật vẫn cần cửa sổ bảo trì và người chịu trách nhiệm quyết định.
