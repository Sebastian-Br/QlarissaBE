using Microsoft.Extensions.Logging;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;

namespace Qlarissa.Application.Updates;

/// <summary>Interval fallback: updates the securities of always-open exchanges, which never produce a closing transition.</summary>
public sealed class AlwaysOpenExchangeUpdater(
    IUpdateScopeFactory scopes,
    AutomaticSecurityUpdateRunner runner,
    INetworkConnectivityMonitor connectivity,
    AutomaticSecurityUpdateOptions options,
    ILogger<AlwaysOpenExchangeUpdater> logger,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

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
