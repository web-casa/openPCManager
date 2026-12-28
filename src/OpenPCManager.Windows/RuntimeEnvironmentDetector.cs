using System.Security.Principal;
using OpenPCManager.Core.Helper;

namespace OpenPCManager.Windows;

/// <summary>
/// Detects whether the current process is running elevated and whether it belongs to an
/// installed copy under <c>Program Files\openPCManager</c> with a trusted sibling helper.
/// </summary>
public static class RuntimeEnvironmentDetector
{
    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool IsTrustedCurrentHelper() =>
        InstallLayout.IsTrustedInstalledHelperPath(
            Environment.ProcessPath,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            NativeFiles.CanonicalPath,
            FileCleaner.HasReparsePointOnPath);

    public static bool IsTrustedHelperPath(string? helperPath) =>
        InstallLayout.IsTrustedInstalledHelperPath(
            helperPath,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            NativeFiles.CanonicalPath,
            FileCleaner.HasReparsePointOnPath);

    public static bool IsTrustedInstalledAppPath(string? appPath) =>
        InstallLayout.IsTrustedInstalledAppPath(
            appPath,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            NativeFiles.CanonicalPath,
            FileCleaner.HasReparsePointOnPath);

    public static bool VerifyPipeServerIsInstalledApp(Microsoft.Win32.SafeHandles.SafePipeHandle pipeHandle)
    {
        if (!GetNamedPipeServerProcessId(pipeHandle, out var serverPid) || serverPid == 0)
        {
            return false;
        }

        if (!ProcessIdToSessionId((uint)Environment.ProcessId, out var helperSession)
            || !ProcessIdToSessionId(serverPid, out var serverSession)
            || helperSession != serverSession)
        {
            return false;
        }

        var imagePath = HelperClient.TryGetProcessImagePath(serverPid);
        return IsTrustedInstalledAppPath(imagePath);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    private const int ErrorInsufficientBuffer = 122;
    private const int AppModelErrorNoPackage = 15700;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, System.Text.StringBuilder? packageFullName);

    /// <summary>Returns true when running inside an MSIX / Microsoft Store package identity.</summary>
    public static bool IsPackagedMsix()
    {
        try
        {
            var length = 0;
            var rc = GetCurrentPackageFullName(ref length, null);
            return rc is 0 or ErrorInsufficientBuffer && rc != AppModelErrorNoPackage;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    public static AppRuntimeEnvironment Detect(bool allowHelper = true)
    {
        var elevated = IsCurrentProcessElevated();
        var isPackaged = IsPackagedMsix();
        string? helperPath = null;
        if (allowHelper && !isPackaged)
        {
            helperPath = InstallLayout.ResolveInstalledHelper(
                Environment.ProcessPath,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                NativeFiles.CanonicalPath,
                FileCleaner.HasReparsePointOnPath,
                File.Exists);
        }

        return new AppRuntimeEnvironment(elevated, !isPackaged && helperPath is not null, helperPath, isPackaged);
    }
}
