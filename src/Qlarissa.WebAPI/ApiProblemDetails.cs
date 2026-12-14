using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace Qlarissa.WebAPI;

/// <summary>
/// Every error response written by this API is an RFC 9457 <c>application/problem+json</c> body produced by the
/// built-in ProblemDetails services: controller failures (<c>Problem</c>/<c>ValidationProblem</c>), MVC model validation,
/// unhandled exceptions (<c>UseExceptionHandler</c>) and bodiless framework responses such as 401/403/404/405/413/429
/// (<c>UseStatusCodePages</c>).
/// </summary>
public static class ApiProblemDetails
{
    /// <summary>Extension member carrying a stable, machine-readable error code.</summary>
    public const string CodeExtension = "code";

    /// <summary>The security's upstream had no newer history; nothing was updated.</summary>
    public const string NoNewHistoryCode = "no_new_history";

    public const string UnexpectedErrorDetail = "An unexpected error occurred. Please try again later.";

    public static IServiceCollection AddApiProblemDetails(this IServiceCollection services)
    {
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            var problem = context.ProblemDetails;
            // Statuses without a framework default (e.g. 429) still get RFC 9457's "about:blank" type and the reason phrase.
            problem.Type ??= "about:blank";
            problem.Title ??= ReasonPhrases.GetReasonPhrase(problem.Status ?? context.HttpContext.Response.StatusCode);

            // Exception messages are logged by the exception handler but never written to the client.
            if (context.HttpContext.Features.Get<IExceptionHandlerFeature>() is not null
                && problem.Status >= StatusCodes.Status500InternalServerError)
                problem.Detail = UnexpectedErrorDetail;
        });

        // Kestrel signals client errors such as an oversized body (413) by throwing; keep their status instead of 500.
        services.Configure<ExceptionHandlerOptions>(options => options.StatusCodeSelector = exception =>
            exception is BadHttpRequestException badRequest ? badRequest.StatusCode : StatusCodes.Status500InternalServerError);

        return services;
    }

    /// <summary>Adds <c>Retry-After</c> to rate-limit rejections; the problem body itself is written by status code pages.</summary>
    public static void SetRetryAfterHeader(OnRejectedContext context)
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
    }

    public static IDictionary<string, object?> WithCode(string code) =>
        new Dictionary<string, object?> { [CodeExtension] = code };
}
