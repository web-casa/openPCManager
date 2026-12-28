using System.Runtime.InteropServices;
using OpenPCManager.Core.Boost;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only Windows Restart Manager (<c>rstrtmgr.dll</c>) wrapper that identifies processes
/// holding locks on a local regular file. Never calls <c>RmShutdown</c> or terminates processes.
/// </summary>
public sealed class FileLockFinder : IFileLockFinder
{
    private const int ErrorSuccess = 0;
    private const int ErrorMoreData = 234;
    private const int CchRmSessionKey = 32;
    private const int CchRmMaxAppName = 255;
    private const int CchRmMaxSvcName = 63;
    private const int MaxResizeAttempts = 8;
    private const uint MaxLockerCount = 1024;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint RmRebootReasonNone = 0;

    private static readonly char[] InvalidPathChars = ['*', '?', '"', '<', '>', '|'];

    public FileLockQueryResult FindLockers(string path, CancellationToken cancel = default)
    {
        if (cancel.IsCancellationRequested)
        {
            return new FileLockQueryResult(path ?? "", false, [], "Operation cancelled.");
        }

        if (!TryValidateLocalRegularFile(path, out var fullPath, out var validationError))
        {
            return new FileLockQueryResult(path ?? "", false, [], validationError);
        }

        uint sessionHandle = 0;
        var sessionStarted = false;
        try
        {
            var sessionKey = new char[CchRmSessionKey + 1];
            var startResult = RmStartSession(out sessionHandle, 0, sessionKey);
            if (startResult != ErrorSuccess)
            {
                return new FileLockQueryResult(fullPath, false, [], $"RmStartSession failed with Win32 error {startResult}.");
            }

            sessionStarted = true;

            var resources = new[] { fullPath };
            var registerResult = RmRegisterResources(
                sessionHandle,
                (uint)resources.Length,
                resources,
                0,
                IntPtr.Zero,
                0,
                IntPtr.Zero);
            if (registerResult != ErrorSuccess)
            {
                return new FileLockQueryResult(fullPath, false, [], $"RmRegisterResources failed with Win32 error {registerResult}.");
            }

            uint needed = 0;
            uint count = 0;
            var listResult = RmGetList(sessionHandle, out needed, ref count, null, out var rebootReasons);
            if (listResult == ErrorSuccess && needed == 0)
            {
                return new FileLockQueryResult(fullPath, true, [], null, rebootReasons != RmRebootReasonNone);
            }

            RmProcessInfo[]? buffer = null;
            var attempts = 0;
            while (listResult == ErrorMoreData && attempts < MaxResizeAttempts)
            {
                if (cancel.IsCancellationRequested)
                {
                    return new FileLockQueryResult(fullPath, false, [], "Operation cancelled.");
                }

                if (needed == 0)
                {
                    return new FileLockQueryResult(fullPath, true, [], null, rebootReasons != RmRebootReasonNone);
                }

                if (needed > MaxLockerCount)
                {
                    return new FileLockQueryResult(
                        fullPath,
                        false,
                        [],
                        $"Restart Manager reported {needed} locking processes, exceeding the safety cap of {MaxLockerCount}.");
                }

                buffer = new RmProcessInfo[needed];
                count = needed;
                listResult = RmGetList(sessionHandle, out needed, ref count, buffer, out rebootReasons);
                attempts++;
            }

            if (listResult != ErrorSuccess)
            {
                return new FileLockQueryResult(fullPath, false, [], $"RmGetList failed with Win32 error {listResult}.");
            }

            var actualCount = buffer is null ? 0 : (int)Math.Min(count, (uint)buffer.Length);
            if (actualCount == 0 || buffer is null)
            {
                return new FileLockQueryResult(fullPath, true, [], null, rebootReasons != RmRebootReasonNone);
            }

            var currentPid = Environment.ProcessId;
            var ancestors = ProcessManager.GetAncestorPids(currentPid);
            var lockers = new List<FileLockProcessInfo>(actualCount);

            for (var i = 0; i < actualCount; i++)
            {
                if (cancel.IsCancellationRequested)
                {
                    return new FileLockQueryResult(fullPath, false, [], "Operation cancelled.");
                }

                var raw = buffer[i];
                var pid = raw.Process.dwProcessId;
                var appName = raw.strAppName ?? "";
                var serviceName = raw.strServiceShortName ?? "";
                var appType = Enum.IsDefined(raw.ApplicationType) ? raw.ApplicationType : FileLockAppType.Unknown;
                var exePath = TryGetExecutablePath(pid);
                var imageNameForPolicy = !string.IsNullOrWhiteSpace(exePath) ? Path.GetFileName(exePath) : appName;
                var isProtected = appType == FileLockAppType.Critical
                    || ProcessPolicy.IsProtected(imageNameForPolicy, exePath, pid, currentPid, ancestors);

                lockers.Add(new FileLockProcessInfo(
                    Pid: pid,
                    ApplicationName: appName,
                    ServiceShortName: serviceName,
                    AppType: appType,
                    Restartable: raw.bRestartable,
                    ExecutablePath: exePath,
                    IsProtected: isProtected));
            }

            return new FileLockQueryResult(fullPath, true, lockers, null, rebootReasons != RmRebootReasonNone);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or IOException or UnauthorizedAccessException)
        {
            return new FileLockQueryResult(fullPath, false, [], ex.Message);
        }
        finally
        {
            if (sessionStarted)
            {
                _ = RmEndSession(sessionHandle);
            }
        }
    }

    internal static bool TryValidateLocalRegularFile(string? rawPath, out string fullPath, out string error)
    {
        fullPath = "";
        error = "";

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "File path must not be empty.";
            return false;
        }

        var trimmed = rawPath.Trim();
        if (trimmed.Any(char.IsControl) || trimmed.IndexOfAny(InvalidPathChars) >= 0)
        {
            error = "File path contains invalid characters.";
            return false;
        }

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal)
            || trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            error = "UNC and device paths are not supported.";
            return false;
        }

        if (!Path.IsPathFullyQualified(trimmed)
            || (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.IsUnc))
        {
            error = "File path must be a fully qualified local path.";
            return false;
        }

        string candidate;
        try
        {
            candidate = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"Invalid file path: {ex.Message}";
            return false;
        }

        if (candidate.StartsWith(@"\\", StringComparison.Ordinal)
            || candidate.StartsWith("//", StringComparison.Ordinal))
        {
            error = "UNC and device paths are not supported.";
            return false;
        }

        FileAttributes attrs;
        try
        {
            // GetFileAttributesW reads attributes of the entry itself without following symlinks/junctions.
            attrs = File.GetAttributes(candidate);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            error = "Target file does not exist.";
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = $"Unable to inspect target file: {ex.Message}";
            return false;
        }

        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            error = "Symbolic links and reparse points are not followed.";
            return false;
        }

        if ((attrs & FileAttributes.Directory) != 0)
        {
            error = "Target path must be a file, not a directory.";
            return false;
        }

        fullPath = candidate;
        return true;
    }

    private static string? TryGetExecutablePath(int pid)
    {
        if (pid <= 4)
        {
            return null;
        }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxAppName + 1)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxSvcName + 1)]
        public string strServiceShortName;
        public FileLockAppType ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmStartSession(out uint pSessionHandle, uint dwSessionFlags, [Out] char[] strSessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmRegisterResources(
        uint dwSessionHandle,
        uint nFiles,
        string[] rgsFileNames,
        uint nApplications,
        IntPtr rgApplications,
        uint nServices,
        IntPtr rgsServiceNames);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmGetList(
        uint dwSessionHandle,
        out uint pnProcInfoNeeded,
        ref uint pnProcInfo,
        [In, Out] RmProcessInfo[]? rgAffectedApps,
        out uint lpdwRebootReasons);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmEndSession(uint dwSessionHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] exeName, ref uint size);
}
