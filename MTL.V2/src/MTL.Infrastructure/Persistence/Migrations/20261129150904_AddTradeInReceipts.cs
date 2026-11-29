using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MTL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTradeInReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TradeInReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReceivedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    TotalAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CitizenIdFrontImageDataUrl = table.Column<string>(type: "text", nullable: true),
                    CitizenIdBackImageDataUrl = table.Column<string>(type: "text", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TradeInReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TradeInReceipts_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TradeInReceiptLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TradeInReceiptId = table.Column<Guid>(type: "uuid", nullable: false),
                    Category = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ProductName = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    UnitName = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    UnitPrice = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    LineTotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TradeInReceiptLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TradeInReceiptLines_TradeInReceipts_TradeInReceiptId",
                        column: x => x.TradeInReceiptId,
                        principalTable: "TradeInReceipts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TradeInReceiptLines_CompanyId_TradeInReceiptId",
                table: "TradeInReceiptLines",
                columns: new[] { "CompanyId", "TradeInReceiptId" });

            migrationBuilder.CreateIndex(
                name: "IX_TradeInReceiptLines_TradeInReceiptId",
                table: "TradeInReceiptLines",
                column: "TradeInReceiptId");

            migrationBuilder.CreateIndex(
                name: "IX_TradeInReceipts_CompanyId_Number",
                table: "TradeInReceipts",
                columns: new[] { "CompanyId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TradeInReceipts_CompanyId_ReceivedAtUtc",
                table: "TradeInReceipts",
                columns: new[] { "CompanyId", "ReceivedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TradeInReceipts_CompanyId_UpdatedAtUtc",
                table: "TradeInReceipts",
                columns: new[] { "CompanyId", "UpdatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TradeInReceipts_CustomerId",
                table: "TradeInReceipts",
                column: "CustomerId");

            migrationBuilder.Sql(
                """
                INSERT INTO "AspNetRoleClaims" ("RoleId", "ClaimType", "ClaimValue")
                SELECT role."Id", 'permission', permission."Value"
                FROM "AspNetRoles" AS role
                CROSS JOIN (VALUES ('tradeins.read'), ('tradeins.manage')) AS permission("Value")
                WHERE role."NormalizedName" IN ('ADMINISTRATOR', 'MANAGER', 'SALES')
                  AND NOT EXISTS (
                      SELECT 1
                      FROM "AspNetRoleClaims" AS claim
                      WHERE claim."RoleId" = role."Id"
                        AND claim."ClaimType" = 'permission'
                        AND claim."ClaimValue" = permission."Value"
                  );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DELETE FROM "AspNetRoleClaims" AS claim
                USING "AspNetRoles" AS role
                WHERE claim."RoleId" = role."Id"
                  AND role."NormalizedName" IN ('ADMINISTRATOR', 'MANAGER', 'SALES')
                  AND claim."ClaimType" = 'permission'
                  AND claim."ClaimValue" IN ('tradeins.read', 'tradeins.manage');
                """);

            migrationBuilder.DropTable(
                name: "TradeInReceiptLines");

            migrationBuilder.DropTable(
                name: "TradeInReceipts");
        }
    }
}
