using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Infrastructure.PyFinance;
using Qlarissa.Infrastructure.PyFinance.Options;

namespace Qlarissa.WebAPI.LivePrices;

public static class LivePriceServiceCollectionExtensions
{
    /// <summary>
    /// Always registers <see cref="ILivePriceService"/>. The Yahoo WebSocket worker and the SignalR broadcaster are only
    /// registered (and so only started) when LivePrices:Enabled is true (default).
    /// </summary>
    public static IServiceCollection AddLivePrices(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("LivePrices");
        services.Configure<LivePriceOptions>(section);

        if (!section.GetValue("Enabled", true))
        {
            services.AddSingleton<ILivePriceService, DisabledLivePriceService>();
            return services;
        }

        services.AddSingleton<YahooLivePriceService>();
        services.AddSingleton<ILivePriceService>(s => s.GetRequiredService<YahooLivePriceService>());
        services.AddHostedService(s => s.GetRequiredService<YahooLivePriceService>());
        services.AddSingleton<LivePriceBroadcaster>();
        services.AddHostedService(s => s.GetRequiredService<LivePriceBroadcaster>());
        return services;
    }
}
