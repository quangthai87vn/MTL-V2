using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Identity;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Voice;

public static class VoiceSetup
{
    public static void Add(IServiceCollection services)
    {
        services.AddHttpClient("Voice.OpenAI", c => {
            c.BaseAddress = new Uri("https://api.openai.com/v1/");
            c.Timeout = TimeSpan.FromSeconds(40);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
          .RemoveAllLoggers();
        services.AddScoped<VoiceService>();
        services.AddScoped<IPhoneRecognizer>(provider => provider.GetRequiredService<VoiceService>());
        services.AddSingleton<Wake>();
        services.AddHostedService<VoiceWorker>();
    }

    public static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    public static bool Can(ClaimsPrincipal p) => p.HasClaim("permission",Permissions.SalesManage)
        && p.HasClaim("permission",Permissions.SalesRead) && p.HasClaim("permission",Permissions.CustomersRead);

    public static async Task<ClaimsPrincipal?> Principal(IServiceProvider sp, Guid company, Guid actor, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        var u = await db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id==actor && x.CompanyId==company &&
            x.IsActive && !x.MustChangePassword,ct);
        if (u == null || u.LockoutEnd > DateTimeOffset.UtcNow) return null;
        var p = await sp.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(u);
        return Can(p) ? p : null;
    }
}

public sealed class Wake
{
    private readonly SemaphoreSlim signal = new(0,1);
    private readonly SemaphoreSlim prints = new(0,1);
    public void Pulse(bool print=false) { try { (print?prints:signal).Release(); } catch (SemaphoreFullException) {} }
    public Task WaitPrint(CancellationToken ct) => prints.WaitAsync(TimeSpan.FromSeconds(6),ct);
    public Task Wait(CancellationToken ct) => signal.WaitAsync(TimeSpan.FromSeconds(4),ct);
}

public sealed class VoiceError(string message, int status=400) : Exception(message)
{
    public int Status => status;
}

public sealed class VoiceErrorsAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        var e = context.Exception as VoiceError;
        context.Result = new ObjectResult(new { message=e?.Message ??
            "Chưa xử lý được. Kiểm tra nháp và kết nối hoặc nhập tay." }) { StatusCode=e?.Status ?? 409 };
        context.ExceptionHandled=true;
    }
}

public sealed record VoiceOptions(bool Pwa=false, bool ZaloText=false, bool ZaloVoice=false, bool DirectPrint=false,
    string Speech="gpt-transcribe", string Extract="gpt-6-luna", int MaxSeconds=60, decimal Budget=5m,
    decimal PerMinute=0.0045m, decimal PerMillionIn=0.10m, decimal PerMillionOut=0.50m, bool Hints=true, bool PhoneOcr=false)
{
    public void Check()
    {
        if (Speech is not ("gpt-transcribe" or "gpt-4o-mini-transcribe" or "gpt-4o-transcribe") ||
            Extract is not ("gpt-6-luna" or "gpt-4.1-mini" or "gpt-4.1-nano" or "gpt-5-mini") ||
            MaxSeconds is < 5 or > 60 || Budget is < 0 or > 10000 ||
            new[]{PerMinute,PerMillionIn,PerMillionOut}.Any(x=>x is < 0.0001m or > 1000m))
            throw new VoiceError("Kiểm tra model, đơn giá, ngân sách và giới hạn 5–60 giây.");
    }
}

public sealed partial class VoiceService(AppDbContext db, ICurrentUser user, IDataProtectionProvider keys,
    IHttpClientFactory clients, IConfiguration config, Wake wake, IServiceProvider services)
{
    public Guid Company => user.CompanyId ?? throw new UnauthorizedAccessException();
    public Guid Actor => user.UserId ?? throw new UnauthorizedAccessException();
    public bool HasCdn => !string.IsNullOrWhiteSpace(config["Voice:CdnHosts"]);
    public static DateTimeOffset Now => DateTimeOffset.UtcNow;
    public static DateTimeOffset Month => new DateTimeOffset(Now.ToOffset(TimeSpan.FromHours(7)).Date.AddDays(
        1-Now.ToOffset(TimeSpan.FromHours(7)).Day), TimeSpan.FromHours(7)).ToUniversalTime();
    public VoiceRecord New(string kind,string key,string channel="PWA") => new() {
        CompanyId=Company, Actor=Actor, Kind=kind, Key=key, Channel=channel
    };
    public static IDataProtector Protector(IDataProtectionProvider provider, VoiceRecord r) =>
        provider.CreateProtector("MTL.Voice.v1", r.CompanyId.ToString(),r.Kind,r.Id.ToString());
    public T Read<T>(VoiceRecord r) => JsonSerializer.Deserialize<T>(Protector(keys,r).Unprotect(r.Payload))!;
    public void Seal<T>(VoiceRecord r,T data) => r.Payload=Protector(keys,r).Protect(JsonSerializer.Serialize(data));
    public async Task<VoiceOptions> Options(CancellationToken ct) =>
        (await db.VoiceRecords.AsNoTracking().SingleOrDefaultAsync(r=>r.Kind=="Settings",ct)) is {} r ?
            JsonSerializer.Deserialize<VoiceOptions>(r.Payload)! : new();
    public async Task<VoiceOptions> Require(string channel,CancellationToken ct)
    {
        var o=await Options(ct);
        if (!(channel switch { "PWA"=>o.Pwa, "ZaloText"=>o.ZaloText, "ZaloVoice"=>o.ZaloVoice, "Test"=>true, _=>false }))
            throw new VoiceError("Kênh AI đang tắt. Có thể tiếp tục nhập tay.",403);
        return o;
    }
}
