using Qlarissa.Application.Settings;
using Qlarissa.Application.Updates;

namespace Qlarissa.Infrastructure;

/// <summary>Any HTTP response from the configured URL (even an error status) proves the upstream is reachable; only transport failures and timeouts do not.</summary>
public sealed class HttpConnectivityProbe(HttpClient client, AutomaticSecurityUpdateOptions options) : IConnectivityProbe
{
    public async Task<bool> IsReachableAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.ConnectivityProbeTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, options.ConnectivityProbeUrl);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return true;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
