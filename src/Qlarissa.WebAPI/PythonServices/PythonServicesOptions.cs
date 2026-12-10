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

    public ValidateOptionsResult Validate(string? name, PythonServicesOptions options)
    {
        if (!options.Enabled) return ValidateOptionsResult.Success;

        var errors = Errors(options).ToList();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private IEnumerable<string> Errors(PythonServicesOptions options)
    {
        var root = environment.ContentRootPath;

        if (string.IsNullOrWhiteSpace(options.PythonExecutable))
            yield return "PythonServices:PythonExecutable must be set to the Qlarissa_yfinance python executable (environment variable PythonServices__PythonExecutable).";
        else if (!File.Exists(options.ResolvePath(options.PythonExecutable, root)))
            yield return $"PythonServices:PythonExecutable '{options.ResolvePath(options.PythonExecutable, root)}' does not exist.";

        if (string.IsNullOrWhiteSpace(options.ScriptDirectory))
            yield return "PythonServices:ScriptDirectory must be set to the directory containing the yfinance scripts.";
        else
        {
            var scriptDirectory = options.ResolvePath(options.ScriptDirectory, root);
            if (!Directory.Exists(scriptDirectory))
                yield return $"PythonServices:ScriptDirectory '{scriptDirectory}' does not exist.";
            else
            {
                var scripts = new[]
                {
                    (options.SearchApi.Enabled, SearchScript),
                    (options.MarketDataApi.Enabled, MarketDataScript),
                    (options.MarketStatePoller.Enabled, PollerScript)
                };
                foreach (var error in scripts.Where(s => s.Item1).Select(s => MissingScript(scriptDirectory, s.Item2)).OfType<string>())
                    yield return error;
            }
        }

        if (options.InitialRestartDelay <= TimeSpan.Zero) yield return "PythonServices:InitialRestartDelay must be positive.";
        if (options.MaxRestartDelay < options.InitialRestartDelay) yield return "PythonServices:MaxRestartDelay must not be shorter than InitialRestartDelay.";
        if (options.StableRunTime <= TimeSpan.Zero) yield return "PythonServices:StableRunTime must be positive.";
        if (options.ShutdownTimeout <= TimeSpan.Zero) yield return "PythonServices:ShutdownTimeout must be positive.";
        if (options.ConsoleMode == ConsoleMode.Separate && !OperatingSystem.IsWindows())
            yield return "PythonServices:ConsoleMode 'Separate' is only supported on Windows.";

        if (options.SearchApi.Enabled && LocalBindError("SearchAPI", "SearchApi", pyFinance.Value.SearchAPI?.BaseUrl) is string search) yield return search;
        if (options.MarketDataApi.Enabled && LocalBindError("MarketDataAPI", "MarketDataApi", pyFinance.Value.MarketDataAPI?.BaseUrl) is string marketData) yield return marketData;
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

    private static string? MissingScript(string directory, string script) =>
        File.Exists(Path.Combine(directory, script)) ? null : $"Script '{Path.Combine(directory, script)}' does not exist.";
}
