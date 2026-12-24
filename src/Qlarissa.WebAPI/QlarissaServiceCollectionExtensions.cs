using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Qlarissa.Application.Interfaces.Authorization;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;
using Qlarissa.Infrastructure.Authorization;
using Qlarissa.Infrastructure.DB;
using Qlarissa.Infrastructure.DB.Repositories;
using Qlarissa.Infrastructure.PyFinance;
using Qlarissa.Infrastructure.PyFinance.Options;
using Qlarissa.WebAPI.AutomaticUpdates;
using Qlarissa.WebAPI.PythonServices;
using ZiggyCreatures.Caching.Fusion;

namespace Qlarissa.WebAPI;

/// <summary>
/// The application's service registrations, grouped by concern. <see cref="Program.Main"/> calls them in a fixed order;
/// keep it, because hosted services start in registration order.
/// </summary>
public static class QlarissaServiceCollectionExtensions
{
    public static IServiceCollection AddQlarissaCaches(this IServiceCollection services)
    {
        services.AddFusionCache()
            .TryWithAutoSetup()
            .WithDefaultEntryOptions(options => options.SetMemoryCacheDuration(TimeSpan.FromMinutes(30)));

        services.AddFusionCache("SearchCache")
            .WithMemoryCache(new MemoryCache(new MemoryCacheOptions
            {
                // Up to 10000 search queries with their results. Requires every cache entry to set its Size.
                SizeLimit = 10000,
                CompactionPercentage = 0.20
            }))
            .WithDefaultEntryOptions(options => options.SetMemoryCacheDuration(TimeSpan.FromMinutes(30)));

        return services;
    }

    public static IServiceCollection AddDisplaySettingsOptions(this IServiceCollection services, IConfiguration configuration) =>
        services.AddValidatedOptions<DisplaySettingsOptions>(configuration, DisplaySettingsOptions.SectionName,
            options => options.IsValid, "DisplaySettings configuration contains an invalid limit.");

    public static IServiceCollection AddAuthTokenOptions(this IServiceCollection services, IConfiguration configuration) =>
        services.AddValidatedOptions<AuthTokenOptions>(configuration, AuthTokenOptions.SectionName,
            options => options.IsValid, "JWT lifetime settings contain an invalid limit.");

    public static IServiceCollection AddUserIdentity(this IServiceCollection services)
    {
        services.AddIdentityCore<Domain.QlarissaUser>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddSignInManager()
            .AddUserManager<UserManager<Domain.QlarissaUser>>()
            .AddDefaultTokenProviders();
        return services;
    }

    /// <summary>Application managers with their repositories, plus the automatic security updates.</summary>
    public static IServiceCollection AddApplicationServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IJwtService, JwtService>();

        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<Application.Interfaces.IQlarissaUserManager, Application.QlarissaUserManager>();

        services.AddScoped<ISecurityRepository, SecurityRepository>();
        services.AddScoped<Application.Interfaces.ISecurityManager, Application.SecurityManager>();

        services.AddScoped<ICurrencyRepository, CurrencyRepository>();
        services.AddScoped<Application.Interfaces.ICurrencyManager, Application.CurrencyManager>();

        services.AddScoped<IWatchlistRepository, WatchlistRepository>();
        services.AddScoped<Application.Interfaces.IWatchlistManager, Application.WatchlistManager>();

        services.AddValidatedOptions<ExchangeHistoryOptions>(configuration, ExchangeHistoryOptions.SectionName,
            options => options.IsValid, "ExchangeHistory configuration contains an invalid limit.");
        services.AddScoped<IExchangeRepository, ExchangeRepository>();
        services.AddScoped<IExchangeTransitionOutboxRepository, ExchangeTransitionOutboxRepository>();

        services.AddHttpClient<Application.Updates.IConnectivityProbe, Infrastructure.HttpConnectivityProbe>();
        services.AddAutomaticSecurityUpdates(configuration);
        services.AddScoped<Application.Interfaces.IExchangeManager, Application.ExchangeManager>();

        services.AddScoped<ISettingsRepository, SettingsRepository>();
        services.AddScoped<Application.Interfaces.ISettingsManager, Application.SettingsManager>();

        services.AddValidatedOptions<DataCorrectionOptions>(configuration, DataCorrectionOptions.SectionName,
            options => options.IsValid,
            $"DataCorrection:MaxMessageLength must be between 1 and {DataCorrectionOptions.LargestAllowedMaxMessageLength}.");
        services.AddScoped<IDataCorrectionRepository, DataCorrectionRepository>();
        services.AddScoped<Application.Interfaces.IDataCorrectionManager, Application.DataCorrectionManager>();

        return services;
    }

    /// <summary>The PyFinance market data client, its HTTP clients and the supervised Python services behind them.</summary>
    public static IServiceCollection AddMarketData(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PyFinanceOptions>(configuration.GetSection("PyFinance"));
        services.AddPythonServices(configuration);

        services.AddHttpClient("PyFinanceSearch", (serviceProvider, client) =>
            client.BaseAddress = new Uri(GetPyFinanceOptions(serviceProvider).SearchAPI.BaseUrl));
        services.AddHttpClient("PyFinanceMarketData", (serviceProvider, client) =>
            client.BaseAddress = new Uri(GetPyFinanceOptions(serviceProvider).MarketDataAPI.BaseUrl));

        services.AddScoped<Application.Interfaces.ExternalAPI.IMarketDataClient, PyFinanceClient>();
        return services;
    }

    /// <summary>MVC controllers, ProblemDetails error responses and the OpenAPI/Swagger documents.</summary>
    public static IServiceCollection AddApiControllers(this IServiceCollection services)
    {
        services.AddControllers()
            .AddJsonOptions(options => Program.ConfigureGraphSettingsJson(options.JsonSerializerOptions));
        services.AddApiProblemDetails();
        // Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
        services.AddOpenApi();
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen();
        return services;
    }

    /// <summary>
    /// Binds the options to a configuration section, validates them at startup and also registers the options value itself,
    /// so it can be injected without IOptions.
    /// </summary>
    private static IServiceCollection AddValidatedOptions<TOptions>(this IServiceCollection services, IConfiguration configuration,
        string sectionName, Func<TOptions, bool> isValid, string invalidMessage) where TOptions : class
    {
        services.AddOptions<TOptions>()
            .Bind(configuration.GetSection(sectionName))
            .Validate(isValid, invalidMessage)
            .ValidateOnStart();
        services.AddSingleton(serviceProvider => serviceProvider.GetRequiredService<IOptions<TOptions>>().Value);
        return services;
    }

    private static PyFinanceOptions GetPyFinanceOptions(IServiceProvider serviceProvider) =>
        serviceProvider.GetRequiredService<IOptions<PyFinanceOptions>>().Value;
}
