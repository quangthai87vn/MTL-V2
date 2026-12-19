-- Chỉ đọc. Mở một kết nối riêng tới đúng cơ sở dữ liệu MTL.
-- Thay UUID toàn số 0 bằng CompanyId của cửa hàng cần kiểm tra.
-- Không xuất khóa kết nối, nội dung sản phẩm, thông tin khách hay toàn bộ nhật ký.
BEGIN TRANSACTION READ ONLY;
SET LOCAL statement_timeout = '15s';
SET LOCAL TIME ZONE 'Asia/Ho_Chi_Minh';
SET LOCAL mtl.woo_company = '00000000-0000-0000-0000-000000000000';

-- 1. Lần lấy sản phẩm gần đây. Bản cũ có thể chưa ghi mã truy vết.
SELECT "StartedAtUtc" AS "BatDau", "CompletedAtUtc" AS "KetThuc", "Status",
       "ProcessedCount", "FailedCount",
       coalesce(substring("DetailsJson" from '"ErrorCode"\s*:\s*"(WOO[A-Z0-9_]+)"'),substring("Error" from '\[(WOO[A-Z0-9_]+)\]')) AS "MaLoiDauTien",
       substring("DetailsJson" from '"[tT]raceId"\s*:\s*"([a-zA-Z0-9.-]+)"') AS "TraceId",
       "Id" AS "JobId"
FROM "SyncJobs"
WHERE "CompanyId" = current_setting('mtl.woo_company')::uuid
  AND NOT "IsDeleted" AND "Type" IN ('WooProductsPull','WooCatalogV2')
ORDER BY "StartedAtUtc" DESC NULLS LAST LIMIT 15;

-- 2. Sản phẩm cần xử lý. Một lỗi của cả lần lấy có thể không gắn với sản phẩm nào.
SELECT p."Id", p."Sku", l."WooProductId", p."SyncState", p."UpdatedAtUtc",
       p."WooModifiedAtUtc", l."LastPulledAtUtc", l."LastPushedAtUtc",
       last_error."Code", last_error."TraceId", last_error."OccurredAtUtc"
FROM "Products" AS p
LEFT JOIN "WooProductLinks" AS l
  ON l."ProductId" = p."Id" AND l."CompanyId" = p."CompanyId" AND NOT l."IsDeleted"
LEFT JOIN LATERAL (
  SELECT a."OccurredAtUtc", a."ChangesJson"::jsonb #>> '{Issue,Code}' AS "Code",
         a."ChangesJson"::jsonb ->> 'TraceId' AS "TraceId"
  FROM "AuditLogs" AS a
  WHERE a."CompanyId" = p."CompanyId" AND a."EntityType" = 'Product'
    AND a."EntityId" = p."Id"::text AND a."Action" = 'WooPushFailed'
    AND a."ChangesJson"::jsonb ->> 'Version' = p."ConcurrencyToken"::text
  ORDER BY a."OccurredAtUtc" DESC LIMIT 1
) AS last_error ON true
WHERE p."CompanyId" = current_setting('mtl.woo_company')::uuid
  AND NOT p."IsDeleted" AND p."SyncState" IN ('Failed','PendingPush','Conflict')
ORDER BY p."UpdatedAtUtc" DESC LIMIT 100;

-- 3. Chỉ liệt kê mã bản sao. Người có quyền có thể đối chiếu nội dung tại MTL.
SELECT "Id" AS "BackupId", "EntityId" AS "ProductId", "OccurredAtUtc",
       "ChangesJson"::jsonb ->> 'wooId' AS "WooId",
       "ChangesJson"::jsonb ->> 'traceId' AS "TraceId"
FROM "AuditLogs"
WHERE "CompanyId" = current_setting('mtl.woo_company')::uuid
  AND "EntityType" = 'Product' AND "Action" = 'WooPullBackup'
ORDER BY "OccurredAtUtc" DESC LIMIT 50;
ROLLBACK;
