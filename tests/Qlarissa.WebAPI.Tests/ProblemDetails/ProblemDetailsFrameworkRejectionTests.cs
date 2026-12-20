using System.Net;
using System.Text.Json;
using Moq;
using static Qlarissa.WebAPI.Tests.ProductionPipelineTestApi;

namespace Qlarissa.WebAPI.Tests;

/// <summary>Rejections produced by the framework or middleware (routing, request size, rate limiting, unhandled exceptions) as problem responses. Runs through the production middleware pipeline (see <see cref="ProductionPipelineTestApi"/>).</summary>
public class ProblemDetailsFrameworkRejectionTests
{
    [Fact]
    public async Task UnknownRouteAndWrongMethod_AreProblems()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();

        using var notFound = await api.SendAsync(HttpMethod.Get, "/api/DoesNotExist");
        await AssertProblemAsync(notFound, HttpStatusCode.NotFound);

        using var wrongMethod = await api.SendAsync(HttpMethod.Get, SyncPath);
        await AssertProblemAsync(wrongMethod, HttpStatusCode.MethodNotAllowed);
        Assert.Contains("PUT", wrongMethod.Content.Headers.Allow);
    }

    [Fact]
    public async Task OversizedBody_IsProblem_WhetherDeclaredOrStreamed()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync(maxRequestBodyBytes: 100);
        var oversized = $$"""{"deviceProfile":0,"changes":[{"key":"theme","value":"{{new string('x', 400)}}"}]}""";
        // The server rejects before reading the body and may then drop the connection; don't let a later request reuse it.
        api.Client.DefaultRequestHeaders.ConnectionClose = true;

        using var declared = await api.SendAsync(HttpMethod.Put, SyncPath, oversized);
        await AssertProblemAsync(declared, HttpStatusCode.RequestEntityTooLarge);

        var request = new HttpRequestMessage(HttpMethod.Put, SyncPath) { Content = new ChunkedJsonContent(oversized) };
        request.Headers.Add(UserHeader, "user-1");
        using var streamed = await api.Client.SendAsync(request);
        await AssertProblemAsync(streamed, HttpStatusCode.RequestEntityTooLarge);
        api.Settings.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RateLimitRejection_IsProblemWithRetryAfter()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync(requestsPerWindow: 1);
        api.Settings.Setup(settings => settings.GetDisplaySettingsAsync("user-1", Domain.Settings.DeviceProfile.Desktop))
            .ReturnsAsync([]);

        using var first = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetDisplaySettings?deviceProfile=0");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("application/json", first.Content.Headers.ContentType?.MediaType);
        var snapshot = JsonDocument.Parse(await first.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(2, snapshot.GetProperty("maxChangedKeysPerRequest").GetInt32());

        using var limited = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetDisplaySettings?deviceProfile=0");
        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests);
        Assert.NotNull(limited.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task UnhandledException_IsGenericProblemWithoutInternals()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        api.Settings.Setup(settings => settings.GetDisplaySettingsAsync(It.IsAny<string>(), It.IsAny<Domain.Settings.DeviceProfile>()))
            .ThrowsAsync(new InvalidOperationException("secret connection string"));

        using var response = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetDisplaySettings?deviceProfile=0");

        var problem = await AssertProblemAsync(response, HttpStatusCode.InternalServerError);
        Assert.Equal(ApiProblemDetails.UnexpectedErrorDetail, problem.GetProperty("detail").GetString());
        Assert.DoesNotContain("secret", problem.GetRawText());
        Assert.DoesNotContain("InvalidOperationException", problem.GetRawText());
    }
}
