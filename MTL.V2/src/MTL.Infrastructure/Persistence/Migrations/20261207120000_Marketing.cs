using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MTL.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261207120000_Marketing")]
public class Marketing : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "MarketingEntries" (
            "Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL, "CampaignId" uuid, "Day" date,
            "IsDeleted" boolean NOT NULL, "CreatedAtUtc" timestamptz NOT NULL, "UpdatedAtUtc" timestamptz NOT NULL,
            "DeletedAtUtc" timestamptz, "CreatedByUserId" uuid, "UpdatedByUserId" uuid,
            "Key" varchar(128) NOT NULL,
            "Kind" text NOT NULL,
            "Title" text NOT NULL,
            "State" text NOT NULL,
            "Audience" text NOT NULL,
            "Goal" text NOT NULL,
            "Platform" text NOT NULL,
            "Brief" text NOT NULL,
            "Script" text NOT NULL,
            "Social" text NOT NULL,
            "Source" text NOT NULL,
            "Delivery" text NOT NULL
        );
        CREATE UNIQUE INDEX "IX_MarketingEntries_CompanyId_Key" ON "MarketingEntries" ("CompanyId","Key");
        CREATE INDEX "IX_MarketingEntries_CompanyId_CampaignId_Day" ON "MarketingEntries" ("CompanyId","CampaignId","Day");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("MarketingEntries");
}
