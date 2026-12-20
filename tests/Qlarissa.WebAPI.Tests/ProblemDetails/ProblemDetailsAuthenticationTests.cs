using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FluentResults;
using Moq;
using static Qlarissa.WebAPI.Tests.ProductionPipelineTestApi;

namespace Qlarissa.WebAPI.Tests;

/// <summary>Authentication, authorization and account failures as problem responses. Runs through the production middleware pipeline (see <see cref="ProductionPipelineTestApi"/>).</summary>
public class ProblemDetailsAuthenticationTests
{
    [Fact]
    public async Task MissingAuthentication_IsProblemWithChallengeHeader()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();

        using var response = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetDisplaySettings?deviceProfile=0", authenticated: false);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized);
        Assert.Equal("Test", response.Headers.WwwAuthenticate.Single().Scheme);
    }

    [Fact]
    public async Task Forbid_IsProblem()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/Account/Refresh");
        request.Headers.Add(UserHeader, "user-1");

        // An untrusted Origin is forbidden by the controller; CORS then (correctly) adds no allow-origin header.
        api.Client.DefaultRequestHeaders.Remove("Origin");
        request.Headers.Add("Origin", "https://attacker.example");
        using var response = await api.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(403, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task RefreshFromConfiguredFrontendOrigin_PassesOriginCheck()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();

        // The client sends the configured Origin; without a refresh cookie the request then fails authentication, not the origin check.
        using var response = await api.SendAsync(HttpMethod.Post, "/api/Account/Refresh", authenticated: false);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UnresolvableAuthenticatedUser_IsUnauthorizedProblem_AndNeverReachesManager()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        api.Users.Setup(users => users.GetAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(Result.Fail<Domain.QlarissaUser>(new Application.UnauthenticatedError("Error retrieving user.")));

        using var read = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetDisplaySettings?deviceProfile=0");
        var problem = await AssertProblemAsync(read, HttpStatusCode.Unauthorized);
        Assert.Equal("Error retrieving user.", problem.GetProperty("detail").GetString());

        using var sync = await api.SendAsync(HttpMethod.Put, SyncPath, ValidSyncBody);
        await AssertProblemAsync(sync, HttpStatusCode.Unauthorized);
        api.Settings.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AccountFailures_AreProblemsWithReadableDetail()
    {
        await using var api = await new ProductionPipelineTestApi().StartAsync();
        api.Users.Setup(users => users.RegisterAsync("ann", "ann@example.com", 1, "pw"))
            .ReturnsAsync(Result.Fail("Failed to register user.").WithError("Username 'ann' is already taken."));
        api.Users.Setup(users => users.LoginAsync("ann", "wrong"))
            .ReturnsAsync(Result.Fail<Application.Models.AuthenticationSession>("Invalid username & password combination or user does not exist."));

        using var register = await api.SendAsync(HttpMethod.Post, "/api/Account/Register",
            """{"username":"ann","email":"ann@example.com","displayCurrencyId":1,"password":"pw"}""", authenticated: false);
        var registerProblem = await AssertProblemAsync(register, HttpStatusCode.BadRequest);
        Assert.Equal("Failed to register user.\nUsername 'ann' is already taken.", registerProblem.GetProperty("detail").GetString());

        using var missingField = await api.SendAsync(HttpMethod.Post, "/api/Account/Register", """{"username":"ann"}""", authenticated: false);
        Assert.NotEmpty((await AssertProblemAsync(missingField, HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateObject());

        using var login = await api.SendAsync(HttpMethod.Post, "/api/Account/Login", """{"username":"ann","password":"wrong"}""", authenticated: false);
        var loginProblem = await AssertProblemAsync(login, HttpStatusCode.Unauthorized);
        Assert.Equal("Invalid username & password combination or user does not exist.", loginProblem.GetProperty("detail").GetString());
    }
}
