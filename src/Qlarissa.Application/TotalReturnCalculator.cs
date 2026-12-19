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

        var pendingPayouts = GetPayouts(security).Where(payout => payout.PayoutDate > prices[0].Date).ToArray();
        var units = CachedBaseValue / prices[0].Average;
        var nextPayout = 0;
        var result = new List<TotalReturnPoint>(prices.Count);
        foreach (var price in prices)
        {
            var payoutPerUnit = 0.0;
            while (nextPayout < pendingPayouts.Length && pendingPayouts[nextPayout].PayoutDate <= price.Date)
                payoutPerUnit += pendingPayouts[nextPayout++].PayoutAmount;

            if (payoutPerUnit > 0)
                units += units * payoutPerUnit / price.Average;

            result.Add(new TotalReturnPoint { Date = price.Date, Value = result.Count == 0 ? CachedBaseValue : units * price.Average, Average = price.Average });
        }

        return result;
    }

    /// <summary>
    /// Filters a full-history total-return series to the graph bounds (inclusive) and rescales it so the first included point equals
    /// the base value. Returns new points; the input is not modified.
    /// </summary>
    public static IReadOnlyList<TotalReturnPoint> FilterAndScale(IReadOnlyList<TotalReturnPoint> points, SecurityGraphSettings settings)
    {
        if (!double.IsFinite(settings.TotalReturnBaseValue) || settings.TotalReturnBaseValue <= 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "TotalReturnBaseValue must be a finite number greater than 0.");

        var start = settings.Bounds?.StartDate;
        var end = settings.Bounds?.EndDate;
        var included = points.Where(point => (start is null || point.Date >= start.Value) && (end is null || point.Date <= end.Value)).ToArray();
        if (included.Length == 0)
            return [];

        var first = included[0].Value;
        var result = new List<TotalReturnPoint>(included.Length);
        foreach (var point in included)
        {
            result.Add(new TotalReturnPoint
            {
                Date = point.Date,
                Value = result.Count == 0 ? settings.TotalReturnBaseValue : settings.TotalReturnBaseValue * (point.Value / first),
                Average = point.Average
            });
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