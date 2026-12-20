using Microsoft.Extensions.Options;
using Qlarissa.Infrastructure.PyFinance.Options;
using Qlarissa.WebAPI.PythonServices;

namespace Qlarissa.WebAPI.Tests;

public class PythonServicesOptionsValidatorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pysvc").FullName;

    public PythonServicesOptionsValidatorTests()
    {
        foreach (var f in new[] { "python.exe", "search_api.py", "marketdata_api.py", "market_state_poller.py" })
            File.WriteAllText(Path.Combine(_dir, f), "");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private ValidateOptionsResult Validate(PythonServicesOptions options)
    {
        var pyFinance = Options.Create(new PyFinanceOptions
        {
            SearchAPI = new SearchApiOptions { BaseUrl = "http://127.0.0.1:7000/" },
            MarketDataAPI = new MarketDataApiOptions { BaseUrl = "http://127.0.0.1:7001/" }
        });
        return new PythonServicesOptionsValidator(new FakeHostEnvironment(_dir), pyFinance).Validate(null, options);
    }

    private PythonServicesOptions Valid() => new() { Enabled = true, PythonExecutable = Path.Combine(_dir, "python.exe"), ScriptDirectory = _dir };

    [Fact]
    public void Disabled_NeedsNoConfiguration() =>
        Assert.True(Validate(new PythonServicesOptions { Enabled = false }).Succeeded);

    [Fact]
    public void ValidConfiguration_Succeeds() => Assert.True(Validate(Valid()).Succeeded);

    [Fact]
    public void MissingExecutableDirectoryAndScripts_AreAllReported()
    {
        var result = Validate(new PythonServicesOptions { Enabled = true });
        Assert.Contains(result.Failures!, f => f.Contains("PythonExecutable"));
        Assert.Contains(result.Failures!, f => f.Contains("ScriptDirectory"));

        File.Delete(Path.Combine(_dir, "search_api.py"));
        var o = Valid();
        o.PythonExecutable = Path.Combine(_dir, "missing.exe");
        var missing = Validate(o);
        Assert.Contains(missing.Failures!, f => f.Contains("missing.exe"));
        Assert.Contains(missing.Failures!, f => f.Contains("search_api.py"));
    }

    [Fact]
    public void RelativePathsResolveAgainstTheContentRoot()
    {
        var o = Valid();
        o.PythonExecutable = "python.exe";
        o.ScriptDirectory = ".";
        Assert.True(Validate(o).Succeeded);
    }

    [Theory]
    [InlineData("http://example.com:7000/", "not local")]
    [InlineData("not a url", "absolute http(s) URL")]
    public void SupervisedServices_MustHaveALocalBaseUrl(string url, string expected)
    {
        var pyFinance = Options.Create(new PyFinanceOptions
        {
            SearchAPI = new SearchApiOptions { BaseUrl = url },
            MarketDataAPI = new MarketDataApiOptions { BaseUrl = "http://127.0.0.1:7001/" }
        });
        var result = new PythonServicesOptionsValidator(new FakeHostEnvironment(_dir), pyFinance).Validate(null, Valid());
        var failure = Assert.Single(result.Failures!);
        Assert.Contains(expected, failure);
        Assert.Contains("PythonServices:SearchApi:Enabled", failure);
    }

    [Fact]
    public void SupervisionIsEnabledByDefault_AndRequiresAnExecutable()
    {
        Assert.True(new PythonServicesOptions().Enabled);
        var result = Validate(new PythonServicesOptions { ScriptDirectory = _dir });
        Assert.Contains(result.Failures!, f => f.Contains("PythonServices:PythonExecutable must be set"));
    }
    [Fact]
    public void ServiceKeyAndPollerSettings_AreNotTheBackendsConcern()
    {
        // The poller reads QLARISSA_* from its own environment and the scripts own their ports, so nothing of that is validated here.
        Assert.True(Validate(Valid()).Succeeded);
        Assert.Null(typeof(PythonServicesOptions).GetProperty(nameof(PythonServicesOptions.MarketStatePoller))!.PropertyType.GetProperty("BackendUrl"));
        Assert.Null(typeof(PythonServicesOptions).GetProperty(nameof(PythonServicesOptions.MarketStatePoller))!.PropertyType.GetProperty("CaBundlePath"));
    }
    [Fact]
    public void InvalidTimings_AreRejected()
    {
        var o = Valid();
        o.InitialRestartDelay = TimeSpan.Zero;
        var failures = Validate(o).Failures!.ToList();
        Assert.Contains(failures, f => f.Contains("InitialRestartDelay"));
    }

    [Fact]
    public void EveryProblem_IsReportedInOrder_WithItsExactMessage()
    {
        File.Delete(Path.Combine(_dir, "search_api.py"));
        File.Delete(Path.Combine(_dir, "market_state_poller.py"));
        var options = Valid();
        options.PythonExecutable = "missing.exe";
        options.MarketStatePoller.Enabled = false;
        options.InitialRestartDelay = TimeSpan.Zero;
        options.MaxRestartDelay = TimeSpan.FromSeconds(-1);
        options.StableRunTime = TimeSpan.Zero;
        options.ShutdownTimeout = TimeSpan.Zero;
        options.ConsoleMode = ConsoleMode.Separate;
        var pyFinance = Options.Create(new PyFinanceOptions
        {
            SearchAPI = new SearchApiOptions { BaseUrl = "http://example.com:7000/" },
            MarketDataAPI = new MarketDataApiOptions { BaseUrl = "not a url" }
        });

        var result = new PythonServicesOptionsValidator(new FakeHostEnvironment(_dir), pyFinance).Validate(null, options);

        var expected = new List<string>
        {
            $"PythonServices:PythonExecutable '{Path.Combine(_dir, "missing.exe")}' does not exist.",
            $"Script '{Path.Combine(_dir, "search_api.py")}' does not exist.",
            "PythonServices:InitialRestartDelay must be positive.",
            "PythonServices:MaxRestartDelay must not be shorter than InitialRestartDelay.",
            "PythonServices:StableRunTime must be positive.",
            "PythonServices:ShutdownTimeout must be positive."
        };
        if (!OperatingSystem.IsWindows())
            expected.Add("PythonServices:ConsoleMode 'Separate' is only supported on Windows.");
        expected.Add("PyFinance:SearchAPI:BaseUrl host 'example.com' is not local, so it cannot be a service this backend supervises. Set PythonServices:SearchApi:Enabled to false if the service runs elsewhere.");
        expected.Add("PyFinance:MarketDataAPI:BaseUrl must be an absolute http(s) URL. Set PythonServices:MarketDataApi:Enabled to false if the service runs elsewhere.");
        Assert.Equal(expected, result.Failures!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void UnsetPaths_AreReportedWithTheirExactMessages(string? path)
    {
        var options = new PythonServicesOptions { PythonExecutable = path, ScriptDirectory = path };

        var result = Validate(options);

        Assert.Equal(
            [
                "PythonServices:PythonExecutable must be set to the Qlarissa_yfinance python executable (environment variable PythonServices__PythonExecutable).",
                "PythonServices:ScriptDirectory must be set to the directory containing the yfinance scripts."
            ],
            result.Failures!);
    }

    [Fact]
    public void MissingScriptDirectory_IsReported_WithoutCheckingTheScripts()
    {
        var options = Valid();
        options.ScriptDirectory = "missing-scripts";

        var result = Validate(options);

        Assert.Equal([$"PythonServices:ScriptDirectory '{Path.Combine(_dir, "missing-scripts")}' does not exist."], result.Failures!);
    }

    [Fact]
    public void DisabledServices_NeedNeitherScriptsNorBaseUrls()
    {
        foreach (var script in new[] { "search_api.py", "marketdata_api.py", "market_state_poller.py" })
            File.Delete(Path.Combine(_dir, script));
        var options = Valid();
        options.SearchApi.Enabled = false;
        options.MarketDataApi.Enabled = false;
        options.MarketStatePoller.Enabled = false;
        var pyFinance = Options.Create(new PyFinanceOptions
        {
            SearchAPI = new SearchApiOptions { BaseUrl = "not a url" },
            MarketDataAPI = new MarketDataApiOptions { BaseUrl = "http://example.com/" }
        });

        var result = new PythonServicesOptionsValidator(new FakeHostEnvironment(_dir), pyFinance).Validate(null, options);

        Assert.True(result.Succeeded);
    }
}
