using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MTL.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261213090000_ZaloOrderNotifications")]
public sealed class ZaloOrderNotifications : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "ZaloConnections" (
            "CompanyId" uuid PRIMARY KEY REFERENCES "Companies" ("Id") ON DELETE RESTRICT,
            "SettingsCiphertext" text NOT NULL,
            "UpdatedBy" uuid NOT NULL,
            "UpdatedAtUtc" timestamptz NOT NULL
        );
        CREATE TABLE "ZaloOrderNotifications" (
            "CompanyId" uuid NOT NULL,
            "InvoiceId" uuid NOT NULL REFERENCES "SalesInvoices" ("Id") ON DELETE RESTRICT,
            "TrackingId" uuid NOT NULL,
            "RequestedBy" uuid NOT NULL,
            "RequestedAtUtc" timestamptz NOT NULL,
            "TemplateId" text NOT NULL,
            "State" text NOT NULL,
            "MessageId" text,
            "ErrorCode" integer,
            PRIMARY KEY ("CompanyId", "InvoiceId")
        );
        CREATE INDEX "IX_ZaloOrderNotifications_InvoiceId" ON "ZaloOrderNotifications" ("InvoiceId");
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("ZaloOrderNotifications");
        migrationBuilder.DropTable("ZaloConnections");
    }
}
