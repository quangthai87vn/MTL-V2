using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MTL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddP1SalesWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CancelledAtUtc",
                table: "SalesInvoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ConcurrencyToken",
                table: "SalesInvoices",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ConfirmedAtUtc",
                table: "SalesInvoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeliveredAtUtc",
                table: "SalesInvoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeliveryDebtReason",
                table: "SalesInvoices",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InventoryPostedAtUtc",
                table: "SalesInvoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReturnedAtUtc",
                table: "SalesInvoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RevenueRecognizedAtUtc",
                table: "SalesInvoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SalesOrderStatus",
                table: "SalesInvoices",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            // Existing sales invoices were created by the legacy flow that posted inventory
            // immediately, so they are classified as delivered without creating any new cash or
            // revenue records. Repair invoices deliberately keep a null sales-order status.
            migrationBuilder.Sql(
                """
                UPDATE "SalesInvoices"
                SET "SalesOrderStatus" = 'Delivered',
                    "ConfirmedAtUtc" = "InvoiceDateUtc",
                    "DeliveredAtUtc" = "InvoiceDateUtc",
                    "InventoryPostedAtUtc" = "InvoiceDateUtc",
                    "ConcurrencyToken" = "Id"
                WHERE "Type" = 'Sale'
                  AND "SalesOrderStatus" IS NULL;

                UPDATE "SalesInvoices"
                SET "ConcurrencyToken" = "Id"
                WHERE "ConcurrencyToken" = '00000000-0000-0000-0000-000000000000';
                """);

            migrationBuilder.CreateTable(
                name: "SalesInventoryReservations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductSerialId = table.Column<Guid>(type: "uuid", nullable: true),
                    Quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ReservedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FulfilledAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReleasedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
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
                    table.PrimaryKey("PK_SalesInventoryReservations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalesInventoryReservations_ProductSerials_ProductSerialId",
                        column: x => x.ProductSerialId,
                        principalTable: "ProductSerials",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesInventoryReservations_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesInventoryReservations_SalesInvoiceLines_SalesInvoiceLi~",
                        column: x => x.SalesInvoiceLineId,
                        principalTable: "SalesInvoiceLines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SalesInventoryReservations_SalesInvoices_SalesInvoiceId",
                        column: x => x.SalesInvoiceId,
                        principalTable: "SalesInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SalesStatusHistories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ToStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ChangedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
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
                    table.PrimaryKey("PK_SalesStatusHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalesStatusHistories_SalesInvoices_SalesInvoiceId",
                        column: x => x.SalesInvoiceId,
                        principalTable: "SalesInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SalesInventoryReservations_CompanyId_ProductId_Status",
                table: "SalesInventoryReservations",
                columns: new[] { "CompanyId", "ProductId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_SalesInventoryReservations_CompanyId_ProductSerialId_Status",
                table: "SalesInventoryReservations",
                columns: new[] { "CompanyId", "ProductSerialId", "Status" },
                unique: true,
                filter: "\"ProductSerialId\" IS NOT NULL AND \"Status\" = 'Active' AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInventoryReservations_CompanyId_SalesInvoiceId_Status",
                table: "SalesInventoryReservations",
                columns: new[] { "CompanyId", "SalesInvoiceId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_SalesInventoryReservations_ProductId",
                table: "SalesInventoryReservations",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInventoryReservations_ProductSerialId",
                table: "SalesInventoryReservations",
                column: "ProductSerialId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInventoryReservations_SalesInvoiceId",
                table: "SalesInventoryReservations",
                column: "SalesInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInventoryReservations_SalesInvoiceLineId",
                table: "SalesInventoryReservations",
                column: "SalesInvoiceLineId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesStatusHistories_CompanyId_SalesInvoiceId_ChangedAtUtc",
                table: "SalesStatusHistories",
                columns: new[] { "CompanyId", "SalesInvoiceId", "ChangedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SalesStatusHistories_SalesInvoiceId",
                table: "SalesStatusHistories",
                column: "SalesInvoiceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SalesInventoryReservations");

            migrationBuilder.DropTable(
                name: "SalesStatusHistories");

            migrationBuilder.DropColumn(
                name: "CancelledAtUtc",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "ConcurrencyToken",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "ConfirmedAtUtc",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "DeliveredAtUtc",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "DeliveryDebtReason",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "InventoryPostedAtUtc",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "ReturnedAtUtc",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "RevenueRecognizedAtUtc",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "SalesOrderStatus",
                table: "SalesInvoices");
        }
    }
}
