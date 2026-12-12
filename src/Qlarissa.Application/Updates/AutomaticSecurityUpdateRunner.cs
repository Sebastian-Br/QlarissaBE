using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Settings;

namespace Qlarissa.Application.Updates;

/// <summary>
/// Executes one automatic security update in its own DI scope (so a scoped DbContext is never shared), waiting for connectivity and
/// retrying network failures with bounded backoff. Mutual exclusion per security is provided by the shared <see cref="ISecurityUpdateLock"/>
/// inside <see cref="ISecurityManager.UpdateSecurityAsync"/> (read, fetch, write and outbox progress); updates of distinct securities are
/// independent. Only cancellation ends a network wait; permanent failures are reported as outcomes so callers can move on.
/// </summary>
public sealed class AutomaticSecurityUpdateRunner(
    IUpdateScopeFactory scopes,
    INetworkConnectivityMonitor connectivity,
    AutomaticSecurityUpdateOptions options,
    ILogger<AutomaticSecurityUpdateRunner> logger,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<SecurityUpdateOutcome> UpdateAsync(int securityId, OutboxProgress? progress, CancellationToken cancellationToken)
    {
        var delay = options.RetryInitialDelay;
        while (true)
        {
            await connectivity.WaitForConnectivityAsync(cancellationToken);

            FluentResults.Result result;
            try
            {
                await using var scope = scopes.CreateScope();
                result = await scope.Manager.UpdateSecurityAsync(securityId, progress, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Automatic update of security {SecurityId} failed unexpectedly.", securityId);
                return SecurityUpdateOutcome.Failed;
            }

            if (result.IsSuccess)
                return SecurityUpdateOutcome.Updated;
            if (result.HasError<NoNewHistoryError>())
                return SecurityUpdateOutcome.NoNewHistory;
            if (!result.HasError<NetworkUnavailableError>())
            {
                logger.LogWarning("Automatic update of security {SecurityId} failed: {Errors}", securityId, string.Join(" ", result.Errors.Select(e => e.Message)));
                return SecurityUpdateOutcome.Failed;
            }

            connectivity.ReportFailure();
            logger.LogWarning("Automatic update of security {SecurityId} hit a network failure; retrying in {Delay}.", securityId, delay);
            await Task.Delay(delay, _time, cancellationToken);
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, options.RetryMaxDelay.Ticks));
        }
    }
}
