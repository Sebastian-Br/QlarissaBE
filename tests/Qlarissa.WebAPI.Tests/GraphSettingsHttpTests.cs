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
        settings.Setup(manager => manager.GetGraphSettingAsync("user-1", It.IsAny<Domain.Settings.Graph.GraphDataSource>()))
            .ReturnsAsync((string _, Domain.Settings.Graph.GraphDataSource source) => saved[source]);
        settings.Setup(manager => manager.GetGraphSettingsAsync("user-1"))
            .ReturnsAsync(() => saved.Values.ToArray());

        var builder = WebApplication.CreateBuilder();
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
            using var document = await client.GetFromJsonAsync<JsonDocument>($"/api/Settings/GetGraphSetting?graphSetting={source}");
            var root = document!.RootElement;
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

        using var all = await client.GetFromJsonAsync<JsonDocument>("/api/Settings/GetGraphSettings");
        Assert.Equal(2, all!.RootElement.GetArrayLength());
        Assert.All(all.RootElement.EnumerateArray(), item =>
            Assert.Equal(1, item.EnumerateObject().Count(property => property.Name == "dataSource")));

        foreach (var body in new[] { "{}", """{"DataSource":0}""", """{"dataSource":5}""", """{"dataSource":"0"}""" })
        {
            using var response = await client.PutAsync("/api/Settings/AddOrUpdateGraphSetting",
                new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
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
