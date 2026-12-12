using Qlarissa.Application.Updates;

namespace Qlarissa.Application.Repositories;

public sealed record PendingExchangeTransition(long Id, int ExchangeId, string ExchangeShortName, int LastProcessedSecurityId);

/// <summary>Durable work list for "exchange closed, update its securities" (REGULAR to non-REGULAR transitions).</summary>
public interface IExchangeTransitionOutboxRepository
{
    /// <summary>The oldest record that is not completed yet, or null.</summary>
    Task<PendingExchangeTransition?> GetOldestPendingAsync(CancellationToken cancellationToken);

    /// <summary>Moves the cursor forward (never backwards) for a security that needs no database write (no new data, permanent failure).</summary>
    Task AdvanceAsync(long id, int securityId, CancellationToken cancellationToken);

    /// <summary>Removes a record whose securities have all been processed.</summary>
    Task CompleteAsync(long id, CancellationToken cancellationToken);
}

/// <summary>One unit of automatic work with its own short-lived data access, so tracked entities never accumulate.</summary>
public interface IUpdateScope : IAsyncDisposable
{
    Interfaces.ISecurityManager SecurityManager { get; }
    ISecurityRepository Securities { get; }
    IExchangeRepository Exchanges { get; }
    IExchangeTransitionOutboxRepository Outbox { get; }
}

public interface IUpdateScopeFactory
{
    IUpdateScope CreateScope();
}
