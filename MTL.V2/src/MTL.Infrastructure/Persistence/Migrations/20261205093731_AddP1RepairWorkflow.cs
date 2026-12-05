using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MTL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddP1RepairWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CompletedAtUtc",
                table: "RepairOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ConcurrencyToken",
                table: "RepairOrders",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CustomerApprovedAtUtc",
                table: "RepairOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeliveredAtUtc",
                table: "RepairOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DiagnosedAtUtc",
                table: "RepairOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "QuotedAtUtc",
                table: "RepairOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReceivedAtUtc",
                table: "RepairOrders",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RepairStartedAtUtc",
                table: "RepairOrders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TechnicianUserId",
                table: "RepairOrders",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "RepairOrders"
                SET "ReceivedAtUtc" = "CreatedAtUtc",
                    "ConcurrencyToken" = "Id",
                    "DiagnosedAtUtc" = CASE
                        WHEN "Status" IN ('Diagnosing', 'Quoted', 'AwaitingCustomerApproval', 'Repairing', 'AwaitingParts', 'RepairCompleted', 'AwaitingPickup', 'Delivered', 'InProgress', 'ReadyForReturn', 'Returned')
                        THEN "UpdatedAtUtc" ELSE NULL END,
                    "QuotedAtUtc" = CASE
                        WHEN "Status" IN ('Quoted', 'AwaitingCustomerApproval', 'Repairing', 'AwaitingParts', 'RepairCompleted', 'AwaitingPickup', 'Delivered', 'InProgress', 'ReadyForReturn', 'Returned')
                        THEN "UpdatedAtUtc" ELSE NULL END,
                    "RepairStartedAtUtc" = CASE
                        WHEN "Status" IN ('Repairing', 'AwaitingParts', 'RepairCompleted', 'AwaitingPickup', 'Delivered', 'InProgress', 'ReadyForReturn', 'Returned')
                        THEN "UpdatedAtUtc" ELSE NULL END,
                    "CompletedAtUtc" = CASE
                        WHEN "Status" IN ('RepairCompleted', 'AwaitingPickup', 'Delivered', 'ReadyForReturn', 'Returned')
                        THEN "UpdatedAtUtc" ELSE NULL END,
                    "DeliveredAtUtc" = CASE
                        WHEN "Status" IN ('Delivered', 'Returned')
                        THEN "UpdatedAtUtc" ELSE NULL END;
                """);

            migrationBuilder.CreateTable(
                name: "RepairStatusHistories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RepairOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    FromStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ToStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ChangedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TechnicianUserId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_RepairStatusHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RepairStatusHistories_RepairOrders_RepairOrderId",
                        column: x => x.RepairOrderId,
                        principalTable: "RepairOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RepairStatusHistories_CompanyId_RepairOrderId_ChangedAtUtc",
                table: "RepairStatusHistories",
                columns: new[] { "CompanyId", "RepairOrderId", "ChangedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RepairStatusHistories_RepairOrderId",
                table: "RepairStatusHistories",
                column: "RepairOrderId");

            migrationBuilder.Sql("""
                INSERT INTO "RepairStatusHistories"
                    ("Id", "RepairOrderId", "FromStatus", "ToStatus", "ChangedAtUtc", "TechnicianUserId", "Reason",
                     "CreatedAtUtc", "UpdatedAtUtc", "CreatedByUserId", "UpdatedByUserId", "IsDeleted", "DeletedAtUtc", "CompanyId")
                SELECT repair."Id", repair."Id", NULL, repair."Status", repair."UpdatedAtUtc", repair."TechnicianUserId",
                       'Khởi tạo lịch sử từ trạng thái dữ liệu hiện có', repair."CreatedAtUtc", repair."UpdatedAtUtc",
                       repair."CreatedByUserId", repair."UpdatedByUserId", false, NULL, repair."CompanyId"
                FROM "RepairOrders" repair
                WHERE repair."IsDeleted" = false;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RepairStatusHistories");

            migrationBuilder.DropColumn(
                name: "CompletedAtUtc",
                table: "RepairOrders");

            migrationBuilder.DropColumn(
                name: "ConcurrencyToken",
                table: "RepairOrders");

            migrationBuilder.DropColumn(
                name: "CustomerApprovedAtUtc",
                table: "RepairOrders");

            migrationBuilder.DropColumn(
                name: "DeliveredAtUtc",
                table: "RepairOrders");

            migrationBuilder.DropColumn(
                name: "DiagnosedAtUtc",
                table: "RepairOrders");

            migrationBuilder.DropColumn(
                name: "QuotedAtUtc",
                table: "RepairOrders");

            migrationBuilder.DropColumn(
                name: "ReceivedAtUtc",
                table: "RepairOrders");

            migrationBuilder.DropColumn(
                name: "RepairStartedAtUtc",
                table: "RepairOrders");

            migrationBuilder.DropColumn(
                name: "TechnicianUserId",
                table: "RepairOrders");
        }
    }
}
