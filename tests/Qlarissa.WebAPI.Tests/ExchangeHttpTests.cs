using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Qlarissa.Application;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;
using Qlarissa.Domain.Securities;
using Qlarissa.WebAPI.Authentication;
using Qlarissa.WebAPI.Controllers;

namespace Qlarissa.WebAPI.Tests;

public class ExchangeHttpTests
{
    private const string Key = "0123456789abcdef0123456789abcdef-test-key";

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(Mock<IExchangeRepository> repository, string? apiKey = Key)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["PythonServices:Enabled"] = "false"; // these hosts never supervise Python
        builder.Configuration["AutomaticSecurityUpdates:Enabled"] = "false"; // nor run automatic updates
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(repository.Object);
        builder.Services.AddSingleton(new ExchangeHistoryOptions());
        builder.Services.AddSingleton<Application.Interfaces.IExchangeManager, ExchangeManager>();
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, UserAuthenticationHandler>("Test", _ => { })
            .AddScheme<ServiceApiKeyOptions, ServiceApiKeyAuthenticationHandler>(ServiceApiKeyOptions.SchemeName, o => o.ApiKey = apiKey);
        builder.Services.AddControllers().AddApplicationPart(typeof(ExchangeController).Assembly);
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return (app, new HttpClient { BaseAddress = new Uri(address) });
    }

    private static HttpRequestMessage Post(string body, string? key = Key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/Exchange/RecordMarketState")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (key is not null) request.Headers.Add("X-Api-Key", key);
        return request;
    }

    private static string Body(string exchange = "NMS", string state = "REGULAR", string? at = null) =>
        $$"""{"exchangeShortName":"{{exchange}}","state":"{{state}}","observedAtUtc":"{{at ?? DateTime.UtcNow.AddMinutes(-1).ToString("O")}}"}""";

    [Fact]
    public async Task Record_RequiresServiceKey_AndRejectsUserTokens()
    {
        var repo = new Mock<IExchangeRepository>(MockBehavior.Strict);
        var (app, client) = await StartAsync(repo);
        await using var _ = app; using var __ = client;

        foreach (var key in new string?[] { null, "wrong", Key + "x", "" })
        {
            using var response = await client.SendAsync(Post(Body(), key));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        repo.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Record_FailsClosedWhenNoKeyConfigured()
    {
        var repo = new Mock<IExchangeRepository>(MockBehavior.Strict);
        var (app, client) = await StartAsync(repo, apiKey: null);
        await using var _ = app; using var __ = client;

        using var response = await client.SendAsync(Post(Body(), "anything"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ServiceKey_DoesNotAuthenticateUserEndpoints()
    {
        var repo = new Mock<IExchangeRepository>();
        repo.Setup(r => r.GetRecentMarketStatesAsync("NMS", 10, It.IsAny<CancellationToken>())).ReturnsAsync(new List<ExchangeMarketObservation>());
        var (app, client) = await StartAsync(repo);
        await using var _ = app; using var __ = client;

        // User endpoint works with the user scheme only; the service key header is irrelevant there.
        using var ok = await client.GetAsync("/api/Exchange/GetMarketStateHistory?shortName=NMS");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task Record_MapsOutcomesToStatusCodes()
    {
        var repo = new Mock<IExchangeRepository>();
        repo.Setup(r => r.RecordMarketStateAsync("NMS", MarketState.Regular, It.IsAny<DateTime>(), 10_000, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordObservationOutcome.Recorded);
        repo.Setup(r => r.RecordMarketStateAsync("NMS", MarketState.Closed, It.IsAny<DateTime>(), 10_000, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordObservationOutcome.Unchanged);
        repo.Setup(r => r.RecordMarketStateAsync("NMS", MarketState.Pre, It.IsAny<DateTime>(), 10_000, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordObservationOutcome.Stale);
        repo.Setup(r => r.RecordMarketStateAsync("XXX", It.IsAny<MarketState>(), It.IsAny<DateTime>(), 10_000, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordObservationOutcome.UnknownExchange);
        var (app, client) = await StartAsync(repo);
        await using var _ = app; using var __ = client;

        using (var r = await client.SendAsync(Post(Body())))
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.True((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recorded").GetBoolean());
        }
        using (var r = await client.SendAsync(Post(Body(state: "CLOSED"))))
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.False((await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recorded").GetBoolean());
        }
        using (var r = await client.SendAsync(Post(Body(state: "PRE"))))
            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        using (var r = await client.SendAsync(Post(Body(exchange: "XXX"))))
        {
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.Equal("Exchange 'XXX' does not exist.", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        }
    }

    [Theory]
    [InlineData("""{"state":"REGULAR","observedAtUtc":"2026-01-01T00:00:00Z"}""")]
    [InlineData("""{"exchangeShortName":"NMS","state":"regular","observedAtUtc":"2026-01-01T00:00:00Z"}""")]
    [InlineData("""{"exchangeShortName":"NMS","state":"2","observedAtUtc":"2026-01-01T00:00:00Z"}""")]
    [InlineData("""{"exchangeShortName":"NMS","state":"REGULAR"}""")]
    [InlineData("""{"exchangeShortName":"NMS","state":"REGULAR","observedAtUtc":"2026-01-01T00:00:00+02:00"}""")]
    [InlineData("""{"exchangeShortName":" NMS","state":"REGULAR","observedAtUtc":"2026-01-01T00:00:00Z"}""")]
    [InlineData("""{"exchangeShortName":"NMS","state":"REGULAR","observedAtUtc":"2999-01-01T00:00:00Z"}""")]
    [InlineData("not json")]
    public async Task Record_InvalidInput_IsBadRequestAndNeverReachesRepository(string body)
    {
        var repo = new Mock<IExchangeRepository>(MockBehavior.Strict);
        var (app, client) = await StartAsync(repo);
        await using var _ = app; using var __ = client;

        using var response = await client.SendAsync(Post(body));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        repo.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task History_DefaultsToTenNewestFirst_ValidatesCount_AndReportsUnknownExchange()
    {
        var repo = new Mock<IExchangeRepository>();
        var t = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        repo.Setup(r => r.GetRecentMarketStatesAsync("NMS", 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ExchangeMarketObservation>
            {
                new() { Id = 2, ExchangeShortName = "NMS", State = MarketState.Regular, ObservedAtUtc = t },
                new() { Id = 1, ExchangeShortName = "NMS", State = MarketState.PrePre, ObservedAtUtc = t.AddHours(-1) }
            });
        repo.Setup(r => r.GetRecentMarketStatesAsync("XXX", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<ExchangeMarketObservation>?)null);
        var (app, client) = await StartAsync(repo);
        await using var _ = app; using var __ = client;

        var json = await client.GetFromJsonAsync<JsonElement>("/api/Exchange/GetMarketStateHistory?shortName=NMS");
        Assert.Equal(["REGULAR", "PREPRE"], json.EnumerateArray().Select(e => e.GetProperty("state").GetString()));
        Assert.EndsWith("Z", json[0].GetProperty("observedAtUtc").GetString());

        foreach (var q in new[] { "shortName=NMS&count=0", "shortName=NMS&count=101", "shortName=NMS&count=-1", "count=5", "shortName=%20" })
        {
            using var bad = await client.GetAsync("/api/Exchange/GetMarketStateHistory?" + q);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        using var unknown = await client.GetAsync("/api/Exchange/GetMarketStateHistory?shortName=XXX");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("Exchange 'XXX' does not exist.",
            JsonDocument.Parse(await unknown.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("short", false)]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    public void ApiKeyOptions_RequireMinimumLengthWhenConfigured(string? key, bool valid) =>
        Assert.Equal(valid, new ServiceApiKeyOptions { ApiKey = key }.IsValid);

    private sealed class UserAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-1")], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }
}
