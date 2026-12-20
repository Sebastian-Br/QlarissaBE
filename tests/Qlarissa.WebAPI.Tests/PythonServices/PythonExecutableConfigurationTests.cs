using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Qlarissa.Infrastructure.PyFinance.Options;
using Qlarissa.WebAPI.PythonServices;

namespace Qlarissa.WebAPI.Tests;

public class PythonExecutableConfigurationTests
{
    private const string EnvName = "PythonServices__PythonExecutable";

    private static PythonServicesOptions Bind(params string[] args)
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args).Build();
        return configuration.GetSection(PythonServicesOptions.SectionName).Get<PythonServicesOptions>() ?? new();
    }

    [Fact]
    public void EnvironmentVariable_BindsThePythonExecutable()
    {
        Environment.SetEnvironmentVariable(EnvName, @"C:\envs\Qlarissa_yfinance\python.exe");
        try { Assert.Equal(@"C:\envs\Qlarissa_yfinance\python.exe", Bind().PythonExecutable); }
        finally { Environment.SetEnvironmentVariable(EnvName, null); }
    }

    [Fact]
    public void MissingEnvironmentVariable_FailsValidationWithAnActionableMessage()
    {
        Environment.SetEnvironmentVariable(EnvName, null);
        var options = Bind();
        options.ScriptDirectory = ".";
        var validator = new PythonServicesOptionsValidator(new FakeHostEnvironment(Path.GetTempPath()),
            Options.Create(new PyFinanceOptions
            {
                SearchAPI = new SearchApiOptions { BaseUrl = "http://127.0.0.1:7000/" },
                MarketDataAPI = new MarketDataApiOptions { BaseUrl = "http://127.0.0.1:7001/" }
            }));
        var result = validator.Validate(null, options);
        Assert.Contains(result.Failures!, f => f.Contains("PythonServices__PythonExecutable"));
    }
}
