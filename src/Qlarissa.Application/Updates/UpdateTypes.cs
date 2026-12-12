using FluentResults;

namespace Qlarissa.Application.Updates;

/// <summary>The upstream could not be reached (no connectivity, connection refused, timeout). Safe to retry later.</summary>
public sealed class NetworkUnavailableError(string message) : Error(message);

/// <summary>The upstream returned no price points beyond the stored last data point. Nothing was changed; this is not a history update.</summary>
public sealed class NoNewHistoryError(string message) : Error(message);

/// <summary>Durable position of an outbox record: the security update and this progress are committed in one transaction.</summary>
public sealed record OutboxProgress(long OutboxId);

public enum SecurityUpdateOutcome
{
    Updated,
    NoNewHistory,
    Failed
}

public enum ExchangeOpenness
{
    NotAlwaysOpen,
    AlwaysOpen,
    /// <summary>No baseline older than the lookback exists, but the latest known state is REGULAR and no non-REGULAR state is known.</summary>
    ProvisionallyAlwaysOpen
}
