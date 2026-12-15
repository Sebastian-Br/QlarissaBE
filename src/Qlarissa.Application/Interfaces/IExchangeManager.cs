using FluentResults;
using Qlarissa.Application.Repositories;
using Qlarissa.Domain.Securities;

namespace Qlarissa.Application.Interfaces;

public interface IExchangeManager
{
    /// <summary>Records an observation. A failed result means invalid input; unknown exchange and stale observations are reported by the outcome.</summary>
    Task<Result<RecordObservationOutcome>> RecordMarketStateAsync(
        string? exchangeShortName,
        string? state,
        DateTime observedAtUtc,
        CancellationToken cancellationToken);

    /// <summary>Latest observations newest first. Fails with <see cref="NotFoundError"/> for an unknown exchange; any other failure means invalid input.</summary>
    Task<Result<IReadOnlyList<ExchangeMarketObservation>>> GetRecentMarketStatesAsync(
        string? exchangeShortName,
        int? count,
        CancellationToken cancellationToken);
}
