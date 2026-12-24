using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Qlarissa.Application.Settings;
using Qlarissa.Domain;
using Qlarissa.Infrastructure.Authorization;
using Qlarissa.WebAPI.Authentication;

namespace Qlarissa.WebAPI.Tests;

/// <summary>
/// Checks the Reviewer policy end to end: a token issued by <see cref="JwtService"/> is validated by the real JWT bearer
/// setup, so the role claims written into the token must be the ones the policy reads.
/// </summary>
public class ReviewerPolicyHttpTests
{
    private const string ReviewerOnlyPath = "/reviewer-only";

    private static readonly Dictionary<string, string?> JwtSettings = new()
    {
        ["Jwt:Key"] = "0123456789012345678901234567890123456789012345678901234567890123",
        ["Jwt:Issuer"] = "test-issuer",
        ["Jwt:Audience"] = "test-audience",
    };

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(JwtSettings);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddQlarissaAuthentication(builder.Configuration);
        builder.Services.AddQlarissaAuthorization();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet(ReviewerOnlyPath, () => Results.Ok()).RequireAuthorization(QlarissaAuthorizationPolicies.Reviewer);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return (app, new HttpClient { BaseAddress = new Uri(address) });
    }

    private static string CreateToken(params string[] roles)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(JwtSettings).Build();
        var jwtService = new JwtService(configuration, Options.Create(new AuthTokenOptions()));
        return jwtService.GenerateToken(new QlarissaUser { Id = "user-1", UserName = "user", Email = "user@example.com" }, roles);
    }

    private static async Task<HttpStatusCode> GetReviewerOnlyAsync(HttpClient client, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, ReviewerOnlyPath);
        if (token is not null)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task ReviewerPolicy_AllowsReviewers_ForbidsOtherUsers_AndRequiresAToken()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        using var __ = client;

        Assert.Equal(HttpStatusCode.OK, await GetReviewerOnlyAsync(client, CreateToken(QlarissaRoles.Reviewer)));
        Assert.Equal(HttpStatusCode.Forbidden, await GetReviewerOnlyAsync(client, CreateToken()));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetReviewerOnlyAsync(client, token: null));
    }
}
