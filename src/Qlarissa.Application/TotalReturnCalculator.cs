using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Application;

/// <summary>
/// Calculates a total-return series from (already split-adjusted) daily prices. The first point equals the base value;
/// payouts are assumed to be reinvested, in fractional units, at the Average of the payout date (or the next available point).
/// </summary>
public static class TotalReturnCalculator
{
    public static IReadOnlyList<TotalReturnPoint> Calculate(
        IEnumerable<DailyPrice> priceHistory,
        IEnumerable<DividendPayout> payouts,
        double baseValue)
    {
        var prices = priceHistory.OrderBy(price => price.Date).ToArray();
        foreach (var price in prices)
        {
            if (!double.IsFinite(price.Average) || price.Average <= 0)
                throw new InvalidOperationException($"Cannot calculate total return: the average price on {price.Date:yyyy-MM-dd} is {price.Average}, but it must be a finite number greater than 0.");
        }

        if (prices.Length == 0)
            return [];

        var allPayouts = payouts.ToArray();
        foreach (var payout in allPayouts)
        {
            if (!double.IsFinite(payout.PayoutAmount) || payout.PayoutAmount < 0)
                throw new InvalidOperationException($"Cannot calculate total return: the payout on {payout.PayoutDate:yyyy-MM-dd} is {payout.PayoutAmount}, but it must be a finite number that is not negative.");
        }

        var firstDate = prices[0].Date;
        var pendingPayouts = allPayouts
            .Where(payout => payout.PayoutDate > firstDate)
            .OrderBy(payout => payout.PayoutDate)
            .ToArray();

        var units = baseValue / prices[0].Average;
        var nextPayout = 0;
        var result = new List<TotalReturnPoint>(prices.Length);
        foreach (var price in prices)
        {
            var payoutPerUnit = 0.0;
            while (nextPayout < pendingPayouts.Length && pendingPayouts[nextPayout].PayoutDate <= price.Date)
                payoutPerUnit += pendingPayouts[nextPayout++].PayoutAmount;

            if (payoutPerUnit > 0)
                units += units * payoutPerUnit / price.Average;

            result.Add(new TotalReturnPoint { Date = price.Date, Value = result.Count == 0 ? baseValue : units * price.Average, Average = price.Average });
        }

        return result;
    }

    public static IEnumerable<DividendPayout> GetPayouts(Domain.Securities.Base.PubliclyTradedSecurityBase security) => security switch
    {
        Stock stock => stock.DividendPayouts,
        ETF etf => etf.DistributionEvents,
        _ => []
    };
}
