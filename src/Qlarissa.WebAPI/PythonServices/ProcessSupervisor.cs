using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;

namespace Qlarissa.WebAPI.PythonServices;

public enum ServiceStatus { Pending, Running, BackingOff, PortConflict, FailedPermanently, Stopped }

/// <param name="Environment">Overrides applied to the backend's environment at every start; a null value removes the variable.</param>
public sealed record ManagedServiceDefinition(
    string Name,
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    Func<IReadOnlyDictionary<string, string?>> Environment,
    (string Host, int Port)? ListenEndpoint = null,
    Func<CancellationToken, Task>? WaitUntilReady = null,
    IReadOnlySet<int>? NonRestartableExitCodes = null);

public sealed record SupervisorTimings(TimeSpan InitialRestartDelay, TimeSpan MaxRestartDelay, TimeSpan StableRunTime, TimeSpan ShutdownTimeout);

/// <summary>
/// Starts, monitors and restarts owned child processes. It only ever stops processes it started itself and never adopts
/// existing ones: if a service's port is already taken it reports the conflict and starts nothing.
/// </summary>
public sealed class ProcessSupervisor(
    IReadOnlyList<ManagedServiceDefinition> services,
    IProcessLauncher launcher,
    SupervisorTimings timings,
    ILogger logger,
    Action<string, string>? onFatal = null)
{
    private readonly ConcurrentDictionary<string, ServiceStatus> _status = new();
    private readonly ConcurrentDictionary<string, int> _processIds = new();
    private readonly ConcurrentDictionary<string, int> _starts = new();

    public ServiceStatus GetStatus(string name) => _status.GetValueOrDefault(name, ServiceStatus.Pending);
    public int? GetProcessId(string name) => _processIds.TryGetValue(name, out var id) ? id : null;
    public int GetStartCount(string name) => _starts.GetValueOrDefault(name);

    /// <summary>Runs until <paramref name="stopping"/> is cancelled, then kills every owned process tree and returns.</summary>
    public Task RunAsync(CancellationToken stopping) =>
        Task.WhenAll(services.Select(service => RunServiceAsync(service, stopping)));

    /// <summary>
    /// Starts the service and restarts it whenever it exits, until the supervisor stops or the service fails in a way that
    /// a restart cannot fix: its port is held by another process, or it exits with a configuration error code.
    /// </summary>
    private async Task RunServiceAsync(ManagedServiceDefinition service, CancellationToken stopping)
    {
        var restartDelay = timings.InitialRestartDelay;
        try
        {
            if (service.WaitUntilReady is not null) await service.WaitUntilReady(stopping);

            while (true)
            {
                stopping.ThrowIfCancellationRequested();

                if (service.ListenEndpoint is ValueTuple<string, int> endpoint && await IsListeningAsync(endpoint, stopping))
                {
                    FailWithPortConflict(service.Name, endpoint);
                    return;
                }

                var process = TryStartProcess(service, restartDelay);
                if (process is null)
                {
                    restartDelay = await WaitBeforeRestartAsync(restartDelay, stopping);
                    continue;
                }

                var startedAt = Stopwatch.GetTimestamp();
                var exitCode = await WaitForExitOrStopAsync(service.Name, process, stopping);

                if (service.NonRestartableExitCodes?.Contains(exitCode) == true)
                {
                    FailWithConfigurationError(service.Name, exitCode);
                    return;
                }

                if (Stopwatch.GetElapsedTime(startedAt) >= timings.StableRunTime) restartDelay = timings.InitialRestartDelay;
                _status[service.Name] = ServiceStatus.BackingOff;
                logger.LogWarning("{Service} exited with code {ExitCode}; restarting in {Delay}.", service.Name, exitCode, restartDelay);
                restartDelay = await WaitBeforeRestartAsync(restartDelay, stopping);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        finally
        {
            if (!EndedWithFatalFailure(service.Name))
                _status[service.Name] = ServiceStatus.Stopped;
        }
    }

    /// <summary>Starts the process and records it as running, or logs the failure and returns null so the caller retries.</summary>
    private IManagedProcess? TryStartProcess(ManagedServiceDefinition service, TimeSpan retryDelay)
    {
        IManagedProcess process;
        try
        {
            process = launcher.Start(BuildSpec(service));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to start {Service}; retrying in {Delay}.", service.Name, retryDelay);
            _status[service.Name] = ServiceStatus.BackingOff;
            return null;
        }

        _processIds[service.Name] = process.Id;
        _starts.AddOrUpdate(service.Name, 1, (_, n) => n + 1);
        _status[service.Name] = ServiceStatus.Running;
        logger.LogInformation("Started {Service} (pid {Pid}).", service.Name, process.Id);
        return process;
    }

    /// <summary>
    /// Waits until the process exits and returns its exit code. When the supervisor stops first, the process is killed
    /// and the cancellation is rethrown.
    /// </summary>
    private async Task<int> WaitForExitOrStopAsync(string name, IManagedProcess process, CancellationToken stopping)
    {
        int exitCode;
        try
        {
            exitCode = await process.WaitForExitAsync(stopping);
        }
        catch (OperationCanceledException)
        {
            await StopAsync(name, process);
            throw;
        }

        process.Dispose();
        _processIds.TryRemove(name, out _);
        return exitCode;
    }

    /// <returns>The delay to use before the next restart.</returns>
    private async Task<TimeSpan> WaitBeforeRestartAsync(TimeSpan restartDelay, CancellationToken stopping)
    {
        await Task.Delay(restartDelay, stopping);
        return DoubleRestartDelay(restartDelay);
    }

    // A required port held by another process is a startup failure: nothing is adopted, started or killed.
    private void FailWithPortConflict(string name, (string Host, int Port) endpoint)
    {
        _status[name] = ServiceStatus.PortConflict;
        var message = PortConflictMessage(name, endpoint);
        logger.LogError("{Message}", message);
        onFatal?.Invoke(name, message);
    }

    private void FailWithConfigurationError(string name, int exitCode)
    {
        _status[name] = ServiceStatus.FailedPermanently;
        var message = $"{name} exited with configuration error code {exitCode} and will not be restarted. Fix its configuration (see its output above) and restart the backend.";
        logger.LogError("{Message}", message);
        onFatal?.Invoke(name, message);
    }

    private bool EndedWithFatalFailure(string name)
    {
        var status = _status.GetValueOrDefault(name);
        return status == ServiceStatus.FailedPermanently || status == ServiceStatus.PortConflict;
    }

    public static string PortConflictMessage(string name, (string Host, int Port) endpoint) =>
        $"Cannot start {name}: {endpoint.Host}:{endpoint.Port} is already in use by another process, which is left untouched. Stop whatever is listening on that port (e.g. a standalone .bat launcher) or set PythonServices:Enabled to false.";

    /// <summary>Returns a message for the first service whose required port is already taken, or null when all are free.</summary>
    public static async Task<string?> FindPortConflictAsync(IEnumerable<ManagedServiceDefinition> services, CancellationToken cancellationToken)
    {
        foreach (var service in services)
            if (service.ListenEndpoint is ValueTuple<string, int> endpoint && await IsListeningAsync(endpoint, cancellationToken))
                return PortConflictMessage(service.Name, endpoint);
        return null;
    }
    private TimeSpan DoubleRestartDelay(TimeSpan delay) =>
        TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, timings.MaxRestartDelay.Ticks));

    private static ProcessLaunchSpec BuildSpec(ManagedServiceDefinition service)
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
            environment[(string)entry.Key] = (string?)entry.Value ?? "";
        foreach (var (key, value) in service.Environment())
        {
            if (value is null) environment.Remove(key);
            else environment[key] = value;
        }
        var dllDirectories = Path.IsPathRooted(service.FileName) ? PythonEnvironment.DllDirectories(service.FileName) : [];
        if (dllDirectories.Count > 0)
        {
            environment.TryGetValue("PATH", out var path);
            environment["PATH"] = PythonEnvironment.PrependToPath(dllDirectories, path);
        }
        return new ProcessLaunchSpec(service.Name, service.FileName, service.Arguments, service.WorkingDirectory, environment);
    }

    private async Task StopAsync(string name, IManagedProcess process)
    {
        process.Kill();
        using var timeout = new CancellationTokenSource(timings.ShutdownTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            logger.LogInformation("Stopped {Service} (pid {Pid}).", name, process.Id);
        }
        catch (OperationCanceledException)
        {
            logger.LogError("{Service} (pid {Pid}) did not exit within {Timeout}.", name, process.Id, timings.ShutdownTimeout);
        }
        finally
        {
            process.Dispose();
            _processIds.TryRemove(name, out _);
        }
    }

    private static async Task<bool> IsListeningAsync((string Host, int Port) endpoint, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await client.ConnectAsync(endpoint.Host, endpoint.Port, timeout.Token);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }
}
