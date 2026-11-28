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
        Assert.Equal(new[] { 3, 1, 5, 2, 4 }, unfiltered!.PriceHistory.Select(point => point.Date.Day));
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

    private static SecurityManager CreateManager(ISecurityRepository repository) => new(
        repository,
        Mock.Of<ICurrencyRepository>(),
        Mock.Of<IMarketDataClient>(),
        Mock.Of<ILivePriceService>());
}
