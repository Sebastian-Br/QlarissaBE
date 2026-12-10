using System.Diagnostics;

namespace Qlarissa.WebAPI.PythonServices;

/// <summary>Everything needed to start one owned child process. Environment is the complete, final environment.</summary>
public sealed record ProcessLaunchSpec(
    string Name,
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment);

/// <summary>A child process this backend started and therefore owns. Never wraps a pre-existing process.</summary>
public interface IManagedProcess : IDisposable
{
    int Id { get; }

    /// <summary>Completes with the exit code when the process has exited.</summary>
    Task<int> WaitForExitAsync(CancellationToken cancellationToken);

    /// <summary>Kills the process and its descendants. Safe to call after exit.</summary>
    void Kill();
}

public interface IProcessLauncher
{
    IManagedProcess Start(ProcessLaunchSpec spec);
}

internal sealed class SystemManagedProcess(Process process, IDisposable? extra = null) : IManagedProcess
{
    public int Id { get; } = process.Id;

    public async Task<int> WaitForExitAsync(CancellationToken cancellationToken)
    {
        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode;
    }

    public void Kill()
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // already exited
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // exited while being killed / access race
        }
    }

    public void Dispose()
    {
        process.Dispose();
        extra?.Dispose();
    }
}

/// <summary>
/// Starts children either headless (output forwarded to the backend log) or, on Windows, in their own console window.
/// On Windows every child is placed in a kill-on-close job object so it dies with the backend even if the backend crashes.
/// </summary>
public sealed class ProcessLauncher(ILogger<ProcessLauncher> logger, bool separateConsoles) : IProcessLauncher, IDisposable
{
    private readonly WindowsJobObject? _job = OperatingSystem.IsWindows() ? WindowsJobObject.Create() : null;

    /// <summary>Raised with the pid as soon as a Windows child exists (still suspended). Intended for tests and diagnostics.</summary>
    public event Action<int>? ProcessCreated;

    /// <summary>Create children directly inside the job (Windows 10+). When unsupported, or when false (tests), the suspended-then-assign fallback is used.</summary>
    public bool AtomicJobAssignment { get; set; } = true;

    /// <summary>True when the Windows child with this pid is in this launcher's job. Diagnostics and tests.</summary>
    public bool IsInJob(int processId) => OperatingSystem.IsWindows() && _job is not null && _job.Contains(processId);

    public IManagedProcess Start(ProcessLaunchSpec spec) =>
        OperatingSystem.IsWindows() ? StartWindows(spec) : StartHeadless(spec);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private IManagedProcess StartWindows(ProcessLaunchSpec spec)
    {
        var process = WindowsSuspendedProcess.Start(
            spec, _job!, separateConsoles,
            line => logger.LogInformation("[{Service}] {Line}", spec.Name, line),
            line => logger.LogWarning("[{Service}] {Line}", spec.Name, line),
            pid => ProcessCreated?.Invoke(pid),
            AtomicJobAssignment);
        return new SystemManagedProcess(process);
    }
    /// <summary>Non-Windows path: no job object exists, so cleanup after a backend crash is best-effort.</summary>
    private IManagedProcess StartHeadless(ProcessLaunchSpec spec)
    {
        var info = new ProcessStartInfo(spec.FileName)
        {
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        foreach (var argument in spec.Arguments) info.ArgumentList.Add(argument);
        info.Environment.Clear();
        foreach (var (key, value) in spec.Environment) info.Environment[key] = value;

        var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) logger.LogInformation("[{Service}] {Line}", spec.Name, e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) logger.LogWarning("[{Service}] {Line}", spec.Name, e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new SystemManagedProcess(process);
    }

    public void Dispose()
    {
        if (OperatingSystem.IsWindows()) _job?.Dispose();
    }
}
