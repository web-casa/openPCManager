using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Security;
using OpenPCManager.Core.Boost;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only single-process inspector combining safe WMI <c>Win32_Process</c> queries,
/// <see cref="Process"/> metadata, and offline Authenticode verification via <c>WinVerifyTrust</c>.
/// Never kills or mutates any process.
/// </summary>
public sealed class ProcessDetailInspector : IProcessDetailInspector
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private static readonly TimeSpan WmiTimeout = TimeSpan.FromSeconds(5);

    private readonly Func<string, AuthenticodeStatus> _signatureChecker;

    public ProcessDetailInspector(Func<string, AuthenticodeStatus>? signatureChecker = null)
    {
        _signatureChecker = signatureChecker ?? AuthenticodeHelper.VerifyFile;
    }

    public ProcessDetailInfo? Inspect(int pid, CancellationToken cancel = default)
    {
        if (pid <= 0 || cancel.IsCancellationRequested)
        {
            return null;
        }

        var wmi = TryQueryWmiProcess(pid);
        if (cancel.IsCancellationRequested)
        {
            return null;
        }

        string? procImageName = null;
        string? procExePath = null;
        DateTimeOffset? startTimeUtc = null;
        long workingSetBytes = 0;
        var processOpened = false;

        try
        {
            using var proc = Process.GetProcessById(pid);
            processOpened = true;
            procImageName = string.IsNullOrWhiteSpace(proc.ProcessName) ? null : proc.ProcessName + ".exe";

            try
            {
                workingSetBytes = proc.WorkingSet64;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
            }

            try
            {
                startTimeUtc = new DateTimeOffset(proc.StartTime.ToUniversalTime(), TimeSpan.Zero);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
            }

            procExePath = TryGetExecutablePath(pid);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Process exited or denied access.
        }

        if (wmi is null && !processOpened)
        {
            return null;
        }

        if (cancel.IsCancellationRequested)
        {
            return null;
        }

        var executablePath = !string.IsNullOrWhiteSpace(wmi?.ExecutablePath) ? wmi.ExecutablePath : procExePath;
        var imageName = !string.IsNullOrWhiteSpace(wmi?.Name)
            ? wmi.Name
            : !string.IsNullOrWhiteSpace(executablePath)
                ? Path.GetFileName(executablePath)
                : procImageName ?? "";

        var parentPid = wmi?.ParentProcessId ?? 0;
        var commandLine = wmi?.CommandLine;
        var resolvedStart = startTimeUtc ?? wmi?.CreationDateUtc;
        var resolvedWorkingSet = workingSetBytes > 0 ? workingSetBytes : (wmi?.WorkingSetBytes ?? 0);

        string? parentImageName = null;
        if (parentPid > 0 && parentPid != pid)
        {
            parentImageName = TryGetProcessImageName(parentPid);
        }

        string? signatureStatus = null;
        if (!string.IsNullOrWhiteSpace(executablePath) && SafeFileExists(executablePath))
        {
            signatureStatus = _signatureChecker(executablePath).ToString();
        }

        var currentPid = Environment.ProcessId;
        var ancestors = ProcessManager.GetAncestorPids(currentPid);
        var isProtected = ProcessPolicy.IsProtected(imageName, executablePath, pid, currentPid, ancestors);

        return new ProcessDetailInfo(
            Pid: pid,
            ParentPid: parentPid,
            ImageName: imageName,
            ExecutablePath: executablePath,
            CommandLine: commandLine,
            ParentImageName: parentImageName,
            SignatureStatus: signatureStatus,
            StartTimeUtc: resolvedStart,
            WorkingSetBytes: Math.Max(0, resolvedWorkingSet),
            IsProtected: isProtected);
    }

    internal static string BuildProcessQuery(int pid)
    {
        if (pid <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pid), "PID must be positive.");
        }

        var safePid = ((uint)pid).ToString(CultureInfo.InvariantCulture);
        return $"SELECT ProcessId, ParentProcessId, Name, ExecutablePath, CommandLine, CreationDate, WorkingSetSize FROM Win32_Process WHERE ProcessId = {safePid}";
    }

    private static WmiProcessSnapshot? TryQueryWmiProcess(int pid)
    {
        try
        {
            var wql = BuildProcessQuery(pid);
            var scope = new ManagementScope(@"\\.\root\cimv2");
            var options = new System.Management.EnumerationOptions
            {
                Timeout = WmiTimeout,
                ReturnImmediately = true,
                Rewindable = false,
            };

            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql), options);
            using var results = searcher.Get();
            foreach (var obj in results)
            {
                using (obj)
                {
                    var parentPid = ToInt32Safe(obj["ParentProcessId"]);
                    var name = obj["Name"] as string;
                    var exePath = obj["ExecutablePath"] as string;
                    var commandLine = obj["CommandLine"] as string;
                    var workingSet = ToInt64Safe(obj["WorkingSetSize"]);
                    DateTimeOffset? createdUtc = null;
                    if (obj["CreationDate"] is string dmtf && !string.IsNullOrWhiteSpace(dmtf))
                    {
                        try
                        {
                            createdUtc = new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(dmtf).ToUniversalTime(), TimeSpan.Zero);
                        }
                        catch (ArgumentException)
                        {
                        }
                    }

                    return new WmiProcessSnapshot(parentPid, name, exePath, commandLine, createdUtc, workingSet);
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or SecurityException or COMException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? TryGetProcessImageName(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return string.IsNullOrWhiteSpace(proc.ProcessName) ? null : proc.ProcessName + ".exe";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static string? TryGetExecutablePath(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new char[1024];
            var size = (uint)buffer.Length;
            return QueryFullProcessImageNameW(handle, 0, buffer, ref size) && size > 0
                ? new string(buffer, 0, (int)size)
                : null;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    private static bool SafeFileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static int ToInt32Safe(object? value) => value switch
    {
        int i => i,
        uint u when u <= int.MaxValue => (int)u,
        long l when l is >= 0 and <= int.MaxValue => (int)l,
        ulong ul when ul <= int.MaxValue => (int)ul,
        _ => 0,
    };

    private static long ToInt64Safe(object? value) => value switch
    {
        long l when l >= 0 => l,
        ulong ul when ul <= long.MaxValue => (long)ul,
        int i when i >= 0 => i,
        uint u => u,
        _ => 0,
    };

    private sealed record WmiProcessSnapshot(
        int ParentProcessId,
        string? Name,
        string? ExecutablePath,
        string? CommandLine,
        DateTimeOffset? CreationDateUtc,
        long WorkingSetBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] exeName, ref uint size);
}
