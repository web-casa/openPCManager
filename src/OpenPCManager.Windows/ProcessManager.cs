using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using OpenPCManager.Core.Boost;

namespace OpenPCManager.Windows;

/// <summary>
/// Reads and gracefully closes non-protected processes belonging strictly to the current user
/// and session. Never calls <see cref="Process.Kill()"/>.
/// </summary>
public sealed class ProcessManager : IProcessReader, IProcessCloser
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;
    private const int ProcessBreakOnTerminationClass = 29;
    private const uint Th32csSnapProcess = 0x00000002;
    private const int MaxTimeoutSliceMs = 150;

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenUser
    {
        public IntPtr UserSid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] exeName, ref uint size);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle, int tokenInfoClass, IntPtr tokenInfo, uint tokenInfoLength, out uint returnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle, int infoClass, out uint info, uint infoLength, out uint returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32W entry);

    public static IReadOnlySet<int> GetAncestorPids(int pid)
    {
        var parents = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return new HashSet<int>();
        }

        try
        {
            var entry = new ProcessEntry32W { dwSize = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    parents[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
                }
                while (Process32NextW(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        var ancestors = new HashSet<int>();
        var current = pid;
        for (var i = 0; i < 64 && parents.TryGetValue(current, out var parent) && parent > 0 && ancestors.Add(parent); i++)
        {
            current = parent;
        }

        return ancestors;
    }

    public IReadOnlyList<ProcessInstance> ListCurrentUserProcesses()
    {
        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is null)
        {
            return [];
        }

        var currentPid = Environment.ProcessId;
        int currentSession;
        using (var self = Process.GetCurrentProcess())
        {
            currentSession = self.SessionId;
        }

        var ancestors = GetAncestorPids(currentPid);
        var list = new List<ProcessInstance>();
        foreach (var proc in Process.GetProcesses())
        {
            using (proc)
            {
                try
                {
                    if (proc.Id <= 4 || proc.Id == currentPid || ancestors.Contains(proc.Id) || proc.SessionId != currentSession)
                    {
                        continue;
                    }

                    var handle = OpenProcess(ProcessQueryLimitedInformation, false, proc.Id);
                    if (handle == IntPtr.Zero)
                    {
                        continue;
                    }

                    try
                    {
                        if (!BelongsToUser(handle, currentUser) || IsCriticalProcess(handle))
                        {
                            continue;
                        }

                        var exePath = ReadImagePath(handle) ?? "";
                        var imageName = exePath.Length > 0 ? Path.GetFileName(exePath) : proc.ProcessName + ".exe";
                        var startUtc = proc.StartTime.ToUniversalTime();
                        var hasWindow = proc.MainWindowHandle != IntPtr.Zero;
                        list.Add(new(proc.Id, startUtc, imageName, exePath, proc.WorkingSet64, hasWindow));
                    }
                    finally
                    {
                        CloseHandle(handle);
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // Process exited or denied access during enumeration.
                }
            }
        }

        return list;
    }

    public ProcessCloseStatus CloseGracefully(ProcessInstance instance, TimeSpan timeout, CancellationToken cancel = default)
    {
        var currentPid = Environment.ProcessId;
        var ancestors = GetAncestorPids(currentPid);
        if (ProcessPolicy.IsProtected(instance.ImageName, instance.ExecutablePath, instance.Pid, currentPid, ancestors))
        {
            return ProcessCloseStatus.Protected;
        }

        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is null)
        {
            return ProcessCloseStatus.AccessDenied;
        }

        Process proc;
        try
        {
            proc = Process.GetProcessById(instance.Pid);
        }
        catch (ArgumentException)
        {
            return ProcessCloseStatus.AlreadyExited;
        }

        using (proc)
        {
            try
            {
                if (proc.HasExited)
                {
                    return ProcessCloseStatus.AlreadyExited;
                }

                var handle = OpenProcess(ProcessQueryLimitedInformation, false, proc.Id);
                if (handle == IntPtr.Zero)
                {
                    return ProcessCloseStatus.AccessDenied;
                }

                string? livePath;
                try
                {
                    if (!BelongsToUser(handle, currentUser) || IsCriticalProcess(handle))
                    {
                        return ProcessCloseStatus.Protected;
                    }

                    livePath = ReadImagePath(handle);
                }
                finally
                {
                    CloseHandle(handle);
                }

                var liveStart = proc.StartTime.ToUniversalTime();
                if (Math.Abs((liveStart - instance.StartTimeUtc).TotalSeconds) > 2.0
                    || (!string.IsNullOrEmpty(instance.ExecutablePath)
                        && !string.Equals(livePath, instance.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                {
                    return ProcessCloseStatus.Mismatch;
                }

                if (proc.MainWindowHandle == IntPtr.Zero)
                {
                    return ProcessCloseStatus.StillRunning;
                }

                if (!proc.CloseMainWindow())
                {
                    return proc.HasExited ? ProcessCloseStatus.Closed : ProcessCloseStatus.StillRunning;
                }

                var deadline = DateTime.UtcNow + timeout;
                while (DateTime.UtcNow < deadline)
                {
                    if (cancel.IsCancellationRequested)
                    {
                        return proc.HasExited ? ProcessCloseStatus.Closed : ProcessCloseStatus.StillRunning;
                    }

                    if (proc.WaitForExit(MaxTimeoutSliceMs))
                    {
                        return ProcessCloseStatus.Closed;
                    }
                }

                return proc.HasExited ? ProcessCloseStatus.Closed : ProcessCloseStatus.StillRunning;
            }
            catch (InvalidOperationException)
            {
                return ProcessCloseStatus.AlreadyExited;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return ProcessCloseStatus.AccessDenied;
            }
        }
    }

    public bool IsCurrentUserProcess(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            var currentUser = WindowsIdentity.GetCurrent().User;
            if (currentUser is null)
            {
                return false;
            }

            int currentSession;
            using (var self = Process.GetCurrentProcess())
            {
                currentSession = self.SessionId;
            }

            using var proc = Process.GetProcessById(pid);
            if (proc.SessionId != currentSession)
            {
                return false;
            }

            var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                return !IsCriticalProcess(handle) && BelongsToUser(handle, currentUser);
            }
            finally
            {
                CloseHandle(handle);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public DateTime? TryGetProcessStartTimeUtc(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string? TryReadExecutablePath(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }

        try
        {
            var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (handle == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return ReadImagePath(handle);
            }
            finally
            {
                CloseHandle(handle);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool BelongsToUser(IntPtr processHandle, SecurityIdentifier expected)
    {
        if (!OpenProcessToken(processHandle, TokenQuery, out var token))
        {
            return false;
        }

        try
        {
            GetTokenInformation(token, TokenUserClass, IntPtr.Zero, 0, out var needed);
            if (needed == 0 || needed > 4096)
            {
                return false;
            }

            var buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!GetTokenInformation(token, TokenUserClass, buffer, needed, out _))
                {
                    return false;
                }

                var user = Marshal.PtrToStructure<TokenUser>(buffer);
                var sid = new SecurityIdentifier(user.UserSid);
                return sid.Equals(expected);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static bool IsCriticalProcess(IntPtr processHandle) =>
        NtQueryInformationProcess(processHandle, ProcessBreakOnTerminationClass, out var critical, sizeof(uint), out _) != 0
        || critical != 0;

    private static string? ReadImagePath(IntPtr processHandle)
    {
        var buffer = new char[1024];
        var size = (uint)buffer.Length;
        return QueryFullProcessImageNameW(processHandle, 0, buffer, ref size) && size > 0
            ? new string(buffer, 0, (int)size)
            : null;
    }
}
