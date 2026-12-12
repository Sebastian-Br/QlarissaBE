using Microsoft.Extensions.Logging;
using Qlarissa.Application.Settings;

namespace Qlarissa.Application.Updates;

/// <summary>
/// Evaluates once immediately, then at UTC-aligned interval+delay slots. The next slot is always computed from the current time after an
/// evaluation, so slots missed during a long evaluation (or while offline) are skipped, never replayed and never overlap.
/// </summary>
public sealed class AlwaysOpenUpdateScheduler(
    AlwaysOpenExchangeUpdater updater,
    AutomaticSecurityUpdateOptions options,
    ILogger<AlwaysOpenUpdateScheduler> logger,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await EvaluateSafelyAsync(cancellationToken);

        while (!cancellationToken.IsCancellationRequested)
        {
            var next = UpdateSchedule.NextSlot(
                _time.GetUtcNow().UtcDateTime,
                options.AlwaysOpenExchangeSecurityUpdateInterval,
                options.AlwaysOpenExchangeSecurityUpdateDelay);
            await Task.Delay(next - _time.GetUtcNow().UtcDateTime, _time, cancellationToken);
            await EvaluateSafelyAsync(cancellationToken);
        }
    }

    // A failed evaluation (e.g. database down) must not end the schedule; the next slot retries.
    private async Task EvaluateSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await updater.EvaluateAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Evaluation of always-open exchange securities failed; waiting for the next slot.");
        }
    }
}