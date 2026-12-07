using FluentResults;
using Qlarissa.Application.Repositories;
using Qlarissa.Domain.Securities;

namespace Qlarissa.Application.Interfaces;

public interface IExchangeManager
{
    /// <summary>Records an observation of a known exchange. Failures describe invalid input.</summary>
    Task<Result<RecordObservationOutcome>> RecordMarketStateAsync(
        string? exchangeShortName,
        string? state,
        DateTime observedAtUtc,
        CancellationToken cancellationToken);

    /// <summary>Returns the latest observations newest first, or a failed result for invalid input / unknown exchange.</summary>
    Task<Result<IReadOnlyList<ExchangeMarketObservation>>> GetRecentMarketStatesAsync(
        string? exchangeShortName,
        int? count,
        CancellationToken cancellationToken);
}

public static class ExchangeErrors
{
    public const string UnknownExchange = "UnknownExchange";
    public const string Stale = "Stale";
}
