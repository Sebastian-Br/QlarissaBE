using Qlarissa.Domain.Securities;

namespace Qlarissa.Application.Repositories;

public enum RecordObservationOutcome
{
    Recorded,
    /// <summary>The latest persisted state already equals the observed one; nothing was written.</summary>
    Unchanged,
    /// <summary>The observation is older than the latest persisted one and differs from it; nothing was written.</summary>
    Stale,
    UnknownExchange
}

/// <summary>Market-state evidence for one exchange relative to a cutoff time (see ExchangeClassifier).</summary>
/// <param name="BaselineState">State in force at the cutoff (latest observation at or before it); null if none.</param>
/// <param name="HasNonRegularInWindow">Any non-REGULAR observation after the cutoff.</param>
/// <param name="LatestState">Latest known state overall; null if the exchange has no observations.</param>
public sealed record ExchangeStateSummary(
    int ExchangeId,
    string ShortName,
    MarketState? BaselineState,
    bool HasNonRegularInWindow,
    MarketState? LatestState);

public interface IExchangeRepository
{
    /// <summary>Evidence for every exchange that has at least one security.</summary>
    Task<IReadOnlyList<ExchangeStateSummary>> GetStateSummariesAsync(DateTime cutoffUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically compares with the latest persisted state of the exchange, inserts only a real change and prunes the oldest
    /// observations beyond <paramref name="maxObservations"/>. Concurrent calls for one exchange are serialized.
    /// A newly recorded REGULAR to non-REGULAR transition also inserts an exchange-transition outbox record in the same transaction.
    /// </summary>
    Task<RecordObservationOutcome> RecordMarketStateAsync(
        string exchangeShortName,
        MarketState state,
        DateTime observedAtUtc,
        int maxObservations,
        CancellationToken cancellationToken);

    /// <summary>Latest observations, newest first (observed time, then id); null if the exchange does not exist.</summary>
    Task<IReadOnlyList<ExchangeMarketObservation>?> GetRecentMarketStatesAsync(
        string exchangeShortName,
        int count,
        CancellationToken cancellationToken);
}
