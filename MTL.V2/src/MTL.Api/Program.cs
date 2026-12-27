using System.IO;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using MTL.Api.Controllers;
using MTL.Application.Financial;
using MTL.Domain.Identity;
using MTL.Infrastructure;
using MTL.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
var requireHttps = builder.Configuration.GetValue<bool?>("Security:RequireHttps")
    ?? !builder.Environment.IsDevelopment();
var cookieSecurePolicy = requireHttps
    ? CookieSecurePolicy.Always
    : CookieSecurePolicy.SameAsRequest;

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddOptions<FinancialCoreOptions>()
    .Bind(builder.Configuration.GetSection(FinancialCoreOptions.SectionName))
    .ValidateOnStart();
builder.Services.Configure<RecoveryGatewayOptions>(
    builder.Configuration.GetSection(RecoveryGatewayOptions.SectionName));
builder.Services.AddHttpClient("MarketingLocal", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Marketing:Endpoint"] ??
        (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true"
        ? "http://host.docker.internal:11434/" : "http://127.0.0.1:11434/"));
    client.Timeout = TimeSpan.FromSeconds(100);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("ZaloOA", client => client.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    .RedactLoggedHeaders(["access_token", "secret_key"]);
builder.Services.AddHttpClient("RecoveryAgent", client =>
    client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddSignalR();
builder.Services.AddHttpClient("WooWorker").ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddHostedService<MTL.Api.WooWorker>();
builder.Services.AddHttpClient<MTL.Api.StaffBot.ZaloBotApi>(client =>
    {
        client.Timeout = TimeSpan.FromSeconds(12);
        client.MaxResponseContentBufferSize = 128 * 1024;
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    .RemoveAllLoggers();
builder.Services.AddScoped<MTL.Api.StaffBot.BotOutbox>();
builder.Services.AddScoped<MTL.Api.StaffBot.BotSender>();
builder.Services.AddHostedService<MTL.Api.StaffBot.BotWorker>();
MTL.Api.Voice.VoiceSetup.Add(builder.Services);

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(
        builder.Configuration["DataProtection:KeysPath"] ??
        Path.Combine(builder.Environment.ContentRootPath, "keys")))
    .SetApplicationName("MTL.V2");

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "mtl.v2.auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Events = new CookieAuthenticationEvents
    {
        OnSigningIn = context =>
        {
            context.Properties.Items.TryAdd("mtl.session", Guid.NewGuid().ToString("N"));
            return Task.CompletedTask;
        },
        OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        },
        OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
    };
});

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = "mtl.v2.csrf";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
});

builder.Services.AddSingleton(new MTL.Api.Controllers.BackupTickets(TimeProvider.System));
builder.Services.AddHttpClient("Backup", c=>c.Timeout=TimeSpan.FromMinutes(5))
    .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false, UseProxy=false })
    .RedactLoggedHeaders(["X-Backup"]);
builder.Services.AddScoped<MTL.Api.Exports.Lists>();
builder.Services.AddSingleton<MTL.Api.Exports.ExcelJobs>();
builder.Services.AddHostedService(sp=>sp.GetRequiredService<MTL.Api.Exports.ExcelJobs>());
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
}).AddJsonOptions(options =>
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();

    // Existing invoices only. Do not grant Administrator new catalogue, delete, or settings claims.
    options.AddPolicy(SalesController.InvoiceEditPolicy, policy => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(ctx => ctx.User.HasClaim("permission", Permissions.SalesManage) ||
            (ctx.User.IsInRole(SystemRoles.Administrator) && ctx.User.HasClaim("permission", Permissions.SalesRead))));

    foreach (var permission in Permissions.All)
    {
        options.AddPolicy(permission, policy => policy.RequireClaim("permission", permission));
    }
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

var app = builder.Build();

app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    if (requireHttps)
    {
        app.UseHttpsRedirection();
    }
}

app.UseExceptionHandler();
app.UseRateLimiter();
app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/api/backups"), branch =>
    branch.UseStatusCodePages(async page =>
    {
        var response = page.HttpContext.Response;
        response.Headers.CacheControl = "no-store";
        var message = response.StatusCode switch
        {
            401 or 400 => "BACKUP_SESSION_EXPIRED · Tải lại trang và đăng nhập lại.",
            403 => "BACKUP_FORBIDDEN · Tài khoản không đủ quyền.",
            _ => "BACKUP_DOWNLOAD_FAILED · Yêu cầu không hoàn tất."
        };
        await response.WriteAsJsonAsync(new { message });
    }));
app.UseAuthentication();
app.Use(async (context, next) =>
{
    var passwordChangeRequired = context.User.Identity?.IsAuthenticated == true &&
        context.User.HasClaim("must_change_password", "true");
    var allowedPath = context.Request.Path.StartsWithSegments("/api/auth/me") ||
        context.Request.Path.StartsWithSegments("/api/auth/csrf") ||
        context.Request.Path.StartsWithSegments("/api/auth/logout") ||
        context.Request.Path.StartsWithSegments("/api/auth/change-password") ||
        context.Request.Path.StartsWithSegments("/api/health");

    if (passwordChangeRequired && !allowedPath)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            message = "Bạn phải đổi mật khẩu tạm trước khi tiếp tục."
        });
        return;
    }

    await next();
});
app.UseAuthorization();
app.UseAntiforgery();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapControllers();
app.MapHub<MTL.Api.Controllers.WooProgressHub>("/api/woo-progress");

if (args is ["import-marketing-preview"])
{
    await MarketingPreviewImport.RunAsync(app.Services);
    return;
}

await using (var scope = app.Services.CreateAsyncScope())
{
    var initializer = scope.ServiceProvider.GetRequiredService<DatabaseInitializer>();
    await initializer.InitializeAsync();
}

await app.RunAsync();

public partial class Program
{
}

