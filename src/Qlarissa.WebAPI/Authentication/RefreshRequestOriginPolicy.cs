namespace Qlarissa.WebAPI.Authentication;

/// <summary>
/// Refresh and logout rely on the refresh cookie, which the browser sends automatically. To guard against cross-site
/// requests they are only accepted from the frontend: the Origin header must exactly match a configured frontend origin.
/// The Referer header is deliberately not used as a fallback.
/// </summary>
public sealed class RefreshRequestOriginPolicy(IReadOnlyCollection<string> allowedOrigins)
{
    private readonly IReadOnlyCollection<string> _allowedOrigins = allowedOrigins ?? throw new ArgumentNullException(nameof(allowedOrigins));

    public bool IsAllowed(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        return !string.IsNullOrEmpty(origin) && _allowedOrigins.Contains(origin, StringComparer.Ordinal);
    }
}
