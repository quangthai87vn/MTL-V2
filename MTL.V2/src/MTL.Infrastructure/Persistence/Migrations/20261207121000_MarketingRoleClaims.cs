using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MTL.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261207121000_MarketingRoleClaims")]
public class MarketingRoleClaims : Migration
{
    // Existing roles are not re-seeded. Only add the new module's defaults once.
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "AspNetRoleClaims" ("RoleId", "ClaimType", "ClaimValue")
        SELECT r."Id", 'permission', p.claim
        FROM "AspNetRoles" r
        CROSS JOIN (VALUES ('marketing.read'), ('marketing.manage')) AS p(claim)
        WHERE r."NormalizedName" IN ('ADMINISTRATOR', 'MANAGER')
          AND NOT EXISTS (
              SELECT 1 FROM "AspNetRoleClaims" c
              WHERE c."RoleId" = r."Id" AND c."ClaimType" = 'permission' AND c."ClaimValue" = p.claim
          );
        """);

    // Preserve role assignments on rollback, including any previously assigned by an admin.
    protected override void Down(MigrationBuilder migrationBuilder) { }
}
