using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MTL.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261212153000_CustomerLookupIndexes")]
public sealed class CustomerLookupIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex("IX_SalesInvoices_CompanyId_CustomerId", "SalesInvoices",
            new[] { "CompanyId", "CustomerId" }, filter: "\"IsDeleted\" = false");
        migrationBuilder.CreateIndex("IX_Customers_CompanyId_Phone", "Customers",
            new[] { "CompanyId", "Phone" }, filter: "\"IsDeleted\" = false");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_SalesInvoices_CompanyId_CustomerId", "SalesInvoices");
        migrationBuilder.DropIndex("IX_Customers_CompanyId_Phone", "Customers");
    }
}
