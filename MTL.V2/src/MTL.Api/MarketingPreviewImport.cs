using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MTL.Api.Controllers;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

// Local CLI only. Keep the actor empty for system imports rather than attributing them to an employee.
internal sealed class MarketingPreviewImport(Guid companyId) : ICurrentUser
{
    public Guid? CompanyId => companyId;
    public Guid? UserId => null;
    public string? Email => null;
    public bool IsAuthenticated => false;

    public static async Task RunAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var seed = provider.GetRequiredService<IOptions<SeedOptions>>().Value;
        var db = provider.GetRequiredService<AppDbContext>();
        if (!seed.CreatePreviewCashAccount || !Console.IsInputRedirected ||
            db.Database.GetDbConnection().Database?.Contains("preview", StringComparison.OrdinalIgnoreCase) != true)
            throw new InvalidOperationException("Chỉ nhập bằng lệnh trên cơ sở dữ liệu preview.");
        var id = await db.Companies.IgnoreQueryFilters().Where(x => x.Code == seed.CompanyCode && !x.IsDeleted)
            .Select(x => x.Id).SingleAsync();
        var system = new MarketingPreviewImport(id);
        await using var context = new AppDbContext(provider.GetRequiredService<DbContextOptions<AppDbContext>>(),system);
        var api = new MarketingController(context,system,provider.GetRequiredService<IHttpClientFactory>(),
            provider.GetRequiredService<IConfiguration>());
        var rows = JsonSerializer.Deserialize<MarketingController.Draft[]>(await Console.In.ReadToEndAsync(),
            JsonSerializerOptions.Web) ?? throw new InvalidDataException();
        if(await api.Save(rows,default,true) is not OkObjectResult result)
            throw new InvalidDataException("Kiểm tra dữ liệu chuyển lịch.");
        Console.WriteLine(JsonSerializer.Serialize(result.Value));
    }
}