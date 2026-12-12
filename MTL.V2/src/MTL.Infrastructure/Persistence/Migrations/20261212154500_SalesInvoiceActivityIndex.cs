using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MTL.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261212154500_SalesInvoiceActivityIndex")]
public sealed class SalesInvoiceActivityIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_AuditLogs_SalesInvoiceActivity",
            table: "AuditLogs",
            columns: new[] { "CompanyId", "Action", "EntityId", "OccurredAtUtc", "Id" },
            filter: "\"EntityType\" = 'SalesInvoice'");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_AuditLogs_SalesInvoiceActivity", "AuditLogs");
    }
}
