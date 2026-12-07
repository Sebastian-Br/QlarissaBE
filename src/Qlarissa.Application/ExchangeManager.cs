using FluentResults;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;
using Qlarissa.Domain.Securities;

namespace Qlarissa.Application;

public sealed class ExchangeManager(
    IExchangeRepository repository,
    ExchangeHistoryOptions options,
    TimeProvider? timeProvider = null) : IExchangeManager
{
    public const int MaxShortNameLength = 64;

    private readonly IExchangeRepository _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    private readonly ExchangeHistoryOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<Result<RecordObservationOutcome>> RecordMarketStateAsync(
        string? exchangeShortName,
        string? state,
        DateTime observedAtUtc,
        CancellationToken cancellationToken)
    {
        var name = ValidateShortName(exchangeShortName);
        if (name.IsFailed) return name.ToResult<RecordObservationOutcome>();
        if (!MarketStateNames.TryParse(state, out var parsed))
            return Result.Fail("State must be one of PREPRE, PRE, REGULAR, POST, POSTPOST, CLOSED.");
        if (observedAtUtc.Kind != DateTimeKind.Utc || observedAtUtc == default)
            return Result.Fail("observedAtUtc must be a UTC timestamp.");
        if (observedAtUtc > _time.GetUtcNow().UtcDateTime.AddSeconds(_options.MaxClockSkewSeconds))
            return Result.Fail("observedAtUtc must not be in the future.");

        var outcome = await _repository.RecordMarketStateAsync(
            name.Value, parsed, observedAtUtc, _options.MaxObservationsPerExchange, cancellationToken);
        return outcome switch
        {
            RecordObservationOutcome.UnknownExchange => Result.Fail(new Error($"Exchange '{name.Value}' does not exist.").WithMetadata("code", ExchangeErrors.UnknownExchange)),
            RecordObservationOutcome.Stale => Result.Fail(new Error("The observation is older than the latest recorded state.").WithMetadata("code", ExchangeErrors.Stale)),
            _ => Result.Ok(outcome)
        };
    }

    public async Task<Result<IReadOnlyList<ExchangeMarketObservation>>> GetRecentMarketStatesAsync(
        string? exchangeShortName,
        int? count,
        CancellationToken cancellationToken)
    {
        var name = ValidateShortName(exchangeShortName);
        if (name.IsFailed) return name.ToResult<IReadOnlyList<ExchangeMarketObservation>>();
        var requested = count ?? _options.DefaultRecentCount;
        if (requested < 1 || requested > _options.MaxRecentCount)
            return Result.Fail($"count must be between 1 and {_options.MaxRecentCount}.");

        var history = await _repository.GetRecentMarketStatesAsync(name.Value, requested, cancellationToken);
        return history is null
            ? Result.Fail(new Error($"Exchange '{name.Value}' does not exist.").WithMetadata("code", ExchangeErrors.UnknownExchange))
            : Result.Ok(history);
    }

    private static Result<string> ValidateShortName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value != value.Trim() || value.Length > MaxShortNameLength)
            return Result.Fail($"Exchange short name must be 1-{MaxShortNameLength} characters without surrounding whitespace.");
        return Result.Ok(value);
    }
}
