using Microsoft.Extensions.Logging;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;

namespace Qlarissa.Application.Updates;

/// <summary>
/// Executes automatic security updates one at a time (process-wide), waiting for connectivity and retrying network failures with
/// bounded backoff. Only cancellation ends a network wait; permanent failures are reported as outcomes so callers can move on.
/// </summary>
public sealed class AutomaticSecurityUpdateRunner(
    IUpdateScopeFactory scopes,
    INetworkConnectivityMonitor connectivity,
    AutomaticSecurityUpdateOptions options,
    ILogger<AutomaticSecurityUpdateRunner> logger,
    TimeProvider? timeProvider = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<SecurityUpdateOutcome> UpdateAsync(int securityId, OutboxProgress? progress, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var delay = options.RetryInitialDelay;
            while (true)
            {
                await connectivity.WaitForConnectivityAsync(cancellationToken);

                FluentResults.Result result;
                try
                {
                    await using var scope = scopes.CreateScope();
                    result = await scope.SecurityManager.UpdateSecurityAsync(securityId, progress, cancellationToken);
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
        finally
        {
            _gate.Release();
        }
    }
}
