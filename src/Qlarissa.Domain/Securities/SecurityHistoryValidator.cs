using Qlarissa.Domain.Securities.Base;
using Qlarissa.Domain.Securities.MarketData;

namespace Qlarissa.Domain.Securities;

/// <summary>
/// Value invariants that persisted/cached securities must satisfy so that consumers (e.g. total-return calculation, which divides by
/// the Average price) need not re-validate: every Average is finite and strictly greater than 0, every payout is finite and not
/// negative, every split ratio is finite and strictly greater than 0, and dates are unique. Ordering is enforced by the repository, not checked here.
/// </summary>
public static class SecurityHistoryValidator
{
    public static IReadOnlyList<string> GetErrors(PubliclyTradedSecurityBase security)
    {
        var errors = new List<string>();

        var priceDates = new HashSet<DateOnly>();
        foreach (var price in security.PriceHistory)
        {
            if (!double.IsFinite(price.Average) || price.Average <= 0)
                errors.Add($"The average price on {price.Date:yyyy-MM-dd} is {price.Average}, but it must be a finite number greater than 0.");
            if (!priceDates.Add(price.Date))
                errors.Add($"There is more than one price entry for {price.Date:yyyy-MM-dd}.");
        }

        var payoutDates = new HashSet<DateOnly>();
        foreach (var payout in GetPayouts(security))
        {
            if (!double.IsFinite(payout.PayoutAmount) || payout.PayoutAmount < 0)
                errors.Add($"The payout on {payout.PayoutDate:yyyy-MM-dd} is {payout.PayoutAmount}, but it must be a finite number that is not negative.");
            if (!payoutDates.Add(payout.PayoutDate))
                errors.Add($"There is more than one payout entry for {payout.PayoutDate:yyyy-MM-dd}.");
        }

        var splitDates = new HashSet<DateOnly>();
        foreach (var split in GetSplits(security))
        {
            if (!double.IsFinite(split.SplitRatio) || split.SplitRatio <= 0)
                errors.Add($"The split ratio on {split.Date:yyyy-MM-dd} is {split.SplitRatio}, but it must be a finite number greater than 0.");
            if (!splitDates.Add(split.Date))
                errors.Add($"There is more than one split entry for {split.Date:yyyy-MM-dd}.");
        }

        return errors;
    }

    public static IEnumerable<Split> GetSplits(PubliclyTradedSecurityBase security) => security switch
    {
        Stock stock => stock.Splits,
        ETF etf => etf.Splits,
        _ => []
    };

    private static IEnumerable<DividendPayout> GetPayouts(PubliclyTradedSecurityBase security) => security switch
    {
        Stock stock => stock.DividendPayouts,
        ETF etf => etf.DistributionEvents,
        _ => []
    };
}
