using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Infrastructure.PyFinance;
using Qlarissa.WebAPI.LivePrices;

namespace Qlarissa.WebAPI.Tests;

public class LivePriceRegistrationTests
{
    private static ServiceCollection Register(string? enabled)
    {
        var values = new Dictionary<string, string?>();
        if (enabled is string)
            values["LivePrices:Enabled"] = enabled;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLivePrices(configuration);
        return services;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("true")]
    public void EnabledOrDefault_RegistersTheYahooWorkerAndBroadcaster(string? enabled)
    {
        var services = Register(enabled);

        Assert.Equal(2, services.Count(d => d.ServiceType == typeof(IHostedService)));
        Assert.Contains(services, d => d.ServiceType == typeof(YahooLivePriceService));
        Assert.Contains(services, d => d.ServiceType == typeof(LivePriceBroadcaster));
        Assert.Contains(services, d => d.ServiceType == typeof(ILivePriceService));
    }

    [Fact]
    public async Task Disabled_StartsNoBackgroundServices_AndProvidesAHarmlessLivePriceService()
    {
        var services = Register("false");

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(YahooLivePriceService));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(LivePriceBroadcaster));

        await using var provider = services.BuildServiceProvider();
        var live = provider.GetRequiredService<ILivePriceService>();
        Assert.IsType<DisabledLivePriceService>(live);
        await live.SubscribeAsync(["AAPL"]);
        Assert.Empty(live.GetLatestPrices());
        Assert.Empty(live.GetPrices(["AAPL"]));
    }
}
