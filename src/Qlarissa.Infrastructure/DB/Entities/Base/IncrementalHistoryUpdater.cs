using Qlarissa.Infrastructure.DB.Entities.MarketData;

namespace Qlarissa.Infrastructure.DB.Entities.Base;

internal enum SecurityUpdateKind
{
    /// <summary>Nothing new: the incoming data was already persisted. Nothing was modified.</summary>
    NoChange,
    /// <summary>Only newly observed splits were applied to the stored history; timestamps and the history marker are unchanged.</summary>
    SplitsOnly,
    /// <summary>New daily prices (and possibly splits) were merged.</summary>
    Full
}

/// <summary>
/// Merges an incremental fetch (only data after <see cref="PubliclyTradedSecurityBase.PriceHistoryLastDataPointDate"/>) into a stock/ETF.
/// Assumed provider basis (yfinance 1.7.0, auto_adjust=False): returned prices and dividends are split-adjusted as of the fetch, so incoming rows
/// are taken as is, and a split not yet stored means all stored rows (which all precede it) and payouts are divided by the ratio.
/// Verified only by docs, yfinance source and one live sample (NVDA 10:1 split 2024-06-10: OHLC and the 2024-03-05 dividend of 0.004 were adjusted);
/// Yahoo has been reported to be inconsistent for dividends (yfinance issue #307), so this is not guaranteed. Splits are identified by their stored
/// (security, date) record, never by the history marker. Entries at or before the marker are accepted only as restatements of stored rows when a new
/// split arrives (pre-existing behavior); they replace the already adjusted stored row.
/// </summary>
internal static class IncrementalHistoryUpdater
{
    private const double RatioTolerance = 1e-9;

    /// <summary>Validates first, then mutates; throws <see cref="InvalidOperationException"/> before any change when the input is inconsistent.</summary>
    /// <returns>The number of newly applied splits.</returns>
    public static int Apply(PubliclyTradedSecurityBase target, PubliclyTradedSecurityBase incoming, string description)
    {
        var last = target.PriceHistoryLastDataPointDate;

        var stored = target.Splits.ToDictionary(s => s.Date);
        var newSplits = new List<Split>();
        foreach (var split in incoming.Splits.OrderBy(s => s.Date))
        {
            if (stored.TryGetValue(split.Date, out var existing))
            {
                if (Math.Abs(existing.SplitRatio - split.SplitRatio) > RatioTolerance * Math.Max(existing.SplitRatio, split.SplitRatio))
                    throw new InvalidOperationException($"The split of {description} on {split.Date:yyyy-MM-dd} is already recorded with ratio {existing.SplitRatio}, but the incoming ratio is {split.SplitRatio}.");
                continue;
            }

            if (split.Date <= last)
                throw new InvalidOperationException($"Incoming split of {description} on {split.Date:yyyy-MM-dd} is not recorded but is not after {last:yyyy-MM-dd}; it can not be applied reliably.");

            newSplits.Add(split);
        }

        // Entries at or before the marker are only acceptable as re-statements of stored rows alongside a new split (pre-existing behavior):
        // they replace the stored row after the split adjustment, so nothing is adjusted twice.
        var existingPrices = target.PriceHistory.ToDictionary(p => p.Date);
        var existingPayouts = target.DividendPayouts.ToDictionary(p => p.PayoutDate);
        if (incoming.PriceHistory.FirstOrDefault(p => p.Date <= last && (newSplits.Count == 0 || !existingPrices.ContainsKey(p.Date))) is DailyPrice oldPrice)
            throw new InvalidOperationException($"Incoming price history for {description} contains an entry for {oldPrice.Date:yyyy-MM-dd}, attempting to insert entries before or at {last:yyyy-MM-dd}.");
        if (incoming.DividendPayouts.FirstOrDefault(p => p.PayoutDate <= last && (newSplits.Count == 0 || !existingPayouts.ContainsKey(p.PayoutDate))) is DividendPayout oldPayout)
            throw new InvalidOperationException($"Incoming payout history for {description} contains an entry for {oldPayout.PayoutDate:yyyy-MM-dd}, attempting to insert entries before or at {last:yyyy-MM-dd}.");
        foreach (var split in newSplits)
        {
            foreach (var price in target.PriceHistory.Where(p => p.Date < split.Date))
            {
                price.Open /= split.SplitRatio;
                price.High /= split.SplitRatio;
                price.Low /= split.SplitRatio;
                price.Close /= split.SplitRatio;
                price.Average /= split.SplitRatio;
            }

            foreach (var payout in target.DividendPayouts.Where(p => p.PayoutDate < split.Date))
                payout.PayoutAmount /= split.SplitRatio;

            target.Splits.Add(split);
        }

        foreach (var price in incoming.PriceHistory)
        {
            if (price.Date <= last)
                existingPrices[price.Date].UpdateFromDbEntity(price);
            else
                target.PriceHistory.Add(price);
        }

        foreach (var payout in incoming.DividendPayouts)
        {
            if (payout.PayoutDate <= last)
                existingPayouts[payout.PayoutDate].UpdateFromDbEntity(payout);
            else
                target.DividendPayouts.Add(payout);
        }

        return newSplits.Count;
    }
}