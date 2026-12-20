using System.Net;
using FluentResults;
using Moq;
using Qlarissa.Application.Settings;
using Qlarissa.Application.Updates;
using static Qlarissa.WebAPI.Tests.ProductionPipelineTestApi;

namespace Qlarissa.WebAPI.Tests;

/// <summary>Request validation errors and failed application results as problem responses. Runs through the production middleware pipeline (see <see cref="ProductionPipelineTestApi"/>).</summary>
public class ProblemDetailsValidationAndResultTests
{
    [Theory]
    [InlineData("""{"deviceProfile":7,"changes":[]}""", "DeviceProfile")]
    [InlineData("""{"deviceProfile":0,"changes":[{"key":"a"},{"key":"b"},{"key":"c"}]}""", "Changes")]
    [InlineData("""{"deviceProfile":0,"changes":[null]}""", "Changes")]
    [InlineData("""{"deviceProfile":0,"changes":[{"value":"x"}]}""", "Changes[0].Key")]
    [InlineData("""{"deviceProfile":0}""", "Changes")]
    [InlineData("""not json""", null)]
    public async Task InvalidSyncRequest_IsValidationProblem_AndNeverReachesManager(string body, string? field)
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();

        using var response = await api.SendAsync(HttpMethod.Put, SyncPath, body);

        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        var errors = problem.GetProperty("errors");
        Assert.NotEmpty(errors.EnumerateObject());
        if (field is not null)
            Assert.True(errors.TryGetProperty(field, out _), $"Expected an error for '{field}' in {errors}");
        api.Settings.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SyncFailures_MapQuotaToConflictAndOtherFailuresToBadRequest()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        api.Settings.SetupSequence(settings => settings.SyncDisplaySettingsAsync("user-1", Domain.Settings.DeviceProfile.Desktop,
                It.IsAny<IReadOnlyCollection<Domain.Settings.DisplaySettingChange>>()))
            .ReturnsAsync(Result.Fail(new DisplaySettingsQuotaExceededError(3000)))
            .ReturnsAsync(Result.Fail("Display setting value exceeds 4000 characters.").WithError("Display setting key is reserved."))
            .ReturnsAsync(Result.Ok());

        using var quota = await api.SendAsync(HttpMethod.Put, SyncPath, ValidSyncBody);
        var quotaProblem = await AssertProblemAsync(quota, HttpStatusCode.Conflict);
        Assert.Contains("quota", quotaProblem.GetProperty("detail").GetString());

        using var invalid = await api.SendAsync(HttpMethod.Put, SyncPath, ValidSyncBody);
        var invalidProblem = await AssertProblemAsync(invalid, HttpStatusCode.BadRequest);
        Assert.Equal("Display setting value exceeds 4000 characters.\nDisplay setting key is reserved.",
            invalidProblem.GetProperty("detail").GetString());

        using var ok = await api.SendAsync(HttpMethod.Put, SyncPath, ValidSyncBody);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task InvalidQuery_IsValidationProblem()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();

        using var response = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetGraphSettings?dataSources=9");

        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty("dataSources", out _));
    }

    [Fact]
    public async Task SecurityUpdate_NoNewHistoryHasStableCode_AndUnreachableUpstreamIs503()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        api.Securities.SetupSequence(securities => securities.UpdateSecurityAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Fail(new NoNewHistoryError("nothing newer")))
            .ReturnsAsync(Result.Fail(new NetworkUnavailableError("unreachable")))
            .ReturnsAsync(Result.Fail("other"));

        using var noNewHistory = await api.SendAsync(HttpMethod.Post, "/api/Security/Update?id=1");
        var problem = await AssertProblemAsync(noNewHistory, HttpStatusCode.BadRequest);
        Assert.Equal(ApiProblemDetails.NoNewHistoryCode, problem.GetProperty("code").GetString());
        Assert.Equal("nothing newer", problem.GetProperty("detail").GetString());

        using var unavailable = await api.SendAsync(HttpMethod.Post, "/api/Security/Update?id=1");
        Assert.False((await AssertProblemAsync(unavailable, HttpStatusCode.ServiceUnavailable)).TryGetProperty("code", out _));

        using var other = await api.SendAsync(HttpMethod.Post, "/api/Security/Update?id=1");
        Assert.False((await AssertProblemAsync(other, HttpStatusCode.BadRequest)).TryGetProperty("code", out _));
    }
}
