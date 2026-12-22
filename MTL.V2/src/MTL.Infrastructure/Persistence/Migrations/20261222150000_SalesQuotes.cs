using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MTL.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261222150000_SalesQuotes")]
public sealed class SalesQuotes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "Quotes" (
          "Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL REFERENCES "Companies"("Id"),
          "Number" text NOT NULL, "Owner" uuid NOT NULL, "Agent" text NOT NULL,
          "CustomerId" uuid, "OriginId" uuid, "Current" uuid NOT NULL, "Token" uuid NOT NULL,
          "Updated" timestamptz NOT NULL, "Status" text NOT NULL,
          UNIQUE ("CompanyId","Id"), UNIQUE ("CompanyId","Number"),
          FOREIGN KEY ("CompanyId","CustomerId") REFERENCES "Customers"("CompanyId","Id"),
          FOREIGN KEY ("CompanyId","OriginId") REFERENCES "Quotes"("CompanyId","Id"));
        CREATE INDEX ON "Quotes" ("CompanyId","Updated" DESC);
        CREATE TABLE "QuoteVersions" (
          "Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL, "QuoteId" uuid NOT NULL,
          "Version" integer NOT NULL, "Issued" date NOT NULL, "Until" date NOT NULL,
          "Customer" text NOT NULL, "Phone" text NOT NULL, "Items" text NOT NULL,
          "Total" numeric(18,2) NOT NULL CHECK ("Total" >= 0), "Snapshot" jsonb NOT NULL, "Pdf" bytea,
          UNIQUE ("CompanyId","QuoteId","Version"), UNIQUE ("CompanyId","QuoteId","Id"),
          FOREIGN KEY ("CompanyId","QuoteId") REFERENCES "Quotes"("CompanyId","Id") DEFERRABLE INITIALLY DEFERRED);
        ALTER TABLE "Quotes" ADD CONSTRAINT "CurrentRevision"
          FOREIGN KEY ("CompanyId","Id","Current") REFERENCES "QuoteVersions"("CompanyId","QuoteId","Id")
          DEFERRABLE INITIALLY DEFERRED;
        CREATE TABLE "QuoteEvents" (
          "Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL, "QuoteId" uuid NOT NULL,
          "RevisionId" uuid NOT NULL, "Actor" uuid NOT NULL, "Agent" text NOT NULL, "At" timestamptz NOT NULL,
          "Action" text NOT NULL, "Reason" text,
          FOREIGN KEY ("CompanyId","QuoteId","RevisionId") REFERENCES "QuoteVersions"("CompanyId","QuoteId","Id") DEFERRABLE INITIALLY DEFERRED);
        CREATE INDEX ON "QuoteEvents" ("CompanyId","QuoteId","At");
        CREATE TABLE "QuoteConversions" (
          "Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL, "QuoteId" uuid NOT NULL, "RevisionId" uuid NOT NULL,
          "InvoiceId" uuid NOT NULL, "Actor" uuid NOT NULL, "At" timestamptz NOT NULL,
          "Key" text NOT NULL, "Fingerprint" text NOT NULL,
          UNIQUE ("CompanyId","QuoteId"), UNIQUE ("CompanyId","InvoiceId"), UNIQUE ("CompanyId","Key"),
          FOREIGN KEY ("CompanyId","QuoteId","RevisionId") REFERENCES "QuoteVersions"("CompanyId","QuoteId","Id"),
          FOREIGN KEY ("CompanyId","InvoiceId") REFERENCES "SalesInvoices"("CompanyId","Id") ON DELETE RESTRICT);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE "QuoteConversions", "QuoteEvents", "Quotes", "QuoteVersions";
        """);
}
