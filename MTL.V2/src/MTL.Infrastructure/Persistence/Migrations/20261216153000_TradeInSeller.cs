using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MTL.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261216153000_TradeInSeller")]
public sealed class TradeInSeller : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("SellerName", "TradeInReceipts", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>("SellerPhone", "TradeInReceipts", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>("SellerAddress", "TradeInReceipts", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>("SellerCitizenId", "TradeInReceipts", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>("SellerCitizenIdTail", "TradeInReceipts", type: "text", nullable: true);
        migrationBuilder.AddColumn<Guid>("Revision", "TradeInReceipts", type: "uuid", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("SellerName", "TradeInReceipts");
        migrationBuilder.DropColumn("SellerPhone", "TradeInReceipts");
        migrationBuilder.DropColumn("SellerAddress", "TradeInReceipts");
        migrationBuilder.DropColumn("SellerCitizenId", "TradeInReceipts");
        migrationBuilder.DropColumn("SellerCitizenIdTail", "TradeInReceipts");
        migrationBuilder.DropColumn("Revision", "TradeInReceipts");
    }
}
