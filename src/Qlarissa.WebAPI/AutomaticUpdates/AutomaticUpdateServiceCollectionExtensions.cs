using Microsoft.Extensions.Options;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;
using Qlarissa.Application.Updates;

namespace Qlarissa.WebAPI.AutomaticUpdates;

public static class AutomaticUpdateServiceCollectionExtensions
{
    /// <summary>
    /// Registers the update services (always, as manual updates share the lock and connectivity monitor) and, unless
    /// <c>AutomaticSecurityUpdates:Enabled</c> is false, the hosted service. Requires <see cref="IConnectivityProbe"/>,
    /// the scoped repositories and <see cref="Application.Interfaces.ISecurityManager"/> to be registered separately.
    /// </summary>
    public static IServiceCollection AddAutomaticSecurityUpdates(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AutomaticSecurityUpdateOptions>()
            .Bind(configuration.GetSection(AutomaticSecurityUpdateOptions.SectionName))
            .Validate(options => !options.GetErrors().Any(), "AutomaticSecurityUpdates configuration is invalid.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<AutomaticSecurityUpdateOptions>>().Value);
        services.AddSingleton<INetworkConnectivityMonitor>(sp => new NetworkConnectivityMonitor(
            sp.GetRequiredService<IConnectivityProbe>(),
            sp.GetRequiredService<AutomaticSecurityUpdateOptions>(),
            logger: sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<NetworkConnectivityMonitor>>()));
        services.AddSingleton<ISecurityUpdateLock, SecurityUpdateLock>();
        services.AddSingleton<IUpdateScopeFactory, Qlarissa.Infrastructure.ServiceUpdateScopeFactory>();
        services.AddSingleton<AutomaticSecurityUpdateRunner>();
        services.AddSingleton<AlwaysOpenExchangeUpdater>();
        services.AddSingleton<AlwaysOpenUpdateScheduler>();
        services.AddSingleton<ExchangeTransitionOutboxProcessor>();
        if (configuration.GetValue("AutomaticSecurityUpdates:Enabled", true))
            services.AddHostedService<AutomaticSecurityUpdateHostedService>();
        return services;
    }
}
