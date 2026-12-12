using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Infrastructure.PyFinance;

/// <summary>Used when LivePrices:Enabled is false: subscriptions are ignored, no connection is made and no prices are ever available.</summary>
public sealed class DisabledLivePriceService : ILivePriceService
{
    public Task SubscribeAsync(IEnumerable<string> symbols, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public IReadOnlyList<LivePrice> GetLatestPrices() => [];

    public IReadOnlyList<LivePrice> GetPrices(IEnumerable<string> symbols) => [];
}
