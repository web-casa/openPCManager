using System.Runtime.InteropServices;
using OpenPCManager.Core.Services;
using OpenPCManager.Core.Uninstall;

namespace OpenPCManager.Windows;

/// <summary>
/// Enumerates non-Microsoft third-party Windows services via Win32 SCM P/Invoke
/// (<c>advapi32.dll</c>) and supports strictly disable-only and restore-from-backup transitions.
/// Never deletes services. Writes the backup BEFORE <c>ChangeServiceConfigW</c> and verifies
/// the resulting start mode by reading back <c>QueryServiceConfigW</c>.
/// </summary>
public sealed class ThirdPartyServiceManager : IThirdPartyServiceManager
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ScManagerEnumerateService = 0x0004;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceWin32 = 0x00000030;
    private const uint ServiceStateAll = 0x00000003;
    private const uint ServiceConfigDescription = 1;
    private const uint ServiceNoChange = 0xFFFFFFFF;
    private const uint ServiceDisabled = 0x00000004;
    private const int ScEnumProcessInfo = 0;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorMoreData = 234;

    private readonly ServiceBackupStore _backupStore;
    private readonly TimeProvider _clock;
    private readonly Func<string, AuthenticodeStatus> _signatureChecker;

    public ThirdPartyServiceManager(
        ServiceBackupStore? backupStore = null,
        TimeProvider? clock = null,
        Func<string, AuthenticodeStatus>? signatureChecker = null)
    {
        _backupStore = backupStore ?? new ServiceBackupStore(ServiceBackupStore.DefaultPath);
        _clock = clock ?? TimeProvider.System;
        _signatureChecker = signatureChecker ?? AuthenticodeHelper.VerifyFile;
    }

    public IReadOnlyList<ThirdPartyServiceInfo> ListThirdPartyServices(
        bool checkSignatures = true,
        CancellationToken cancel = default)
    {
        var results = new List<ThirdPartyServiceInfo>();
        var scm = OpenSCManagerW(null, null, ScManagerConnect | ScManagerEnumerateService);
        if (scm == IntPtr.Zero)
        {
            return results;
        }

        try
        {
            foreach (var raw in EnumerateServices(scm))
            {
                cancel.ThrowIfCancellationRequested();

                if (ThirdPartyServicePolicy.IsDriverServiceType(raw.ServiceType))
                {
                    continue;
                }

                var svc = OpenServiceW(scm, raw.ServiceName, ServiceQueryConfig);
                if (svc == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    if (!TryQueryServiceConfig(svc, out var config) || config is null)
                    {
                        continue;
                    }

                    if (ThirdPartyServicePolicy.IsDriverServiceType(config.ServiceType))
                    {
                        continue;
                    }

                    var exePath = ThirdPartyServicePolicy.ExtractExecutablePath(config.BinaryPath);
                    var isMicrosoftSigned = false;
                    if (checkSignatures && !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                    {
                        isMicrosoftSigned = _signatureChecker(exePath) == AuthenticodeStatus.ValidMicrosoft;
                    }

                    var isProtected = ThirdPartyServicePolicy.IsProtectedService(
                        raw.ServiceName, config.BinaryPath, isMicrosoftSigned, out var protectionReason);
                    if (isProtected || ThirdPartyServicePolicy.IsProtectedStartMode(config.StartMode))
                    {
                        continue;
                    }

                    var description = TryQueryServiceDescription(svc);
                    results.Add(new ThirdPartyServiceInfo(
                        ServiceName: raw.ServiceName,
                        DisplayName: string.IsNullOrWhiteSpace(config.DisplayName) ? raw.DisplayName : config.DisplayName,
                        BinaryPath: config.BinaryPath,
                        AccountName: config.AccountName,
                        StartMode: config.StartMode,
                        RunState: raw.RunState,
                        ServiceType: config.ServiceType,
                        IsProtected: false,
                        ProtectionReason: protectionReason.Length > 0 ? protectionReason : null,
                        Description: description,
                        IsMicrosoftSigned: isMicrosoftSigned));
                }
                finally
                {
                    CloseServiceHandle(svc);
                }
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }

        return results
            .OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public ServiceActionResult DisableService(string serviceName, CancellationToken cancel = default)
    {
        if (!ThirdPartyServicePolicy.IsValidServiceName(serviceName))
        {
            return new ServiceActionResult(false, serviceName ?? "", null, null, "Invalid service name.");
        }

        if (cancel.IsCancellationRequested)
        {
            return new ServiceActionResult(false, serviceName, null, null, "Operation cancelled.");
        }

        var scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            return new ServiceActionResult(false, serviceName, null, null, $"OpenSCManagerW failed ({err}).");
        }

        try
        {
            var svc = OpenServiceW(scm, serviceName, ServiceQueryConfig | ServiceChangeConfig);
            if (svc == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                return new ServiceActionResult(false, serviceName, null, null, $"OpenServiceW failed ({err}).");
            }

            try
            {
                if (!TryQueryServiceConfig(svc, out var config) || config is null)
                {
                    return new ServiceActionResult(false, serviceName, null, null, "QueryServiceConfigW failed.");
                }

                if (ThirdPartyServicePolicy.IsDriverServiceType(config.ServiceType))
                {
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, "Driver services cannot be disabled.");
                }

                if (ThirdPartyServicePolicy.IsProtectedStartMode(config.StartMode))
                {
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, "Boot/System start services cannot be disabled.");
                }

                var exePath = ThirdPartyServicePolicy.ExtractExecutablePath(config.BinaryPath);
                var isMicrosoftSigned = !string.IsNullOrWhiteSpace(exePath)
                    && File.Exists(exePath)
                    && _signatureChecker(exePath) == AuthenticodeStatus.ValidMicrosoft;

                if (ThirdPartyServicePolicy.IsProtectedService(serviceName, config.BinaryPath, isMicrosoftSigned, out var reason))
                {
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, reason);
                }

                if (config.StartMode == ServiceStartMode.Disabled)
                {
                    return new ServiceActionResult(true, serviceName, ServiceStartMode.Disabled, ServiceStartMode.Disabled, "Service is already disabled.");
                }

                if (cancel.IsCancellationRequested)
                {
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, "Operation cancelled.");
                }

                // Persist backup BEFORE modifying SCM configuration.
                try
                {
                    _backupStore.SaveOriginalIfAbsent(new ServiceBackupEntry(
                        ServiceName: serviceName,
                        DisplayName: config.DisplayName,
                        OriginalStartMode: config.StartMode,
                        BinaryPath: config.BinaryPath,
                        BackedUpAtUtc: _clock.GetUtcNow()));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, $"Backup failed; service unchanged: {ex.Message}");
                }

                if (!ChangeServiceConfigW(
                        svc,
                        ServiceNoChange,
                        ServiceDisabled,
                        ServiceNoChange,
                        null,
                        null,
                        IntPtr.Zero,
                        null,
                        null,
                        null,
                        null))
                {
                    var err = Marshal.GetLastWin32Error();
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, $"ChangeServiceConfigW failed ({err}).");
                }

                // Read back configuration to verify the change actually took effect.
                if (!TryQueryServiceConfig(svc, out var verified) || verified is null)
                {
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, "Verification read-back failed.");
                }

                if (verified.StartMode != ServiceStartMode.Disabled)
                {
                    return new ServiceActionResult(
                        false,
                        serviceName,
                        config.StartMode,
                        verified.StartMode,
                        $"Verification mismatch: expected Disabled, got {verified.StartMode}.");
                }

                return new ServiceActionResult(true, serviceName, config.StartMode, verified.StartMode);
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public ServiceActionResult RestoreService(string serviceName, CancellationToken cancel = default)
    {
        if (!ThirdPartyServicePolicy.IsValidServiceName(serviceName))
        {
            return new ServiceActionResult(false, serviceName ?? "", null, null, "Invalid service name.");
        }

        if (cancel.IsCancellationRequested)
        {
            return new ServiceActionResult(false, serviceName, null, null, "Operation cancelled.");
        }

        var backup = _backupStore.Get(serviceName);
        if (backup is null)
        {
            return new ServiceActionResult(false, serviceName, null, null, "No backup entry found for service.");
        }

        if (backup.OriginalStartMode is not (ServiceStartMode.Auto or ServiceStartMode.Manual or ServiceStartMode.Disabled))
        {
            return new ServiceActionResult(false, serviceName, null, null, "Backup start mode cannot be restored safely.");
        }

        var scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            return new ServiceActionResult(false, serviceName, null, null, $"OpenSCManagerW failed ({err}).");
        }

        try
        {
            var svc = OpenServiceW(scm, serviceName, ServiceQueryConfig | ServiceChangeConfig);
            if (svc == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                return new ServiceActionResult(false, serviceName, null, null, $"OpenServiceW failed ({err}).");
            }

            try
            {
                if (!TryQueryServiceConfig(svc, out var config) || config is null)
                {
                    return new ServiceActionResult(false, serviceName, null, null, "QueryServiceConfigW failed.");
                }

                if (ThirdPartyServicePolicy.IsDriverServiceType(config.ServiceType))
                {
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, "Driver services cannot be modified.");
                }

                var exePath = ThirdPartyServicePolicy.ExtractExecutablePath(config.BinaryPath);
                var isMicrosoftSigned = !string.IsNullOrWhiteSpace(exePath)
                    && File.Exists(exePath)
                    && _signatureChecker(exePath) == AuthenticodeStatus.ValidMicrosoft;

                if (ThirdPartyServicePolicy.IsProtectedService(serviceName, config.BinaryPath, isMicrosoftSigned, out var reason))
                {
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, reason);
                }

                if (!ChangeServiceConfigW(
                        svc,
                        ServiceNoChange,
                        (uint)backup.OriginalStartMode,
                        ServiceNoChange,
                        null,
                        null,
                        IntPtr.Zero,
                        null,
                        null,
                        null,
                        null))
                {
                    var err = Marshal.GetLastWin32Error();
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, $"ChangeServiceConfigW failed ({err}).");
                }

                if (!TryQueryServiceConfig(svc, out var verified) || verified is null)
                {
                    return new ServiceActionResult(false, serviceName, config.StartMode, null, "Verification read-back failed.");
                }

                if (verified.StartMode != backup.OriginalStartMode)
                {
                    return new ServiceActionResult(
                        false,
                        serviceName,
                        config.StartMode,
                        verified.StartMode,
                        $"Verification mismatch: expected {backup.OriginalStartMode}, got {verified.StartMode}.");
                }

                try
                {
                    _backupStore.Remove(serviceName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return new ServiceActionResult(true, serviceName, config.StartMode, verified.StartMode, $"Restored, but backup cleanup failed: {ex.Message}");
                }

                return new ServiceActionResult(true, serviceName, config.StartMode, verified.StartMode);
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static List<EnumeratedService> EnumerateServices(IntPtr scm)
    {
        var list = new List<EnumeratedService>();
        uint bytesNeeded = 0;
        uint resumeHandle = 0;

        _ = EnumServicesStatusExW(
            scm,
            ScEnumProcessInfo,
            ServiceWin32,
            ServiceStateAll,
            IntPtr.Zero,
            0,
            out bytesNeeded,
            out _,
            ref resumeHandle,
            null);

        if (bytesNeeded == 0)
        {
            return list;
        }

        var bufferSize = bytesNeeded;
        var buffer = Marshal.AllocHGlobal((int)bufferSize);
        try
        {
            resumeHandle = 0;
            while (true)
            {
                var ok = EnumServicesStatusExW(
                    scm,
                    ScEnumProcessInfo,
                    ServiceWin32,
                    ServiceStateAll,
                    buffer,
                    bufferSize,
                    out bytesNeeded,
                    out var count,
                    ref resumeHandle,
                    null);

                var err = ok ? 0 : Marshal.GetLastWin32Error();
                if (!ok && err != ErrorMoreData)
                {
                    break;
                }

                var structSize = Marshal.SizeOf<EnumServiceStatusProcess>();
                for (var i = 0; i < count; i++)
                {
                    var itemPtr = IntPtr.Add(buffer, i * structSize);
                    var entry = Marshal.PtrToStructure<EnumServiceStatusProcess>(itemPtr);
                    var name = Marshal.PtrToStringUni(entry.ServiceName) ?? "";
                    var displayName = Marshal.PtrToStringUni(entry.DisplayName) ?? "";
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        var runState = Enum.IsDefined((ServiceRunState)entry.ServiceStatusProcess.CurrentState)
                            ? (ServiceRunState)entry.ServiceStatusProcess.CurrentState
                            : ServiceRunState.Unknown;
                        list.Add(new EnumeratedService(
                            name,
                            displayName,
                            entry.ServiceStatusProcess.ServiceType,
                            runState));
                    }
                }

                if (ok)
                {
                    break;
                }

                if (bytesNeeded > bufferSize)
                {
                    Marshal.FreeHGlobal(buffer);
                    bufferSize = bytesNeeded;
                    buffer = Marshal.AllocHGlobal((int)bufferSize);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return list;
    }

    private static bool TryQueryServiceConfig(IntPtr svc, out QueriedServiceConfig? config)
    {
        config = null;
        _ = QueryServiceConfigW(svc, IntPtr.Zero, 0, out var bytesNeeded);
        var err = Marshal.GetLastWin32Error();
        if (bytesNeeded == 0 || (err != ErrorInsufficientBuffer && err != 0))
        {
            return false;
        }

        var buffer = Marshal.AllocHGlobal((int)bytesNeeded);
        try
        {
            if (!QueryServiceConfigW(svc, buffer, bytesNeeded, out _))
            {
                return false;
            }

            var raw = Marshal.PtrToStructure<QueryServiceConfigStruct>(buffer);
            var startMode = Enum.IsDefined((ServiceStartMode)raw.StartType)
                ? (ServiceStartMode)raw.StartType
                : ServiceStartMode.Unknown;

            config = new QueriedServiceConfig(
                ServiceType: raw.ServiceType,
                StartMode: startMode,
                BinaryPath: Marshal.PtrToStringUni(raw.BinaryPathName) ?? "",
                AccountName: Marshal.PtrToStringUni(raw.ServiceStartName) ?? "",
                DisplayName: Marshal.PtrToStringUni(raw.DisplayName) ?? "");
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? TryQueryServiceDescription(IntPtr svc)
    {
        _ = QueryServiceConfig2W(svc, ServiceConfigDescription, IntPtr.Zero, 0, out var bytesNeeded);
        if (bytesNeeded == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)bytesNeeded);
        try
        {
            if (!QueryServiceConfig2W(svc, ServiceConfigDescription, buffer, bytesNeeded, out _))
            {
                return null;
            }

            var descPtr = Marshal.ReadIntPtr(buffer);
            var desc = descPtr != IntPtr.Zero ? Marshal.PtrToStringUni(descPtr) : null;
            return string.IsNullOrWhiteSpace(desc) ? null : desc.Trim();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private sealed record EnumeratedService(string ServiceName, string DisplayName, uint ServiceType, ServiceRunState RunState);

    private sealed record QueriedServiceConfig(uint ServiceType, ServiceStartMode StartMode, string BinaryPath, string AccountName, string DisplayName);

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumServiceStatusProcess
    {
        public IntPtr ServiceName;
        public IntPtr DisplayName;
        public ServiceStatusProcess ServiceStatusProcess;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryServiceConfigStruct
    {
        public uint ServiceType;
        public uint StartType;
        public uint ErrorControl;
        public IntPtr BinaryPathName;
        public IntPtr LoadOrderGroup;
        public uint TagId;
        public IntPtr Dependencies;
        public IntPtr ServiceStartName;
        public IntPtr DisplayName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusExW(
        IntPtr scManager,
        int infoLevel,
        uint serviceType,
        uint serviceState,
        IntPtr services,
        uint bufSize,
        out uint bytesNeeded,
        out uint servicesReturned,
        ref uint resumeHandle,
        string? groupName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfigW(
        IntPtr service,
        IntPtr serviceConfig,
        uint bufSize,
        out uint bytesNeeded);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceConfig2W(
        IntPtr service,
        uint infoLevel,
        IntPtr buffer,
        uint bufSize,
        out uint bytesNeeded);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfigW(
        IntPtr service,
        uint serviceType,
        uint startType,
        uint errorControl,
        string? binaryPathName,
        string? loadOrderGroup,
        IntPtr tagId,
        string? dependencies,
        string? serviceStartName,
        string? password,
        string? displayName);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
