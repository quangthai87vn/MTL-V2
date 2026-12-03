using MTL.Domain.Common;
using MTL.Domain.Sales;

namespace MTL.Domain.Finance;

public sealed class LegacyFinancialDecision : CompanyOwnedEntity
{
    public string BatchId { get; set; } = string.Empty;
    public LegacyFinancialSource Source { get; set; }
    public Guid LegacyRecordId { get; set; }
    public LegacyFinancialDecisionType DecisionType { get; set; }
    public Guid? FinancialAccountId { get; set; }
    public PaymentAccount? FinancialAccount { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string EvidenceReference { get; set; } = string.Empty;
    public Guid? ApprovedByUserId { get; set; }
    public DateTimeOffset ApprovedAtUtc { get; set; }
}
