using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Qlarissa.Infrastructure.PyFinance.Options;
using Qlarissa.WebAPI.PythonServices;

namespace Qlarissa.WebAPI.Tests;

public class PythonServicesHostedServiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pysvc-definitions").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private PythonServicesHostedService CreateHostedService(PythonServicesOptions settings, string environmentName = "Development") =>
        new(Options.Create(settings),
            new FakeHostEnvironment(_dir) { EnvironmentName = environmentName },
            new Microsoft.Extensions.Hosting.Internal.ApplicationLifetime(NullLogger<Microsoft.Extensions.Hosting.Internal.ApplicationLifetime>.Instance),
            Options.Create(new PyFinanceOptions
            {
                SearchAPI = new SearchApiOptions { BaseUrl = "http://127.0.0.1:7000/" },
                MarketDataAPI = new MarketDataApiOptions { BaseUrl = "http://localhost:7001/" }
            }),
            NullLoggerFactory.Instance);

    [Fact]
    public void Definitions_StartTheApisFirstAndThePollerLast_WithTheirLaunchSettings()
    {
        var settings = new PythonServicesOptions { PythonExecutable = "python.exe", ScriptDirectory = "scripts" };
        var python = Path.Combine(_dir, "python.exe");
        var scripts = Path.Combine(_dir, "scripts");

        var definitions = CreateHostedService(settings).BuildDefinitions(settings);

        Assert.Equal(["search_api", "marketdata_api", "market_state_poller"], definitions.Select(d => d.Name));
        Assert.All(definitions, d => Assert.Equal(python, d.FileName));
        Assert.All(definitions, d => Assert.Equal(scripts, d.WorkingDirectory));
        Assert.Equal(["-u", Path.Combine(scripts, "search_api.py")], definitions[0].Arguments);
        Assert.Equal(["-u", Path.Combine(scripts, "marketdata_api.py")], definitions[1].Arguments);
        Assert.Equal(["-u", Path.Combine(scripts, "market_state_poller.py")], definitions[2].Arguments);

        Assert.Equal(("127.0.0.1", 7000), definitions[0].ListenEndpoint);
        Assert.Equal(("localhost", 7001), definitions[1].ListenEndpoint);
        Assert.Null(definitions[2].ListenEndpoint);

        Assert.Null(definitions[0].WaitUntilReady);
        Assert.Null(definitions[1].WaitUntilReady);
        Assert.NotNull(definitions[2].WaitUntilReady);
        Assert.Null(definitions[0].NonRestartableExitCodes);
        Assert.Null(definitions[1].NonRestartableExitCodes);
        Assert.Equal([2], definitions[2].NonRestartableExitCodes!);

        var expectedEnvironment = new Dictionary<string, string?>
        {
            ["PYTHONUNBUFFERED"] = "1",
            ["PYTHONIOENCODING"] = "utf-8",
            ["ServiceAuth__ApiKey"] = null,
            ["Jwt__Key"] = null,
            ["ConnectionStrings__DefaultConnection"] = null
        };
        Assert.All(definitions, d => Assert.Equal(expectedEnvironment, d.Environment()));
    }

    [Fact]
    public void Definitions_OnlyContainEnabledServices()
    {
        var settings = new PythonServicesOptions
        {
            PythonExecutable = "python.exe",
            ScriptDirectory = ".",
            SearchApi = { Enabled = false },
            MarketStatePoller = { Enabled = false }
        };

        var definitions = CreateHostedService(settings).BuildDefinitions(settings);

        Assert.Equal("marketdata_api", Assert.Single(definitions).Name);
    }

    [Fact]
    public void SeparateConsoles_AreUsedWhenConfigured_OrInAutoModeForInteractiveWindowsDevelopment()
    {
        var development = new FakeHostEnvironment(_dir) { EnvironmentName = "Development" };
        var production = new FakeHostEnvironment(_dir) { EnvironmentName = "Production" };

        Assert.True(PythonServicesHostedService.ShouldUseSeparateConsoles(ConsoleMode.Separate, production));
        Assert.False(PythonServicesHostedService.ShouldUseSeparateConsoles(ConsoleMode.Headless, development));
        Assert.False(PythonServicesHostedService.ShouldUseSeparateConsoles(ConsoleMode.Auto, production));
        Assert.Equal(
            OperatingSystem.IsWindows() && Environment.UserInteractive,
            PythonServicesHostedService.ShouldUseSeparateConsoles(ConsoleMode.Auto, development));
    }
}
