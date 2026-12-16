using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace Qlarissa.WebAPI;

/// <summary>
/// Every error response written by this API is an RFC 9457 application/problem+json body produced by the
/// built-in ProblemDetails services: controller failures (<see cref="Microsoft.AspNetCore.Mvc.ControllerBase.Problem(string?, string?, int?, string?, string?, IDictionary{string, object?}?)"/> /
/// <see cref="Microsoft.AspNetCore.Mvc.ControllerBase.ValidationProblem(Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary)"/>), MVC model validation, unhandled exceptions
/// (<see cref="ExceptionHandlerExtensions.UseExceptionHandler(IApplicationBuilder)"/>) and bodiless framework responses
/// such as 401/403/404/405/413/429 (<see cref="StatusCodePagesExtensions.UseStatusCodePages(IApplicationBuilder)"/>).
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
        var writersBefore = services.Where(IsProblemDetailsWriter).ToHashSet();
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
        AlwaysWriteJsonForApiRequests(services, writersBefore);

        // Kestrel signals client errors such as an oversized body (413) by throwing; keep their status instead of 500.
        services.Configure<ExceptionHandlerOptions>(options => options.StatusCodeSelector = exception =>
            exception is BadHttpRequestException badRequest ? badRequest.StatusCode : StatusCodes.Status500InternalServerError);

        return services;
    }

    /// <summary>Adds the Retry-After header to rate-limit rejections; the problem body itself is written by status code pages.</summary>
    public static void SetRetryAfterHeader(OnRejectedContext context)
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
    }

    public static IDictionary<string, object?> WithCode(string code) =>
        new Dictionary<string, object?> { [CodeExtension] = code };

    private static bool IsApiRequest(HttpRequest request) => request.Path.StartsWithSegments("/api");

    private static bool IsProblemDetailsWriter(ServiceDescriptor descriptor) => descriptor.ServiceType == typeof(IProblemDetailsWriter);

    /// <summary>
    /// The framework's JSON writer declines requests whose Accept header excludes JSON (e.g. text/html); status code
    /// pages and the exception handler then fall back to plain text or an empty body. MVC's writer covers matched API controllers
    /// regardless, but not unknown routes (404/405) or failures before an endpoint is selected. Wrapping the framework writer keeps
    /// its serializer, defaults and <see cref="ProblemDetailsOptions.CustomizeProblemDetails"/>, and only widens it to every
    /// /api request. Non-API endpoints (e.g. the SignalR hub) keep the framework's content negotiation.
    /// </summary>
    private static void AlwaysWriteJsonForApiRequests(IServiceCollection services, IReadOnlySet<ServiceDescriptor> writersBefore)
    {
        var jsonWriter = services.Where(IsProblemDetailsWriter).Except(writersBefore).SingleOrDefault()
            ?? throw new InvalidOperationException($"{nameof(AddApiProblemDetails)} must register the ProblemDetails services itself.");

        services[services.IndexOf(jsonWriter)] = ServiceDescriptor.Describe(typeof(IProblemDetailsWriter),
            serviceProvider => new ApiJsonProblemDetailsWriter(
                (IProblemDetailsWriter)ActivatorUtilities.CreateInstance(serviceProvider, jsonWriter.ImplementationType!)),
            jsonWriter.Lifetime);
    }

    private sealed class ApiJsonProblemDetailsWriter(IProblemDetailsWriter jsonWriter) : IProblemDetailsWriter
    {
        public bool CanWrite(ProblemDetailsContext context) => IsApiRequest(context.HttpContext.Request) || jsonWriter.CanWrite(context);

        public ValueTask WriteAsync(ProblemDetailsContext context) => jsonWriter.WriteAsync(context);
    }
}
