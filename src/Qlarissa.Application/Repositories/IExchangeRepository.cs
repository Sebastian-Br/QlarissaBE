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

public interface IExchangeRepository
{
    /// <summary>
    /// Atomically compares with the latest persisted state of the exchange, inserts only a real change and prunes the oldest
    /// observations beyond <paramref name="maxObservations"/>. Concurrent calls for one exchange are serialized.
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
