using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentResults;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Settings;
using Qlarissa.Application.Updates;
using Qlarissa.WebAPI.Controllers;

namespace Qlarissa.WebAPI.Tests;

/// <summary>Error responses through the production middleware pipeline (<see cref="Program.ConfigureRequestPipeline"/>).</summary>
public class ProblemDetailsHttpTests
{
    private const string Origin = "https://frontend.example";
    private const string UserHeader = "X-Test-User";
    private const string ThrowHeader = "X-Test-Throw-During-Authentication";
    private const string HtmlOnly = "text/html";
    private const string SyncPath = "/api/Settings/SyncDisplaySettings";
    private const string ValidSyncBody = """{"deviceProfile":0,"changes":[{"key":"theme","value":"dark"}]}""";

    private sealed class TestApi : IAsyncDisposable
    {
        private WebApplication? _app;

        public Mock<ISettingsManager> Settings { get; } = new();
        public Mock<ISecurityManager> Securities { get; } = new();
        public Mock<IQlarissaUserManager> Users { get; } = new();
        public HttpClient Client { get; private set; } = null!;

        public TestApi() =>
            Users.Setup(users => users.GetAsync(It.IsAny<ClaimsPrincipal>()))
                .ReturnsAsync(Result.Ok(new Domain.QlarissaUser { Id = "user-1" }));

        public async Task<TestApi> StartAsync(int requestsPerWindow = 100, int maxRequestBodyBytes = 1000)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Configuration["PythonServices:Enabled"] = "false";
            builder.Configuration["AutomaticSecurityUpdates:Enabled"] = "false";
            builder.Configuration["Cors:AllowedOrigins:0"] = Origin;
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.Configure<DisplaySettingsOptions>(options =>
            {
                options.RequestsPerWindow = requestsPerWindow;
                options.MaxRequestBodyBytes = maxRequestBodyBytes;
                options.MaxChangedKeysPerRequest = 2;
            });
            builder.Services.AddSingleton(Settings.Object);
            builder.Services.AddSingleton(Securities.Object);
            builder.Services.AddSingleton(Users.Object);
            builder.Services.AddAuthentication("Test")
                .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddFrontendCors(builder.Configuration);
            builder.Services.AddDisplaySettingsRateLimiting();
            builder.Services.AddSignalR();
            builder.Services.AddControllers()
                .AddApplicationPart(typeof(SettingsController).Assembly)
                .AddJsonOptions(options => Program.ConfigureGraphSettingsJson(options.JsonSerializerOptions));
            builder.Services.AddApiProblemDetails();

            _app = builder.Build();
            Program.ConfigureRequestPipeline(_app);
            await _app.StartAsync();
            var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            Client = new HttpClient { BaseAddress = new Uri(address) };
            Client.DefaultRequestHeaders.Add("Origin", Origin);
            return this;
        }

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? json = null, bool authenticated = true, string? accept = null)
        {
            var request = new HttpRequestMessage(method, path);
            if (json is not null)
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            if (authenticated)
                request.Headers.Add(UserHeader, "user-1");
            if (accept is not null)
                request.Headers.TryAddWithoutValidation("Accept", accept);
            return Client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            if (_app is not null)
                await _app.DisposeAsync();
        }
    }

    private static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Origin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("type").GetString()));
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("traceId").GetString()));
        return problem;
    }

    [Fact]
    public async Task MissingAuthentication_IsProblemWithChallengeHeader()
    {
        await using var api = await new TestApi().StartAsync();

        using var response = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetDisplaySettings?deviceProfile=0", authenticated: false);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized);
        Assert.Equal("Test", response.Headers.WwwAuthenticate.Single().Scheme);
    }

    [Fact]
    public async Task Forbid_IsProblem()
    {
        await using var api = await new TestApi().StartAsync();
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
        await using var api = await new TestApi().StartAsync();

        // The client sends the configured Origin; without a refresh cookie the request then fails authentication, not the origin check.
        using var response = await api.SendAsync(HttpMethod.Post, "/api/Account/Refresh", authenticated: false);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UnknownRouteAndWrongMethod_AreProblems()
    {
        await using var api = await new TestApi().StartAsync();

        using var notFound = await api.SendAsync(HttpMethod.Get, "/api/DoesNotExist");
        await AssertProblemAsync(notFound, HttpStatusCode.NotFound);

        using var wrongMethod = await api.SendAsync(HttpMethod.Get, SyncPath);
        await AssertProblemAsync(wrongMethod, HttpStatusCode.MethodNotAllowed);
        Assert.Contains("PUT", wrongMethod.Content.Headers.Allow);
    }

    [Theory]
    [InlineData("""{"deviceProfile":7,"changes":[]}""", "DeviceProfile")]
    [InlineData("""{"deviceProfile":0,"changes":[{"key":"a"},{"key":"b"},{"key":"c"}]}""", "Changes")]
    [InlineData("""{"deviceProfile":0,"changes":[null]}""", "Changes")]
    [InlineData("""{"deviceProfile":0,"changes":[{"value":"x"}]}""", "Changes[0].Key")]
    [InlineData("""{"deviceProfile":0}""", "Changes")]
    [InlineData("""not json""", null)]
    public async Task InvalidSyncRequest_IsValidationProblem_AndNeverReachesManager(string body, string? field)
    {
        await using var api = await new TestApi().StartAsync();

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
        await using var api = await new TestApi().StartAsync();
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
    public async Task OversizedBody_IsProblem_WhetherDeclaredOrStreamed()
    {
        await using var api = await new TestApi().StartAsync(maxRequestBodyBytes: 100);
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
        await using var api = await new TestApi().StartAsync(requestsPerWindow: 1);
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
        await using var api = await new TestApi().StartAsync();
        api.Settings.Setup(settings => settings.GetDisplaySettingsAsync(It.IsAny<string>(), It.IsAny<Domain.Settings.DeviceProfile>()))
            .ThrowsAsync(new InvalidOperationException("secret connection string"));

        using var response = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetDisplaySettings?deviceProfile=0");

        var problem = await AssertProblemAsync(response, HttpStatusCode.InternalServerError);
        Assert.Equal(ApiProblemDetails.UnexpectedErrorDetail, problem.GetProperty("detail").GetString());
        Assert.DoesNotContain("secret", problem.GetRawText());
        Assert.DoesNotContain("InvalidOperationException", problem.GetRawText());
    }

    [Fact]
    public async Task InvalidQuery_IsValidationProblem()
    {
        await using var api = await new TestApi().StartAsync();

        using var response = await api.SendAsync(HttpMethod.Get, "/api/Settings/GetGraphSettings?dataSources=9");

        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty("dataSources", out _));
    }

    [Fact]
    public async Task UnresolvableAuthenticatedUser_IsUnauthorizedProblem_AndNeverReachesManager()
    {
        await using var api = await new TestApi().StartAsync();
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
    public async Task SecurityUpdate_NoNewHistoryHasStableCode_AndUnreachableUpstreamIs503()
    {
        await using var api = await new TestApi().StartAsync();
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

    [Fact]
    public async Task AccountFailures_AreProblemsWithReadableDetail()
    {
        await using var api = await new TestApi().StartAsync();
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

    [Fact]
    public async Task HtmlOnlyAccept_ApiErrorsWithoutControllerEndpoint_AreStillProblemJson()
    {
        await using var api = await new TestApi().StartAsync();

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
        await using var api = await new TestApi().StartAsync();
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

    private sealed class ChunkedJsonContent(string json) : HttpContent
    {
        private readonly byte[] _bytes = Encoding.UTF8.GetBytes(json);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(_bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            Headers.ContentType ??= new MediaTypeHeaderValue("application/json");
            length = 0;
            return false;
        }
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers.TryGetValue(ThrowHeader, out var message))
                throw new InvalidOperationException(message);
            if (!Request.Headers.TryGetValue(UserHeader, out var userId))
                return Task.FromResult(AuthenticateResult.NoResult());

            var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.Headers.WWWAuthenticate = Scheme.Name;
            return Task.CompletedTask;
        }
    }
}
