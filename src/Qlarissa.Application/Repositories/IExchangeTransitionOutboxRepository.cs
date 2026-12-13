using Qlarissa.Application.Updates;

namespace Qlarissa.Application.Repositories;

public sealed record PendingExchangeTransition(long Id, int ExchangeId, string ExchangeShortName, int LastProcessedSecurityId);

/// <summary>Durable work list for "exchange closed, update its securities" (REGULAR to non-REGULAR transitions).</summary>
public interface IExchangeTransitionOutboxRepository
{
    /// <summary>The oldest record that is not completed yet, or null.</summary>
    Task<PendingExchangeTransition?> GetOldestPendingAsync(CancellationToken cancellationToken);

    /// <summary>Moves the cursor forward (never backwards) for a security that needs no database write (no new history).</summary>
    Task AdvanceAsync(long id, int securityId, CancellationToken cancellationToken);

    /// <summary>Removes a record whose securities have all been processed.</summary>
    Task CompleteAsync(long id, CancellationToken cancellationToken);
}
