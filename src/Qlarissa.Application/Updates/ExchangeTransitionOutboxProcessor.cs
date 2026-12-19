using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;

namespace Qlarissa.Application.Updates;

/// <summary>
/// Works through the exchange-transition outbox: oldest record first, the securities of its exchange in id order. Each successful update
/// commits together with the record's cursor (at-least-once; a crash repeats at most the security in flight).
/// </summary>
public sealed class ExchangeTransitionOutboxProcessor(
    IUpdateScopeFactory scopes,
    AutomaticSecurityUpdateRunner runner,
    AutomaticSecurityUpdateOptions options,
    ILogger<ExchangeTransitionOutboxProcessor> logger,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>Processes records until none is pending. Returns the number of completed records.</summary>
    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        var completedCount = 0;
        while (await GetOldestPendingAsync(cancellationToken) is PendingExchangeTransition pending)
        {
            await UpdateSecuritiesOfExchangeAsync(pending, cancellationToken);
            await CompleteAsync(pending, cancellationToken);
            completedCount++;
        }
        return completedCount;
    }

    private async Task<PendingExchangeTransition?> GetOldestPendingAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateScope();
        return await scope.Outbox.GetOldestPendingAsync(cancellationToken);
    }

    /// <summary>
    /// Updates the exchange's securities in id order, starting after the record's durable cursor. Security ids are read in batches;
    /// the next batch starts after the last security that was handled.
    /// </summary>
    private async Task UpdateSecuritiesOfExchangeAsync(PendingExchangeTransition pending, CancellationToken cancellationToken)
    {
        var progress = new OutboxProgress(pending.Id);
        var lastHandledSecurityId = pending.LastProcessedSecurityId;
        while (true)
        {
            var securityIds = await GetSecurityIdsAfterAsync(pending.ExchangeId, lastHandledSecurityId, cancellationToken);
            if (securityIds.Count == 0)
                return;

            foreach (var securityId in securityIds)
            {
                var outcome = await UpdateUntilSettledAsync(securityId, progress, pending, cancellationToken);
                if (outcome == SecurityUpdateOutcome.NoNewHistory)
                    await RecordNoOpProgressAsync(pending, securityId, cancellationToken);
                lastHandledSecurityId = securityId;
            }
        }
    }

    private async Task<IReadOnlyList<int>> GetSecurityIdsAfterAsync(int exchangeId, int afterSecurityId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateScope();
        return await scope.Securities.GetSecurityIdsOfExchangeAsync(exchangeId, afterSecurityId, options.BatchSize, cancellationToken);
    }

    // A successful update commits the cursor in its own transaction. A security without new history writes nothing,
    // so its cursor has to be persisted separately.
    private async Task RecordNoOpProgressAsync(PendingExchangeTransition pending, int securityId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateScope();
        await scope.Outbox.AdvanceAsync(pending.Id, securityId, cancellationToken);
    }

    private async Task CompleteAsync(PendingExchangeTransition pending, CancellationToken cancellationToken)
    {
        await using (var scope = scopes.CreateScope())
            await scope.Outbox.CompleteAsync(pending.Id, cancellationToken);
        logger.LogInformation("Finished updating the securities of exchange {Exchange} after its market closed.", pending.ExchangeShortName);
    }

    // A failed update keeps the record pending at its durable cursor: the same security is retried with bounded backoff (never a busy loop)
    // until it succeeds, so no security is skipped or its event completed early. Only cancellation (host shutdown) leaves the loop otherwise.
    private async Task<SecurityUpdateOutcome> UpdateUntilSettledAsync(int securityId, OutboxProgress progress, PendingExchangeTransition pending, CancellationToken cancellationToken)
    {
        var retryDelay = options.RetryInitialDelay;
        while (true)
        {
            var outcome = await runner.UpdateAsync(securityId, progress, cancellationToken);
            if (outcome != SecurityUpdateOutcome.Failed)
                return outcome;

            logger.LogError("Updating security {SecurityId} of exchange {Exchange} failed; the event stays pending and is retried in {Delay}.", securityId, pending.ExchangeShortName, retryDelay);
            await Task.Delay(retryDelay, _time, cancellationToken);
            retryDelay = DoubleUpToMax(retryDelay);
        }
    }

    private TimeSpan DoubleUpToMax(TimeSpan retryDelay)
        => TimeSpan.FromTicks(Math.Min(retryDelay.Ticks * 2, options.RetryMaxDelay.Ticks));
}