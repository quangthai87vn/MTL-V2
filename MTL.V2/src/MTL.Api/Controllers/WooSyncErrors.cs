using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MTL.Infrastructure.Integrations.WooCommerce;

namespace MTL.Api.Controllers;

// Provide the same response when the failure happens outside the network call
// (for example, while recording the local result after a successful Woo write).
[AttributeUsage(AttributeTargets.Method)]
internal sealed class WooSyncErrorsAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.HttpContext.RequestAborted.IsCancellationRequested) return;
        var fault = WooSyncIssue.From(context.Exception);
        var trace = WooSyncIssue.Trace();
        var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<WooSyncErrorsAttribute>>();
        logger.LogError("Woo sync {Code} trace {TraceId} failure {ErrorType}", fault.Code, trace,
            context.Exception.GetBaseException().GetType().Name);
        context.Result = Response(fault, trace);
        context.ExceptionHandled = true;
    }

    public static ObjectResult Response(WooSyncIssue issue, string? traceId = null)
    {
        var body = new { at = DateTimeOffset.UtcNow, message = issue.Message, code = issue.Code, traceId = traceId ?? WooSyncIssue.Trace(), wooCode = issue.WooCode };
        return issue.Status == 409 ? new ConflictObjectResult(body) : new ObjectResult(body) { StatusCode = issue.Status };
    }
}
