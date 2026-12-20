using Microsoft.Extensions.Options;
using Qlarissa.Infrastructure.PyFinance.Options;

namespace Qlarissa.WebAPI.PythonServices;

public enum ConsoleMode
{
    /// <summary>Separate console windows when running interactively on Windows in Development, otherwise headless.</summary>
    Auto,
    /// <summary>Always a separate console window per service (Windows only).</summary>
    Separate,
    /// <summary>No windows; child output is forwarded to the backend log.</summary>
    Headless
}

public class PythonServiceToggle
{
    public bool Enabled { get; set; } = true;
}

public sealed class PythonServicesOptions
{
    public const string SectionName = "PythonServices";

    /// <summary>Supervision is on by default; set to false to opt out (e.g. when the Python services run elsewhere).</summary>
    public bool Enabled { get; set; } = true;
    public string? PythonExecutable { get; set; }
    public string? ScriptDirectory { get; set; }
    public ConsoleMode ConsoleMode { get; set; } = ConsoleMode.Auto;
    public TimeSpan InitialRestartDelay { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxRestartDelay { get; set; } = TimeSpan.FromSeconds(60);
    /// <summary>A run at least this long resets the restart backoff.</summary>
    public TimeSpan StableRunTime { get; set; } = TimeSpan.FromSeconds(60);
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public PythonServiceToggle SearchApi { get; set; } = new();
    public PythonServiceToggle MarketDataApi { get; set; } = new();
    public PythonServiceToggle MarketStatePoller { get; set; } = new();

    public string ResolvePath(string path, string contentRoot) =>
        Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(contentRoot, path));
}

/// <summary>Fails host startup with every configuration problem listed, never including secret values.</summary>
public sealed class PythonServicesOptionsValidator(IHostEnvironment environment, IOptions<PyFinanceOptions> pyFinance)
    : IValidateOptions<PythonServicesOptions>
{
    public const string SearchScript = "search_api.py";
    public const string MarketDataScript = "marketdata_api.py";
    public const string PollerScript = "market_state_poller.py";

    private sealed record ServiceScript(bool IsEnabled, string ScriptName);

    public ValidateOptionsResult Validate(string? name, PythonServicesOptions options)
    {
        if (!options.Enabled) return ValidateOptionsResult.Success;

        var errors = GetErrors(options).ToList();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private IEnumerable<string> GetErrors(PythonServicesOptions options)
    {
        var contentRoot = environment.ContentRootPath;

        return ValidateExecutable(options, contentRoot)
            .Concat(ValidateScripts(options, contentRoot))
            .Concat(ValidateTimings(options))
            .Concat(ValidateConsoleMode(options))
            .Concat(ValidateEndpoints(options));
    }

    private static IEnumerable<string> ValidateExecutable(PythonServicesOptions options, string contentRoot)
    {
        if (string.IsNullOrWhiteSpace(options.PythonExecutable))
        {
            yield return "PythonServices:PythonExecutable must be set to the Qlarissa_yfinance python executable (environment variable PythonServices__PythonExecutable).";
            yield break;
        }

        var pythonExecutable = options.ResolvePath(options.PythonExecutable, contentRoot);
        if (!File.Exists(pythonExecutable))
            yield return $"PythonServices:PythonExecutable '{pythonExecutable}' does not exist.";
    }

    // The scripts are only checked once their directory is known to exist.
    private static IEnumerable<string> ValidateScripts(PythonServicesOptions options, string contentRoot)
    {
        if (string.IsNullOrWhiteSpace(options.ScriptDirectory))
        {
            yield return "PythonServices:ScriptDirectory must be set to the directory containing the yfinance scripts.";
            yield break;
        }

        var scriptDirectory = options.ResolvePath(options.ScriptDirectory, contentRoot);
        if (!Directory.Exists(scriptDirectory))
        {
            yield return $"PythonServices:ScriptDirectory '{scriptDirectory}' does not exist.";
            yield break;
        }

        foreach (var scriptName in GetEnabledScriptNames(options))
        {
            var scriptPath = Path.Combine(scriptDirectory, scriptName);
            if (!File.Exists(scriptPath))
                yield return $"Script '{scriptPath}' does not exist.";
        }
    }

    private static IEnumerable<string> GetEnabledScriptNames(PythonServicesOptions options)
    {
        ServiceScript[] scripts =
        [
            new(options.SearchApi.Enabled, SearchScript),
            new(options.MarketDataApi.Enabled, MarketDataScript),
            new(options.MarketStatePoller.Enabled, PollerScript)
        ];

        return scripts.Where(script => script.IsEnabled).Select(script => script.ScriptName);
    }

    private static IEnumerable<string> ValidateTimings(PythonServicesOptions options)
    {
        if (options.InitialRestartDelay <= TimeSpan.Zero) yield return "PythonServices:InitialRestartDelay must be positive.";
        if (options.MaxRestartDelay < options.InitialRestartDelay) yield return "PythonServices:MaxRestartDelay must not be shorter than InitialRestartDelay.";
        if (options.StableRunTime <= TimeSpan.Zero) yield return "PythonServices:StableRunTime must be positive.";
        if (options.ShutdownTimeout <= TimeSpan.Zero) yield return "PythonServices:ShutdownTimeout must be positive.";
    }

    private static IEnumerable<string> ValidateConsoleMode(PythonServicesOptions options)
    {
        if (options.ConsoleMode == ConsoleMode.Separate && !OperatingSystem.IsWindows())
            yield return "PythonServices:ConsoleMode 'Separate' is only supported on Windows.";
    }

    private IEnumerable<string> ValidateEndpoints(PythonServicesOptions options)
    {
        if (options.SearchApi.Enabled && LocalBindError("SearchAPI", "SearchApi", pyFinance.Value.SearchAPI?.BaseUrl) is string searchError)
            yield return searchError;
        if (options.MarketDataApi.Enabled && LocalBindError("MarketDataAPI", "MarketDataApi", pyFinance.Value.MarketDataAPI?.BaseUrl) is string marketDataError)
            yield return marketDataError;
    }

    public static bool TryEndpoint(string? baseUrl, out (string Host, int Port) endpoint)
    {
        endpoint = default;
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return false;
        endpoint = (uri.Host, uri.Port);
        return true;
    }

    // The BaseUrl the backend already uses to call a service is also where it probes for a port conflict; the script itself owns the port.
    private static string? LocalBindError(string pyFinanceName, string toggleName, string? baseUrl)
    {
        var hint = $"Set PythonServices:{toggleName}:Enabled to false if the service runs elsewhere.";
        if (!TryEndpoint(baseUrl, out var endpoint))
            return $"PyFinance:{pyFinanceName}:BaseUrl must be an absolute http(s) URL. {hint}";
        var isLocal = endpoint.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || (System.Net.IPAddress.TryParse(endpoint.Host, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && System.Net.IPAddress.IsLoopback(ip));
        return isLocal ? null : $"PyFinance:{pyFinanceName}:BaseUrl host '{endpoint.Host}' is not local, so it cannot be a service this backend supervises. {hint}";
    }
}
