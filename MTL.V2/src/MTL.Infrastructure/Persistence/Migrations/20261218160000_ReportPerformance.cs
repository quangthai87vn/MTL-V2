using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MTL.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261218160000_ReportPerformance")]
public sealed class ReportPerformance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "ProductSerials" ADD CONSTRAINT "AK_ProductSerials_CompanyId_Id" UNIQUE ("CompanyId","Id");
        ALTER TABLE "TradeInReceiptLines" ADD CONSTRAINT "AK_TradeInReceiptLines_CompanyId_Id" UNIQUE ("CompanyId","Id");
        ALTER TABLE "AspNetUsers" ADD CONSTRAINT "AK_AspNetUsers_CompanyId_Id" UNIQUE ("CompanyId","Id");
        ALTER TABLE "RepairOrders" ADD COLUMN "AssignedTechnicianId" uuid,
            ADD CONSTRAINT "FK_Repair_Assigned" FOREIGN KEY ("CompanyId","AssignedTechnicianId")
                REFERENCES "AspNetUsers" ("CompanyId","Id") ON DELETE RESTRICT;
        CREATE INDEX "IX_Repair_Assigned" ON "RepairOrders" ("CompanyId","AssignedTechnicianId");
        CREATE TABLE "TradeInUnitLinks" (
            "Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL, "TradeInReceiptLineId" uuid NOT NULL,
            "ProductSerialId" uuid NOT NULL, "RefurbishmentCost" numeric(18,2) CONSTRAINT "CK_TradeUnit_Cost" CHECK ("RefurbishmentCost" >= 0),
            "Revision" uuid NOT NULL, "CreatedAtUtc" timestamptz NOT NULL, "UpdatedAtUtc" timestamptz NOT NULL,
            "CreatedByUserId" uuid, "UpdatedByUserId" uuid, "IsDeleted" boolean NOT NULL, "DeletedAtUtc" timestamptz,
            CONSTRAINT "FK_TradeUnit_Line" FOREIGN KEY ("CompanyId","TradeInReceiptLineId") REFERENCES "TradeInReceiptLines" ("CompanyId","Id") ON DELETE RESTRICT,
            CONSTRAINT "FK_TradeUnit_Serial" FOREIGN KEY ("CompanyId","ProductSerialId") REFERENCES "ProductSerials" ("CompanyId","Id") ON DELETE RESTRICT
        );
        CREATE UNIQUE INDEX "IX_TradeUnit_Serial" ON "TradeInUnitLinks" ("CompanyId","ProductSerialId") WHERE NOT "IsDeleted";
        CREATE INDEX "IX_TradeUnit_Line" ON "TradeInUnitLinks" ("CompanyId","TradeInReceiptLineId");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE "TradeInUnitLinks";
        ALTER TABLE "RepairOrders" DROP COLUMN "AssignedTechnicianId";
        ALTER TABLE "AspNetUsers" DROP CONSTRAINT "AK_AspNetUsers_CompanyId_Id";
        ALTER TABLE "TradeInReceiptLines" DROP CONSTRAINT "AK_TradeInReceiptLines_CompanyId_Id";
        ALTER TABLE "ProductSerials" DROP CONSTRAINT "AK_ProductSerials_CompanyId_Id";
        """);
}
