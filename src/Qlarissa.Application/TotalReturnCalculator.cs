using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.Domain.Settings;
using Qlarissa.Domain.Settings.Graph;
using System.Diagnostics;

namespace Qlarissa.Application;

/// <summary>
/// Calculates a total-return series from (already split-adjusted) daily prices. The first point equals the base value;
/// payouts are assumed to be reinvested, in fractional units, at the Average of the payout date (or the next available point).
/// Preconditions, guaranteed by the repository (see SecurityHistoryValidator) and not re-checked here: prices and payouts are in
/// chronological order, every Average is finite and greater than 0 (it is a divisor), and payouts are finite and not negative.
/// </summary>
public static class TotalReturnCalculator
{
    // Securities in Cache are stored with a base value of 100
    public const double CachedBaseValue = 100.0;

    /// <summary>
    /// Calculates the settings-independent total-return series over the security's full history, with the first point equal to 100.
    /// Payouts on or before the first price date are ignored; later payouts are reinvested at the Average of their date
    /// (or the next available point). Payouts after the last price point have no effect.
    /// </summary>
    public static IReadOnlyList<TotalReturnPoint> CalculateWithBase100(PubliclyTradedSecurityBase security)
    {
        var prices = security.PriceHistory;
        if (prices.Count == 0)
            return [];

        var firstPrice = prices[0];
        // Payouts on or before the first price date happened before the series starts.
        var payoutsToReinvest = GetPayouts(security).Where(payout => payout.PayoutDate > firstPrice.Date).ToArray();
        var units = CachedBaseValue / firstPrice.Average;
        var nextPayoutIndex = 0;

        // The first point is the base value by definition (computing units * Average could be off by rounding).
        var result = new List<TotalReturnPoint>(prices.Count) { CreatePoint(firstPrice, CachedBaseValue) };
        for (var priceIndex = 1; priceIndex < prices.Count; priceIndex++)
        {
            var price = prices[priceIndex];

            // All payouts up to this price date, including those between two price dates, are reinvested at this price.
            var payoutPerUnit = 0.0;
            while (nextPayoutIndex < payoutsToReinvest.Length && payoutsToReinvest[nextPayoutIndex].PayoutDate <= price.Date)
            {
                payoutPerUnit += payoutsToReinvest[nextPayoutIndex].PayoutAmount;
                nextPayoutIndex++;
            }

            if (payoutPerUnit > 0)
                units += units * payoutPerUnit / price.Average;

            result.Add(CreatePoint(price, units * price.Average));
        }

        return result;
    }

    /// <summary>
    /// Filters a full-history total-return series to the graph bounds (inclusive) and rescales it so the first included point equals
    /// the base value. Returns new points; the input is not modified to avoid mutating cached objects.
    /// </summary>
    public static IReadOnlyList<TotalReturnPoint> FilterAndScale(IReadOnlyList<TotalReturnPoint> points, SecurityGraphSettings settings)
    {
        var baseValue = settings.TotalReturnBaseValue;
        if (!double.IsFinite(baseValue) || baseValue <= 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "TotalReturnBaseValue must be a finite number greater than 0.");

        var included = FilterToBounds(points, settings.Bounds);
        if (included.Length == 0)
            return [];

        var firstIncluded = included[0];
        var result = new List<TotalReturnPoint>(included.Length) { CopyWithValue(firstIncluded, baseValue) };
        foreach (var point in included.Skip(1))
            result.Add(CopyWithValue(point, baseValue * (point.Value / firstIncluded.Value)));

        return result;
    }

    private static TotalReturnPoint[] FilterToBounds(IReadOnlyList<TotalReturnPoint> points, Bounds? bounds)
    {
        var start = bounds?.StartDate;
        var end = bounds?.EndDate;
        return points.Where(point => (start is null || point.Date >= start.Value) && (end is null || point.Date <= end.Value)).ToArray();
    }

    private static TotalReturnPoint CreatePoint(DailyPrice price, double value)
        => new() { Date = price.Date, Value = value, Average = price.Average };

    private static TotalReturnPoint CopyWithValue(TotalReturnPoint point, double value)
        => new() { Date = point.Date, Value = value, Average = point.Average };

    public static IEnumerable<DividendPayout> GetPayouts(Domain.Securities.Base.PubliclyTradedSecurityBase security) => security switch
    {
        Stock stock => stock.DividendPayouts,
        ETF etf => etf.DistributionEvents,
        _ => []
    };
}