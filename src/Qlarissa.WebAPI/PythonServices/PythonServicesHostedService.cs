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
        var separate = settings.ConsoleMode == ConsoleMode.Separate
            || (settings.ConsoleMode == ConsoleMode.Auto && OperatingSystem.IsWindows() && Environment.UserInteractive && environment.IsDevelopment());
        using var launcher = new ProcessLauncher(loggerFactory.CreateLogger<ProcessLauncher>(), separate);
        var logger = loggerFactory.CreateLogger<PythonServicesHostedService>();
        var supervisor = new ProcessSupervisor(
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
        await supervisor.RunAsync(stoppingToken);
    }
    private List<ManagedServiceDefinition> BuildDefinitions(PythonServicesOptions settings)
    {
        var root = environment.ContentRootPath;
        var python = settings.ResolvePath(settings.PythonExecutable!, root);
        var scripts = settings.ResolvePath(settings.ScriptDirectory!, root);
        // The scripts read their own settings (ports, QLARISSA_* variables) from the ambient environment; only the backend's own secrets are kept out.
        var none = new Dictionary<string, string?>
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
            PythonServicesOptionsValidator.TryEndpoint(pyFinance.Value.SearchAPI.BaseUrl, out var endpoint);
            definitions.Add(new("search_api", python, ["-u", Path.Combine(scripts, PythonServicesOptionsValidator.SearchScript)], scripts, () => none, endpoint));
        }
        if (settings.MarketDataApi.Enabled)
        {
            PythonServicesOptionsValidator.TryEndpoint(pyFinance.Value.MarketDataAPI.BaseUrl, out var endpoint);
            definitions.Add(new("marketdata_api", python, ["-u", Path.Combine(scripts, PythonServicesOptionsValidator.MarketDataScript)], scripts, () => none, endpoint));
        }
        if (settings.MarketStatePoller.Enabled)
        {
            definitions.Add(new(
                "market_state_poller", python, ["-u", Path.Combine(scripts, PythonServicesOptionsValidator.PollerScript)], scripts,
                () => none,
                WaitUntilReady: WaitForBackendAsync,
                NonRestartableExitCodes: new HashSet<int> { ConfigurationErrorExitCode }));
        }
        return definitions;
    }

    // The poller needs the backend to accept requests, so it only starts once Kestrel is listening.
    private async Task WaitForBackendAsync(CancellationToken cancellationToken)
    {
        var started = new TaskCompletionSource();
        await using var _ = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(cancellationToken);
    }
}
