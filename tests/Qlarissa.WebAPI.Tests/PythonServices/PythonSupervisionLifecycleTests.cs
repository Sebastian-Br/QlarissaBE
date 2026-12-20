using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Qlarissa.WebAPI.PythonServices;

namespace Qlarissa.WebAPI.Tests;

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
            await PollUntilAsync(() => File.Exists(marker), TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100));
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

    /// <summary>
    /// Checks the condition every <paramref name="interval"/> until it holds or <paramref name="timeout"/> has passed.
    /// It does not fail on timeout; the caller asserts the outcome afterwards.
    /// </summary>
    private static async Task PollUntilAsync(Func<bool> condition, TimeSpan timeout, TimeSpan interval)
    {
        for (var waited = TimeSpan.Zero; waited < timeout && !condition(); waited += interval)
            await Task.Delay(interval);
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
        await PollUntilAsync(() => !pids.Any(IsAlive), TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(50));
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

        await PollUntilAsync(() => lines.Count >= 2, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(50));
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
        await PollUntilAsync(() => File.Exists(marker), TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(50));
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

        await PollUntilAsync(() => supervisor.GetProcessId("live") is not null, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(25));
        var first = supervisor.GetProcessId("live")!.Value;
        using (var p = Process.GetProcessById(first)) p.Kill(true);
        await PollUntilAsync(() => supervisor.GetProcessId("live") is int id && id != first, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(25));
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
