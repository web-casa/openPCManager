using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenPCManager.Core.Services;

/// <summary>
/// Matches Win32 SCM <c>dwStartType</c> values.
/// </summary>
public enum ServiceStartMode
{
    Unknown = -1,
    Boot = 0,
    System = 1,
    Auto = 2,
    Manual = 3,
    Disabled = 4,
}

/// <summary>
/// Matches Win32 SCM <c>dwCurrentState</c> values.
/// </summary>
public enum ServiceRunState
{
    Unknown = 0,
    Stopped = 1,
    StartPending = 2,
    StopPending = 3,
    Running = 4,
    ContinuePending = 5,
    PausePending = 6,
    Paused = 7,
}

public sealed record ThirdPartyServiceInfo(
    string ServiceName,
    string DisplayName,
    string BinaryPath,
    string AccountName,
    ServiceStartMode StartMode,
    ServiceRunState RunState,
    uint ServiceType,
    bool IsProtected,
    string? ProtectionReason = null,
    string? Description = null,
    bool IsMicrosoftSigned = false);

public sealed record ServiceBackupEntry(
    string ServiceName,
    string DisplayName,
    ServiceStartMode OriginalStartMode,
    string BinaryPath,
    DateTimeOffset BackedUpAtUtc);

public sealed record ServiceActionResult(
    bool Succeeded,
    string ServiceName,
    ServiceStartMode? PreviousStartMode,
    ServiceStartMode? NewStartMode,
    string? Detail = null);

/// <summary>
/// Hard safety policy that refuses disabling or modifying Windows, Microsoft, Defender, Security,
/// <c>svchost.exe</c>, RPC/DCOM/WinMgmt/EventLog, core OS services, drivers, and Microsoft-signed
/// binaries under <c>%SystemRoot%</c>.
/// </summary>
public static class ThirdPartyServicePolicy
{
    private const uint ServiceKernelDriver = 0x00000001;
    private const uint ServiceFileSystemDriver = 0x00000002;
    private const uint ServiceRecognizerDriver = 0x00000008;
    private const uint DriverTypeMask = ServiceKernelDriver | ServiceFileSystemDriver | ServiceRecognizerDriver;

    private static readonly HashSet<string> ProtectedServiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Core RPC / DCOM / WMI / Session / Eventing
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "Winmgmt", "EventLog", "EventSystem",
        "PlugPlay", "Power", "ProfSvc", "SamSs", "Schedule", "SENS", "ShellHWDetection",
        "StateRepository", "SystemEventsBroker", "TextInputManagementService", "Themes",
        "TimeBrokerSvc", "TokenBroker", "UserManager", "VaultSvc", "BrokerInfrastructure",
        "CoreMessagingRegistrar", "CryptSvc", "KeyIso", "EFS", "gpsvc", "Appinfo",
        "AppXSvc", "ClipSVC", "COMSysApp", "MSDTC", "DeviceInstall", "DsmSvc", "hidserv",
        "StorSvc", "stisvc", "VSS", "swprv", "SysMain", "TrkWks", "UALSVC", "W32Time",
        "WSearch", "FontCache", "DispBrokerDesktopSvc", "Spooler", "sppsvc", "PcaSvc",
        "WerSvc", "DPS", "WdiServiceHost", "WdiSystemHost", "camsvc", "lfsvc", "RmSvc",
        "LicenseManager", "InstallService", "DoSvc",

        // Security / Defender / Firewall
        "WinDefend", "WdNisSvc", "Sense", "SecurityHealthService", "wscsvc", "MDCoreSvc",
        "SgrmBroker", "SgrmAgent", "MsSecFlt", "BFE", "mpssvc", "IKEEXT", "PolicyAgent",

        // Networking / Update / Installer
        "Dhcp", "Dnscache", "NlaSvc", "nsi", "Netman", "netprofm", "NcbService", "NcdAutoSetup",
        "LanmanServer", "LanmanWorkstation", "lmhosts", "iphlpsvc", "Wcmsvc", "WinHttpAutoProxySvc",
        "WlanSvc", "WwanSvc", "SharedAccess", "SSDPSRV", "upnphost", "WebClient", "wcncsvc",
        "SstpSvc", "RasMan", "WinRM", "TermService", "UmRdpService", "SessionEnv",
        "bthserv", "BthAvctpSvc", "BthHFSrv", "BITS", "wuauserv", "UsoSvc", "WaaSMedicSvc",
        "TrustedInstaller", "msiserver",

        // Audio / User / Cloud
        "AudioSrv", "AudioEndpointBuilder", "WpnService", "CDPSvc", "DusmSvc",
        "wlidsvc", "XboxGipSvc", "XblAuthManager", "DiagTrack", "dmwappushservice",
    };

    private static readonly string[] ProtectedNamePrefixes =
    [
        "WinDefend",
        "WdNis",
        "MsSec",
        "Microsoft",
        "Windows",
        "Security",
        "Defender",
        "OpenPCManager",
        "WpnUserService_",
        "CDPUserSvc_",
        "cbdhsvc_",
        "OneSyncSvc_",
        "PimIndexMaintenanceSvc_",
        "UserDataSvc_",
        "UnistoreSvc_",
        "UdkUserSvc_",
        "MessagingService_",
        "DevicesFlowUserSvc_",
        "BcastDVRUserService_",
        "BluetoothUserService_",
        "CaptureService_",
        "CredentialEnrollmentManagerUserSvc_",
        "DeviceAssociationBrokerSvc_",
        "DevicePickerUserSvc_",
        "PrintWorkflowUserSvc_",
        "NPSMSvc_",
    ];

    public static bool IsValidServiceName(string? serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName) || serviceName.Length > 256)
        {
            return false;
        }

        if (!string.Equals(serviceName, serviceName.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var ch in serviceName)
        {
            if (char.IsControl(ch) || ch is '\\' or '/' or '*' or '?' or ';' or '|' or '&' or '<' or '>' or '"' or '\'' or '`' or '$')
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsDriverServiceType(uint serviceType) => (serviceType & DriverTypeMask) != 0;

    public static bool IsProtectedStartMode(ServiceStartMode mode) =>
        mode is ServiceStartMode.Boot or ServiceStartMode.System;

    public static bool IsProtectedService(
        string? serviceName,
        string? binaryPath,
        bool isMicrosoftSigned = false,
        string? systemRoot = null) =>
        IsProtectedService(serviceName, binaryPath, isMicrosoftSigned, out _, systemRoot);

    public static bool IsProtectedService(
        string? serviceName,
        string? binaryPath,
        bool isMicrosoftSigned,
        out string reason,
        string? systemRoot = null)
    {
        if (!IsValidServiceName(serviceName))
        {
            reason = "Invalid service name.";
            return true;
        }

        var name = serviceName!;
        if (ProtectedServiceNames.Contains(name))
        {
            reason = "Core Windows or security service.";
            return true;
        }

        foreach (var prefix in ProtectedNamePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                reason = "Protected Windows, Microsoft, or security service prefix.";
                return true;
            }
        }

        var resolvedSystemRoot = NormalizeDir(systemRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var exePath = ExtractExecutablePath(binaryPath, resolvedSystemRoot);
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var fileName = Path.GetFileName(exePath);
            if (fileName.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
            {
                reason = "Service is hosted by svchost.exe.";
                return true;
            }

            if (isMicrosoftSigned && IsUnderDirectory(exePath, resolvedSystemRoot))
            {
                reason = "Microsoft-signed binary under SystemRoot.";
                return true;
            }

            // Windows catalog-signed built-ins (e.g. alg.exe, wbengine.exe) may report Unsigned via
            // embedded WinVerifyTrust checks; treat System32 / SysWOW64 binaries as protected OS services.
            if (!string.IsNullOrEmpty(resolvedSystemRoot)
                && (IsUnderDirectory(exePath, Path.Combine(resolvedSystemRoot, "System32"))
                    || IsUnderDirectory(exePath, Path.Combine(resolvedSystemRoot, "SysWOW64"))))
            {
                reason = "Binary resides under Windows System32/SysWOW64.";
                return true;
            }
        }

        reason = "";
        return false;
    }

    /// <summary>
    /// Extracts the normalized executable path from a Win32 SCM <c>lpBinaryPathName</c> string.
    /// Handles quoted paths, unquoted paths with spaces, <c>\??\</c>, <c>\SystemRoot\</c>, and <c>%SystemRoot%</c>.
    /// </summary>
    public static string? ExtractExecutablePath(string? rawBinaryPath, string? systemRoot = null)
    {
        if (string.IsNullOrWhiteSpace(rawBinaryPath))
        {
            return null;
        }

        var trimmed = rawBinaryPath.Trim();
        if (trimmed.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..].TrimStart();
        }

        string exe;
        if (trimmed.StartsWith('"'))
        {
            var close = trimmed.IndexOf('"', 1);
            if (close <= 1)
            {
                return null;
            }

            exe = trimmed[1..close].Trim();
        }
        else
        {
            var exeBoundary = FindUnquotedExeBoundary(trimmed);
            if (exeBoundary >= 0)
            {
                exe = trimmed[..(exeBoundary + 4)].Trim();
            }
            else
            {
                var space = trimmed.IndexOfAny([' ', '\t']);
                exe = space > 0 ? trimmed[..space].Trim() : trimmed;
            }
        }

        if (string.IsNullOrWhiteSpace(exe))
        {
            return null;
        }

        var resolvedRoot = NormalizeDir(systemRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (!string.IsNullOrEmpty(resolvedRoot))
        {
            if (exe.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            {
                exe = Path.Combine(resolvedRoot, exe[@"\SystemRoot\".Length..]);
            }
            else if (exe.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase)
                     || exe.StartsWith(@"SysWOW64\", StringComparison.OrdinalIgnoreCase))
            {
                exe = Path.Combine(resolvedRoot, exe);
            }
            else if (exe.StartsWith(@"%SystemRoot%\", StringComparison.OrdinalIgnoreCase))
            {
                exe = Path.Combine(resolvedRoot, exe[@"%SystemRoot%\".Length..]);
            }
            else if (exe.StartsWith(@"%windir%\", StringComparison.OrdinalIgnoreCase))
            {
                exe = Path.Combine(resolvedRoot, exe[@"%windir%\".Length..]);
            }
        }

        if (exe.Contains('%'))
        {
            exe = Environment.ExpandEnvironmentVariables(exe);
        }

        return exe;
    }

    private static string NormalizeDir(string? path) =>
        string.IsNullOrWhiteSpace(path)
            ? ""
            : path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsUnderDirectory(string candidatePath, string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        var prefix = directoryPath + Path.DirectorySeparatorChar;
        try
        {
            var fullCandidate = Path.GetFullPath(candidatePath);
            var fullDir = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return fullCandidate.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return candidatePath.Replace('/', '\\').StartsWith(prefix.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static int FindUnquotedExeBoundary(string input)
    {
        var idx = 0;
        while (idx < input.Length)
        {
            var found = input.IndexOf(".exe", idx, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return -1;
            }

            var end = found + 4;
            if (end == input.Length || char.IsWhiteSpace(input[end]))
            {
                return found;
            }

            idx = end;
        }

        return -1;
    }
}

/// <summary>
/// Atomic JSON backup store recording each service's original <see cref="ServiceStartMode"/>
/// prior to disabling. Corrupt or missing files recover gracefully to an empty store.
/// </summary>
public sealed class ServiceBackupStore(string filePath)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Lock _lock = new();

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "openPCManager", "service-backups.json");

    public IReadOnlyList<ServiceBackupEntry> LoadAll()
    {
        lock (_lock)
        {
            return LoadMapUnsafe().Values.ToList();
        }
    }

    public ServiceBackupEntry? Get(string serviceName)
    {
        if (!ThirdPartyServicePolicy.IsValidServiceName(serviceName))
        {
            return null;
        }

        lock (_lock)
        {
            var map = LoadMapUnsafe();
            return map.GetValueOrDefault(serviceName);
        }
    }

    /// <summary>
    /// Saves the service's original start mode only if no backup exists for it yet.
    /// Returns <c>true</c> if written, <c>false</c> if already present.
    /// Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> if atomic persistence fails.
    /// </summary>
    public bool SaveOriginalIfAbsent(ServiceBackupEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!IsValidEntry(entry))
        {
            throw new ArgumentException("Invalid service backup entry.", nameof(entry));
        }

        lock (_lock)
        {
            var map = LoadMapStrictUnsafe();
            if (map.ContainsKey(entry.ServiceName))
            {
                return false;
            }

            map[entry.ServiceName] = entry;
            SaveMapAtomicUnsafe(map);
            return true;
        }
    }

    public bool Remove(string serviceName)
    {
        if (!ThirdPartyServicePolicy.IsValidServiceName(serviceName))
        {
            return false;
        }

        lock (_lock)
        {
            var map = LoadMapStrictUnsafe();
            if (!map.Remove(serviceName))
            {
                return false;
            }

            SaveMapAtomicUnsafe(map);
            return true;
        }
    }

    private Dictionary<string, ServiceBackupEntry> LoadMapStrictUnsafe()
    {
        var map = new Dictionary<string, ServiceBackupEntry>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(filePath))
        {
            return map;
        }

        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length == 0)
        {
            throw new InvalidDataException("Service backup file is empty or truncated; refusing to overwrite.");
        }

        var list = JsonSerializer.Deserialize<List<ServiceBackupEntry>>(bytes, Options)
            ?? throw new InvalidDataException("Service backup file deserialized to null; refusing to overwrite.");

        foreach (var entry in list)
        {
            if (IsValidEntry(entry) && !map.ContainsKey(entry.ServiceName))
            {
                map[entry.ServiceName] = entry;
            }
        }

        return map;
    }

    private Dictionary<string, ServiceBackupEntry> LoadMapUnsafe()
    {
        var map = new Dictionary<string, ServiceBackupEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(filePath))
            {
                return map;
            }

            var bytes = File.ReadAllBytes(filePath);
            if (bytes.Length == 0)
            {
                return map;
            }

            var list = JsonSerializer.Deserialize<List<ServiceBackupEntry>>(bytes, Options);
            if (list is null)
            {
                return map;
            }

            foreach (var entry in list)
            {
                if (IsValidEntry(entry) && !map.ContainsKey(entry.ServiceName))
                {
                    map[entry.ServiceName] = entry;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Dictionary<string, ServiceBackupEntry>(StringComparer.OrdinalIgnoreCase);
        }

        return map;
    }

    private void SaveMapAtomicUnsafe(Dictionary<string, ServiceBackupEntry> map)
    {
        var fullPath = Path.GetFullPath(filePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var moved = false;
        try
        {
            var payload = map.Values
                .OrderBy(e => e.ServiceName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var json = JsonSerializer.SerializeToUtf8Bytes(payload, Options);

            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(json);
                stream.Flush(flushToDisk: true);
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, fullPath, overwrite: true);
                    moved = true;
                    return;
                }
                catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }
        finally
        {
            if (!moved)
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private static bool IsValidEntry(ServiceBackupEntry? entry) =>
        entry is not null
        && ThirdPartyServicePolicy.IsValidServiceName(entry.ServiceName)
        && entry.OriginalStartMode is ServiceStartMode.Auto or ServiceStartMode.Manual or ServiceStartMode.Disabled;
}

/// <summary>
/// Manages non-Microsoft third-party Windows services.
/// Strictly disable-only and restore-from-backup; service deletion is intentionally excluded.
/// </summary>
public interface IThirdPartyServiceManager
{
    IReadOnlyList<ThirdPartyServiceInfo> ListThirdPartyServices(
        bool checkSignatures = true,
        CancellationToken cancel = default);

    ServiceActionResult DisableService(string serviceName, CancellationToken cancel = default);

    ServiceActionResult RestoreService(string serviceName, CancellationToken cancel = default);
}
