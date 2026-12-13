using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Qlarissa.Application;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Updates;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.WebAPI.AutomaticUpdates;

namespace Qlarissa.WebAPI.Tests;

/// <summary>Runs the real hosted-service wiring (the same registration Program.cs uses) against mocked repositories, upstream and probe.</summary>
public class AutomaticUpdateHostedServiceTests
{
    private static readonly DateOnly LastDate = new(2026, 1, 10);

    private static async Task<WebApplication> StartAsync(
        bool enabled,
        Mock<ISecurityRepository> securities,
        Mock<IExchangeRepository> exchanges,
        Mock<IExchangeTransitionOutboxRepository> outbox,
        Mock<IMarketDataClient> market,
        bool online = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["PythonServices:Enabled"] = "false";
        builder.Configuration["AutomaticSecurityUpdates:Enabled"] = enabled ? "true" : "false";
        builder.Configuration["AutomaticSecurityUpdates:OutboxPollInterval"] = "00:00:01";
        builder.Configuration["AutomaticSecurityUpdates:BatchSize"] = "1";
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var probe = new Mock<IConnectivityProbe>();
        probe.Setup(p => p.IsReachableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(online);
        builder.Services.AddSingleton(probe.Object);
        builder.Services.AddSingleton(securities.Object);
        builder.Services.AddSingleton(exchanges.Object);
        builder.Services.AddSingleton(outbox.Object);
        builder.Services.AddSingleton(market.Object);
        builder.Services.AddSingleton(Mock.Of<ICurrencyRepository>());
        builder.Services.AddSingleton(Mock.Of<ILivePriceService>());
        builder.Services.AddScoped<ISecurityManager, SecurityManager>();
        builder.Services.AddAutomaticSecurityUpdates(builder.Configuration);
        var app = builder.Build();
        await app.StartAsync();
        return app;
    }

    private static Mock<ISecurityRepository> Securities(params (int exchange, int[] ids)[] map)
    {
        var repo = new Mock<ISecurityRepository>();
        repo.Setup(r => r.GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => new ISecurityRepository.SecuritySymbolAndLastDataPointDate("S" + id, LastDate));
        repo.Setup(r => r.GetSecurityIdsOfExchangeAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int ex, int after, int take, CancellationToken _) =>
                map.Where(m => m.exchange == ex).SelectMany(m => m.ids).Where(i => i > after).OrderBy(i => i).Take(take).ToList());
        repo.Setup(r => r.UpdateSecurityAsync(It.IsAny<Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase>(), It.IsAny<CancellationToken>(), It.IsAny<OutboxProgress?>()))
            .ReturnsAsync(FluentResults.Result.Ok());
        return repo;
    }

    // Securities whose id ends in 0 have no new daily history (the usual outcome right after a close); others return a new point.
    private static Mock<IMarketDataClient> Market()
    {
        var market = new Mock<IMarketDataClient>();
        market.Setup(m => m.GetSecurityWithHistoryFromDateAsync(It.IsAny<string>(), LastDate.AddDays(1), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string symbol, DateOnly _, CancellationToken _) => new Stock
            {
                Symbol = symbol,
                PriceHistory = symbol.EndsWith('0') ? [] : [new DailyPrice { Date = LastDate.AddDays(1), Average = 5 }]
            });
        return market;
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
            await Task.Delay(20);
        Assert.True(condition(), "Timed out waiting for the automatic update.");
    }

    [Fact]
    public async Task HostedService_UpdatesAlwaysOpenAndOutboxSecurities_NoNewHistoryDoesNotBlockTheRest()
    {
        var securities = Securities((1, [10, 11, 12]), (2, [20, 21]));
        var exchanges = new Mock<IExchangeRepository>();
        exchanges.Setup(e => e.GetStateSummariesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ExchangeStateSummary> { new(1, "CRYPTO", MarketState.Regular, false, MarketState.Regular) });
        var outbox = new Mock<IExchangeTransitionOutboxRepository>();
        var pending = true;
        outbox.Setup(o => o.GetOldestPendingAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => pending ? new PendingExchangeTransition(5, 2, "NMS", 0) : null);
        outbox.Setup(o => o.CompleteAsync(5, It.IsAny<CancellationToken>())).Callback(() => pending = false).Returns(Task.CompletedTask);

        await using var app = await StartAsync(true, securities, exchanges, outbox, Market());
        await WaitForAsync(() => !pending);

        // Scheduled path: 10 had no new history, yet 11 and 12 were still processed.
        foreach (var symbol in new[] { "S11", "S12", "S21" })
            securities.Verify(r => r.UpdateSecurityAsync(It.Is<Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase>(s => s.Symbol == symbol), It.IsAny<CancellationToken>(), It.IsAny<OutboxProgress?>()), Times.AtLeastOnce);
        // Neither no-op security was written.
        securities.Verify(r => r.UpdateSecurityAsync(It.Is<Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase>(s => s.Symbol == "S10" || s.Symbol == "S20"), It.IsAny<CancellationToken>(), It.IsAny<OutboxProgress?>()), Times.Never);
        // Outbox path: the no-op security 20 advanced the cursor explicitly, the updated one 21 carried the progress in its write.
        outbox.Verify(o => o.AdvanceAsync(5, 20, It.IsAny<CancellationToken>()), Times.Once);
        securities.Verify(r => r.UpdateSecurityAsync(It.Is<Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase>(s => s.Symbol == "S21"), It.IsAny<CancellationToken>(), It.Is<OutboxProgress?>(p => p != null && p.OutboxId == 5)), Times.Once);
        outbox.Verify(o => o.AdvanceAsync(5, 21, It.IsAny<CancellationToken>()), Times.Never);
        // The no-op did not mark anything as successfully updated through the history path.
        securities.Verify(r => r.UpdateSecurityAsync(It.Is<Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase>(s => s.Symbol == "S10"), It.IsAny<CancellationToken>(), null), Times.Never);

        await app.StopAsync();
    }

    [Fact]
    public async Task HostedService_WhenDisabled_DoesNothing()
    {
        var securities = Securities((1, [11]));
        var exchanges = new Mock<IExchangeRepository>();
        var outbox = new Mock<IExchangeTransitionOutboxRepository>();

        await using var app = await StartAsync(false, securities, exchanges, outbox, Market());
        await Task.Delay(300);

        exchanges.VerifyNoOtherCalls();
        outbox.VerifyNoOtherCalls();
        await app.StopAsync();
    }

    [Fact]
    public async Task HostedService_WhenOffline_PausesAndDoesNotCallTheUpstream()
    {
        var securities = Securities((1, [11]));
        var exchanges = new Mock<IExchangeRepository>();
        var outbox = new Mock<IExchangeTransitionOutboxRepository>();
        outbox.Setup(o => o.GetOldestPendingAsync(It.IsAny<CancellationToken>())).ReturnsAsync((PendingExchangeTransition?)null);
        var market = Market();

        await using var app = await StartAsync(true, securities, exchanges, outbox, market, online: false);
        await Task.Delay(400);

        exchanges.Verify(e => e.GetStateSummariesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        market.VerifyNoOtherCalls();
        await app.StopAsync(); // shutdown is not blocked by the offline wait
    }
}
