using Moq;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Application.Repositories;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.Domain.Settings;
using Qlarissa.Domain.Settings.Graph;

namespace Qlarissa.Application.Tests;

public class TotalReturnCalculatorTests
{
    private static DailyPrice Price(int day, double average) => new() { Date = new DateOnly(2025, 1, day), Average = average };

    private static DividendPayout Payout(int day, double amount) => new() { PayoutDate = new DateOnly(2025, 1, day), PayoutAmount = amount };

    private static DateOnly D(int day) => new(2025, 1, day);

    private static Stock StockOf(DailyPrice[] prices, DividendPayout[] payouts) => new() { Symbol = "S", PriceHistory = prices, DividendPayouts = payouts };

    // The previous filter-first semantics: filter prices to the bounds, ignore payouts on or before the first included date, normalize to base.
    private static List<(DateOnly Date, double Value, double Average)> Reference(DailyPrice[] prices, DividendPayout[] payouts, double baseValue, DateOnly? start, DateOnly? end)
    {
        var included = prices.Where(p => (start is null || p.Date >= start) && (end is null || p.Date <= end)).ToArray();
        var result = new List<(DateOnly, double, double)>();
        if (included.Length == 0)
            return result;

        var pending = payouts.Where(p => p.PayoutDate > included[0].Date).OrderBy(p => p.PayoutDate).ToArray();
        var units = baseValue / included[0].Average;
        var next = 0;
        foreach (var price in included)
        {
            var perUnit = 0.0;
            while (next < pending.Length && pending[next].PayoutDate <= price.Date)
                perUnit += pending[next++].PayoutAmount;
            units += units * perUnit / price.Average;
            result.Add((price.Date, result.Count == 0 ? baseValue : units * price.Average, price.Average));
        }

        return result;
    }

    private static IReadOnlyList<TotalReturnPoint> CachedThenScaled(Stock stock, double baseValue, DateOnly? start, DateOnly? end)
        => TotalReturnCalculator.FilterAndScale(TotalReturnCalculator.CalculateWithBase100(stock),
            new SecurityGraphSettings { TotalReturnBaseValue = baseValue, Bounds = new Bounds { StartDate = start, EndDate = end } });

    [Fact]
    public void FirstPoint_IsExactlyTheBaseValue_NotARecomputedValue()
    {
        // 100 / 0.3 * 0.3 is 100.00000000000001, so the first point must be set to the base value rather than computed from units.
        var series = TotalReturnCalculator.CalculateWithBase100(StockOf([Price(1, 0.3), Price(2, 0.3)], []));
        Assert.Equal(TotalReturnCalculator.CachedBaseValue, series[0].Value);
        Assert.Equal(100.0 / 0.3 * 0.3, series[1].Value);

        var scaled = TotalReturnCalculator.FilterAndScale(series, new SecurityGraphSettings { TotalReturnBaseValue = 0.7 });
        Assert.Equal(0.7, scaled[0].Value);
        Assert.Equal(0.7 * (series[1].Value / series[0].Value), scaled[1].Value);
    }

    [Fact]
    public void CalculateWithBase100_ReinvestsPayoutOnPayoutDate()
    {
        var result = TotalReturnCalculator.CalculateWithBase100(StockOf([Price(1, 50), Price(2, 50), Price(3, 55)], [Payout(2, 2)]));

        Assert.Equal([100, 104, 114.4], result.Select(p => p.Value).ToArray(), new DoubleComparer());
        Assert.Equal([50, 50, 55], result.Select(p => p.Average).ToArray());
    }

    [Fact]
    public void CalculateWithBase100_ExcludesPayoutsOnOrBeforeFirstPoint()
    {
        var result = TotalReturnCalculator.CalculateWithBase100(StockOf([Price(2, 10), Price(5, 10)], [Payout(1, 5), Payout(2, 5)]));

        Assert.Equal([100, 100], result.Select(p => p.Value).ToArray(), new DoubleComparer());
    }

    [Fact]
    public void CalculateWithBase100_ReinvestsPayoutWithoutPriceDateAtNextPoint_AndIgnoresPayoutsAfterLastPoint()
    {
        var result = TotalReturnCalculator.CalculateWithBase100(StockOf([Price(1, 100), Price(5, 100), Price(6, 100)], [Payout(3, 1), Payout(4, 1), Payout(20, 5)]));

        Assert.Equal([100, 102, 102], result.Select(p => p.Value).ToArray(), new DoubleComparer());
    }

    [Fact]
    public void CalculateWithBase100_HandlesEmptySingleAndPriceOnlySecurities()
    {
        Assert.Empty(TotalReturnCalculator.CalculateWithBase100(StockOf([], [Payout(2, 1)])));
        Assert.Equal([100], TotalReturnCalculator.CalculateWithBase100(StockOf([Price(1, 7)], [Payout(2, 1)])).Select(p => p.Value).ToArray());
        var crypto = new CryptoCurrency { PriceHistory = [Price(1, 4), Price(2, 6)] };
        Assert.Equal([100, 150], TotalReturnCalculator.CalculateWithBase100(crypto).Select(p => p.Value).ToArray(), new DoubleComparer());
    }

    [Fact]
    public void Scale_RebasesToFirstIncludedPoint()
    {
        var stock = StockOf([Price(1, 50), Price(2, 50), Price(3, 55)], [Payout(2, 2)]);

        Assert.Equal([100, 110], CachedThenScaled(stock, 100, D(2), null).Select(p => p.Value).ToArray(), new DoubleComparer());
        Assert.Equal([50, 52, 57.2], CachedThenScaled(stock, 50, null, null).Select(p => p.Value).ToArray(), new DoubleComparer());
        Assert.Empty(CachedThenScaled(stock, 100, D(10), null));
        Assert.Equal([100], CachedThenScaled(stock, 100, null, D(1)).Select(p => p.Value).ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Scale_RejectsNonPositiveOrNonFiniteBase(double baseValue)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TotalReturnCalculator.FilterAndScale([], new SecurityGraphSettings { TotalReturnBaseValue = baseValue }));
    }

    [Fact]
    public void Scale_DoesNotMutateInput()
    {
        var cached = TotalReturnCalculator.CalculateWithBase100(StockOf([Price(1, 50), Price(2, 55)], []));
        var before = cached.Select(p => p.Value).ToArray();

        var scaled = TotalReturnCalculator.FilterAndScale(cached, new SecurityGraphSettings { TotalReturnBaseValue = 7, Bounds = new Bounds { StartDate = D(2) } });

        Assert.Equal(before, cached.Select(p => p.Value).ToArray());
        Assert.All(scaled, point => Assert.DoesNotContain(point, cached));
    }

    public static IEnumerable<object?[]> BoundCases()
    {
        DateOnly?[] starts = [null, D(1), D(2), D(3), D(4), D(7)];
        DateOnly?[] ends = [null, D(1), D(3), D(4), D(8)];
        foreach (var start in starts)
            foreach (var end in ends)
                foreach (var baseValue in new[] { 100.0, 0.5, 2500.0 })
                    yield return [start, end, baseValue];
    }

    [Theory]
    [MemberData(nameof(BoundCases))]
    public void CachedThenScaled_MatchesFilterFirstReference(DateOnly? start, DateOnly? end, double baseValue)
    {
        // Payouts: on the first overall date, between price dates, at selected boundaries, multiple on one point, and after the last point.
        DailyPrice[] prices = [Price(1, 10), Price(2, 12), Price(4, 9), Price(5, 15), Price(7, 11), Price(8, 13)];
        DividendPayout[] payouts = [Payout(1, 1), Payout(2, 0.5), Payout(3, 0.7), Payout(3, 0.3), Payout(4, 0.4), Payout(6, 0.9), Payout(9, 3)];
        var expected = Reference(prices, payouts, baseValue, start, end);

        foreach (var security in new PubliclyTradedSecurityBase[]
                 {
                     new Stock { PriceHistory = prices, DividendPayouts = payouts },
                     new ETF { PriceHistory = prices, DistributionEvents = payouts }
                 })
        {
            var actual = TotalReturnCalculator.FilterAndScale(TotalReturnCalculator.CalculateWithBase100(security),
                new SecurityGraphSettings { TotalReturnBaseValue = baseValue, Bounds = new Bounds { StartDate = start, EndDate = end } });

            Assert.Equal(expected.Select(e => e.Date), actual.Select(a => a.Date));
            Assert.Equal(expected.Select(e => e.Average), actual.Select(a => a.Average));
            Assert.Equal(expected.Select(e => e.Value).ToArray(), actual.Select(a => a.Value).ToArray(), new DoubleComparer());
        }
    }

    private static (SecurityManager Manager, Mock<ISecurityRepository> Repository) CreateManager(PubliclyTradedSecurityBase cached)
    {
        var repository = new Mock<ISecurityRepository>();
        repository.Setup(repo => repo.GetSecurityAsTotalReturnFromCacheAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(cached);
        return (new SecurityManager(repository.Object, Mock.Of<ICurrencyRepository>(), Mock.Of<IMarketDataClient>(), Mock.Of<ILivePriceService>(), new Qlarissa.Application.Updates.SecurityUpdateLock(), Mock.Of<Qlarissa.Application.Updates.INetworkConnectivityMonitor>()), repository);
    }

    private static PubliclyTradedSecurityBase CachedTotalReturn(Stock stock)
    {
        stock.PriceHistoryAsTotalReturns = TotalReturnCalculator.CalculateWithBase100(stock);
        stock.PriceHistory = [];
        return stock;
    }

    [Fact]
    public async Task GetSecurityAsync_TotalReturnReusesOneCachedSeriesAcrossSettingsWithoutMutatingIt()
    {
        var cached = CachedTotalReturn(new Stock { Symbol = "S", PriceHistory = [Price(1, 10), Price(2, 10), Price(3, 10), Price(4, 20)], DividendPayouts = [Payout(1, 1), Payout(3, 1)] });
        var cachedValues = cached.PriceHistoryAsTotalReturns.Select(p => p.Value).ToArray();
        var (manager, repository) = CreateManager(cached);

        var fromSecond = (await manager.GetSecurityAsync(1, new SecurityGraphSettings { AsTotalReturn = true, Bounds = new Bounds { StartDate = D(2) } }, CancellationToken.None)).Value;
        var otherBase = (await manager.GetSecurityAsync(1, new SecurityGraphSettings { AsTotalReturn = true, TotalReturnBaseValue = 1 }, CancellationToken.None)).Value;

        Assert.Empty(fromSecond.PriceHistory);
        Assert.Equal([100, 110, 220], fromSecond.PriceHistoryAsTotalReturns.Select(p => p.Value).ToArray(), new DoubleComparer());
        Assert.Equal(1, otherBase.PriceHistoryAsTotalReturns[0].Value);
        Assert.NotSame(cached, fromSecond);
        Assert.Equal(cachedValues, cached.PriceHistoryAsTotalReturns.Select(p => p.Value).ToArray());
        Assert.Equal(4, cached.PriceHistoryAsTotalReturns.Count);
        repository.Verify(repo => repo.GetSecurityAsTotalReturnFromCacheAsync(1, It.IsAny<CancellationToken>()), Times.Exactly(2));
        repository.Verify(repo => repo.GetSecurityFromCacheAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetSecurityAsync_TotalReturnRejectsBadBaseAndFailsWithNotFoundForMissingSecurity()
    {
        var (manager, _) = CreateManager(CachedTotalReturn(new Stock { PriceHistory = [Price(1, 4), Price(2, 6)] }));

        foreach (var bad in new[] { 0, -5, double.NaN, double.PositiveInfinity })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                manager.GetSecurityAsync(1, new SecurityGraphSettings { AsTotalReturn = true, TotalReturnBaseValue = bad }, CancellationToken.None));

        Assert.True((await manager.GetSecurityAsync(2, new SecurityGraphSettings { AsTotalReturn = true }, CancellationToken.None)).HasError<NotFoundError>());
    }

    [Fact]
    public async Task GetSecurityAsync_WithoutTotalReturnUsesNormalCacheAndKeepsBoundsBehavior()
    {
        var stock = new Stock { PriceHistory = [Price(1, 4), Price(2, 6), Price(3, 8)] };
        var repository = new Mock<ISecurityRepository>();
        repository.Setup(repo => repo.GetSecurityFromCacheAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(stock);
        var manager = new SecurityManager(repository.Object, Mock.Of<ICurrencyRepository>(), Mock.Of<IMarketDataClient>(), Mock.Of<ILivePriceService>(), new Qlarissa.Application.Updates.SecurityUpdateLock(), Mock.Of<Qlarissa.Application.Updates.INetworkConnectivityMonitor>());

        Assert.Same(stock, (await manager.GetSecurityAsync(1, new SecurityGraphSettings { Bounds = new Bounds() }, CancellationToken.None)).Value);
        var bounded = (await manager.GetSecurityAsync(1, new SecurityGraphSettings { Bounds = new Bounds { EndDate = D(2) } }, CancellationToken.None)).Value;

        Assert.Equal([1, 2], bounded.PriceHistory.Select(p => p.Date.Day));
        Assert.Empty(bounded.PriceHistoryAsTotalReturns);
        Assert.Equal(3, stock.PriceHistory.Count);
        repository.Verify(repo => repo.GetSecurityAsTotalReturnFromCacheAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private sealed class DoubleComparer : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) < 1e-9 * Math.Max(1, Math.Abs(y));

        public int GetHashCode(double obj) => 0;
    }
}