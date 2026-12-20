using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MTL.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261219152000_VoiceIntake")]
public sealed class VoiceIntake : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "VoiceRecords" (
            "Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL REFERENCES "Companies" ("Id") ON DELETE RESTRICT,
            "Actor" uuid NOT NULL, "LinkVersion" uuid NOT NULL, "Destination" uuid NOT NULL, "Version" uuid NOT NULL,
            "Kind" text NOT NULL, "Key" text NOT NULL, "Channel" text NOT NULL, "State" text NOT NULL,
            "Payload" text NOT NULL, "Created" timestamptz NOT NULL, "Expires" timestamptz,
            "InvoiceId" uuid, "PrintId" uuid, "Model" text NOT NULL, "Cost" numeric(18,9) NOT NULL,
            "InputTokens" integer NOT NULL, "OutputTokens" integer NOT NULL, "Seconds" integer NOT NULL, "ElapsedMs" bigint NOT NULL,
            UNIQUE ("CompanyId","Kind","Key")
        );
        CREATE UNIQUE INDEX "IX_Voice_identity" ON "VoiceRecords" ("CompanyId","Destination","Actor")
            WHERE "Kind"='Link' AND "State"='Active';
        CREATE UNIQUE INDEX "IX_Voice_code" ON "VoiceRecords" ("CompanyId","Destination","Actor","Model")
            WHERE "Kind"='Draft' AND "State"='Review' AND "Model"<>'';
        CREATE INDEX "IX_Voice_queue" ON "VoiceRecords" ("State","Created");
        CREATE INDEX "IX_Voice_usage" ON "VoiceRecords" ("CompanyId","Kind","Created");
        CREATE INDEX "IX_Voice_expiry" ON "VoiceRecords" ("Expires") WHERE "Expires" IS NOT NULL;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("VoiceRecords");
}
