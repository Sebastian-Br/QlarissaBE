using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Qlarissa.Infrastructure.PyFinance.Options;
using Qlarissa.WebAPI.PythonServices;

namespace Qlarissa.WebAPI.Tests;

public class PythonSupervisorTests
{
    private static readonly SupervisorTimings Fast = new(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(80), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2));

    private sealed class FakeProcess(int id) : IManagedProcess
    {
        public readonly TaskCompletionSource<int> Exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Killed;
        public int Id => id;
        public Task<int> WaitForExitAsync(CancellationToken ct) => Exit.Task.WaitAsync(ct);
        public void Kill() { Killed = true; Exit.TrySetResult(137); }
        public void Dispose() { }
    }

    private sealed class FakeLauncher : IProcessLauncher
    {
        private int _next = 100;
        public readonly ConcurrentQueue<Exception> StartFailures = new();
        public readonly ConcurrentQueue<FakeProcess> Processes = new();
        public readonly ConcurrentQueue<ProcessLaunchSpec> Specs = new();

        public IManagedProcess Start(ProcessLaunchSpec spec)
        {
            if (StartFailures.TryDequeue(out var failure)) throw failure;
            Specs.Enqueue(spec);
            var process = new FakeProcess(Interlocked.Increment(ref _next));
            Processes.Enqueue(process);
            return process;
        }
    }

    private static ManagedServiceDefinition Service(string name = "svc", (string, int)? endpoint = null, Func<CancellationToken, Task>? gate = null,
        IReadOnlySet<int>? fatal = null, IReadOnlyDictionary<string, string?>? env = null) =>
        new(name, "python", ["-u", "x.py"], ".", () => env ?? new Dictionary<string, string?>(), endpoint, gate, fatal);

    private static async Task Eventually(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Timed out: " + because);
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task CrashedProcess_IsRestartedWithAFreshProcess()
    {
        var launcher = new FakeLauncher();
        var supervisor = new ProcessSupervisor([Service()], launcher, Fast, NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);

        await Eventually(() => launcher.Processes.Count == 1, "first start");
        launcher.Processes.First().Exit.SetResult(1);
        await Eventually(() => launcher.Processes.Count == 2, "restart after crash");

        Assert.Equal(ServiceStatus.Running, supervisor.GetStatus("svc"));
        Assert.Equal(launcher.Processes.Last().Id, supervisor.GetProcessId("svc"));
        cts.Cancel();
        await run;
    }

    [Fact]
    public async Task RepeatedCrashes_BackOffWithABound()
    {
        var launcher = new FakeLauncher();
        var supervisor = new ProcessSupervisor([Service()], launcher, Fast, NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);
        var stamps = new List<DateTime>();

        for (var i = 0; i < 5; i++)
        {
            await Eventually(() => launcher.Processes.Count == i + 1, $"start {i}");
            stamps.Add(DateTime.UtcNow);
            launcher.Processes.ElementAt(i).Exit.SetResult(1);
        }
        await Eventually(() => launcher.Processes.Count == 6, "sixth start");
        cts.Cancel();
        await run;

        var gaps = stamps.Zip(stamps.Skip(1), (a, b) => b - a).ToList();
        Assert.True(gaps.All(g => g < TimeSpan.FromSeconds(1)), "delay stays bounded by MaxRestartDelay");
        Assert.True(gaps[^1] >= gaps[0], "delay grows");
    }

    [Fact]
    public async Task StartFailure_IsRetriedAndNeverBusyLoops()
    {
        var launcher = new FakeLauncher();
        launcher.StartFailures.Enqueue(new InvalidOperationException("cannot start"));
        launcher.StartFailures.Enqueue(new InvalidOperationException("cannot start"));
        var supervisor = new ProcessSupervisor([Service()], launcher, Fast, NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);

        await Eventually(() => launcher.Processes.Count == 1, "recovery after failed starts");
        Assert.Equal(1, supervisor.GetStartCount("svc"));
        cts.Cancel();
        await run;
    }

    [Fact]
    public async Task PortConflict_IsFatal_StartsNothingAndLeavesTheExistingListenerAlone()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var launcher = new FakeLauncher();
        var fatal = new List<string>();
        var supervisor = new ProcessSupervisor([Service(endpoint: ("127.0.0.1", port))], launcher, Fast, NullLogger.Instance, (n, m) => fatal.Add(m));

        await supervisor.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ServiceStatus.PortConflict, supervisor.GetStatus("svc"));
        Assert.Empty(launcher.Processes);
        Assert.Contains($"127.0.0.1:{port}", Assert.Single(fatal));
        // the foreign listener is untouched and still accepting
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
    }

    [Fact]
    public async Task FindPortConflict_ReportsOnlyTakenPorts()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var taken = ((IPEndPoint)listener.LocalEndpoint).Port;
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var freePort = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();

        Assert.Null(await ProcessSupervisor.FindPortConflictAsync([Service("a", ("127.0.0.1", freePort))], CancellationToken.None));
        var message = await ProcessSupervisor.FindPortConflictAsync([Service("a", ("127.0.0.1", freePort)), Service("b", ("127.0.0.1", taken))], CancellationToken.None);
        Assert.Contains("b", message);
    }

    [Fact]
    public async Task HostedService_FailsStartupOnPortConflict_WithoutLaunchingAnything()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var dir = Directory.CreateTempSubdirectory("pysvc-host").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "python.exe"), "");
            var settings = new PythonServicesOptions
            {
                PythonExecutable = Path.Combine(dir, "python.exe"),
                ScriptDirectory = dir,
                MarketStatePoller = { Enabled = false },
                MarketDataApi = { Enabled = false }
            };
            var pyFinance = Options.Create(new PyFinanceOptions { SearchAPI = new SearchApiOptions { BaseUrl = $"http://127.0.0.1:{port}/" } });
            var host = new PythonServicesHostedService(Options.Create(settings), new PythonServicesOptionsValidatorTests.FakeEnvironment(dir),
                new Microsoft.Extensions.Hosting.Internal.ApplicationLifetime(NullLogger<Microsoft.Extensions.Hosting.Internal.ApplicationLifetime>.Instance),
                pyFinance, NullLoggerFactory.Instance);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(CancellationToken.None));

            Assert.Contains("already in use", ex.Message);
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task OnFatal_IsRaisedForConfigurationExitCode()
    {
        var launcher = new FakeLauncher();
        var fatal = new List<string>();
        var supervisor = new ProcessSupervisor([Service(fatal: new HashSet<int> { 2 })], launcher, Fast, NullLogger.Instance, (n, m) => fatal.Add(n));
        var run = supervisor.RunAsync(CancellationToken.None);
        await Eventually(() => launcher.Processes.Count == 1, "start");
        launcher.Processes.First().Exit.SetResult(2);
        await run.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(["svc"], fatal);
    }
    [Fact]
    public async Task Shutdown_KillsEveryOwnedProcessAndWaitsForThem()
    {
        var launcher = new FakeLauncher();
        var supervisor = new ProcessSupervisor([Service("a"), Service("b")], launcher, Fast, NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);
        await Eventually(() => launcher.Processes.Count == 2, "both started");

        cts.Cancel();
        await run;

        Assert.All(launcher.Processes, p => Assert.True(p.Killed));
        Assert.Equal(ServiceStatus.Stopped, supervisor.GetStatus("a"));
        Assert.Null(supervisor.GetProcessId("b"));
    }

    [Fact]
    public async Task ShutdownDuringBackoff_DoesNotRestart()
    {
        var launcher = new FakeLauncher();
        var slow = new SupervisorTimings(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2));
        var supervisor = new ProcessSupervisor([Service()], launcher, slow, NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);
        await Eventually(() => launcher.Processes.Count == 1, "start");
        launcher.Processes.First().Exit.SetResult(1);
        await Eventually(() => supervisor.GetStatus("svc") == ServiceStatus.BackingOff, "backing off");

        cts.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Single(launcher.Processes);
    }

    [Fact]
    public async Task ConfigurationErrorExitCode_IsNotRestarted()
    {
        var launcher = new FakeLauncher();
        var supervisor = new ProcessSupervisor([Service(fatal: new HashSet<int> { 2 })], launcher, Fast, NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);
        await Eventually(() => launcher.Processes.Count == 1, "start");
        launcher.Processes.First().Exit.SetResult(2);

        await run.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ServiceStatus.FailedPermanently, supervisor.GetStatus("svc"));
        Assert.Single(launcher.Processes);
    }

    [Fact]
    public async Task WaitUntilReady_GatesTheFirstStart()
    {
        var launcher = new FakeLauncher();
        var gate = new TaskCompletionSource();
        var supervisor = new ProcessSupervisor([Service(gate: ct => gate.Task.WaitAsync(ct))], launcher, Fast, NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);

        await Task.Delay(150);
        Assert.Empty(launcher.Processes);
        gate.SetResult();
        await Eventually(() => launcher.Processes.Count == 1, "start after gate");
        cts.Cancel();
        await run;
    }

    [Fact]
    public async Task Environment_OverridesAndRemovalsAreAppliedToTheChildOnly()
    {
        Environment.SetEnvironmentVariable("QTEST_REMOVE_ME", "inherited");
        try
        {
            var launcher = new FakeLauncher();
            var env = new Dictionary<string, string?> { ["QTEST_SECRET"] = "s3cret-value", ["QTEST_REMOVE_ME"] = null };
            var supervisor = new ProcessSupervisor([Service(env: env)], launcher, Fast, NullLogger.Instance);
            using var cts = new CancellationTokenSource();
            var run = supervisor.RunAsync(cts.Token);
            await Eventually(() => launcher.Specs.Count == 1, "start");

            var spec = launcher.Specs.Single();
            Assert.Equal("s3cret-value", spec.Environment["QTEST_SECRET"]);
            Assert.False(spec.Environment.ContainsKey("QTEST_REMOVE_ME"));
            Assert.DoesNotContain(spec.Arguments, a => a.Contains("s3cret"));
            Assert.Null(Environment.GetEnvironmentVariable("QTEST_SECRET"));
            cts.Cancel();
            await run;
        }
        finally
        {
            Environment.SetEnvironmentVariable("QTEST_REMOVE_ME", null);
        }
    }

    [Fact]
    public async Task CondaInterpreter_GetsItsDllDirectoriesPrependedToPath_ButPlainOnesDoNot()
    {
        var dir = Directory.CreateTempSubdirectory("conda").FullName;
        try
        {
            foreach (var sub in new[] { @"Library\bin", @"Library\mingw-w64\bin", "Scripts" }) Directory.CreateDirectory(Path.Combine(dir, sub));
            var plain = Directory.CreateTempSubdirectory("plain").FullName;
            var launcher = new FakeLauncher();
            var conda = new ManagedServiceDefinition("conda", Path.Combine(dir, "python.exe"), [], ".", () => new Dictionary<string, string?>(), null, null, null);
            var other = new ManagedServiceDefinition("plain", Path.Combine(plain, "python.exe"), [], ".", () => new Dictionary<string, string?>(), null, null, null);
            using var cts = new CancellationTokenSource();
            var run = new ProcessSupervisor([conda, other], launcher, Fast, NullLogger.Instance).RunAsync(cts.Token);
            await Eventually(() => launcher.Specs.Count == 2, "start");

            var condaPath = launcher.Specs.Single(s => s.Name == "conda").Environment["PATH"].Split(Path.PathSeparator);
            Assert.Equal(dir, condaPath[0]);
            Assert.Equal(Path.Combine(dir, "Library", "bin"), condaPath[2]);
            Assert.Contains(Path.Combine(dir, "Scripts"), condaPath);
            Assert.Equal(Environment.GetEnvironmentVariable("PATH"), launcher.Specs.Single(s => s.Name == "plain").Environment["PATH"]);
            cts.Cancel();
            await run;
            Directory.Delete(plain, true);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task PortTakenBeforeARestart_IsFatal_AndNothingIsRestarted()
    {
        var reserved = new TcpListener(IPAddress.Loopback, 0);
        reserved.Start();
        var port = ((IPEndPoint)reserved.LocalEndpoint).Port;
        reserved.Stop();
        var launcher = new FakeLauncher();
        var fatal = new List<string>();
        var supervisor = new ProcessSupervisor([Service(endpoint: ("127.0.0.1", port))], launcher, Fast, NullLogger.Instance, (n, m) => fatal.Add(m));
        var run = supervisor.RunAsync(CancellationToken.None);
        await Eventually(() => launcher.Processes.Count == 1, "first start on the free port");

        using var foreignListener = new TcpListener(IPAddress.Loopback, port);
        foreignListener.Start();
        launcher.Processes.First().Exit.SetResult(1);
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ServiceStatus.PortConflict, supervisor.GetStatus("svc"));
        Assert.Single(launcher.Processes);
        Assert.Equal(ProcessSupervisor.PortConflictMessage("svc", ("127.0.0.1", port)), Assert.Single(fatal));
    }

    [Fact]
    public async Task StartFailure_IsReportedAsBackingOff_AndShutdownEndsAsStopped()
    {
        var launcher = new FakeLauncher();
        launcher.StartFailures.Enqueue(new InvalidOperationException("cannot start"));
        var slow = new SupervisorTimings(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(2));
        var supervisor = new ProcessSupervisor([Service()], launcher, slow, NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);

        await Eventually(() => supervisor.GetStatus("svc") == ServiceStatus.BackingOff, "backing off after the failed start");
        Assert.Equal(0, supervisor.GetStartCount("svc"));
        Assert.Null(supervisor.GetProcessId("svc"));

        cts.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ServiceStatus.Stopped, supervisor.GetStatus("svc"));
        Assert.Empty(launcher.Processes);
    }

    [Fact]
    public async Task ShutdownWhileWaitingUntilReady_StartsNothing_AndEndsAsStopped()
    {
        var launcher = new FakeLauncher();
        var supervisor = new ProcessSupervisor([Service(gate: ct => Task.Delay(Timeout.Infinite, ct))], launcher, Fast, NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);

        await Task.Delay(50);
        cts.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Empty(launcher.Processes);
        Assert.Equal(ServiceStatus.Stopped, supervisor.GetStatus("svc"));
    }

    [Fact]
    public async Task ConfigurationErrorExit_KeepsFailedPermanentlyAndReportsTheExactMessage()
    {
        var launcher = new FakeLauncher();
        var fatal = new List<(string Name, string Message)>();
        var supervisor = new ProcessSupervisor([Service(fatal: new HashSet<int> { 2 })], launcher, Fast, NullLogger.Instance, (n, m) => fatal.Add((n, m)));
        var run = supervisor.RunAsync(CancellationToken.None);
        await Eventually(() => launcher.Processes.Count == 1, "start");

        launcher.Processes.First().Exit.SetResult(2);
        await run.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(ServiceStatus.FailedPermanently, supervisor.GetStatus("svc"));
        Assert.Null(supervisor.GetProcessId("svc"));
        Assert.Equal(
            ("svc", "svc exited with configuration error code 2 and will not be restarted. Fix its configuration (see its output above) and restart the backend."),
            Assert.Single(fatal));
    }
}

public class PythonServicesHostedServiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pysvc-definitions").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private PythonServicesHostedService CreateHostedService(PythonServicesOptions settings, string environmentName = "Development") =>
        new(Options.Create(settings),
            new PythonServicesOptionsValidatorTests.FakeEnvironment(_dir) { EnvironmentName = environmentName },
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
        var development = new PythonServicesOptionsValidatorTests.FakeEnvironment(_dir) { EnvironmentName = "Development" };
        var production = new PythonServicesOptionsValidatorTests.FakeEnvironment(_dir) { EnvironmentName = "Production" };

        Assert.True(PythonServicesHostedService.ShouldUseSeparateConsoles(ConsoleMode.Separate, production));
        Assert.False(PythonServicesHostedService.ShouldUseSeparateConsoles(ConsoleMode.Headless, development));
        Assert.False(PythonServicesHostedService.ShouldUseSeparateConsoles(ConsoleMode.Auto, production));
        Assert.Equal(
            OperatingSystem.IsWindows() && Environment.UserInteractive,
            PythonServicesHostedService.ShouldUseSeparateConsoles(ConsoleMode.Auto, development));
    }
}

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
        return new PythonServicesOptionsValidator(new FakeEnvironment(_dir), pyFinance).Validate(null, options);
    }

    private PythonServicesOptions Valid() => new() { Enabled = true, PythonExecutable = Path.Combine(_dir, "python.exe"), ScriptDirectory = _dir };

    internal sealed class FakeEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = root;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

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
        var result = new PythonServicesOptionsValidator(new FakeEnvironment(_dir), pyFinance).Validate(null, Valid());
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

        var result = new PythonServicesOptionsValidator(new FakeEnvironment(_dir), pyFinance).Validate(null, options);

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

        var result = new PythonServicesOptionsValidator(new FakeEnvironment(_dir), pyFinance).Validate(null, options);

        Assert.True(result.Succeeded);
    }
}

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
        var validator = new PythonServicesOptionsValidator(new PythonServicesOptionsValidatorTests.FakeEnvironment(Path.GetTempPath()),
            Options.Create(new PyFinanceOptions
            {
                SearchAPI = new SearchApiOptions { BaseUrl = "http://127.0.0.1:7000/" },
                MarketDataAPI = new MarketDataApiOptions { BaseUrl = "http://127.0.0.1:7001/" }
            }));
        var result = validator.Validate(null, options);
        Assert.Contains(result.Failures!, f => f.Contains("PythonServices__PythonExecutable"));
    }
}
/// <summary>Runs real Python child processes; skipped when the configured Qlarissa_yfinance interpreter is absent.</summary>
public sealed class WindowsPythonFactAttribute : FactAttribute
{
    public const string Python = @"G:\Applications\miniforge3\envs\Qlarissa_yfinance\python.exe";

    public WindowsPythonFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Windows only (job objects).";
        else if (!File.Exists(Python)) Skip = "Qlarissa_yfinance python not installed.";
    }
}

public class PythonSupervisionLifecycleTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pysvc-live").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    // A parent that spawns a grandchild and records its pid, so tree cleanup can be verified.
    private ProcessLaunchSpec ParentWithGrandchild(out string pidFile)
    {
        pidFile = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".pid");
        var script = Path.Combine(_dir, "parent.py");
        File.WriteAllText(script, """
            import subprocess, sys, time
            child = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(300)"])
            open(sys.argv[1], "w").write(str(child.pid))
            time.sleep(300)
            """);
        return Spec(script, pidFile);
    }

    private ProcessLaunchSpec Spec(string script, string arg)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables()) env[(string)e.Key] = (string?)e.Value ?? "";
        return new ProcessLaunchSpec("live-test", WindowsPythonFactAttribute.Python, ["-u", script, arg], _dir, env);
    }

    [WindowsPythonFact]
    public async Task SupervisedCondaInterpreter_ImportsNativePackages_InBothConsoleModes()
    {
        // Regression: without the env's DLL directories on PATH the interpreter died with exit code -1066598273 (0xC06D007F).
        foreach (var separate in new[] { false, true })
        {
            var marker = Path.Combine(_dir, $"imports-{separate}.ok");
            var script = Path.Combine(_dir, $"imports-{separate}.py");
            File.WriteAllText(script, "import sys, time\nimport numpy, pandas, flask, requests, yfinance\nopen(sys.argv[1], 'w').write('ok')\ntime.sleep(300)\n");
            using var launcher = new ProcessLauncher(NullLogger<ProcessLauncher>.Instance, separate);
            var service = new ManagedServiceDefinition("imports", WindowsPythonFactAttribute.Python, ["-u", script, marker], _dir, () => new Dictionary<string, string?>());
            var supervisor = new ProcessSupervisor([service], launcher, new SupervisorTimings(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5)), NullLogger.Instance);
            using var cts = new CancellationTokenSource();
            var run = supervisor.RunAsync(cts.Token);
            for (var i = 0; i < 300 && !File.Exists(marker); i++) await Task.Delay(100);
            Assert.True(File.Exists(marker), $"interpreter did not import its dependencies (separateConsoles={separate})");
            cts.Cancel();
            await run;
        }
    }

    [WindowsPythonFact]
    public async Task InterpreterWithoutCondaPath_StillFailsToImport_ProvingTheTestDetectsTheRegression()
    {
        var marker = Path.Combine(_dir, "raw.ok");
        var script = Path.Combine(_dir, "raw.py");
        File.WriteAllText(script, "import sys\nimport numpy, pandas\nopen(sys.argv[1], 'w').write('ok')\n");
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = Environment.GetEnvironmentVariable("SystemRoot") + @"\System32",
            ["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot")!
        };
        using var launcher = new ProcessLauncher(NullLogger<ProcessLauncher>.Instance, separateConsoles: false);
        using var process = launcher.Start(new ProcessLaunchSpec("raw", WindowsPythonFactAttribute.Python, [script, marker], _dir, env));
        var code = await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);
        Assert.NotEqual(0, code);
        Assert.False(File.Exists(marker));
    }

    private static async Task<int> ReadPid(string file)
    {
        for (var i = 0; i < 300; i++)
        {
            if (File.Exists(file) && File.ReadAllText(file) is string text && text.Length > 0) return int.Parse(text);
            await Task.Delay(50);
        }
        throw new TimeoutException("pid file not written");
    }

    private static bool IsAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static async Task AssertDead(params int[] pids)
    {
        for (var i = 0; i < 100 && pids.Any(IsAlive); i++) await Task.Delay(50);
        Assert.All(pids, pid => Assert.False(IsAlive(pid), $"pid {pid} should be dead"));
    }

    [WindowsPythonFact]
    public async Task Kill_StopsTheWholeProcessTree()
    {
        using var launcher = new ProcessLauncher(NullLogger<ProcessLauncher>.Instance, separateConsoles: false);
        using var process = launcher.Start(ParentWithGrandchild(out var pidFile));
        var grandchild = await ReadPid(pidFile);
        Assert.True(IsAlive(process.Id) && IsAlive(grandchild));

        process.Kill();

        await AssertDead(process.Id, grandchild);
    }

    [WindowsPythonFact]
    public async Task BackendCrash_JobObjectKillsChildrenAndGrandchildren()
    {
        int parent, grandchild;
        var launcher = new ProcessLauncher(NullLogger<ProcessLauncher>.Instance, separateConsoles: false);
        var process = launcher.Start(ParentWithGrandchild(out var pidFile));
        parent = process.Id;
        grandchild = await ReadPid(pidFile);
        Assert.True(IsAlive(parent) && IsAlive(grandchild));

        // Closing the job handle is exactly what the OS does when the backend process dies, however it dies.
        launcher.Dispose();

        await AssertDead(parent, grandchild);
        process.Dispose();
    }

    [WindowsPythonFact]
    public async Task Headless_ChildIsInTheJobBeforeItRuns_AndOutputIsForwarded()
    {
        var lines = new ConcurrentQueue<string>();
        using var launcher = new ProcessLauncher(new CollectingLogger(lines), separateConsoles: false);
        var script = Path.Combine(_dir, "hello.py");
        File.WriteAllText(script, "import sys, time\nprint('hello-out', flush=True)\nsys.stderr.write('hello-err\\n')\nsys.stderr.flush()\ntime.sleep(300)\n");
        using var process = launcher.Start(Spec(script, ""));

        for (var i = 0; i < 100 && lines.Count < 2; i++) await Task.Delay(50);
        Assert.Contains(lines, l => l.Contains("hello-out"));
        Assert.Contains(lines, l => l.Contains("hello-err"));

        // Job-owned: closing the job (what a backend crash does) kills it.
        launcher.Dispose();
        await AssertDead(process.Id);
    }

    [WindowsPythonFact]
    public async Task AtomicAssignment_ChildIsAlreadyInTheJobWhenCreationReturns_AndRuns()
    {
        using var launcher = new ProcessLauncher(NullLogger<ProcessLauncher>.Instance, separateConsoles: false);
        Assert.True(launcher.AtomicJobAssignment);
        var inJobAtCreation = new List<bool>();
        launcher.ProcessCreated += pid => inJobAtCreation.Add(launcher.IsInJob(pid));
        var script = Path.Combine(_dir, "atomic.py");
        var marker = Path.Combine(_dir, "atomic.txt");
        File.WriteAllText(script, "import sys, time\nopen(sys.argv[1], 'w').write('ran')\ntime.sleep(300)\n");

        using var process = launcher.Start(Spec(script, marker));

        Assert.Equal([true], inJobAtCreation);
        for (var i = 0; i < 100 && !File.Exists(marker); i++) await Task.Delay(50);
        Assert.True(File.Exists(marker), "the atomically created child must run (it is not left suspended)");
        launcher.Dispose();
        await AssertDead(process.Id);
    }

    [WindowsPythonFact]
    public async Task AtomicAssignment_WithAnUnusableJob_FailsWithoutEverCreatingAChild()
    {
        var launcher = new ProcessLauncher(NullLogger<ProcessLauncher>.Instance, separateConsoles: false);
        var pids = new List<int>();
        launcher.ProcessCreated += pids.Add;
        launcher.Dispose();
        var script = Path.Combine(_dir, "never-atomic.py");
        var marker = Path.Combine(_dir, "ran-atomic.txt");
        File.WriteAllText(script, "import sys\nopen(sys.argv[1], 'w').write('ran')\n");

        Assert.ThrowsAny<Exception>(() => launcher.Start(Spec(script, marker)));

        await Task.Delay(500);
        Assert.Empty(pids);
        Assert.False(File.Exists(marker));
    }

    [WindowsPythonFact]
    public async Task SuspendedFallback_FailedJobAssignment_TerminatesTheSuspendedChild_InBothModes()
    {
        foreach (var separate in new[] { false, true })
        {
            var launcher = new ProcessLauncher(NullLogger<ProcessLauncher>.Instance, separate) { AtomicJobAssignment = false };
            var pids = new List<int>();
            launcher.ProcessCreated += pids.Add;
            launcher.Dispose(); // the job handle is now closed, so AssignProcessToJobObject must fail

            var script = Path.Combine(_dir, "never.py");
            var marker = Path.Combine(_dir, $"ran-{separate}.txt");
            File.WriteAllText(script, "import sys, time\nopen(sys.argv[1], 'w').write('ran')\ntime.sleep(300)\n");

            Assert.ThrowsAny<Exception>(() => launcher.Start(Spec(script, marker)));

            var pid = Assert.Single(pids);
            await AssertDead(pid);
            Assert.False(File.Exists(marker), "the child must never run outside the job");
        }
    }
    [WindowsPythonFact]
    public async Task FailureAfterCreation_TerminatesTheChild()
    {
        using var launcher = new ProcessLauncher(NullLogger<ProcessLauncher>.Instance, separateConsoles: false);
        var pids = new List<int>();
        launcher.ProcessCreated += pid => { pids.Add(pid); throw new InvalidOperationException("injected"); };
        var script = Path.Combine(_dir, "never2.py");
        var marker = Path.Combine(_dir, "ran2.txt");
        File.WriteAllText(script, "import sys\nopen(sys.argv[1], 'w').write('ran')\n");

        Assert.Throws<InvalidOperationException>(() => launcher.Start(Spec(script, marker)));

        await AssertDead(Assert.Single(pids));
        Assert.False(File.Exists(marker));
    }

    private sealed class CollectingLogger(ConcurrentQueue<string> lines) : ILogger<ProcessLauncher>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue(formatter(state, exception));
    }
    [WindowsPythonFact]
    public async Task Supervisor_RestartsARealCrashedProcess_AndCleansUpOnShutdown()
    {
        using var launcher = new ProcessLauncher(NullLogger<ProcessLauncher>.Instance, separateConsoles: false);
        var script = Path.Combine(_dir, "svc.py");
        File.WriteAllText(script, "import sys, time\nopen(sys.argv[1], 'a').write('x')\ntime.sleep(300)\n");
        var starts = Path.Combine(_dir, "starts.txt");
        var spec = Spec(script, starts);
        var definition = new ManagedServiceDefinition("live", spec.FileName, spec.Arguments, _dir, () => new Dictionary<string, string?>());
        var supervisor = new ProcessSupervisor([definition], launcher,
            new SupervisorTimings(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5)), NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);

        for (var i = 0; i < 200 && supervisor.GetProcessId("live") is null; i++) await Task.Delay(25);
        var first = supervisor.GetProcessId("live")!.Value;
        using (var p = Process.GetProcessById(first)) p.Kill(true);
        for (var i = 0; i < 200 && (supervisor.GetProcessId("live") is not int id || id == first); i++) await Task.Delay(25);
        var second = supervisor.GetProcessId("live")!.Value;
        Assert.NotEqual(first, second);
        Assert.True(IsAlive(second));

        cts.Cancel();
        await run;
        await AssertDead(second);
    }

    [WindowsPythonFact]
    public async Task StartupFailure_ExitsAreRestartedWithBackoffNotBusyLooped()
    {
        using var launcher = new ProcessLauncher(NullLogger<ProcessLauncher>.Instance, separateConsoles: false);
        var script = Path.Combine(_dir, "fail.py");
        File.WriteAllText(script, "import sys\nsys.exit(1)\n");
        var spec = Spec(script, "");
        var definition = new ManagedServiceDefinition("failing", spec.FileName, spec.Arguments, _dir, () => new Dictionary<string, string?>());
        var supervisor = new ProcessSupervisor([definition], launcher,
            new SupervisorTimings(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5)), NullLogger.Instance);
        using var cts = new CancellationTokenSource();
        var run = supervisor.RunAsync(cts.Token);

        await Task.Delay(1500);
        cts.Cancel();
        await run;

        var starts = supervisor.GetStartCount("failing");
        Assert.InRange(starts, 2, 8);
    }
}
