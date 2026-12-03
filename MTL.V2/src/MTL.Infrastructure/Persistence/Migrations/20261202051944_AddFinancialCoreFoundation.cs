using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MTL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFinancialCoreFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccountType",
                table: "PaymentAccounts",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "Bank");

            migrationBuilder.AddColumn<string>(
                name: "Code",
                table: "PaymentAccounts",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ConcurrencyToken",
                table: "PaymentAccounts",
                type: "uuid",
                nullable: false,
                defaultValueSql: "gen_random_uuid()");

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "PaymentAccounts",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "VND");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CutoverAtUtc",
                table: "PaymentAccounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LedgerStartAtUtc",
                table: "PaymentAccounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OpeningBalance",
                table: "PaymentAccounts",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReconciliationReference",
                table: "PaymentAccounts",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_TradeInReceipts_CompanyId_Id",
                table: "TradeInReceipts",
                columns: new[] { "CompanyId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Suppliers_CompanyId_Id",
                table: "Suppliers",
                columns: new[] { "CompanyId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_SalesInvoices_CompanyId_Id",
                table: "SalesInvoices",
                columns: new[] { "CompanyId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_RepairOrders_CompanyId_Id",
                table: "RepairOrders",
                columns: new[] { "CompanyId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_RepairOrders_CompanyId_SalesInvoiceId_Id",
                table: "RepairOrders",
                columns: new[] { "CompanyId", "SalesInvoiceId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_PurchaseInvoices_CompanyId_Id",
                table: "PurchaseInvoices",
                columns: new[] { "CompanyId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_PaymentAccounts_CompanyId_Id",
                table: "PaymentAccounts",
                columns: new[] { "CompanyId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_InstallmentProviders_CompanyId_Id",
                table: "InstallmentProviders",
                columns: new[] { "CompanyId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Customers_CompanyId_Id",
                table: "Customers",
                columns: new[] { "CompanyId", "Id" });

            migrationBuilder.CreateTable(
                name: "CreditNotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    PurchaseInvoiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ReversalOfCreditNoteId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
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
                    table.PrimaryKey("PK_CreditNotes", x => x.Id);
                    table.UniqueConstraint("AK_CreditNotes_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_CreditNotes_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_CreditNotes_ExactlyOneDocument", "(CASE WHEN \"SalesInvoiceId\" IS NULL THEN 0 ELSE 1 END + CASE WHEN \"PurchaseInvoiceId\" IS NULL THEN 0 ELSE 1 END) = 1");
                    table.CheckConstraint("CK_CreditNotes_Reversal_NotSelf", "\"ReversalOfCreditNoteId\" IS NULL OR \"ReversalOfCreditNoteId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_CreditNotes_CreditNotes_CompanyId_ReversalOfCreditNoteId",
                        columns: x => new { x.CompanyId, x.ReversalOfCreditNoteId },
                        principalTable: "CreditNotes",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CreditNotes_PurchaseInvoices_CompanyId_PurchaseInvoiceId",
                        columns: x => new { x.CompanyId, x.PurchaseInvoiceId },
                        principalTable: "PurchaseInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CreditNotes_SalesInvoices_CompanyId_SalesInvoiceId",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DocumentOffsets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    TradeInReceiptId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ReversalOfDocumentOffsetId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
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
                    table.PrimaryKey("PK_DocumentOffsets", x => x.Id);
                    table.UniqueConstraint("AK_DocumentOffsets_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_DocumentOffsets_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_DocumentOffsets_Reversal_NotSelf", "\"ReversalOfDocumentOffsetId\" IS NULL OR \"ReversalOfDocumentOffsetId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_DocumentOffsets_DocumentOffsets_CompanyId_ReversalOfDocumen~",
                        columns: x => new { x.CompanyId, x.ReversalOfDocumentOffsetId },
                        principalTable: "DocumentOffsets",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DocumentOffsets_SalesInvoices_CompanyId_SalesInvoiceId",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DocumentOffsets_TradeInReceipts_CompanyId_TradeInReceiptId",
                        columns: x => new { x.CompanyId, x.TradeInReceiptId },
                        principalTable: "TradeInReceipts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FinanceReceivables",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    FinanceProviderId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovedGrossAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    DueAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Reference = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    Notes = table.Column<string>(type: "text", nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_FinanceReceivables", x => x.Id);
                    table.UniqueConstraint("AK_FinanceReceivables_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_FinanceReceivables_ApprovedGrossAmount_Positive", "\"ApprovedGrossAmount\" > 0");
                    table.ForeignKey(
                        name: "FK_FinanceReceivables_InstallmentProviders_CompanyId_FinancePr~",
                        columns: x => new { x.CompanyId, x.FinanceProviderId },
                        principalTable: "InstallmentProviders",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinanceReceivables_SalesInvoices_CompanyId_SalesInvoiceId",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FinancialPeriods",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Scope = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    FinancialAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    BusinessDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ClosedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReopenedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReopenedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CloseReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ReopenReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_FinancialPeriods", x => x.Id);
                    table.UniqueConstraint("AK_FinancialPeriods_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_FinancialPeriods_Scope", "(\"Scope\" = 'Company' AND \"FinancialAccountId\" IS NULL) OR (\"Scope\" = 'FinancialAccount' AND \"FinancialAccountId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_FinancialPeriods_PaymentAccounts_CompanyId_FinancialAccount~",
                        columns: x => new { x.CompanyId, x.FinancialAccountId },
                        principalTable: "PaymentAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "IdempotencyRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Scope = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    PayloadFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ResourceType = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    ResourceId = table.Column<Guid>(type: "uuid", nullable: true),
                    HttpStatusCode = table.Column<int>(type: "integer", nullable: true),
                    ResponseJson = table.Column<string>(type: "jsonb", nullable: true),
                    ErrorCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_IdempotencyRequests", x => x.Id);
                    table.UniqueConstraint("AK_IdempotencyRequests_CompanyId_Id", x => new { x.CompanyId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "InternalTransfers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    FromFinancialAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    ToFinancialAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EnteredAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalOfInternalTransferId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_InternalTransfers", x => x.Id);
                    table.UniqueConstraint("AK_InternalTransfers_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_InternalTransfers_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_InternalTransfers_DifferentAccounts", "\"FromFinancialAccountId\" <> \"ToFinancialAccountId\"");
                    table.CheckConstraint("CK_InternalTransfers_Reversal_NotSelf", "\"ReversalOfInternalTransferId\" IS NULL OR \"ReversalOfInternalTransferId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_InternalTransfers_InternalTransfers_CompanyId_ReversalOfInt~",
                        columns: x => new { x.CompanyId, x.ReversalOfInternalTransferId },
                        principalTable: "InternalTransfers",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InternalTransfers_PaymentAccounts_CompanyId_FromFinancialAc~",
                        columns: x => new { x.CompanyId, x.FromFinancialAccountId },
                        principalTable: "PaymentAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InternalTransfers_PaymentAccounts_CompanyId_ToFinancialAcco~",
                        columns: x => new { x.CompanyId, x.ToFinancialAccountId },
                        principalTable: "PaymentAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LegacyFinancialDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    LegacyRecordId = table.Column<Guid>(type: "uuid", nullable: false),
                    DecisionType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    FinancialAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    EvidenceReference = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_LegacyFinancialDecisions", x => x.Id);
                    table.UniqueConstraint("AK_LegacyFinancialDecisions_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_LegacyFinancialDecisions_Target", "(\"DecisionType\" = 'MapToFinancialAccount' AND \"FinancialAccountId\" IS NOT NULL) OR (\"DecisionType\" = 'Exclude' AND \"FinancialAccountId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_LegacyFinancialDecisions_PaymentAccounts_CompanyId_Financia~",
                        columns: x => new { x.CompanyId, x.FinancialAccountId },
                        principalTable: "PaymentAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Payments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Direction = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    BusinessSource = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Purpose = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Method = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    PartyKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: true),
                    FinanceProviderId = table.Column<Guid>(type: "uuid", nullable: true),
                    CounterpartyName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    FinancialAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    PaidAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EnteredAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    BankReference = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    Notes = table.Column<string>(type: "text", nullable: true),
                    Reason = table.Column<string>(type: "text", nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    DataQualityStatus = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ReversalOfPaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_Payments", x => x.Id);
                    table.UniqueConstraint("AK_Payments_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_Payments_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_Payments_Party", "(\"PartyKind\" = 'Customer' AND \"CustomerId\" IS NOT NULL AND \"SupplierId\" IS NULL AND \"FinanceProviderId\" IS NULL) OR (\"PartyKind\" = 'Supplier' AND \"CustomerId\" IS NULL AND \"SupplierId\" IS NOT NULL AND \"FinanceProviderId\" IS NULL) OR (\"PartyKind\" = 'FinanceProvider' AND \"CustomerId\" IS NULL AND \"SupplierId\" IS NULL AND \"FinanceProviderId\" IS NOT NULL) OR (\"PartyKind\" = 'Other' AND \"CustomerId\" IS NULL AND \"SupplierId\" IS NULL AND \"FinanceProviderId\" IS NULL)");
                    table.CheckConstraint("CK_Payments_Reversal_NotSelf", "\"ReversalOfPaymentId\" IS NULL OR \"ReversalOfPaymentId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_Payments_Customers_CompanyId_CustomerId",
                        columns: x => new { x.CompanyId, x.CustomerId },
                        principalTable: "Customers",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payments_InstallmentProviders_CompanyId_FinanceProviderId",
                        columns: x => new { x.CompanyId, x.FinanceProviderId },
                        principalTable: "InstallmentProviders",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payments_PaymentAccounts_CompanyId_FinancialAccountId",
                        columns: x => new { x.CompanyId, x.FinancialAccountId },
                        principalTable: "PaymentAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payments_Payments_CompanyId_ReversalOfPaymentId",
                        columns: x => new { x.CompanyId, x.ReversalOfPaymentId },
                        principalTable: "Payments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Payments_Suppliers_CompanyId_SupplierId",
                        columns: x => new { x.CompanyId, x.SupplierId },
                        principalTable: "Suppliers",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RevenueEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    RepairOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    EventType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    RevenueDateUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReversalOfRevenueEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_RevenueEvents", x => x.Id);
                    table.UniqueConstraint("AK_RevenueEvents_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_RevenueEvents_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_RevenueEvents_Reversal_NotSelf", "\"ReversalOfRevenueEventId\" IS NULL OR \"ReversalOfRevenueEventId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_RevenueEvents_RepairOrders_CompanyId_SalesInvoiceId_RepairO~",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId, x.RepairOrderId },
                        principalTable: "RepairOrders",
                        principalColumns: new[] { "CompanyId", "SalesInvoiceId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RevenueEvents_RevenueEvents_CompanyId_ReversalOfRevenueEven~",
                        columns: x => new { x.CompanyId, x.ReversalOfRevenueEventId },
                        principalTable: "RevenueEvents",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RevenueEvents_SalesInvoices_CompanyId_SalesInvoiceId",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WriteOffs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    PurchaseInvoiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    TradeInReceiptId = table.Column<Guid>(type: "uuid", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ReversalOfWriteOffId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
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
                    table.PrimaryKey("PK_WriteOffs", x => x.Id);
                    table.UniqueConstraint("AK_WriteOffs_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_WriteOffs_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_WriteOffs_ExactlyOneDocument", "(CASE WHEN \"SalesInvoiceId\" IS NULL THEN 0 ELSE 1 END + CASE WHEN \"PurchaseInvoiceId\" IS NULL THEN 0 ELSE 1 END + CASE WHEN \"TradeInReceiptId\" IS NULL THEN 0 ELSE 1 END) = 1");
                    table.CheckConstraint("CK_WriteOffs_Reversal_NotSelf", "\"ReversalOfWriteOffId\" IS NULL OR \"ReversalOfWriteOffId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_WriteOffs_PurchaseInvoices_CompanyId_PurchaseInvoiceId",
                        columns: x => new { x.CompanyId, x.PurchaseInvoiceId },
                        principalTable: "PurchaseInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WriteOffs_SalesInvoices_CompanyId_SalesInvoiceId",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WriteOffs_TradeInReceipts_CompanyId_TradeInReceiptId",
                        columns: x => new { x.CompanyId, x.TradeInReceiptId },
                        principalTable: "TradeInReceipts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WriteOffs_WriteOffs_CompanyId_ReversalOfWriteOffId",
                        columns: x => new { x.CompanyId, x.ReversalOfWriteOffId },
                        principalTable: "WriteOffs",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DailyCashClosings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FinancialAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    FinancialPeriodId = table.Column<Guid>(type: "uuid", nullable: false),
                    BusinessDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OpeningBalance = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalInflow = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TotalOutflow = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TransferIn = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TransferOut = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    LedgerClosingBalance = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    CountedAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    Difference = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    DifferenceReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ClosedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClosedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReopenedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReopenedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReopenReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_DailyCashClosings", x => x.Id);
                    table.UniqueConstraint("AK_DailyCashClosings_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_DailyCashClosings_TotalInflow_NonNegative", "\"TotalInflow\" >= 0");
                    table.CheckConstraint("CK_DailyCashClosings_TotalOutflow_NonNegative", "\"TotalOutflow\" >= 0");
                    table.CheckConstraint("CK_DailyCashClosings_TransferIn_NonNegative", "\"TransferIn\" >= 0");
                    table.CheckConstraint("CK_DailyCashClosings_TransferOut_NonNegative", "\"TransferOut\" >= 0");
                    table.ForeignKey(
                        name: "FK_DailyCashClosings_FinancialPeriods_CompanyId_FinancialPerio~",
                        columns: x => new { x.CompanyId, x.FinancialPeriodId },
                        principalTable: "FinancialPeriods",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DailyCashClosings_PaymentAccounts_CompanyId_FinancialAccoun~",
                        columns: x => new { x.CompanyId, x.FinancialAccountId },
                        principalTable: "PaymentAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FinanceDisbursements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FinanceReceivableId = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    GrossAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    WithheldFeeAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    NetCashAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    BankReference = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    ReversalOfFinanceDisbursementId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_FinanceDisbursements", x => x.Id);
                    table.UniqueConstraint("AK_FinanceDisbursements_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_FinanceDisbursements_AmountEquation", "\"GrossAmount\" = \"WithheldFeeAmount\" + \"NetCashAmount\"");
                    table.CheckConstraint("CK_FinanceDisbursements_GrossAmount_Positive", "\"GrossAmount\" > 0");
                    table.CheckConstraint("CK_FinanceDisbursements_NetCashAmount_NonNegative", "\"NetCashAmount\" >= 0");
                    table.CheckConstraint("CK_FinanceDisbursements_Reversal_NotSelf", "\"ReversalOfFinanceDisbursementId\" IS NULL OR \"ReversalOfFinanceDisbursementId\" <> \"Id\"");
                    table.CheckConstraint("CK_FinanceDisbursements_WithheldFeeAmount_NonNegative", "\"WithheldFeeAmount\" >= 0");
                    table.ForeignKey(
                        name: "FK_FinanceDisbursements_FinanceDisbursements_CompanyId_Reversa~",
                        columns: x => new { x.CompanyId, x.ReversalOfFinanceDisbursementId },
                        principalTable: "FinanceDisbursements",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinanceDisbursements_FinanceReceivables_CompanyId_FinanceRe~",
                        columns: x => new { x.CompanyId, x.FinanceReceivableId },
                        principalTable: "FinanceReceivables",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinanceDisbursements_Payments_CompanyId_PaymentId",
                        columns: x => new { x.CompanyId, x.PaymentId },
                        principalTable: "Payments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FinancialLedgerEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FinancialAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    FinancialPeriodId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionGroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    SignedAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    EntryType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EnteredAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    InternalTransferId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalOfLedgerEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    DataQualityStatus = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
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
                    table.PrimaryKey("PK_FinancialLedgerEntries", x => x.Id);
                    table.UniqueConstraint("AK_FinancialLedgerEntries_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_FinancialLedgerEntries_Reversal_NotSelf", "\"ReversalOfLedgerEntryId\" IS NULL OR \"ReversalOfLedgerEntryId\" <> \"Id\"");
                    table.CheckConstraint("CK_FinancialLedgerEntries_SignedAmount_NonZero", "\"SignedAmount\" <> 0");
                    table.ForeignKey(
                        name: "FK_FinancialLedgerEntries_FinancialLedgerEntries_CompanyId_Rev~",
                        columns: x => new { x.CompanyId, x.ReversalOfLedgerEntryId },
                        principalTable: "FinancialLedgerEntries",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialLedgerEntries_FinancialPeriods_CompanyId_Financial~",
                        columns: x => new { x.CompanyId, x.FinancialPeriodId },
                        principalTable: "FinancialPeriods",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialLedgerEntries_InternalTransfers_CompanyId_Internal~",
                        columns: x => new { x.CompanyId, x.InternalTransferId },
                        principalTable: "InternalTransfers",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialLedgerEntries_PaymentAccounts_CompanyId_FinancialA~",
                        columns: x => new { x.CompanyId, x.FinancialAccountId },
                        principalTable: "PaymentAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialLedgerEntries_Payments_CompanyId_PaymentId",
                        columns: x => new { x.CompanyId, x.PaymentId },
                        principalTable: "Payments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentPurchaseAllocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PurchaseInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Purpose = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EnteredAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalOfAllocationId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_PaymentPurchaseAllocations", x => x.Id);
                    table.UniqueConstraint("AK_PaymentPurchaseAllocations_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_PaymentPurchaseAllocations_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_PaymentPurchaseAllocations_Reversal_NotSelf", "\"ReversalOfAllocationId\" IS NULL OR \"ReversalOfAllocationId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_PaymentPurchaseAllocations_PaymentPurchaseAllocations_Compa~",
                        columns: x => new { x.CompanyId, x.ReversalOfAllocationId },
                        principalTable: "PaymentPurchaseAllocations",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentPurchaseAllocations_Payments_CompanyId_PaymentId",
                        columns: x => new { x.CompanyId, x.PaymentId },
                        principalTable: "Payments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentPurchaseAllocations_PurchaseInvoices_CompanyId_Purch~",
                        columns: x => new { x.CompanyId, x.PurchaseInvoiceId },
                        principalTable: "PurchaseInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentRefunds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OriginalPaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    RefundPaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    Source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreditNoteId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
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
                    table.PrimaryKey("PK_PaymentRefunds", x => x.Id);
                    table.UniqueConstraint("AK_PaymentRefunds_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_PaymentRefunds_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_PaymentRefunds_DifferentPayments", "\"OriginalPaymentId\" <> \"RefundPaymentId\"");
                    table.ForeignKey(
                        name: "FK_PaymentRefunds_CreditNotes_CompanyId_CreditNoteId",
                        columns: x => new { x.CompanyId, x.CreditNoteId },
                        principalTable: "CreditNotes",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentRefunds_Payments_CompanyId_OriginalPaymentId",
                        columns: x => new { x.CompanyId, x.OriginalPaymentId },
                        principalTable: "Payments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentRefunds_Payments_CompanyId_RefundPaymentId",
                        columns: x => new { x.CompanyId, x.RefundPaymentId },
                        principalTable: "Payments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentSalesAllocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Purpose = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EnteredAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalOfAllocationId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_PaymentSalesAllocations", x => x.Id);
                    table.UniqueConstraint("AK_PaymentSalesAllocations_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.UniqueConstraint("AK_PaymentSalesAllocations_CompanyId_SalesInvoiceId_Id", x => new { x.CompanyId, x.SalesInvoiceId, x.Id });
                    table.CheckConstraint("CK_PaymentSalesAllocations_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_PaymentSalesAllocations_Reversal_NotSelf", "\"ReversalOfAllocationId\" IS NULL OR \"ReversalOfAllocationId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_PaymentSalesAllocations_PaymentSalesAllocations_CompanyId_R~",
                        columns: x => new { x.CompanyId, x.ReversalOfAllocationId },
                        principalTable: "PaymentSalesAllocations",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentSalesAllocations_Payments_CompanyId_PaymentId",
                        columns: x => new { x.CompanyId, x.PaymentId },
                        principalTable: "Payments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentSalesAllocations_SalesInvoices_CompanyId_SalesInvoic~",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentSchedules",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    PayerKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: true),
                    FinanceProviderId = table.Column<Guid>(type: "uuid", nullable: true),
                    ExpectedFinancialAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    Purpose = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ExpectedMethod = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ExpectedAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    ExpectedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ActualPaymentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Notes = table.Column<string>(type: "text", nullable: true),
                    ConcurrencyToken = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("PK_PaymentSchedules", x => x.Id);
                    table.UniqueConstraint("AK_PaymentSchedules_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_PaymentSchedules_ExpectedAmount_Positive", "\"ExpectedAmount\" > 0");
                    table.CheckConstraint("CK_PaymentSchedules_Payer", "(\"PayerKind\" = 'Customer' AND \"CustomerId\" IS NOT NULL AND \"FinanceProviderId\" IS NULL) OR (\"PayerKind\" = 'FinanceProvider' AND \"CustomerId\" IS NULL AND \"FinanceProviderId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_PaymentSchedules_Customers_CompanyId_CustomerId",
                        columns: x => new { x.CompanyId, x.CustomerId },
                        principalTable: "Customers",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentSchedules_InstallmentProviders_CompanyId_FinanceProv~",
                        columns: x => new { x.CompanyId, x.FinanceProviderId },
                        principalTable: "InstallmentProviders",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentSchedules_PaymentAccounts_CompanyId_ExpectedFinancia~",
                        columns: x => new { x.CompanyId, x.ExpectedFinancialAccountId },
                        principalTable: "PaymentAccounts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentSchedules_Payments_CompanyId_ActualPaymentId",
                        columns: x => new { x.CompanyId, x.ActualPaymentId },
                        principalTable: "Payments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentSchedules_SalesInvoices_CompanyId_SalesInvoiceId",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId },
                        principalTable: "SalesInvoices",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentTradeInAllocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uuid", nullable: false),
                    TradeInReceiptId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Purpose = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    EffectiveAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EnteredAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PostedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReversalOfAllocationId = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_PaymentTradeInAllocations", x => x.Id);
                    table.UniqueConstraint("AK_PaymentTradeInAllocations_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_PaymentTradeInAllocations_Amount_Positive", "\"Amount\" > 0");
                    table.CheckConstraint("CK_PaymentTradeInAllocations_Reversal_NotSelf", "\"ReversalOfAllocationId\" IS NULL OR \"ReversalOfAllocationId\" <> \"Id\"");
                    table.ForeignKey(
                        name: "FK_PaymentTradeInAllocations_PaymentTradeInAllocations_Company~",
                        columns: x => new { x.CompanyId, x.ReversalOfAllocationId },
                        principalTable: "PaymentTradeInAllocations",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentTradeInAllocations_Payments_CompanyId_PaymentId",
                        columns: x => new { x.CompanyId, x.PaymentId },
                        principalTable: "Payments",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentTradeInAllocations_TradeInReceipts_CompanyId_TradeIn~",
                        columns: x => new { x.CompanyId, x.TradeInReceiptId },
                        principalTable: "TradeInReceipts",
                        principalColumns: new[] { "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PaymentRepairAllocationDetails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    PaymentSalesAllocationId = table.Column<Guid>(type: "uuid", nullable: false),
                    RepairOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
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
                    table.PrimaryKey("PK_PaymentRepairAllocationDetails", x => x.Id);
                    table.UniqueConstraint("AK_PaymentRepairAllocationDetails_CompanyId_Id", x => new { x.CompanyId, x.Id });
                    table.CheckConstraint("CK_PaymentRepairAllocationDetails_Amount_Positive", "\"Amount\" > 0");
                    table.ForeignKey(
                        name: "FK_PaymentRepairAllocationDetails_PaymentSalesAllocations_Comp~",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId, x.PaymentSalesAllocationId },
                        principalTable: "PaymentSalesAllocations",
                        principalColumns: new[] { "CompanyId", "SalesInvoiceId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PaymentRepairAllocationDetails_RepairOrders_CompanyId_Sales~",
                        columns: x => new { x.CompanyId, x.SalesInvoiceId, x.RepairOrderId },
                        principalTable: "RepairOrders",
                        principalColumns: new[] { "CompanyId", "SalesInvoiceId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAccounts_CompanyId_Code",
                table: "PaymentAccounts",
                columns: new[] { "CompanyId", "Code" },
                unique: true,
                filter: "\"Code\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CreditNotes_CompanyId_Number",
                table: "CreditNotes",
                columns: new[] { "CompanyId", "Number" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_CreditNotes_CompanyId_PurchaseInvoiceId",
                table: "CreditNotes",
                columns: new[] { "CompanyId", "PurchaseInvoiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_CreditNotes_CompanyId_ReversalOfCreditNoteId",
                table: "CreditNotes",
                columns: new[] { "CompanyId", "ReversalOfCreditNoteId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditNotes_CompanyId_SalesInvoiceId",
                table: "CreditNotes",
                columns: new[] { "CompanyId", "SalesInvoiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_DailyCashClosings_CompanyId_FinancialAccountId_BusinessDate",
                table: "DailyCashClosings",
                columns: new[] { "CompanyId", "FinancialAccountId", "BusinessDate" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_DailyCashClosings_CompanyId_FinancialPeriodId",
                table: "DailyCashClosings",
                columns: new[] { "CompanyId", "FinancialPeriodId" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentOffsets_CompanyId_Number",
                table: "DocumentOffsets",
                columns: new[] { "CompanyId", "Number" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentOffsets_CompanyId_ReversalOfDocumentOffsetId",
                table: "DocumentOffsets",
                columns: new[] { "CompanyId", "ReversalOfDocumentOffsetId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DocumentOffsets_CompanyId_SalesInvoiceId_TradeInReceiptId",
                table: "DocumentOffsets",
                columns: new[] { "CompanyId", "SalesInvoiceId", "TradeInReceiptId" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentOffsets_CompanyId_TradeInReceiptId",
                table: "DocumentOffsets",
                columns: new[] { "CompanyId", "TradeInReceiptId" });

            migrationBuilder.CreateIndex(
                name: "IX_FinanceDisbursements_CompanyId_FinanceReceivableId_Effectiv~",
                table: "FinanceDisbursements",
                columns: new[] { "CompanyId", "FinanceReceivableId", "EffectiveAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_FinanceDisbursements_CompanyId_PaymentId",
                table: "FinanceDisbursements",
                columns: new[] { "CompanyId", "PaymentId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_FinanceDisbursements_CompanyId_ReversalOfFinanceDisbursemen~",
                table: "FinanceDisbursements",
                columns: new[] { "CompanyId", "ReversalOfFinanceDisbursementId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FinanceReceivables_CompanyId_FinanceProviderId",
                table: "FinanceReceivables",
                columns: new[] { "CompanyId", "FinanceProviderId" });

            migrationBuilder.CreateIndex(
                name: "IX_FinanceReceivables_CompanyId_SalesInvoiceId_FinanceProvider~",
                table: "FinanceReceivables",
                columns: new[] { "CompanyId", "SalesInvoiceId", "FinanceProviderId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_FinanceReceivables_CompanyId_Status_DueAtUtc",
                table: "FinanceReceivables",
                columns: new[] { "CompanyId", "Status", "DueAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialLedgerEntries_CompanyId_FinancialAccountId_Effecti~",
                table: "FinancialLedgerEntries",
                columns: new[] { "CompanyId", "FinancialAccountId", "EffectiveAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialLedgerEntries_CompanyId_FinancialPeriodId",
                table: "FinancialLedgerEntries",
                columns: new[] { "CompanyId", "FinancialPeriodId" });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialLedgerEntries_CompanyId_InternalTransferId_Financi~",
                table: "FinancialLedgerEntries",
                columns: new[] { "CompanyId", "InternalTransferId", "FinancialAccountId" },
                unique: true,
                filter: "\"InternalTransferId\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialLedgerEntries_CompanyId_PaymentId",
                table: "FinancialLedgerEntries",
                columns: new[] { "CompanyId", "PaymentId" },
                unique: true,
                filter: "\"PaymentId\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialLedgerEntries_CompanyId_ReversalOfLedgerEntryId",
                table: "FinancialLedgerEntries",
                columns: new[] { "CompanyId", "ReversalOfLedgerEntryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FinancialLedgerEntries_CompanyId_TransactionGroupId",
                table: "FinancialLedgerEntries",
                columns: new[] { "CompanyId", "TransactionGroupId" });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialPeriods_CompanyId_BusinessDate",
                table: "FinancialPeriods",
                columns: new[] { "CompanyId", "BusinessDate" },
                unique: true,
                filter: "\"Scope\" = 'Company' AND \"FinancialAccountId\" IS NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialPeriods_CompanyId_FinancialAccountId_BusinessDate",
                table: "FinancialPeriods",
                columns: new[] { "CompanyId", "FinancialAccountId", "BusinessDate" },
                unique: true,
                filter: "\"Scope\" = 'FinancialAccount' AND \"FinancialAccountId\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_IdempotencyRequests_CompanyId_ExpiresAtUtc",
                table: "IdempotencyRequests",
                columns: new[] { "CompanyId", "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_IdempotencyRequests_CompanyId_Scope_IdempotencyKey",
                table: "IdempotencyRequests",
                columns: new[] { "CompanyId", "Scope", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InternalTransfers_CompanyId_EffectiveAtUtc",
                table: "InternalTransfers",
                columns: new[] { "CompanyId", "EffectiveAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_InternalTransfers_CompanyId_FromFinancialAccountId",
                table: "InternalTransfers",
                columns: new[] { "CompanyId", "FromFinancialAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_InternalTransfers_CompanyId_Number",
                table: "InternalTransfers",
                columns: new[] { "CompanyId", "Number" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_InternalTransfers_CompanyId_ReversalOfInternalTransferId",
                table: "InternalTransfers",
                columns: new[] { "CompanyId", "ReversalOfInternalTransferId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InternalTransfers_CompanyId_ToFinancialAccountId",
                table: "InternalTransfers",
                columns: new[] { "CompanyId", "ToFinancialAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyFinancialDecisions_CompanyId_BatchId",
                table: "LegacyFinancialDecisions",
                columns: new[] { "CompanyId", "BatchId" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyFinancialDecisions_CompanyId_FinancialAccountId",
                table: "LegacyFinancialDecisions",
                columns: new[] { "CompanyId", "FinancialAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_LegacyFinancialDecisions_CompanyId_Source_LegacyRecordId",
                table: "LegacyFinancialDecisions",
                columns: new[] { "CompanyId", "Source", "LegacyRecordId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentPurchaseAllocations_CompanyId_PaymentId",
                table: "PaymentPurchaseAllocations",
                columns: new[] { "CompanyId", "PaymentId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentPurchaseAllocations_CompanyId_PurchaseInvoiceId_Stat~",
                table: "PaymentPurchaseAllocations",
                columns: new[] { "CompanyId", "PurchaseInvoiceId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentPurchaseAllocations_CompanyId_ReversalOfAllocationId",
                table: "PaymentPurchaseAllocations",
                columns: new[] { "CompanyId", "ReversalOfAllocationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRefunds_CompanyId_CreditNoteId",
                table: "PaymentRefunds",
                columns: new[] { "CompanyId", "CreditNoteId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRefunds_CompanyId_OriginalPaymentId_EffectiveAtUtc",
                table: "PaymentRefunds",
                columns: new[] { "CompanyId", "OriginalPaymentId", "EffectiveAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRefunds_CompanyId_RefundPaymentId",
                table: "PaymentRefunds",
                columns: new[] { "CompanyId", "RefundPaymentId" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRepairAllocationDetails_CompanyId_PaymentSalesAlloca~",
                table: "PaymentRepairAllocationDetails",
                columns: new[] { "CompanyId", "PaymentSalesAllocationId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRepairAllocationDetails_CompanyId_RepairOrderId",
                table: "PaymentRepairAllocationDetails",
                columns: new[] { "CompanyId", "RepairOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRepairAllocationDetails_CompanyId_SalesInvoiceId_Pay~",
                table: "PaymentRepairAllocationDetails",
                columns: new[] { "CompanyId", "SalesInvoiceId", "PaymentSalesAllocationId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRepairAllocationDetails_CompanyId_SalesInvoiceId_Rep~",
                table: "PaymentRepairAllocationDetails",
                columns: new[] { "CompanyId", "SalesInvoiceId", "RepairOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CompanyId_CorrelationId",
                table: "Payments",
                columns: new[] { "CompanyId", "CorrelationId" },
                filter: "\"CorrelationId\" IS NOT NULL AND \"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CompanyId_CustomerId",
                table: "Payments",
                columns: new[] { "CompanyId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CompanyId_FinanceProviderId",
                table: "Payments",
                columns: new[] { "CompanyId", "FinanceProviderId" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CompanyId_FinancialAccountId_PaidAtUtc",
                table: "Payments",
                columns: new[] { "CompanyId", "FinancialAccountId", "PaidAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CompanyId_Number",
                table: "Payments",
                columns: new[] { "CompanyId", "Number" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CompanyId_ReversalOfPaymentId",
                table: "Payments",
                columns: new[] { "CompanyId", "ReversalOfPaymentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CompanyId_Status_PostedAtUtc",
                table: "Payments",
                columns: new[] { "CompanyId", "Status", "PostedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CompanyId_SupplierId",
                table: "Payments",
                columns: new[] { "CompanyId", "SupplierId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentSalesAllocations_CompanyId_PaymentId",
                table: "PaymentSalesAllocations",
                columns: new[] { "CompanyId", "PaymentId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentSalesAllocations_CompanyId_ReversalOfAllocationId",
                table: "PaymentSalesAllocations",
                columns: new[] { "CompanyId", "ReversalOfAllocationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentSalesAllocations_CompanyId_SalesInvoiceId_Status",
                table: "PaymentSalesAllocations",
                columns: new[] { "CompanyId", "SalesInvoiceId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentSchedules_CompanyId_ActualPaymentId",
                table: "PaymentSchedules",
                columns: new[] { "CompanyId", "ActualPaymentId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentSchedules_CompanyId_CustomerId",
                table: "PaymentSchedules",
                columns: new[] { "CompanyId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentSchedules_CompanyId_ExpectedFinancialAccountId",
                table: "PaymentSchedules",
                columns: new[] { "CompanyId", "ExpectedFinancialAccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentSchedules_CompanyId_FinanceProviderId",
                table: "PaymentSchedules",
                columns: new[] { "CompanyId", "FinanceProviderId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentSchedules_CompanyId_SalesInvoiceId_ExpectedAtUtc",
                table: "PaymentSchedules",
                columns: new[] { "CompanyId", "SalesInvoiceId", "ExpectedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentSchedules_CompanyId_Status_ExpectedAtUtc",
                table: "PaymentSchedules",
                columns: new[] { "CompanyId", "Status", "ExpectedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTradeInAllocations_CompanyId_PaymentId",
                table: "PaymentTradeInAllocations",
                columns: new[] { "CompanyId", "PaymentId" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTradeInAllocations_CompanyId_ReversalOfAllocationId",
                table: "PaymentTradeInAllocations",
                columns: new[] { "CompanyId", "ReversalOfAllocationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentTradeInAllocations_CompanyId_TradeInReceiptId_Status",
                table: "PaymentTradeInAllocations",
                columns: new[] { "CompanyId", "TradeInReceiptId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_RevenueEvents_CompanyId_RevenueDateUtc",
                table: "RevenueEvents",
                columns: new[] { "CompanyId", "RevenueDateUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RevenueEvents_CompanyId_ReversalOfRevenueEventId",
                table: "RevenueEvents",
                columns: new[] { "CompanyId", "ReversalOfRevenueEventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RevenueEvents_CompanyId_SalesInvoiceId_RepairOrderId",
                table: "RevenueEvents",
                columns: new[] { "CompanyId", "SalesInvoiceId", "RepairOrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_RevenueEvents_CompanyId_SalesInvoiceId_Status",
                table: "RevenueEvents",
                columns: new[] { "CompanyId", "SalesInvoiceId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_WriteOffs_CompanyId_Number",
                table: "WriteOffs",
                columns: new[] { "CompanyId", "Number" },
                unique: true,
                filter: "\"IsDeleted\" = false");

            migrationBuilder.CreateIndex(
                name: "IX_WriteOffs_CompanyId_PurchaseInvoiceId",
                table: "WriteOffs",
                columns: new[] { "CompanyId", "PurchaseInvoiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_WriteOffs_CompanyId_ReversalOfWriteOffId",
                table: "WriteOffs",
                columns: new[] { "CompanyId", "ReversalOfWriteOffId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WriteOffs_CompanyId_SalesInvoiceId",
                table: "WriteOffs",
                columns: new[] { "CompanyId", "SalesInvoiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_WriteOffs_CompanyId_TradeInReceiptId",
                table: "WriteOffs",
                columns: new[] { "CompanyId", "TradeInReceiptId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DailyCashClosings");

            migrationBuilder.DropTable(
                name: "DocumentOffsets");

            migrationBuilder.DropTable(
                name: "FinanceDisbursements");

            migrationBuilder.DropTable(
                name: "FinancialLedgerEntries");

            migrationBuilder.DropTable(
                name: "IdempotencyRequests");

            migrationBuilder.DropTable(
                name: "LegacyFinancialDecisions");

            migrationBuilder.DropTable(
                name: "PaymentPurchaseAllocations");

            migrationBuilder.DropTable(
                name: "PaymentRefunds");

            migrationBuilder.DropTable(
                name: "PaymentRepairAllocationDetails");

            migrationBuilder.DropTable(
                name: "PaymentSchedules");

            migrationBuilder.DropTable(
                name: "PaymentTradeInAllocations");

            migrationBuilder.DropTable(
                name: "RevenueEvents");

            migrationBuilder.DropTable(
                name: "WriteOffs");

            migrationBuilder.DropTable(
                name: "FinanceReceivables");

            migrationBuilder.DropTable(
                name: "FinancialPeriods");

            migrationBuilder.DropTable(
                name: "InternalTransfers");

            migrationBuilder.DropTable(
                name: "CreditNotes");

            migrationBuilder.DropTable(
                name: "PaymentSalesAllocations");

            migrationBuilder.DropTable(
                name: "Payments");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_TradeInReceipts_CompanyId_Id",
                table: "TradeInReceipts");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Suppliers_CompanyId_Id",
                table: "Suppliers");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_SalesInvoices_CompanyId_Id",
                table: "SalesInvoices");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_RepairOrders_CompanyId_Id",
                table: "RepairOrders");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_RepairOrders_CompanyId_SalesInvoiceId_Id",
                table: "RepairOrders");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_PurchaseInvoices_CompanyId_Id",
                table: "PurchaseInvoices");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_PaymentAccounts_CompanyId_Id",
                table: "PaymentAccounts");

            migrationBuilder.DropIndex(
                name: "IX_PaymentAccounts_CompanyId_Code",
                table: "PaymentAccounts");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_InstallmentProviders_CompanyId_Id",
                table: "InstallmentProviders");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Customers_CompanyId_Id",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "AccountType",
                table: "PaymentAccounts");

            migrationBuilder.DropColumn(
                name: "Code",
                table: "PaymentAccounts");

            migrationBuilder.DropColumn(
                name: "ConcurrencyToken",
                table: "PaymentAccounts");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "PaymentAccounts");

            migrationBuilder.DropColumn(
                name: "CutoverAtUtc",
                table: "PaymentAccounts");

            migrationBuilder.DropColumn(
                name: "LedgerStartAtUtc",
                table: "PaymentAccounts");

            migrationBuilder.DropColumn(
                name: "OpeningBalance",
                table: "PaymentAccounts");

            migrationBuilder.DropColumn(
                name: "ReconciliationReference",
                table: "PaymentAccounts");
        }
    }
}
