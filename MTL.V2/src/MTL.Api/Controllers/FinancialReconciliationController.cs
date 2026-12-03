using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MTL.Application.Financial;
using MTL.Domain.Identity;

namespace MTL.Api.Controllers;

[ApiController]
[Route("api/financial-reconciliation")]
public sealed class FinancialReconciliationController(
    IFinancialReconciliationService reconciliationService,
    IFinancialReadService financialReadService) : ControllerBase
{
    [Authorize(Policy = Permissions.FinancialCutoverManage)]
    [HttpGet("report")]
    public async Task<ActionResult<FinancialReconciliationReport>> GetReport(
        [FromQuery] DateTimeOffset? asOfUtc,
        CancellationToken cancellationToken)
    {
        var report = await reconciliationService.BuildReportAsync(
            asOfUtc?.ToUniversalTime() ?? DateTimeOffset.UtcNow,
            cancellationToken);
        return Ok(report);
    }

    [Authorize(Policy = Permissions.FinanceRead)]
    [HttpGet("sales/{id:guid}")]
    public async Task<ActionResult<FinancialDocumentReadResult>> GetSalesDocument(
        Guid id,
        CancellationToken cancellationToken) =>
        Ok(await financialReadService.GetSalesDocumentAsync(id, cancellationToken));

    [Authorize(Policy = Permissions.FinanceRead)]
    [HttpGet("purchases/{id:guid}")]
    public async Task<ActionResult<FinancialDocumentReadResult>> GetPurchaseDocument(
        Guid id,
        CancellationToken cancellationToken) =>
        Ok(await financialReadService.GetPurchaseDocumentAsync(id, cancellationToken));

    [Authorize(Policy = Permissions.FinanceRead)]
    [HttpGet("accounts/{id:guid}")]
    public async Task<ActionResult<FinancialAccountReadResult>> GetAccount(
        Guid id,
        [FromQuery] DateTimeOffset? asOfUtc,
        CancellationToken cancellationToken) =>
        Ok(await financialReadService.GetAccountAsync(
            id,
            asOfUtc?.ToUniversalTime() ?? DateTimeOffset.UtcNow,
            cancellationToken));
}
