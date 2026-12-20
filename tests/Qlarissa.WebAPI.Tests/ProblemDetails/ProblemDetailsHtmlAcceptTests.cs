using System.Net;
using FluentResults;
using Moq;
using Qlarissa.Application.Updates;
using static Qlarissa.WebAPI.Tests.ProductionPipelineTestApi;

namespace Qlarissa.WebAPI.Tests;

/// <summary>API errors stay problem JSON when the client only accepts HTML; successful and non-API responses keep content negotiation. Runs through the production middleware pipeline (see <see cref="ProductionPipelineTestApi"/>).</summary>
public class ProblemDetailsHtmlAcceptTests
{
    [Fact]
    public async Task HtmlOnlyAccept_ApiErrorsWithoutControllerEndpoint_AreStillProblemJson()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();

        // Bodiless statuses completed by status code pages.
        using var notFound = await api.SendAsync(HttpMethod.Get, "/api/DoesNotExist", accept: HtmlOnly);
        await AssertProblemAsync(notFound, HttpStatusCode.NotFound);

        using var wrongMethod = await api.SendAsync(HttpMethod.Get, SyncPath, accept: HtmlOnly);
        await AssertProblemAsync(wrongMethod, HttpStatusCode.MethodNotAllowed);
        Assert.Contains("PUT", wrongMethod.Content.Headers.Allow);

        // An exception thrown by middleware before any endpoint ran.
        var throwing = new HttpRequestMessage(HttpMethod.Get, "/api/DoesNotExist");
        throwing.Headers.Add(ThrowHeader, "secret");
        throwing.Headers.TryAddWithoutValidation("Accept", HtmlOnly);
        using var crashed = await api.Client.SendAsync(throwing);
        var problem = await AssertProblemAsync(crashed, HttpStatusCode.InternalServerError);
        Assert.Equal(ApiProblemDetails.UnexpectedErrorDetail, problem.GetProperty("detail").GetString());
        Assert.DoesNotContain("secret", problem.GetRawText());
    }

    [Fact]
    public async Task HtmlOnlyAccept_ControllerErrorsAreProblemJson_WhileSuccessAndNonApiResponsesAreUnchanged()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        api.Settings.SetupSequence(settings => settings.GetDisplaySettingsAsync("user-1", Domain.Settings.DeviceProfile.Desktop))
            .ReturnsAsync([])
            .ThrowsAsync(new InvalidOperationException("secret connection string"));
        api.Securities.Setup(securities => securities.UpdateSecurityAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Fail(new NoNewHistoryError("nothing newer")));

        using var ok = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetDisplaySettings?deviceProfile=0", accept: HtmlOnly);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("application/json", ok.Content.Headers.ContentType?.MediaType);

        using var crashed = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetDisplaySettings?deviceProfile=0", accept: HtmlOnly);
        Assert.Equal(ApiProblemDetails.UnexpectedErrorDetail,
            (await AssertProblemAsync(crashed, HttpStatusCode.InternalServerError)).GetProperty("detail").GetString());

        using var invalid = await api.SendAsync(HttpMethod.Put, SyncPath, """{"deviceProfile":7,"changes":[]}""", accept: HtmlOnly);
        Assert.True((await AssertProblemAsync(invalid, HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("DeviceProfile", out _));

        using var noNewHistory = await api.SendAsync(HttpMethod.Post, "/api/Security/Update?id=1", accept: HtmlOnly);
        Assert.Equal(ApiProblemDetails.NoNewHistoryCode,
            (await AssertProblemAsync(noNewHistory, HttpStatusCode.BadRequest)).GetProperty("code").GetString());

        using var unauthenticated = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetDisplaySettings?deviceProfile=0",
            authenticated: false, accept: HtmlOnly);
        await AssertProblemAsync(unauthenticated, HttpStatusCode.Unauthorized);

        // The SignalR hub is not part of the REST contract and keeps the framework's content negotiation.
        using var hub = await api.SendAsync(HttpMethod.Post, "/hubs/live-prices/negotiate", authenticated: false, accept: HtmlOnly);
        Assert.Equal(HttpStatusCode.Unauthorized, hub.StatusCode);
        Assert.Equal("text/plain", hub.Content.Headers.ContentType?.MediaType);
    }
}
