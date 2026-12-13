using Microsoft.Extensions.Logging;
using Qlarissa.Application.Settings;

namespace Qlarissa.Application.Updates;

/// <summary>Probes whether the upstream data provider is reachable from this machine (implemented in Infrastructure).</summary>
public interface IConnectivityProbe
{
    Task<bool> IsReachableAsync(CancellationToken cancellationToken);
}

public interface INetworkConnectivityMonitor
{
    /// <summary>True when the upstream was recently confirmed reachable; probes otherwise.</summary>
    Task<bool> IsOnlineAsync(CancellationToken cancellationToken);

    /// <summary>Returns once the upstream is reachable, probing with bounded backoff. Throws only on cancellation.</summary>
    Task WaitForConnectivityAsync(CancellationToken cancellationToken);

    /// <summary>Forget a cached online verdict, e.g. after an operation failed with a network error.</summary>
    void ReportFailure();
}

public sealed class NetworkConnectivityMonitor(
    IConnectivityProbe probe,
    AutomaticSecurityUpdateOptions options,
    TimeProvider? timeProvider = null,
    ILogger<NetworkConnectivityMonitor>? logger = null) : INetworkConnectivityMonitor
{
    private static readonly TimeSpan OnlineCacheDuration = TimeSpan.FromSeconds(15);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private long _onlineUntilTicks;

    public async Task<bool> IsOnlineAsync(CancellationToken cancellationToken)
    {
        if (_time.GetUtcNow().UtcTicks < Interlocked.Read(ref _onlineUntilTicks))
            return true;

        bool reachable;
        try
        {
            reachable = await probe.IsReachableAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The probe maps expected transport failures to false itself, so anything thrown here is unexpected (a defect), not an outage.
            logger?.LogError(ex, "The connectivity probe threw unexpectedly; treating the upstream as unreachable.");
            reachable = false;
        }

        if (reachable)
            Interlocked.Exchange(ref _onlineUntilTicks, (_time.GetUtcNow() + OnlineCacheDuration).UtcTicks);
        return reachable;
    }

    public async Task WaitForConnectivityAsync(CancellationToken cancellationToken)
    {
        var delay = options.ConnectivityRecheckInterval;
        while (!await IsOnlineAsync(cancellationToken))
        {
            await Task.Delay(delay, _time, cancellationToken);
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, options.RetryMaxDelay.Ticks));
        }
    }

    public void ReportFailure() => Interlocked.Exchange(ref _onlineUntilTicks, 0);
}
