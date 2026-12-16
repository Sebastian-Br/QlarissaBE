using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Qlarissa.WebAPI.LivePrices;

namespace Qlarissa.WebAPI.Authentication;

public static class AuthenticationServiceCollectionExtensions
{
    private const int MinimumJwtKeyBytes = 32;

    /// <summary>
    /// Registers JWT bearer authentication (the default scheme) and the service API key scheme. Throws at startup when
    /// Jwt:Key is missing or too short, or when a configured service API key is too short.
    /// </summary>
    public static IServiceCollection AddQlarissaAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var jwtSigningKey = ReadJwtSigningKey(configuration);
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.TokenValidationParameters = CreateTokenValidationParameters(configuration, jwtSigningKey);
                options.Events = new JwtBearerEvents { OnMessageReceived = ReadLivePriceHubAccessTokenFromQuery };
            });

        var serviceApiKey = ReadServiceApiKey(configuration);
        services.AddAuthentication()
            .AddScheme<ServiceApiKeyOptions, ServiceApiKeyAuthenticationHandler>(
                ServiceApiKeyOptions.SchemeName, options => options.ApiKey = serviceApiKey.ApiKey);

        return services;
    }

    private static string ReadJwtSigningKey(IConfiguration configuration)
    {
        var jwtKey = configuration["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(jwtKey) || Encoding.UTF8.GetByteCount(jwtKey) < MinimumJwtKeyBytes)
            throw new InvalidOperationException("Configure Jwt:Key with a secret of at least 32 UTF-8 bytes using a secure configuration provider.");

        return jwtKey;
    }

    private static TokenValidationParameters CreateTokenValidationParameters(IConfiguration configuration, string jwtSigningKey) => new()
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = configuration["Jwt:Issuer"],
        ValidAudience = configuration["Jwt:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSigningKey)),
        NameClaimType = ClaimTypes.Name,
        RoleClaimType = ClaimTypes.Role
    };

    /// <summary>
    /// Browsers cannot send an Authorization header when opening a WebSocket, so SignalR passes the token as the
    /// access_token query parameter. It is only accepted on the live price hub.
    /// </summary>
    private static Task ReadLivePriceHubAccessTokenFromQuery(MessageReceivedContext context)
    {
        if (context.Request.Path.StartsWithSegments(LivePriceHub.Path))
        {
            var accessToken = context.Request.Query["access_token"];
            if (!string.IsNullOrEmpty(accessToken))
                context.Token = accessToken;
        }

        return Task.CompletedTask;
    }

    private static ServiceApiKeyOptions ReadServiceApiKey(IConfiguration configuration)
    {
        var serviceApiKey = new ServiceApiKeyOptions { ApiKey = configuration[$"{ServiceApiKeyOptions.SectionName}:ApiKey"] };
        if (!serviceApiKey.IsValid)
            throw new InvalidOperationException($"Configure {ServiceApiKeyOptions.SectionName}:ApiKey with a secret of at least {ServiceApiKeyOptions.MinimumKeyBytes} UTF-8 bytes, or leave it unset to disable service endpoints.");

        return serviceApiKey;
    }
}
