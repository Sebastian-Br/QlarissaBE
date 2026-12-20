using Microsoft.Extensions.Options;

namespace Qlarissa.WebAPI.PythonServices;

/// <summary>Supervises the yfinance Python scripts for the lifetime of the backend.</summary>
public sealed class PythonServicesHostedService(
    IOptions<PythonServicesOptions> options,
    IHostEnvironment environment,
    IHostApplicationLifetime lifetime,
    IOptions<Infrastructure.PyFinance.Options.PyFinanceOptions> pyFinance,
    ILoggerFactory loggerFactory) : BackgroundService
{
    private const int ConfigurationErrorExitCode = 2;

    private List<ManagedServiceDefinition>? _definitions;

    // Runs before the host reports started: a required port already held by another process fails startup clearly.
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        _definitions = BuildDefinitions(options.Value);
        if (await ProcessSupervisor.FindPortConflictAsync(_definitions, cancellationToken) is string conflict)
            throw new InvalidOperationException(conflict);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var settings = options.Value;
        using var launcher = new ProcessLauncher(loggerFactory.CreateLogger<ProcessLauncher>(), ShouldUseSeparateConsoles(settings.ConsoleMode, environment));
        var supervisor = CreateSupervisor(settings, launcher);
        await supervisor.RunAsync(stoppingToken);
    }

    /// <summary>
    /// Separate console windows are used when configured explicitly, or in Auto mode when a developer runs the backend
    /// interactively on Windows in Development. Otherwise the services run headless.
    /// </summary>
    internal static bool ShouldUseSeparateConsoles(ConsoleMode consoleMode, IHostEnvironment environment)
    {
        if (consoleMode == ConsoleMode.Separate)
            return true;

        return consoleMode == ConsoleMode.Auto
            && OperatingSystem.IsWindows()
            && Environment.UserInteractive
            && environment.IsDevelopment();
    }

    private ProcessSupervisor CreateSupervisor(PythonServicesOptions settings, ProcessLauncher launcher)
    {
        var logger = loggerFactory.CreateLogger<PythonServicesHostedService>();
        return new ProcessSupervisor(
            _definitions ?? BuildDefinitions(settings),
            launcher,
            new SupervisorTimings(settings.InitialRestartDelay, settings.MaxRestartDelay, settings.StableRunTime, settings.ShutdownTimeout),
            loggerFactory.CreateLogger<ProcessSupervisor>(),
            // Every supervised service is required: a configuration failure or lost port must not leave the backend running without it.
            (name, message) =>
            {
                logger.LogCritical("Required Python service {Service} failed: {Message} Stopping the backend.", name, message);
                Environment.ExitCode = 1;
                lifetime.StopApplication();
            });
    }

    /// <summary>Returns the enabled services in start order: the search API, the market data API and then the poller.</summary>
    internal List<ManagedServiceDefinition> BuildDefinitions(PythonServicesOptions settings)
    {
        var root = environment.ContentRootPath;
        var python = settings.ResolvePath(settings.PythonExecutable!, root);
        var scriptDirectory = settings.ResolvePath(settings.ScriptDirectory!, root);
        // The scripts read their own settings (ports, QLARISSA_* variables) from the ambient environment; only the backend's own secrets are kept out.
        var environmentOverrides = new Dictionary<string, string?>
        {
            ["PYTHONUNBUFFERED"] = "1",
            ["PYTHONIOENCODING"] = "utf-8",
            ["ServiceAuth__ApiKey"] = null,
            ["Jwt__Key"] = null,
            ["ConnectionStrings__DefaultConnection"] = null
        };
        var definitions = new List<ManagedServiceDefinition>();

        if (settings.SearchApi.Enabled)
        {
            definitions.Add(CreateApiService(
                "search_api", PythonServicesOptionsValidator.SearchScript, pyFinance.Value.SearchAPI.BaseUrl, python, scriptDirectory, environmentOverrides));
        }
        if (settings.MarketDataApi.Enabled)
        {
            definitions.Add(CreateApiService(
                "marketdata_api", PythonServicesOptionsValidator.MarketDataScript, pyFinance.Value.MarketDataAPI.BaseUrl, python, scriptDirectory, environmentOverrides));
        }
        if (settings.MarketStatePoller.Enabled)
        {
            definitions.Add(new(
                "market_state_poller", python, ["-u", Path.Combine(scriptDirectory, PythonServicesOptionsValidator.PollerScript)], scriptDirectory,
                () => environmentOverrides,
                WaitUntilReady: WaitForBackendAsync,
                NonRestartableExitCodes: new HashSet<int> { ConfigurationErrorExitCode }));
        }
        return definitions;
    }

    // An API service listens on the host and port of the BaseUrl the backend uses to call it; the validator has already checked that URL.
    private static ManagedServiceDefinition CreateApiService(
        string name,
        string scriptName,
        string? baseUrl,
        string python,
        string scriptDirectory,
        IReadOnlyDictionary<string, string?> environmentOverrides)
    {
        PythonServicesOptionsValidator.TryEndpoint(baseUrl, out var endpoint);
        return new(name, python, ["-u", Path.Combine(scriptDirectory, scriptName)], scriptDirectory, () => environmentOverrides, endpoint);
    }

    // The poller needs the backend to accept requests, so it only starts once Kestrel is listening.
    private async Task WaitForBackendAsync(CancellationToken cancellationToken)
    {
        var started = new TaskCompletionSource();
        await using var _ = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(cancellationToken);
    }
}
