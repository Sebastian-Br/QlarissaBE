namespace Qlarissa.WebAPI.Tests;

/// <summary>
/// Startup configuration checks in <see cref="Program.Main"/>. Each case is invalid, so Main throws while registering
/// services, before the host is built or started.
/// </summary>
public class StartupConfigurationTests
{
    private const string ValidJwtKey = "0123456789abcdef0123456789abcdef";
    private const string ValidOrigin = "https://frontend.example";

    private static string StartWith(params string[] settings)
    {
        string[] args =
        [
            "--environment=Production",
            "--PythonServices:Enabled=false",
            "--AutomaticSecurityUpdates:Enabled=false",
            "--LivePrices:Enabled=false",
            .. settings.Select(setting => "--" + setting)
        ];
        return Assert.Throws<InvalidOperationException>(() => Program.Main(args)).Message;
    }

    [Fact]
    public void ShortJwtKey_IsRejectedFirst()
    {
        var message = StartWith("Jwt:Key=too-short", "ServiceAuth:ApiKey=short", "Cors:AllowedOrigins:0=not-an-origin");

        Assert.Equal("Configure Jwt:Key with a secret of at least 32 UTF-8 bytes using a secure configuration provider.", message);
    }

    [Fact]
    public void ShortServiceApiKey_IsRejectedBeforeCorsOrigins()
    {
        var message = StartWith($"Jwt:Key={ValidJwtKey}", "ServiceAuth:ApiKey=short", "Cors:AllowedOrigins:0=not-an-origin");

        Assert.Equal("Configure ServiceAuth:ApiKey with a secret of at least 32 UTF-8 bytes, or leave it unset to disable service endpoints.", message);
    }

    [Fact]
    public void MissingFrontendOrigins_AreRejected()
    {
        var message = StartWith($"Jwt:Key={ValidJwtKey}");

        Assert.Equal("Configure Cors:AllowedOrigins with one or more exact frontend origins.", message);
    }

    [Theory]
    [InlineData("frontend.example")]
    [InlineData("ftp://frontend.example")]
    [InlineData("https://frontend.example/app")]
    [InlineData("https://user@frontend.example")]
    [InlineData("https://frontend.example?x=1")]
    [InlineData("https://frontend.example#top")]
    [InlineData("https://*.frontend.example")]
    public void InexactFrontendOrigin_IsRejected(string origin)
    {
        var message = StartWith($"Jwt:Key={ValidJwtKey}", $"Cors:AllowedOrigins:0={ValidOrigin}", $"Cors:AllowedOrigins:1={origin}");

        Assert.Equal($"Cors:AllowedOrigins entry '{origin}' must be an exact HTTP(S) origin without a path, credentials, query, or fragment.", message);
    }
}
