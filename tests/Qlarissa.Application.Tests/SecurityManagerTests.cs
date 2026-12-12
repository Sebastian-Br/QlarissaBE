using Moq;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Application.Repositories;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.Domain.Settings;
using Qlarissa.Domain.Settings.Graph;

namespace Qlarissa.Application.Tests;

public class SecurityManagerTests
{
    [Theory]
    [InlineData(null, null, new[] { 3, 1, 5, 2, 4 })]
    [InlineData(2, null, new[] { 3, 5, 2, 4 })]
    [InlineData(null, 4, new[] { 3, 1, 2, 4 })]
    [InlineData(2, 4, new[] { 3, 2, 4 })]
    [InlineData(3, 3, new[] { 3 })]
    [InlineData(5, 2, new int[0])]
    public async Task GetSecurityAsync_FiltersInclusiveBoundsWithoutChangingOrderOrCache(int? start, int? end, int[] expectedDays)
    {
        var security = new Stock
        {
            Id = 42,
            Symbol = "TEST",
            ISIN = "isin",
            PriceHistory = new[] { 3, 1, 5, 2, 4 }.Select(day => new DailyPrice { Date = new DateOnly(2025, 1, day) }).ToArray()
        };
        var repository = new Mock<ISecurityRepository>();
        repository.Setup(repo => repo.GetSecurityFromCacheAsync(42, It.IsAny<CancellationToken>())).ReturnsAsync(security);
        var manager = CreateManager(repository.Object);
        var settings = new SecurityGraphSettings
        {
            Bounds = new Bounds
            {
                StartDate = start is null ? null : new DateOnly(2025, 1, start.Value),
                EndDate = end is null ? null : new DateOnly(2025, 1, end.Value)
            }
        };

        var result = Assert.IsType<Stock>(await manager.GetSecurityAsync(42, settings, CancellationToken.None));
        Assert.Equal(expectedDays, result.PriceHistory.Select(point => point.Date.Day));
        Assert.Equal("TEST", result.Symbol);
        Assert.Equal("isin", result.ISIN);
        var unfiltered = await manager.GetSecurityAsync(42, null, CancellationToken.None);
        Assert.Same(security, unfiltered);
        Assert.Equal([3, 1, 5, 2, 4], unfiltered!.PriceHistory.Select(point => point.Date.Day));
    }

    [Fact]
    public async Task GetSecurityAsync_NullBoundsDoesNotFilterAndMissingSecurityReturnsNull()
    {
        var security = new Stock { PriceHistory = [new DailyPrice { Date = new DateOnly(2025, 1, 1) }] };
        var repository = new Mock<ISecurityRepository>();
        repository.Setup(repo => repo.GetSecurityFromCacheAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(security);
        var manager = CreateManager(repository.Object);

        Assert.Same(security, await manager.GetSecurityAsync(1, new SecurityGraphSettings(), CancellationToken.None));
        Assert.Null(await manager.GetSecurityAsync(2, new SecurityGraphSettings { Bounds = new Bounds { StartDate = new DateOnly(2025, 1, 1) } }, CancellationToken.None));
    }

    private static (Mock<ISecurityRepository> repo, Mock<IMarketDataClient> client, Mock<Updates.INetworkConnectivityMonitor> net, SecurityManager manager) UpdateSetup(DateOnly lastDate, bool online = true)
    {
        var repo = new Mock<ISecurityRepository>();
        repo.Setup(r => r.GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(1))
            .ReturnsAsync(new ISecurityRepository.SecuritySymbolAndLastDataPointDate("TEST", lastDate));
        var client = new Mock<IMarketDataClient>();
        var net = new Mock<Updates.INetworkConnectivityMonitor>();
        net.Setup(n => n.IsOnlineAsync(It.IsAny<CancellationToken>())).ReturnsAsync(online);
        return (repo, client, net, CreateManager(repo.Object, client.Object, net.Object));
    }

    [Fact]
    public async Task UpdateSecurityAsync_EmptyHistory_ReportsNoNewHistoryAndWritesNothing()
    {
        var (repo, client, _, manager) = UpdateSetup(new DateOnly(2025, 1, 10));
        client.Setup(c => c.GetSecurityWithHistoryFromDateAsync("TEST", new DateOnly(2025, 1, 11), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Stock { Symbol = "TEST", PriceHistory = [] });

        var result = await manager.UpdateSecurityAsync(1, null, CancellationToken.None);

        Assert.True(result.IsFailed);
        Assert.True(result.HasError<Updates.NoNewHistoryError>());
        repo.Verify(r => r.UpdateSecurityAsync(It.IsAny<Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase>(), It.IsAny<CancellationToken>(), It.IsAny<Updates.OutboxProgress?>()), Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateSecurityAsync_InvalidLastDate_FailsWithoutCallingUpstream(bool max)
    {
        var (_, client, _, manager) = UpdateSetup(max ? DateOnly.MaxValue : default);

        var result = await manager.UpdateSecurityAsync(1, null, CancellationToken.None);

        Assert.True(result.IsFailed);
        client.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpdateSecurityAsync_Offline_ReportsNetworkUnavailableWithoutCallingUpstream()
    {
        var (_, client, _, manager) = UpdateSetup(new DateOnly(2025, 1, 10), online: false);

        var result = await manager.UpdateSecurityAsync(1, null, CancellationToken.None);

        Assert.True(result.HasError<Updates.NetworkUnavailableError>());
        client.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpdateSecurityAsync_ConnectionFailure_MapsToNetworkUnavailable()
    {
        var (_, client, net, manager) = UpdateSetup(new DateOnly(2025, 1, 10));
        client.Setup(c => c.GetSecurityWithHistoryFromDateAsync(It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("refused"));

        var result = await manager.UpdateSecurityAsync(1, null, CancellationToken.None);

        Assert.True(result.HasError<Updates.NetworkUnavailableError>());
        net.Verify(n => n.ReportFailure(), Times.Once);
    }

    [Fact]
    public async Task UpdateSecurityAsync_HttpErrorStatus_IsNotTreatedAsNetworkFailure()
    {
        var (_, client, _, manager) = UpdateSetup(new DateOnly(2025, 1, 10));
        client.Setup(c => c.GetSecurityWithHistoryFromDateAsync(It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("bad", null, System.Net.HttpStatusCode.InternalServerError));

        await Assert.ThrowsAsync<HttpRequestException>(() => manager.UpdateSecurityAsync(1, null, CancellationToken.None));
    }

    [Fact]
    public async Task UpdateSecurityAsync_SameSecurityIsSerialized_AndProgressIsForwarded()
    {
        var (repo, client, _, manager) = UpdateSetup(new DateOnly(2025, 1, 10));
        var running = 0;
        var max = 0;
        var progress = new Updates.OutboxProgress(9);
        client.Setup(c => c.GetSecurityWithHistoryFromDateAsync(It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Stock { Symbol = "TEST", PriceHistory = [new DailyPrice { Date = new DateOnly(2025, 1, 11) }] });
        repo.Setup(r => r.UpdateSecurityAsync(It.IsAny<Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase>(), It.IsAny<CancellationToken>(), progress))
            .Returns(async () =>
            {
                max = Math.Max(max, Interlocked.Increment(ref running));
                await Task.Delay(30);
                Interlocked.Decrement(ref running);
                return FluentResults.Result.Ok();
            });

        var results = await Task.WhenAll(manager.UpdateSecurityAsync(1, progress, CancellationToken.None), manager.UpdateSecurityAsync(1, progress, CancellationToken.None));

        Assert.All(results, r => Assert.True(r.IsSuccess));
        Assert.Equal(1, max);
    }

    internal static SecurityManager CreateManager(
        ISecurityRepository repository,
        IMarketDataClient? marketDataClient = null,
        Updates.INetworkConnectivityMonitor? connectivity = null,
        Updates.ISecurityUpdateLock? updateLock = null) => new(
        repository,
        Mock.Of<ICurrencyRepository>(),
        marketDataClient ?? Mock.Of<IMarketDataClient>(),
        Mock.Of<ILivePriceService>(),
        updateLock ?? new Updates.SecurityUpdateLock(),
        connectivity ?? Mock.Of<Updates.INetworkConnectivityMonitor>());
}
