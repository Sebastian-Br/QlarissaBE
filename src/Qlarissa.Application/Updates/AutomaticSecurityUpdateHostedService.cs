using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Qlarissa.Application.Settings;

namespace Qlarissa.Application.Updates;

/// <summary>Runs the interval fallback and the exchange-transition outbox worker for the lifetime of the (single) backend instance.</summary>
public sealed class AutomaticSecurityUpdateHostedService(
    AlwaysOpenUpdateScheduler scheduler,
    ExchangeTransitionOutboxProcessor outbox,
    AutomaticSecurityUpdateOptions options,
    ILogger<AutomaticSecurityUpdateHostedService> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.WhenAll(
            Task.Run(() => RunSchedulerAsync(stoppingToken), stoppingToken),
            Task.Run(() => RunOutboxAsync(stoppingToken), stoppingToken));

    private async Task RunSchedulerAsync(CancellationToken stoppingToken)
    {
        try
        {
            await scheduler.RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunOutboxAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.OutboxPollInterval);
        do
        {
            try
            {
                await outbox.ProcessPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Processing the exchange-transition outbox failed; it will be retried.");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken token)
    {
        try
        {
            return await timer.WaitForNextTickAsync(token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
