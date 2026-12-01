using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Application.Tests;

public class SecurityHistoryValidatorTests
{
    private static DailyPrice Price(int day, double average) => new() { Date = new DateOnly(2025, 1, day), Average = average };

    private static DividendPayout Payout(int day, double amount) => new() { PayoutDate = new DateOnly(2025, 1, day), PayoutAmount = amount };

    [Fact]
    public void ValidAndUnorderedHistoryHasNoErrors()
    {
        var stock = new Stock { PriceHistory = [Price(3, 1), Price(1, 2)], DividendPayouts = [Payout(3, 0), Payout(2, 1)] };

        Assert.Empty(SecurityHistoryValidator.GetErrors(stock));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidAverageIsReportedWithDate(double average)
    {
        var errors = SecurityHistoryValidator.GetErrors(new CryptoCurrency { PriceHistory = [Price(2, 10), Price(3, average)] });

        Assert.Contains("2025-01-03", Assert.Single(errors));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidPayoutIsReportedForStocksAndEtfs(double amount)
    {
        Assert.Single(SecurityHistoryValidator.GetErrors(new Stock { PriceHistory = [Price(1, 1)], DividendPayouts = [Payout(2, amount)] }));
        Assert.Single(SecurityHistoryValidator.GetErrors(new ETF { PriceHistory = [Price(1, 1)], DistributionEvents = [Payout(2, amount)] }));
    }

    [Fact]
    public void DuplicateDatesAreReported()
    {
        var errors = SecurityHistoryValidator.GetErrors(new Stock { PriceHistory = [Price(1, 1), Price(1, 2)], DividendPayouts = [Payout(2, 1), Payout(2, 1)] });

        Assert.Equal(2, errors.Count);
    }
}
