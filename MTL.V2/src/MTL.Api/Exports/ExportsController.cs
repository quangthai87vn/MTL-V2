using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using MTL.Domain.Identity;
using MTL.Infrastructure.Identity;

namespace MTL.Api.Exports;

internal sealed record Access(Guid User, Guid Company, bool Phone, bool Cost, bool Serial, bool Admin, bool Invoice = false)
{
    public static async Task<Access?> Read(IServiceProvider services, Guid id, Guid company, string kind)
    {
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var person = await users.FindByIdAsync(id.ToString());
        if (person == null || !person.IsActive || person.MustChangePassword || person.CompanyId != company ||
            await users.IsLockedOutAsync(person)) return null;
        var principal = await services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(person);
        bool Can(string permission) => principal.HasClaim("permission", permission);
        if (kind == "quotes" && !services.GetRequiredService<IConfiguration>().GetValue<bool>("Quotes:Enabled")) return null;
        if (!Can(kind switch { "quotes" => Permissions.QuotesRead, "products" => Permissions.ProductsRead, "trade" => Permissions.TradeInsRead, _ => Permissions.SalesRead })) return null;
        return new(id, company, Can(Permissions.CustomersRead), Can(Permissions.FinanceRead) && Can(Permissions.ProductsManage),
            Can(Permissions.InventoryRead), principal.IsInRole(SystemRoles.Administrator), kind == "quotes" && Can(Permissions.SalesRead));
    }
}

[ApiController, Authorize, Route("api/exports"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ExportsController(ICurrentUser user, ExcelJobs jobs) : ControllerBase
{
    [HttpPost("preview")]
    public Task<IActionResult> Preview(ExportRequest request) => Submit(request, true);

    [HttpPost]
    public Task<IActionResult> Create(ExportRequest request) => Submit(request, false);

    private async Task<IActionResult> Submit(ExportRequest request, bool preview)
    {
        if (!request.Valid) return BadRequest(new { message = "EXCEL_FILTER · Kiểm tra phạm vi và bộ lọc." });
        var access = await Access.Read(HttpContext.RequestServices, user.UserId!.Value, user.CompanyId!.Value, request.Kind);
        if (access == null || request.Scope == "all" && !access.Admin) return Forbid();
        if (!preview)
        {
            var job = jobs.Add(access, request);
            return job == null ? StatusCode(429, new { message = "EXCEL_BUSY · Thử lại sau." }) : Accepted(job.Info);
        }
        try
        {
            var count = await HttpContext.RequestServices.GetRequiredService<Lists>().Run(request, access, null, HttpContext.RequestAborted);
            return Ok(new { count });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        { return BadRequest(new { message = "EXCEL_FILTER · Kiểm tra lại bộ lọc." }); }
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> FileOrStatus(Guid id, bool download = false)
    {
        var job = jobs.Get(id);
        if (job == null || job.Access.User != user.UserId || job.Access.Company != user.CompanyId) return NotFound();
        if (job.Access != await Access.Read(HttpContext.RequestServices, job.Access.User, job.Access.Company, job.Request.Kind)) return Forbid();
        if (!download) return Ok(job.Info);
        if (job.State != "ready" || !System.IO.File.Exists(job.Path)) return NotFound();
        return File(new FileStream(job.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", job.Name);
    }
}
