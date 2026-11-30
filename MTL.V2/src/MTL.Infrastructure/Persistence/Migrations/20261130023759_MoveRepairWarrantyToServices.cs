using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MTL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MoveRepairWarrantyToServices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "WarrantyPeriod",
                table: "RepairOrderServiceTypes",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "3 tháng");

            migrationBuilder.Sql(
                """
                UPDATE "RepairOrderServiceTypes" AS service
                SET "WarrantyPeriod" = repair."WarrantyPeriod"
                FROM "RepairOrders" AS repair
                WHERE service."RepairOrderId" = repair."Id"
                  AND NULLIF(BTRIM(repair."WarrantyPeriod"), '') IS NOT NULL;
                """);

            migrationBuilder.Sql(
                """
                UPDATE "SalesInvoiceLines"
                SET "WarrantyPeriod" = 'Theo từng dịch vụ'
                WHERE "Sku" = 'DICH-VU-SUA-CHUA'
                  AND "WarrantyPeriod" = 'Theo phiếu sửa chữa';
                """);

            migrationBuilder.DropColumn(
                name: "WarrantyPeriod",
                table: "RepairOrders");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "WarrantyPeriod",
                table: "RepairOrders",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "3 tháng");

            migrationBuilder.Sql(
                """
                UPDATE "RepairOrders" AS repair
                SET "WarrantyPeriod" = COALESCE((
                    SELECT service."WarrantyPeriod"
                    FROM "RepairOrderServiceTypes" AS service
                    WHERE service."RepairOrderId" = repair."Id"
                      AND service."IsDeleted" = FALSE
                    ORDER BY service."CreatedAtUtc"
                    LIMIT 1
                ), '3 tháng');
                """);

            migrationBuilder.Sql(
                """
                UPDATE "SalesInvoiceLines"
                SET "WarrantyPeriod" = 'Theo phiếu sửa chữa'
                WHERE "Sku" = 'DICH-VU-SUA-CHUA'
                  AND "WarrantyPeriod" = 'Theo từng dịch vụ';
                """);

            migrationBuilder.DropColumn(
                name: "WarrantyPeriod",
                table: "RepairOrderServiceTypes");
        }
    }
}
