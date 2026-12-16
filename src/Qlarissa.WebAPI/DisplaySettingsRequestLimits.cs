using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Qlarissa.Application.Settings;

namespace Qlarissa.WebAPI;

/// <summary>Request rate and body size limits for the display settings endpoints, configured by <see cref="DisplaySettingsOptions"/>.</summary>
public static class DisplaySettingsRequestLimits
{
    public const string RateLimitPolicyName = "DisplaySettings";

    private const string SyncDisplaySettingsPath = "/api/Settings/SyncDisplaySettings";

    /// <summary>
    /// Registers the rate limiter with the DisplaySettings policy: a fixed window per user. Rejections are 429 with a
    /// Retry-After header; status code pages write the problem body.
    /// </summary>
    public static IServiceCollection AddDisplaySettingsRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, _) =>
            {
                ApiProblemDetails.SetRetryAfterHeader(context);
                return ValueTask.CompletedTask;
            };
            options.AddPolicy(RateLimitPolicyName, context =>
            {
                var limits = GetLimits(context);
                return RateLimitPartition.GetFixedWindowLimiter(GetRateLimitPartitionKey(context), _ =>
                    new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = limits.RequestsPerWindow,
                        Window = TimeSpan.FromSeconds(limits.RateLimitWindowSeconds),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });
        });

    /// <summary>
    /// Limits the SyncDisplaySettings request body to MaxRequestBodyBytes. A larger declared Content-Length is rejected
    /// with 413 right away; a larger streamed body fails while it is read.
    /// </summary>
    public static IApplicationBuilder UseDisplaySettingsRequestSizeLimit(this IApplicationBuilder app) =>
        app.Use(LimitSyncDisplaySettingsBodySize);

    private static async Task LimitSyncDisplaySettingsBodySize(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.Equals(SyncDisplaySettingsPath, StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        var maxRequestBytes = GetLimits(context).MaxRequestBodyBytes;
        var requestBodySize = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (requestBodySize is not null && !requestBodySize.IsReadOnly)
            requestBodySize.MaxRequestBodySize = maxRequestBytes;

        if (context.Request.ContentLength > maxRequestBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        await next(context);
    }

    private static DisplaySettingsOptions GetLimits(HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptions<DisplaySettingsOptions>>().Value;

    /// <summary>The user's id or email claim; the remote IP address for anonymous requests.</summary>
    private static string GetRateLimitPartitionKey(HttpContext context) =>
        context.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? context.User.FindFirst("sub")?.Value
        ?? context.User.FindFirstValue(ClaimTypes.Email)
        ?? context.User.FindFirst("email")?.Value
        ?? context.Connection.RemoteIpAddress?.ToString()
        ?? "unknown";
}
