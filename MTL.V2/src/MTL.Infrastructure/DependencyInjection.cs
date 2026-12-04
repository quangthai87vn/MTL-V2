using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MTL.Application.Financial;
using MTL.Infrastructure.Financial;
using MTL.Infrastructure.Identity;
using MTL.Infrastructure.Integrations.WooCommerce;
using MTL.Infrastructure.Persistence;
using MTL.Infrastructure.Security;

namespace MTL.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Database")
            ?? throw new InvalidOperationException("ConnectionStrings:Database is required.");

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddScoped<ISecretProtector, SecretProtector>();
        services.AddSingleton<IFinancialClock, SystemFinancialClock>();
        services.AddSingleton<IValidateOptions<FinancialCoreOptions>, FinancialCoreOptionsValidator>();
        services.AddScoped<IFinancialAuthorization, FinancialAuthorization>();
        services.AddScoped<ILegacyFinancialWriteGuard, LegacyFinancialWriteGuard>();
        services.AddScoped<IFinancialReadService, FinancialReadService>();
        services.AddScoped<IFinancialDocumentPaymentGateway, FinancialDocumentPaymentGateway>();
        services.AddScoped<IFinancialReconciliationService, FinancialReconciliationService>();
        services.AddScoped<IFinancialCommandExecutor, FinancialCommandExecutor>();
        services.AddScoped<IFinancialPeriodGuard, FinancialPeriodGuard>();
        services.AddScoped<IFinancialLockManager, FinancialLockManager>();
        services.AddScoped<IFinancialPostingService, FinancialPostingService>();
        services.AddScoped<FinancialPositionReader>();
        services.AddScoped<IPaymentService, PaymentService>();
        services.AddScoped<IPaymentAllocationService, PaymentAllocationService>();
        services.AddScoped<IPaymentAdjustmentService, PaymentAdjustmentService>();
        services.AddScoped<IInternalTransferService, InternalTransferService>();
        services.AddScoped<IRevenueRecognitionService, RevenueRecognitionService>();
        services.AddScoped<IFinancialPeriodService, FinancialPeriodService>();

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)));

        services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                options.SignIn.RequireConfirmedEmail = false;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddClaimsPrincipalFactory<ApplicationClaimsPrincipalFactory>()
            .AddDefaultTokenProviders();

        services.Configure<SeedOptions>(configuration.GetSection(SeedOptions.SectionName));
        services.AddScoped<DatabaseInitializer>();

        services.AddHttpClient<IWooProductSyncService, WooProductSyncService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MTL-V2/1.0");
        });

        services.AddHttpClient<IWooMediaService, WooMediaService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(90);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MTL-V2/1.0");
        });

        return services;
    }
}

