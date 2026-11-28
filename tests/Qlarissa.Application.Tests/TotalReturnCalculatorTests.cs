using Moq;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Application.Repositories;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.Domain.Settings;
using Qlarissa.Domain.Settings.Graph;

namespace Qlarissa.Application.Tests;

public class TotalReturnCalculatorTests
{
    private static DailyPrice Price(int day, double average) => new() { Date = new DateOnly(2025, 1, day), Average = average };

    private static DividendPayout Payout(int day, double amount) => new() { PayoutDate = new DateOnly(2025, 1, day), PayoutAmount = amount };

    [Fact]
    public void Calculate_NormalizesFirstPointAndReinvestsPayoutOnPayoutDate()
    {
        var result = TotalReturnCalculator.Calculate([Price(1, 50), Price(2, 50), Price(3, 55)], [Payout(2, 2)], 100);

        Assert.Equal([100, 104, 114.4], result.Select(point => point.Value).ToArray(), new DoubleComparer());
        Assert.Equal([50, 50, 55], result.Select(point => point.Average));
    }

    [Fact]
    public void Calculate_UsesCustomBaseAndSortsInput()
    {
        var result = TotalReturnCalculator.Calculate([Price(3, 20), Price(1, 10)], [], 1);

        Assert.Equal([1, 2], result.Select(point => point.Value));
        Assert.Equal([1, 3], result.Select(point => point.Date.Day));
    }

    [Fact]
    public void Calculate_MissingPayoutDateReinvestsAtNextPointAndMultiplePayoutsCombine()
    {
        var result = TotalReturnCalculator.Calculate([Price(1, 100), Price(5, 100), Price(6, 100)], [Payout(3, 1), Payout(4, 1), Payout(20, 5)], 100);

        Assert.Equal([100, 102, 102], result.Select(point => point.Value).ToArray(), new DoubleComparer());
    }

    [Fact]
    public void Calculate_ExcludesPayoutsOnOrBeforeFirstPoint()
    {
        var result = TotalReturnCalculator.Calculate([Price(2, 10), Price(5, 10)], [Payout(1, 5), Payout(2, 5)], 100);

        Assert.Equal([100, 100], result.Select(point => point.Value).ToArray(), new DoubleComparer());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Calculate_InvalidAverageThrowsInsteadOfDroppingPoint(double average)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => TotalReturnCalculator.Calculate([Price(2, 10), Price(3, average)], [], 100));
        Assert.Contains("2025-01-03", exception.Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Calculate_InvalidPayoutThrowsAndZeroPayoutIsHarmless(double amount)
    {
        Assert.Throws<InvalidOperationException>(() => TotalReturnCalculator.Calculate([Price(1, 10), Price(3, 10)], [Payout(2, amount)], 100));
        var result = TotalReturnCalculator.Calculate([Price(1, 10), Price(3, 10)], [Payout(2, 0)], 100);
        Assert.Equal([100, 100], result.Select(point => point.Value).ToArray(), new DoubleComparer());
    }

    [Fact]
    public void Calculate_EmptyAndSinglePoint()
    {
        Assert.Empty(TotalReturnCalculator.Calculate([], [Payout(2, 1)], 100));
        Assert.Equal([100], TotalReturnCalculator.Calculate([Price(1, 7)], [Payout(2, 1)], 100).Select(point => point.Value));
    }

    [Fact]
    public async Task GetSecurityAsync_TotalReturnUsesBoundsEtfDistributionsAndDoesNotMutateCache()
    {
        var etf = new ETF
        {
            Symbol = "ETF",
            PriceHistory = [Price(1, 10), Price(2, 10), Price(3, 10), Price(4, 20)],
            DistributionEvents = [Payout(1, 1), Payout(3, 1)]
        };
        var repository = new Mock<ISecurityRepository>();
        repository.Setup(repo => repo.GetSecurityFromCacheAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(etf);
        var manager = new SecurityManager(repository.Object, Mock.Of<ICurrencyRepository>(), Mock.Of<IMarketDataClient>(), Mock.Of<ILivePriceService>());
        var settings = new SecurityGraphSettings
        {
            AsTotalReturn = true,
            Bounds = new Bounds { StartDate = new DateOnly(2025, 1, 2) }
        };

        var result = Assert.IsType<ETF>(await manager.GetSecurityAsync(1, settings, CancellationToken.None));

        Assert.Empty(result.PriceHistory);
        Assert.Equal([100, 110, 220], result.PriceHistoryAsTotalReturns.Select(point => point.Value).ToArray(), new DoubleComparer());
        Assert.Equal(4, etf.PriceHistory.Count);
        Assert.Empty(etf.PriceHistoryAsTotalReturns);
        Assert.NotSame(etf, result);
    }

    [Fact]
    public async Task GetSecurityAsync_TotalReturnForPriceOnlySecurityNormalizesPrice()
    {
        var crypto = new CryptoCurrency { PriceHistory = [Price(1, 4), Price(2, 6)] };
        var repository = new Mock<ISecurityRepository>();
        repository.Setup(repo => repo.GetSecurityFromCacheAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(crypto);
        var manager = new SecurityManager(repository.Object, Mock.Of<ICurrencyRepository>(), Mock.Of<IMarketDataClient>(), Mock.Of<ILivePriceService>());

        var result = await manager.GetSecurityAsync(1, new SecurityGraphSettings { AsTotalReturn = true, TotalReturnBaseValue = 100 }, CancellationToken.None);

        Assert.Equal([100, 150], result!.PriceHistoryAsTotalReturns.Select(point => point.Value).ToArray(), new DoubleComparer());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            manager.GetSecurityAsync(1, new SecurityGraphSettings { AsTotalReturn = true, TotalReturnBaseValue = 0 }, CancellationToken.None));
    }

    private sealed class DoubleComparer : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) < 1e-9;

        public int GetHashCode(double obj) => 0;
    }
}
