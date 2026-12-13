using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;

namespace Qlarissa.Application.Updates;

/// <summary>
/// Interval fallback: updates the securities of always-open exchanges, which never produce a closing transition. <see cref="RunAsync"/>
/// evaluates once immediately, then at UTC-aligned interval+delay slots. The next slot is always computed from the current time after an
/// evaluation, so slots missed during a long evaluation (or while offline) are skipped, never replayed and never overlap.
/// </summary>
public sealed class AlwaysOpenExchangeUpdater(
    IUpdateScopeFactory scopes,
    AutomaticSecurityUpdateRunner runner,
    INetworkConnectivityMonitor connectivity,
    AutomaticSecurityUpdateOptions options,
    ILogger<AlwaysOpenExchangeUpdater> logger,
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
            await EvaluateAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Evaluation of always-open exchange securities failed; waiting for the next slot.");
        }
    }

    /// <summary>One evaluation: classifies the exchanges now and updates each qualifying exchange's securities sequentially.</summary>
    public async Task EvaluateAsync(CancellationToken cancellationToken)
    {
        // Paused while offline; resumes (once) on connectivity.
        await connectivity.WaitForConnectivityAsync(cancellationToken);

        var cutoff = _time.GetUtcNow().UtcDateTime - AutomaticSecurityUpdateOptions.NonRegularLookback;
        IReadOnlyList<ExchangeStateSummary> summaries;
        await using (var scope = scopes.CreateScope())
            summaries = await scope.Exchanges.GetStateSummariesAsync(cutoff, cancellationToken);

        foreach (var summary in summaries.OrderBy(s => s.ExchangeId))
        {
            var openness = ExchangeClassifier.Classify(summary);
            if (openness == ExchangeOpenness.NotAlwaysOpen)
                continue;
            if (openness == ExchangeOpenness.ProvisionallyAlwaysOpen)
                logger.LogInformation("Exchange {Exchange} has no baseline older than the lookback window; treating it as always-open provisionally.", summary.ShortName);

            var cursor = 0;
            while (true)
            {
                IReadOnlyList<int> ids;
                await using (var scope = scopes.CreateScope())
                    ids = await scope.Securities.GetSecurityIdsOfExchangeAsync(summary.ExchangeId, cursor, options.BatchSize, cancellationToken);
                if (ids.Count == 0)
                    break;

                foreach (var id in ids)
                {
                    await runner.UpdateAsync(id, null, cancellationToken);
                    cursor = id;
                }
            }
        }
    }
}
