using Qlarissa.WebAPI.Authentication;

namespace Qlarissa.WebAPI;

public static class FrontendCorsServiceCollectionExtensions
{
    public const string PolicyName = "AllowFrontend";

    /// <summary>
    /// Allows the frontend origins from Cors:AllowedOrigins to call the API with credentials (the refresh cookie), and
    /// registers the <see cref="RefreshRequestOriginPolicy"/> for the same origins. Throws at startup unless every
    /// configured origin is an exact HTTP(S) origin.
    /// </summary>
    public static IServiceCollection AddFrontendCors(this IServiceCollection services, IConfiguration configuration)
    {
        var allowedOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        ValidateFrontendOrigins(allowedOrigins);

        services.AddSingleton(new RefreshRequestOriginPolicy(allowedOrigins));
        return services.AddCors(options => options.AddPolicy(PolicyName, policy => policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));
    }

    private static void ValidateFrontendOrigins(string[] origins)
    {
        if (origins.Length == 0)
            throw new InvalidOperationException("Configure Cors:AllowedOrigins with one or more exact frontend origins.");

        foreach (var origin in origins)
        {
            if (!IsExactHttpOrigin(origin))
                throw new InvalidOperationException($"Cors:AllowedOrigins entry '{origin}' must be an exact HTTP(S) origin without a path, credentials, query, or fragment.");
        }
    }

    /// <summary>An origin such as https://app.example or http://localhost:3000: scheme, host and optional port only.</summary>
    private static bool IsExactHttpOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri))
            return false;

        var isHttp = originUri.Scheme == Uri.UriSchemeHttp || originUri.Scheme == Uri.UriSchemeHttps;
        var hasOnlySchemeHostAndPort = originUri.AbsolutePath == "/"
            && string.IsNullOrEmpty(originUri.UserInfo)
            && string.IsNullOrEmpty(originUri.Query)
            && string.IsNullOrEmpty(originUri.Fragment);
        var isLiteral = !origin.Contains('*') && string.Equals(origin, origin.Trim(), StringComparison.Ordinal);

        return isHttp && hasOnlySchemeHostAndPort && isLiteral;
    }
}
