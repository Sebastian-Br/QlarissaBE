using System.Text.Json;
using Qlarissa.WebAPI.Authentication;
using Qlarissa.WebAPI.LivePrices;

namespace Qlarissa.WebAPI;

public class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        ConfigureServices(builder);

        var app = builder.Build();
        ConfigureRequestPipeline(app);
        app.Run();
    }

    /// <summary>
    /// Registration order matters: hosted services start in this order, and the configuration checks below throw in this
    /// order (JWT key, service API key, CORS origins).
    /// </summary>
    private static void ConfigureServices(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;

        services.AddQlarissaCaches();
        services.AddApplicationDbContext(configuration);
        builder.Logging.ConfigureSqlCommandLogging(configuration);
        services.AddDisplaySettingsOptions(configuration);
        services.AddAuthTokenOptions(configuration);
        services.AddDisplaySettingsRateLimiting();
        services.AddUserIdentity();
        services.AddSignalR();
        services.AddLivePrices(configuration);
        services.AddApplicationServices(configuration);
        services.AddMarketData(configuration);
        services.AddApiControllers();
        services.AddQlarissaAuthentication(configuration);
        services.AddQlarissaAuthorization();
        services.AddFrontendCors(configuration);
    }

    public static void ConfigureGraphSettingsJson(JsonSerializerOptions options)
    {
        options.AllowOutOfOrderMetadataProperties = true;
    }

    public static void ConfigureRequestPipeline(WebApplication app)
    {
        // Outermost, so that responses from every later middleware (including short-circuits) get problem+json bodies.
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwagger(); // https://localhost:7145/swagger/v1/swagger.json
            app.UseSwaggerUI(); // https://localhost:7145/swagger
        }

        app.UseHttpsRedirection();
        app.UseRouting();
        // Before any rejection, so browsers may read error responses (CORS headers are applied when the response starts).
        app.UseCors(FrontendCorsServiceCollectionExtensions.PolicyName);
        // Cheap header check, intentionally ahead of authentication and rate limiting.
        app.UseDisplaySettingsRequestSizeLimit();
        app.UseAuthentication();
        // Needs the authenticated user: the DisplaySettings policy is partitioned per user.
        app.UseRateLimiter();
        app.UseAuthorization();
        app.MapHub<LivePriceHub>(LivePriceHub.Path, options =>
            options.CloseOnAuthenticationExpiration = true);
        app.MapControllers();
    }
}