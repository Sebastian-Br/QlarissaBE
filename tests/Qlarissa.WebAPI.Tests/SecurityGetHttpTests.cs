using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentResults;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Qlarissa.Application;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Application.Repositories;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.Domain.Settings;
using Qlarissa.Domain.Settings.Graph;
using Qlarissa.WebAPI.Controllers;
using System.Text.Json;

namespace Qlarissa.WebAPI.Tests;

public class SecurityGetHttpTests
{
    [Fact]
    public async Task Get_UsesStoredOrQuerySettingsAndDoesNotMutateCachedSecurity()
    {
        var users = new Mock<IQlarissaUserManager>();
        users.Setup(manager => manager.GetAsync(It.IsAny<ClaimsPrincipal>()))
            .ReturnsAsync(Result.Ok(new Domain.QlarissaUser { Id = "user-1" }));
        var settings = new Mock<ISettingsManager>();
        settings.Setup(manager => manager.GetGraphSettingsAsync("user-1", It.Is<IReadOnlyCollection<GraphDataSource>>(sources => sources.SequenceEqual(new[] { GraphDataSource.Security }))))
            .ReturnsAsync(new GraphSettingBase[] { new SecurityGraphSettings { Bounds = new Bounds { EndDate = new DateOnly(2025, 1, 2) } } });
        var security = new Stock
        {
            Id = 42,
            Currency = new Domain.Currency(),
            Exchange = new Domain.Securities.Exchange { Id = 1, Name = "NasdaqGS", ShortName = "NMS" },
            PriceHistory = new[] { 1, 2, 3 }.Select(day => new DailyPrice { Date = new DateOnly(2025, 1, day), Average = 10 + day }).ToArray()
        };
        var repository = new Mock<ISecurityRepository>();
        repository.Setup(repo => repo.GetSecurityFromCacheAsync(42, It.IsAny<CancellationToken>())).ReturnsAsync(security);
        var totalReturnCached = new Stock { Id = 42, Currency = security.Currency, Exchange = security.Exchange, PriceHistory = [] };
        totalReturnCached.PriceHistoryAsTotalReturns = TotalReturnCalculator.CalculateWithBase100(security);
        repository.Setup(repo => repo.GetSecurityAsTotalReturnFromCacheAsync(42, It.IsAny<CancellationToken>())).ReturnsAsync(totalReturnCached);
        var manager = new SecurityManager(repository.Object, Mock.Of<ICurrencyRepository>(), Mock.Of<IMarketDataClient>(), Mock.Of<ILivePriceService>(), new Qlarissa.Application.Updates.SecurityUpdateLock(), Mock.Of<Qlarissa.Application.Updates.INetworkConnectivityMonitor>());

        var builder = WebApplication.CreateBuilder();
        builder.Configuration["PythonServices:Enabled"] = "false"; // these hosts never supervise Python
        builder.Configuration["AutomaticSecurityUpdates:Enabled"] = "false"; // nor run automatic updates
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(users.Object);
        builder.Services.AddSingleton(settings.Object);
        builder.Services.AddSingleton<ISecurityManager>(manager);
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        builder.Services.AddControllers().AddApplicationPart(typeof(SecurityController).Assembly)
            .AddJsonOptions(options => Program.ConfigureGraphSettingsJson(options.JsonSerializerOptions));
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address) };

        var getParameters = app.Services.GetRequiredService<Microsoft.AspNetCore.Mvc.ApiExplorer.IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items.SelectMany(group => group.Items)
            .Single(description => description.RelativePath == "api/Security/Get")
            .ParameterDescriptions.Select(parameter => parameter.Name).Order();
        Assert.Equal(new[] { "asTotalReturn", "end", "endDate", "id", "start", "startDate", "totalReturnBaseValue" }, getParameters);

        using var stored = await client.GetFromJsonAsync<JsonDocument>("/api/Security/Get?id=42");
        Assert.Equal(new[] { "2025-01-01", "2025-01-02" }, Dates(stored!));
        settings.Verify(manager => manager.GetGraphSettingsAsync("user-1", It.IsAny<IReadOnlyCollection<GraphDataSource>>()), Times.Once);

        using var overridden = await client.GetFromJsonAsync<JsonDocument>("/api/Security/Get?id=42&startDate=2025-01-02&endDate=2025-01-03");
        Assert.Equal(new[] { "2025-01-02", "2025-01-03" }, Dates(overridden!));
        using var unbounded = await client.GetFromJsonAsync<JsonDocument>("/api/Security/Get?id=42&totalReturnBaseValue=100");
        Assert.Equal(new[] { "2025-01-01", "2025-01-02", "2025-01-03" }, Dates(unbounded!));
        settings.Verify(manager => manager.GetGraphSettingsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<GraphDataSource>>()), Times.Once);
        users.Verify(manager => manager.GetAsync(It.IsAny<ClaimsPrincipal>()), Times.Once);
        Assert.Equal(new[] { 1, 2, 3 }, security.PriceHistory.Select(point => point.Date.Day));

        using var totalReturn = await client.GetFromJsonAsync<JsonDocument>("/api/Security/Get?id=42&asTotalReturn=true&totalReturnBaseValue=200");
        Assert.Empty(totalReturn!.RootElement.GetProperty("priceHistory").EnumerateArray());
        var points = totalReturn.RootElement.GetProperty("priceHistoryAsTotalReturns").EnumerateArray().ToArray();
        Assert.Equal(new[] { "2025-01-01", "2025-01-02", "2025-01-03" }, points.Select(point => point.GetProperty("date").GetString()));
        Assert.Equal(200, points[0].GetProperty("value").GetDouble());
        Assert.True(points[0].TryGetProperty("average", out _));
        Assert.False(points[0].TryGetProperty("open", out _));
        Assert.Empty(security.PriceHistoryAsTotalReturns);
        Assert.Equal(100, totalReturnCached.PriceHistoryAsTotalReturns[0].Value);
        Assert.Equal(3, security.PriceHistory.Count);
        foreach (var badBase in new[] { "0", "-5", "NaN", "Infinity" })
        {
            using var badResponse = await client.GetAsync($"/api/Security/Get?id=42&asTotalReturn=true&totalReturnBaseValue={badBase}");
            Assert.Equal(new[] { "totalReturnBaseValue" }, await ValidationErrorKeysAsync(badResponse));
        }

        using var onlyStart = await client.GetFromJsonAsync<JsonDocument>("/api/Security/Get?id=42&startDate=2025-01-02");
        Assert.Equal(new[] { "2025-01-02", "2025-01-03" }, Dates(onlyStart!));
        using var onlyEnd = await client.GetFromJsonAsync<JsonDocument>("/api/Security/Get?id=42&endDate=2025-01-01");
        Assert.Equal(new[] { "2025-01-01" }, Dates(onlyEnd!));
        using var emptyBound = await client.GetFromJsonAsync<JsonDocument>("/api/Security/Get?id=42&startDate=&asTotalReturn=false");
        Assert.Equal(3, Dates(emptyBound!).Length);
        settings.Verify(manager => manager.GetGraphSettingsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<GraphDataSource>>()), Times.Once);

        using var numericBounds = await client.GetAsync("/api/Security/Get?id=42&start=1&end=2");
        Assert.Equal(HttpStatusCode.OK, numericBounds.StatusCode);
        settings.Verify(manager => manager.GetGraphSettingsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<GraphDataSource>>()), Times.Once);

        using var missing = await client.GetAsync("/api/Security/Get?id=99&asTotalReturn=true");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("Security with ID '99' not found.",
            JsonDocument.Parse(await missing.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString());
        using var invalid = await client.GetAsync("/api/Security/Get?id=42&startDate=not-a-date");
        Assert.Equal(new[] { "startDate" }, await ValidationErrorKeysAsync(invalid));
        using var invalidFlag = await client.GetAsync("/api/Security/Get?id=42&asTotalReturn=maybe");
        Assert.Equal(new[] { "asTotalReturn" }, await ValidationErrorKeysAsync(invalidFlag));
        settings.Verify(manager => manager.GetGraphSettingsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<GraphDataSource>>()), Times.Once);
    }

    private static async Task<string[]> ValidationErrorKeysAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.GetProperty("errors").EnumerateObject().Select(error => error.Name).ToArray();
    }

    private static string?[] Dates(JsonDocument document) => document.RootElement.GetProperty("priceHistory")
        .EnumerateArray().Select(point => point.GetProperty("date").GetString()).ToArray();

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-1")], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }
}
