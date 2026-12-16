using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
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
using Qlarissa.WebAPI.Controllers;

namespace Qlarissa.WebAPI.Tests;

public class GraphSettingsHttpTests
{
    [Fact]
    public async Task PutAndGet_UseConfiguredJsonAndPreserveDerivedSettings()
    {
        var users = new Mock<Application.Interfaces.IQlarissaUserManager>();
        users.Setup(manager => manager.GetAsync(It.IsAny<System.Security.Claims.ClaimsPrincipal>()))
            .ReturnsAsync(Result.Ok(new Domain.QlarissaUser { Id = "user-1" }));
        var settings = new Mock<Application.Interfaces.ISettingsManager>();
        var saved = new Dictionary<Domain.Settings.Graph.GraphDataSource, Domain.Settings.Graph.GraphSettingBase>();
        settings.Setup(manager => manager.AddOrUpdateGraphSettingAsync("user-1", It.IsAny<Domain.Settings.Graph.GraphSettingBase>()))
            .Callback<string, Domain.Settings.Graph.GraphSettingBase>((_, setting) => saved[setting.DataSource] = setting)
            .Returns(Task.CompletedTask);
        settings.Setup(manager => manager.GetGraphSettingsAsync("user-1", It.IsAny<IReadOnlyCollection<Domain.Settings.Graph.GraphDataSource>>()))
            .ReturnsAsync((string _, IReadOnlyCollection<Domain.Settings.Graph.GraphDataSource> sources) =>
                (IReadOnlyList<Domain.Settings.Graph.GraphSettingBase>)saved.Values.Where(setting => sources.Contains(setting.DataSource)).ToArray());

        var builder = WebApplication.CreateBuilder();
        builder.Configuration["PythonServices:Enabled"] = "false"; // these hosts never supervise Python
        builder.Configuration["AutomaticSecurityUpdates:Enabled"] = "false"; // nor run automatic updates
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(users.Object);
        builder.Services.AddSingleton(settings.Object);
        builder.Services.AddOptions<Application.Settings.DisplaySettingsOptions>();
        builder.Services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(SettingsController).Assembly)
            .AddJsonOptions(options => Program.ConfigureGraphSettingsJson(options.JsonSerializerOptions));
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var client = new HttpClient { BaseAddress = new Uri(address) };

        foreach (var (body, source) in new[]
        {
            ("""{"asTotalReturn":true,"bounds":{"endDate":"2025-01-01"},"dataSource":0}""", 0),
            ("""{"dataSource":1,"isSynchronizedWithSecurityGraph":false}""", 1)
        })
        {
            using var response = await client.PutAsync("/api/Settings/AddOrUpdateGraphSetting",
                new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = await client.GetFromJsonAsync<JsonDocument>($"/api/Settings/GetGraphSettings?dataSources={source}");
            Assert.Equal(1, document!.RootElement.GetArrayLength());
            var root = document.RootElement[0];
            Assert.Equal(1, root.EnumerateObject().Count(property => property.Name.Equals("dataSource", StringComparison.OrdinalIgnoreCase)));
            Assert.Equal(source, root.GetProperty("dataSource").GetInt32());
            if (source == 0)
            {
                Assert.True(root.GetProperty("asTotalReturn").GetBoolean());
                Assert.Equal("2025-01-01", root.GetProperty("bounds").GetProperty("endDate").GetString());
            }
            else
                Assert.False(root.GetProperty("isSynchronizedWithSecurityGraph").GetBoolean());
        }

        using var all = await client.GetFromJsonAsync<JsonDocument>("/api/Settings/GetGraphSettings?dataSources=0&dataSources=1&dataSources=1");
        Assert.Equal(2, all!.RootElement.GetArrayLength());
        settings.Verify(manager => manager.GetGraphSettingsAsync("user-1", It.Is<IReadOnlyCollection<Domain.Settings.Graph.GraphDataSource>>(s => s.Count == 2)), Times.Once);
        foreach (var query in new[] { "", "?dataSources=", "?dataSources=5", "?dataSources=0&dataSources=-1", "?dataSources=abc" })
        {
            using var invalid = await client.GetAsync("/api/Settings/GetGraphSettings" + query);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        using var removed = await client.GetAsync("/api/Settings/GetGraphSetting?graphSetting=0");
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        Assert.All(all.RootElement.EnumerateArray(), item =>
            Assert.Equal(1, item.EnumerateObject().Count(property => property.Name == "dataSource")));

        foreach (var (body, errorKey) in new[] { ("{}", "dataSource"), ("""{"DataSource":0}""", "dataSource"),         ("""{"dataSource":5}""", "$"), ("""{"dataSource":"0"}""", "$") })
        {
            using var response = await client.PutAsync("/api/Settings/AddOrUpdateGraphSetting",
                new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    var expectedKeys = errorKey == "$" ? new[] { "$", "graphSetting" } : new[] { errorKey };
                    Assert.Equal(expectedKeys, problem.RootElement.GetProperty("errors").EnumerateObject().Select(error => error.Name));
        }
    }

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
