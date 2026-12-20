using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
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
            var host = new PythonServicesHostedService(Options.Create(settings), new FakeHostEnvironment(dir),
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
