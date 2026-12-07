using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Qlarissa.WebAPI.Authentication;

public sealed class ServiceApiKeyOptions : AuthenticationSchemeOptions
{
    public const string SchemeName = "ServiceApiKey";
    public const string SectionName = "ServiceAuth";
    public const string HeaderName = "X-Api-Key";
    public const int MinimumKeyBytes = 32;

    /// <summary>Supplied via environment/secret configuration (ServiceAuth__ApiKey); never stored in the repository.</summary>
    public string? ApiKey { get; set; }

    public bool IsValid => string.IsNullOrEmpty(ApiKey) || Encoding.UTF8.GetByteCount(ApiKey) >= MinimumKeyBytes;
}

/// <summary>
/// Authenticates service callers (the market-state poller) by a shared secret. It is only used by endpoints that name this
/// scheme explicitly, fails closed when no key is configured and never grants user (JWT) access.
/// </summary>
public sealed class ServiceApiKeyAuthenticationHandler(
    IOptionsMonitor<ServiceApiKeyOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<ServiceApiKeyOptions>(options, logger, encoder)
{
    public const string ServiceRole = "ExchangeStateWriter";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var configured = Options.ApiKey;
        if (string.IsNullOrEmpty(configured) || !Options.IsValid)
            return Task.FromResult(AuthenticateResult.Fail("Service authentication is not configured."));

        var remote = Context.Connection.RemoteIpAddress;
        if (!Request.IsHttps && (remote is null || !System.Net.IPAddress.IsLoopback(remote)))
            return Task.FromResult(AuthenticateResult.Fail("Service credentials require HTTPS."));

        if (!Request.Headers.TryGetValue(ServiceApiKeyOptions.HeaderName, out var values) || values.Count != 1 || string.IsNullOrEmpty(values[0]))
            return Task.FromResult(AuthenticateResult.NoResult());

        // Hashing equalizes lengths so the comparison is constant-time for any input.
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(configured));
        var provided = SHA256.HashData(Encoding.UTF8.GetBytes(values[0]!));
        if (!CryptographicOperations.FixedTimeEquals(expected, provided))
            return Task.FromResult(AuthenticateResult.Fail("Invalid service credentials."));

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "service"), new Claim(ClaimTypes.Role, ServiceRole)], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
