using Qlarissa.Application.Repositories;
using Qlarissa.Domain.Securities;

namespace Qlarissa.Application.Updates;

public static class ExchangeClassifier
{
    public static ExchangeOpenness Classify(ExchangeStateSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        // A non-REGULAR state that applied at any time within the lookback window (including the one in force at its start).
        if (summary.BaselineState is not null && summary.BaselineState != MarketState.Regular)
            return ExchangeOpenness.NotAlwaysOpen;
        if (summary.HasNonRegularInWindow)
            return ExchangeOpenness.NotAlwaysOpen;

        // Unchanged polls create no rows, so a single longstanding REGULAR row proves REGULAR for the whole window.
        if (summary.BaselineState == MarketState.Regular)
            return ExchangeOpenness.AlwaysOpen;

        return summary.LatestState == MarketState.Regular
            ? ExchangeOpenness.ProvisionallyAlwaysOpen
            : ExchangeOpenness.NotAlwaysOpen;
    }
}
