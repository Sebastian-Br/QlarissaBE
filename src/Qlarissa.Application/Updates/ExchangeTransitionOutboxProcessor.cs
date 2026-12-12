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
        var completed = 0;
        while (true)
        {
            PendingExchangeTransition? pending;
            await using (var scope = scopes.CreateScope())
                pending = await scope.Outbox.GetOldestPendingAsync(cancellationToken);
            if (pending is null)
                return completed;

            await ProcessAsync(pending, cancellationToken);
            completed++;
        }
    }

    private async Task ProcessAsync(PendingExchangeTransition pending, CancellationToken cancellationToken)
    {
        var cursor = pending.LastProcessedSecurityId;
        var progress = new OutboxProgress(pending.Id);
        while (true)
        {
            IReadOnlyList<int> ids;
            await using (var scope = scopes.CreateScope())
                ids = await scope.Securities.GetSecurityIdsOfExchangeAsync(pending.ExchangeId, cursor, options.BatchSize, cancellationToken);
            if (ids.Count == 0)
                break;

            foreach (var id in ids)
            {
                var outcome = await UpdateUntilSettledAsync(id, progress, pending, cancellationToken);
                if (outcome == SecurityUpdateOutcome.NoNewHistory)
                {
                    // Intentional terminal no-op (nothing was written), so the cursor is persisted separately.
                    await using var scope = scopes.CreateScope();
                    await scope.Outbox.AdvanceAsync(pending.Id, id, cancellationToken);
                }
                cursor = id;
            }
        }

        await using (var scope = scopes.CreateScope())
            await scope.Outbox.CompleteAsync(pending.Id, cancellationToken);
        logger.LogInformation("Finished updating the securities of exchange {Exchange} after its market closed.", pending.ExchangeShortName);
    }

    // A failed update keeps the record pending at its durable cursor: the same security is retried with bounded backoff (never a busy loop)
    // until it succeeds, so no security is skipped or its event completed early. Only cancellation (host shutdown) leaves the loop otherwise.
    private async Task<SecurityUpdateOutcome> UpdateUntilSettledAsync(int id, OutboxProgress progress, PendingExchangeTransition pending, CancellationToken cancellationToken)
    {
        var delay = options.RetryInitialDelay;
        while (true)
        {
            var outcome = await runner.UpdateAsync(id, progress, cancellationToken);
            if (outcome != SecurityUpdateOutcome.Failed)
                return outcome;

            logger.LogError("Updating security {SecurityId} of exchange {Exchange} failed; the event stays pending and is retried in {Delay}.", id, pending.ExchangeShortName, delay);
            await Task.Delay(delay, _time, cancellationToken);
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, options.RetryMaxDelay.Ticks));
        }
    }
}