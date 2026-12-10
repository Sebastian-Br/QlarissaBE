using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Qlarissa.WebAPI.PythonServices;

/// <summary>
/// Starts a Windows child suspended, assigns it to the kill-on-close job and only then resumes it, so it never runs any code
/// outside the job. Every failure after the process exists terminates it. Either in its own console window or headless
/// (no window, stdout/stderr piped to the supplied line handlers).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsSuspendedProcess
{
    public static Process Start(
        ProcessLaunchSpec spec,
        WindowsJobObject job,
        bool newConsole,
        Action<string>? onOutput = null,
        Action<string>? onError = null,
        Action<int>? created = null,
        bool atomicJob = true)
    {
        var commandLine = new StringBuilder();
        commandLine.Append(Quote(spec.FileName));
        foreach (var argument in spec.Arguments) commandLine.Append(' ').Append(Quote(argument));

        // Environment blocks are sorted case-insensitively and double-NUL terminated.
        var block = new StringBuilder();
        foreach (var (key, value) in spec.Environment.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            block.Append(key).Append('=').Append(value).Append('\0');
        block.Append('\0');

        SafeFileHandle? outRead = null, outWrite = null, errRead = null, errWrite = null;
        IntPtr attributeList = IntPtr.Zero, jobValue = IntPtr.Zero;
        var atomic = atomicJob && TryCreateJobList(job, out attributeList, out jobValue);
        var environment = Marshal.StringToHGlobalUni(block.ToString());
        try
        {
            var startup = new WindowsJobObject.Native.STARTUPINFO { lpTitle = $"Qlarissa {spec.Name}" };
            // Atomic: the child is created inside the job (PROC_THREAD_ATTRIBUTE_JOB_LIST), so there is no unowned moment at all.
            // Fallback: create suspended and assign before resuming.
            var flags = WindowsJobObject.Native.CREATE_UNICODE_ENVIRONMENT | (atomic ? WindowsJobObject.Native.EXTENDED_STARTUPINFO_PRESENT : WindowsJobObject.Native.CREATE_SUSPENDED);
            if (newConsole)
            {
                flags |= WindowsJobObject.Native.CREATE_NEW_CONSOLE;
            }
            else
            {
                flags |= WindowsJobObject.Native.CREATE_NO_WINDOW;
                CreateInheritablePipe(out outRead, out outWrite);
                CreateInheritablePipe(out errRead, out errWrite);
                startup.dwFlags = WindowsJobObject.Native.STARTF_USESTDHANDLES;
                startup.hStdOutput = outWrite.DangerousGetHandle();
                startup.hStdError = errWrite.DangerousGetHandle();
            }
            WindowsJobObject.Native.PROCESS_INFORMATION info;
            bool started;
            if (atomic)
            {
                var extended = new WindowsJobObject.Native.STARTUPINFOEX { StartupInfo = startup, lpAttributeList = attributeList };
                extended.StartupInfo.cb = Marshal.SizeOf(extended);
                started = WindowsJobObject.Native.CreateProcessExW(spec.FileName, commandLine, IntPtr.Zero, IntPtr.Zero, !newConsole, flags,
                    environment, spec.WorkingDirectory, ref extended, out info);
            }
            else
            {
                startup.cb = Marshal.SizeOf(startup);
                started = WindowsJobObject.Native.CreateProcessW(spec.FileName, commandLine, IntPtr.Zero, IntPtr.Zero, !newConsole, flags,
                    environment, spec.WorkingDirectory, ref startup, out info);
            }
            if (!started)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Cannot start '{spec.Name}'.");

            try
            {
                created?.Invoke(info.dwProcessId);
                var process = Process.GetProcessById(info.dwProcessId);
                try
                {
                    if (!atomic)
                    {
                        using var handle = new SafeFileHandle(info.hProcess, ownsHandle: false);
                        job.Assign(handle);
                        if (WindowsJobObject.Native.ResumeThread(info.hThread) == uint.MaxValue)
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "ResumeThread failed.");
                    }
                }
                catch
                {
                    process.Dispose();
                    throw;
                }

                // The child holds its own copies; closing ours lets the readers see EOF when the tree exits.
                outWrite?.Dispose();
                errWrite?.Dispose();
                outWrite = errWrite = null;
                if (outRead is not null && onOutput is not null) Pump(outRead, onOutput);
                if (errRead is not null && onError is not null) Pump(errRead, onError);
                outRead = errRead = null;
                return process;
            }
            catch
            {
                WindowsJobObject.Native.TerminateProcess(info.hProcess, 1);
                throw;
            }
            finally
            {
                WindowsJobObject.Native.CloseHandle(info.hThread);
                WindowsJobObject.Native.CloseHandle(info.hProcess);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(environment);
            if (attributeList != IntPtr.Zero)
            {
                WindowsJobObject.Native.DeleteProcThreadAttributeList(attributeList);
                Marshal.FreeHGlobal(attributeList);
                Marshal.FreeHGlobal(jobValue);
            }
            outRead?.Dispose();
            outWrite?.Dispose();
            errRead?.Dispose();
            errWrite?.Dispose();
        }
    }

    /// <summary>Builds a one-entry JOB_LIST attribute list (Windows 10+). Returns false, releasing everything, when unsupported.</summary>
    private static bool TryCreateJobList(WindowsJobObject job, out IntPtr attributeList, out IntPtr jobValue)
    {
        attributeList = jobValue = IntPtr.Zero;
        var size = IntPtr.Zero;
        WindowsJobObject.Native.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        if (size == IntPtr.Zero) return false;
        var list = Marshal.AllocHGlobal(size);
        if (!WindowsJobObject.Native.InitializeProcThreadAttributeList(list, 1, 0, ref size))
        {
            Marshal.FreeHGlobal(list);
            return false;
        }
        var value = Marshal.AllocHGlobal(IntPtr.Size);
        Marshal.WriteIntPtr(value, job.DangerousHandle);
        if (!WindowsJobObject.Native.UpdateProcThreadAttribute(list, 0, WindowsJobObject.Native.PROC_THREAD_ATTRIBUTE_JOB_LIST, value, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
        {
            WindowsJobObject.Native.DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(list);
            Marshal.FreeHGlobal(value);
            return false;
        }
        attributeList = list;
        jobValue = value;
        return true;
    }
    private static void CreateInheritablePipe(out SafeFileHandle read, out SafeFileHandle write)
    {
        var attributes = new WindowsJobObject.Native.SECURITY_ATTRIBUTES
        {
            nLength = Marshal.SizeOf<WindowsJobObject.Native.SECURITY_ATTRIBUTES>(),
            bInheritHandle = true
        };
        if (!WindowsJobObject.Native.CreatePipe(out read, out write, ref attributes, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreatePipe failed.");
        // Only the child's end may be inherited.
        if (!WindowsJobObject.Native.SetHandleInformation(read, WindowsJobObject.Native.HANDLE_FLAG_INHERIT, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetHandleInformation failed.");
    }

    private static void Pump(SafeFileHandle readEnd, Action<string> onLine) =>
        Task.Run(() =>
        {
            using var stream = new FileStream(readEnd, FileAccess.Read, 4096, isAsync: false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            try
            {
                while (reader.ReadLine() is string line) onLine(line);
            }
            catch (IOException)
            {
                // pipe broken because the tree was killed
            }
        });

    private static string Quote(string value) =>
        value.Length > 0 && value.IndexOfAny([' ', '\t', '"']) < 0 ? value : "\"" + value.Replace("\"", "\\\"") + "\"";
}
