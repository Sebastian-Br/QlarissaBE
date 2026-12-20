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
        var lastStoredDate = target.PriceHistoryLastDataPointDate;

        // 1. Validate everything; nothing is changed yet.
        var newSplits = FindNewSplits(target, incoming, description, lastStoredDate);
        var storedPrices = target.PriceHistory.ToDictionary(p => p.Date);
        var storedPayouts = target.DividendPayouts.ToDictionary(p => p.PayoutDate);
        var storedRowsMayBeRestated = newSplits.Count > 0;
        if (FindInvalidIncomingPrice(incoming, storedPrices, lastStoredDate, storedRowsMayBeRestated) is DailyPrice invalidPrice)
            throw new InvalidOperationException($"Incoming price history for {description} contains an entry for {invalidPrice.Date:yyyy-MM-dd}, attempting to insert entries before or at {lastStoredDate:yyyy-MM-dd}.");
        if (FindInvalidIncomingPayout(incoming, storedPayouts, lastStoredDate, storedRowsMayBeRestated) is DividendPayout invalidPayout)
            throw new InvalidOperationException($"Incoming payout history for {description} contains an entry for {invalidPayout.PayoutDate:yyyy-MM-dd}, attempting to insert entries before or at {lastStoredDate:yyyy-MM-dd}.");

        // 2. Apply: adjust the stored history for each new split, then merge the incoming rows.
        foreach (var split in newSplits)
            AdjustStoredHistoryForNewSplit(target, split);
        MergeIncomingPrices(target, incoming, storedPrices, lastStoredDate);
        MergeIncomingPayouts(target, incoming, storedPayouts, lastStoredDate);

        return newSplits.Count;
    }

    /// <summary>
    /// Returns the incoming splits that are not recorded yet, ordered by date. A split that is already recorded must have the same
    /// ratio; a split that is not recorded must be after the last stored date, because only then do all stored rows precede it.
    /// </summary>
    private static List<Split> FindNewSplits(PubliclyTradedSecurityBase target, PubliclyTradedSecurityBase incoming, string description, DateOnly lastStoredDate)
    {
        var recordedSplits = target.Splits.ToDictionary(s => s.Date);
        var newSplits = new List<Split>();
        foreach (var split in incoming.Splits.OrderBy(s => s.Date))
        {
            if (recordedSplits.TryGetValue(split.Date, out var recorded))
            {
                if (HaveDifferentRatios(recorded, split))
                    throw new InvalidOperationException($"The split of {description} on {split.Date:yyyy-MM-dd} is already recorded with ratio {recorded.SplitRatio}, but the incoming ratio is {split.SplitRatio}.");
                continue;
            }

            if (split.Date <= lastStoredDate)
                throw new InvalidOperationException($"Incoming split of {description} on {split.Date:yyyy-MM-dd} is not recorded but is not after {lastStoredDate:yyyy-MM-dd}; it can not be applied reliably.");

            newSplits.Add(split);
        }

        return newSplits;
    }

    private static bool HaveDifferentRatios(Split recorded, Split incoming)
        => Math.Abs(recorded.SplitRatio - incoming.SplitRatio) > RatioTolerance * Math.Max(recorded.SplitRatio, incoming.SplitRatio);

    /// <summary>
    /// The key rule for old rows (at or before the last stored date): they are only accepted as restatements of stored rows, and only
    /// when a new split arrives. Returns the first incoming price that breaks this rule, or null.
    /// </summary>
    private static DailyPrice? FindInvalidIncomingPrice(PubliclyTradedSecurityBase incoming, Dictionary<DateOnly, DailyPrice> storedPrices, DateOnly lastStoredDate, bool storedRowsMayBeRestated)
        => incoming.PriceHistory.FirstOrDefault(price => price.Date <= lastStoredDate && !(storedRowsMayBeRestated && storedPrices.ContainsKey(price.Date)));

    /// <summary>The same rule as <see cref="FindInvalidIncomingPrice"/>, for payouts.</summary>
    private static DividendPayout? FindInvalidIncomingPayout(PubliclyTradedSecurityBase incoming, Dictionary<DateOnly, DividendPayout> storedPayouts, DateOnly lastStoredDate, bool storedRowsMayBeRestated)
        => incoming.DividendPayouts.FirstOrDefault(payout => payout.PayoutDate <= lastStoredDate && !(storedRowsMayBeRestated && storedPayouts.ContainsKey(payout.PayoutDate)));

    /// <summary>Divides every stored price and payout before the split date by the split ratio, then records the split.</summary>
    private static void AdjustStoredHistoryForNewSplit(PubliclyTradedSecurityBase target, Split split)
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

    /// <summary>
    /// Incoming rows after the last stored date are added. Older rows are validated restatements: they overwrite the stored row,
    /// which was already split-adjusted above, so nothing is adjusted twice.
    /// </summary>
    private static void MergeIncomingPrices(PubliclyTradedSecurityBase target, PubliclyTradedSecurityBase incoming, Dictionary<DateOnly, DailyPrice> storedPrices, DateOnly lastStoredDate)
    {
        foreach (var price in incoming.PriceHistory)
        {
            if (price.Date <= lastStoredDate)
                storedPrices[price.Date].UpdateFromDbEntity(price);
            else
                target.PriceHistory.Add(price);
        }
    }

    /// <summary>The same merge as <see cref="MergeIncomingPrices"/>, for payouts.</summary>
    private static void MergeIncomingPayouts(PubliclyTradedSecurityBase target, PubliclyTradedSecurityBase incoming, Dictionary<DateOnly, DividendPayout> storedPayouts, DateOnly lastStoredDate)
    {
        foreach (var payout in incoming.DividendPayouts)
        {
            if (payout.PayoutDate <= lastStoredDate)
                storedPayouts[payout.PayoutDate].UpdateFromDbEntity(payout);
            else
                target.DividendPayouts.Add(payout);
        }
    }
}