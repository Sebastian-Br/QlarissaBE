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
using Qlarissa.WebAPI.Authentication;
using Qlarissa.WebAPI.Controllers;

namespace Qlarissa.WebAPI.Tests;

/// <summary>
/// A real Kestrel host that runs the production middleware pipeline (<see cref="Program.ConfigureRequestPipeline"/>) with mocked
/// application managers and a header-based test authentication scheme. Used by the ProblemDetails HTTP tests.
/// </summary>
internal sealed class ProductionPipelineTestApi : IAsyncDisposable
{
    public const string Origin = "https://frontend.example";
    public const string UserHeader = "X-Test-User";
    public const string RolesHeader = "X-Test-Roles";
    public const string ThrowHeader = "X-Test-Throw-During-Authentication";
    public const string HtmlOnly = "text/html";
    public const string SyncPath = "/api/Settings/SyncDisplaySettings";
    public const string ValidSyncBody = """{"deviceProfile":0,"changes":[{"key":"theme","value":"dark"}]}""";

    private WebApplication? _app;

    public Mock<ISettingsManager> Settings { get; } = new();
    public Mock<ISecurityManager> Securities { get; } = new();
    public Mock<IQlarissaUserManager> Users { get; } = new();
    public Mock<IDataCorrectionManager> DataCorrections { get; } = new();
    public HttpClient Client { get; private set; } = null!;

    public ProductionPipelineTestApi() =>
        Users.Setup(users => users.GetAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(Result.Ok(new Domain.QlarissaUser { Id = "user-1" }));

    public async Task<ProductionPipelineTestApi> StartAsync(int requestsPerWindow = 100, int maxRequestBodyBytes = 1000)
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
        builder.Services.AddSingleton(DataCorrections.Object);
        builder.Services.AddSingleton(new DataCorrectionOptions { MaxMessageLength = 1000 });
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        builder.Services.AddAuthorization(QlarissaAuthorizationPolicies.AddPolicies);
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

    /// <param name="roles">Roles of the authenticated test user (for example the Reviewer role).</param>
    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? json = null, bool authenticated = true, string? accept = null, params string[] roles)
    {
        var request = new HttpRequestMessage(method, path);
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (authenticated)
            request.Headers.Add(UserHeader, "user-1");
        if (roles.Length > 0)
            request.Headers.Add(RolesHeader, string.Join(',', roles));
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

    /// <summary>
    /// Checks the shared problem contract (status, application/problem+json, CORS allow-origin, title, type and traceId)
    /// and returns the problem body for scenario-specific checks.
    /// </summary>
    public static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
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

    /// <summary>A JSON body sent without Content-Length, so the server only notices its size while reading it.</summary>
    public sealed class ChunkedJsonContent(string json) : HttpContent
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

    // Authenticates the user named in the UserHeader and throws when the ThrowHeader is present.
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

            List<Claim> claims = [new Claim(ClaimTypes.NameIdentifier, userId.ToString())];
            if (Request.Headers.TryGetValue(RolesHeader, out var roles))
                claims.AddRange(roles.ToString().Split(',').Select(role => new Claim(ClaimTypes.Role, role)));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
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
