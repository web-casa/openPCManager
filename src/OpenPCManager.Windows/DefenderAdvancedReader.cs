using System.Management;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using OpenPCManager.Core.Security;

namespace OpenPCManager.Windows;

/// <summary>
/// Read-only reader for advanced Microsoft Defender preferences (exclusions, ASR rules, CFA)
/// and extended Windows security baselines (Device Guard / VBS / HVCI, Credential Guard,
/// BitLocker volumes, SmartScreen, and LSA Protection). Never throws on restricted environments.
/// </summary>
public sealed class DefenderAdvancedReader : IDefenderAdvancedReader
{
    private const string DefenderNamespace = @"\\.\root\Microsoft\Windows\Defender";
    private const string DeviceGuardNamespace = @"\\.\root\Microsoft\Windows\DeviceGuard";
    private const string BitLockerNamespace = @"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption";

    private const string SmartScreenPolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\System";
    private const string SmartScreenExplorerKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer";
    private const string LsaKey = @"SYSTEM\CurrentControlSet\Control\Lsa";

    private readonly TimeProvider _clock;

    public DefenderAdvancedReader(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    public Task<DefenderExclusionAudit> ReadExclusionsAsync(CancellationToken cancel = default) =>
        Task.Run(() =>
        {
            cancel.ThrowIfCancellationRequested();
            var now = _clock.GetUtcNow();
            var query = QueryFirst(DefenderNamespace, "SELECT ExclusionPath, ExclusionExtension, ExclusionProcess, ExclusionIpAddress FROM MSFT_MpPreference");
            if (!query.Success)
            {
                return DefenderExclusionPolicy.Audit(
                    paths: null,
                    extensions: null,
                    processes: null,
                    ipAddresses: null,
                    isAvailable: false,
                    accessDenied: query.AccessDenied,
                    unavailableReason: query.ErrorMessage,
                    readAtUtc: now);
            }

            var row = query.Row;
            return ParseExclusions(row, now);
        }, cancel);

    public Task<IReadOnlyList<AsrRuleStatus>> ReadAsrRulesAsync(CancellationToken cancel = default) =>
        Task.Run(() => ReadAsrCore(cancel).Rules, cancel);

    public Task<CfaStatus> ReadCfaStatusAsync(CancellationToken cancel = default) =>
        Task.Run(() =>
        {
            cancel.ThrowIfCancellationRequested();
            var now = _clock.GetUtcNow();
            var query = QueryFirst(
                DefenderNamespace,
                "SELECT EnableControlledFolderAccess, ControlledFolderAccessProtectedFolders, ControlledFolderAccessAllowedApplications FROM MSFT_MpPreference");
            if (!query.Success)
            {
                return new CfaStatus(
                    IsAvailable: false,
                    AccessDenied: query.AccessDenied,
                    Mode: CfaMode.Unknown,
                    ProtectedFolders: [],
                    AllowedApplications: [],
                    ReadAtUtc: now,
                    UnavailableReason: query.ErrorMessage);
            }

            return ParseCfaStatus(query.Row, now);
        }, cancel);

    public Task<ExtendedSecurityBaseline> ReadExtendedBaselineAsync(CancellationToken cancel = default) =>
        Task.Run(() =>
        {
            cancel.ThrowIfCancellationRequested();
            var now = _clock.GetUtcNow();
            var deviceGuard = ReadDeviceGuard();
            cancel.ThrowIfCancellationRequested();
            var bitLocker = ReadBitLocker();
            cancel.ThrowIfCancellationRequested();
            var smartScreen = ReadSmartScreen();
            var lsa = ReadLsaProtection();
            return new ExtendedSecurityBaseline(deviceGuard, bitLocker, smartScreen, lsa, now);
        }, cancel);

    public Task<DefenderAdvancedSnapshot> ReadAllAsync(CancellationToken cancel = default) =>
        Task.Run(() =>
        {
            cancel.ThrowIfCancellationRequested();
            var now = _clock.GetUtcNow();
            var prefQuery = QueryFirst(DefenderNamespace, "SELECT * FROM MSFT_MpPreference");

            DefenderExclusionAudit exclusions;
            IReadOnlyList<AsrRuleStatus> asrRules;
            bool asrAvailable;
            bool asrAccessDenied;
            string? asrUnavailableReason;
            CfaStatus cfa;

            if (!prefQuery.Success)
            {
                exclusions = DefenderExclusionPolicy.Audit(
                    paths: null,
                    extensions: null,
                    processes: null,
                    ipAddresses: null,
                    isAvailable: false,
                    accessDenied: prefQuery.AccessDenied,
                    unavailableReason: prefQuery.ErrorMessage,
                    readAtUtc: now);
                asrRules = AsrCatalog.All.Select(r => new AsrRuleStatus(r, AsrRuleMode.Unknown, false)).ToList();
                asrAvailable = false;
                asrAccessDenied = prefQuery.AccessDenied;
                asrUnavailableReason = prefQuery.ErrorMessage;
                cfa = new CfaStatus(
                    IsAvailable: false,
                    AccessDenied: prefQuery.AccessDenied,
                    Mode: CfaMode.Unknown,
                    ProtectedFolders: [],
                    AllowedApplications: [],
                    ReadAtUtc: now,
                    UnavailableReason: prefQuery.ErrorMessage);
            }
            else
            {
                exclusions = ParseExclusions(prefQuery.Row, now);
                asrRules = ParseAsrRules(prefQuery.Row);
                asrAvailable = true;
                asrAccessDenied = false;
                asrUnavailableReason = null;
                cfa = ParseCfaStatus(prefQuery.Row, now);
            }

            cancel.ThrowIfCancellationRequested();
            var baseline = new ExtendedSecurityBaseline(
                ReadDeviceGuard(),
                ReadBitLocker(),
                ReadSmartScreen(),
                ReadLsaProtection(),
                now);

            return new DefenderAdvancedSnapshot(
                exclusions,
                asrRules,
                asrAvailable,
                asrAccessDenied,
                cfa,
                baseline,
                now,
                asrUnavailableReason);
        }, cancel);

    internal static DefenderExclusionAudit ParseExclusions(
        IReadOnlyDictionary<string, object?>? row,
        DateTimeOffset readAtUtc,
        string? userProfile = null)
    {
        if (row is null)
        {
            return DefenderExclusionPolicy.Audit(
                null, null, null, null,
                isAvailable: false,
                accessDenied: false,
                unavailableReason: "MSFT_MpPreference returned no instance.",
                readAtUtc: readAtUtc,
                userProfile: userProfile);
        }

        return DefenderExclusionPolicy.Audit(
            paths: GetStringArray(row, "ExclusionPath"),
            extensions: GetStringArray(row, "ExclusionExtension"),
            processes: GetStringArray(row, "ExclusionProcess"),
            ipAddresses: GetStringArray(row, "ExclusionIpAddress"),
            isAvailable: true,
            accessDenied: false,
            unavailableReason: null,
            readAtUtc: readAtUtc,
            userProfile: userProfile);
    }

    internal static IReadOnlyList<AsrRuleStatus> ParseAsrRules(IReadOnlyDictionary<string, object?>? row)
    {
        var configured = new Dictionary<string, AsrRuleMode>(StringComparer.OrdinalIgnoreCase);
        if (row is not null)
        {
            var ids = GetStringArray(row, "AttackSurfaceReductionRules_Ids");
            var actions = GetIntArray(row, "AttackSurfaceReductionRules_Actions");
            var pairCount = Math.Min(ids.Count, actions.Count);
            for (var i = 0; i < pairCount; i++)
            {
                if (AsrCatalog.TryNormalizeGuid(ids[i], out var normalized))
                {
                    configured[normalized] = AsrCatalog.ParseMode(actions[i]);
                }
            }
        }

        return AsrCatalog.All
            .Select(rule => configured.TryGetValue(rule.Guid, out var mode)
                ? new AsrRuleStatus(rule, mode, IsConfigured: true)
                : new AsrRuleStatus(rule, AsrRuleMode.Disabled, IsConfigured: false))
            .ToList();
    }

    internal static CfaStatus ParseCfaStatus(IReadOnlyDictionary<string, object?>? row, DateTimeOffset readAtUtc)
    {
        if (row is null)
        {
            return new CfaStatus(
                IsAvailable: false,
                AccessDenied: false,
                Mode: CfaMode.Unknown,
                ProtectedFolders: [],
                AllowedApplications: [],
                ReadAtUtc: readAtUtc,
                UnavailableReason: "MSFT_MpPreference returned no instance.");
        }

        var mode = CfaPolicy.ParseMode(GetInt(row, "EnableControlledFolderAccess"));
        var folders = GetStringArray(row, "ControlledFolderAccessProtectedFolders");
        var apps = GetStringArray(row, "ControlledFolderAccessAllowedApplications");
        return CfaPolicy.BuildStatus(
            mode,
            folders,
            apps,
            isAvailable: true,
            accessDenied: false,
            unavailableReason: null,
            readAtUtc: readAtUtc);
    }

    internal static DeviceGuardStatus ParseDeviceGuard(IReadOnlyDictionary<string, object?>? row)
    {
        if (row is null)
        {
            return new DeviceGuardStatus(
                IsAvailable: false,
                AccessDenied: false,
                VbsStatus: VbsStatus.Unknown,
                HvciConfigured: null,
                HvciRunning: null,
                CredentialGuardConfigured: null,
                CredentialGuardRunning: null,
                SecurityServicesConfigured: [],
                SecurityServicesRunning: [],
                UnavailableReason: "Win32_DeviceGuard returned no instance.");
        }

        var vbsRaw = GetInt(row, "VirtualizationBasedSecurityStatus");
        var vbs = vbsRaw switch
        {
            0 => VbsStatus.NotEnabled,
            1 => VbsStatus.EnabledNotRunning,
            2 => VbsStatus.Running,
            _ => VbsStatus.Unknown,
        };

        var configured = GetIntArray(row, "SecurityServicesConfigured");
        var running = GetIntArray(row, "SecurityServicesRunning");
        // Official Win32_DeviceGuard IDs: 1 = Credential Guard, 2 = HVCI (Memory Integrity).
        return new DeviceGuardStatus(
            IsAvailable: true,
            AccessDenied: false,
            VbsStatus: vbs,
            HvciConfigured: configured.Contains(2),
            HvciRunning: running.Contains(2),
            CredentialGuardConfigured: configured.Contains(1),
            CredentialGuardRunning: running.Contains(1),
            SecurityServicesConfigured: configured,
            SecurityServicesRunning: running);
    }

    internal static BitLockerBaseline ParseBitLocker(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        var volumes = new List<BitLockerVolumeStatus>(rows.Count);
        foreach (var row in rows)
        {
            var letter = GetString(row, "DriveLetter") ?? string.Empty;
            var prot = GetInt(row, "ProtectionStatus") switch
            {
                0 => BitLockerProtectionState.Off,
                1 => BitLockerProtectionState.On,
                _ => BitLockerProtectionState.Unknown,
            };
            var conv = GetInt(row, "ConversionStatus") switch
            {
                0 => BitLockerConversionState.FullyDecrypted,
                1 => BitLockerConversionState.FullyEncrypted,
                2 => BitLockerConversionState.EncryptionInProgress,
                3 => BitLockerConversionState.DecryptionInProgress,
                4 => BitLockerConversionState.EncryptionPaused,
                5 => BitLockerConversionState.DecryptionPaused,
                _ => BitLockerConversionState.Unknown,
            };
            var method = GetInt(row, "EncryptionMethod");
            var persistentId = GetString(row, "PersistentVolumeID");
            volumes.Add(new BitLockerVolumeStatus(letter, prot, conv, method, persistentId));
        }

        return new BitLockerBaseline(
            IsAvailable: true,
            AccessDenied: false,
            Volumes: volumes.OrderBy(v => v.DriveLetter, StringComparer.OrdinalIgnoreCase).ToList());
    }

    private (IReadOnlyList<AsrRuleStatus> Rules, bool Available, bool AccessDenied, string? Error) ReadAsrCore(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var query = QueryFirst(
            DefenderNamespace,
            "SELECT AttackSurfaceReductionRules_Ids, AttackSurfaceReductionRules_Actions FROM MSFT_MpPreference");
        if (!query.Success)
        {
            return (
                AsrCatalog.All.Select(r => new AsrRuleStatus(r, AsrRuleMode.Unknown, false)).ToList(),
                false,
                query.AccessDenied,
                query.ErrorMessage);
        }

        return (ParseAsrRules(query.Row), true, false, null);
    }

    private static DeviceGuardStatus ReadDeviceGuard()
    {
        var query = QueryFirst(
            DeviceGuardNamespace,
            "SELECT VirtualizationBasedSecurityStatus, SecurityServicesConfigured, SecurityServicesRunning FROM Win32_DeviceGuard");
        if (!query.Success)
        {
            return new DeviceGuardStatus(
                IsAvailable: false,
                AccessDenied: query.AccessDenied,
                VbsStatus: VbsStatus.Unknown,
                HvciConfigured: null,
                HvciRunning: null,
                CredentialGuardConfigured: null,
                CredentialGuardRunning: null,
                SecurityServicesConfigured: [],
                SecurityServicesRunning: [],
                UnavailableReason: query.ErrorMessage);
        }

        return ParseDeviceGuard(query.Row);
    }

    private static BitLockerBaseline ReadBitLocker()
    {
        var query = QueryAll(
            BitLockerNamespace,
            "SELECT DriveLetter, ProtectionStatus, ConversionStatus, EncryptionMethod, PersistentVolumeID FROM Win32_EncryptableVolume");
        if (!query.Success)
        {
            return new BitLockerBaseline(
                IsAvailable: false,
                AccessDenied: query.AccessDenied,
                Volumes: [],
                UnavailableReason: query.ErrorMessage);
        }

        return ParseBitLocker(query.Rows);
    }

    private static SmartScreenBaseline ReadSmartScreen()
    {
        try
        {
            int? policyDword = null;
            using (var policyKey = Registry.LocalMachine.OpenSubKey(SmartScreenPolicyKey, writable: false))
            {
                if (policyKey?.GetValue("EnableSmartScreen") is int p)
                {
                    policyDword = p;
                }
            }

            string? explorerMode = null;
            using (var explorerKey = Registry.LocalMachine.OpenSubKey(SmartScreenExplorerKey, writable: false))
            {
                explorerMode = explorerKey?.GetValue("SmartScreenEnabled") as string;
            }

            bool? policyEnabled = policyDword is int pv ? pv != 0 : null;
            bool? isEnabled = policyEnabled
                ?? (explorerMode is not null
                    ? !string.Equals(explorerMode, "Off", StringComparison.OrdinalIgnoreCase)
                    : true);

            return new SmartScreenBaseline(
                IsAvailable: true,
                PolicyEnabled: policyEnabled,
                ExplorerMode: explorerMode,
                IsEnabled: isEnabled);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return new SmartScreenBaseline(false, null, null, null, ex.Message);
        }
    }

    private static LsaProtectionBaseline ReadLsaProtection()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(LsaKey, writable: false);
            var raw = key?.GetValue("RunAsPPL") is int v ? v : (int?)null;
            var isEnabled = raw is 1 or 2;
            var isUefiLocked = raw == 1;
            return new LsaProtectionBaseline(
                IsAvailable: true,
                RunAsPplRawValue: raw,
                IsEnabled: isEnabled,
                IsUefiLocked: isUefiLocked);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return new LsaProtectionBaseline(false, null, null, null, ex.Message);
        }
    }

    private readonly record struct WmiQueryResult(
        bool Success,
        bool AccessDenied,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
        string? ErrorMessage)
    {
        public IReadOnlyDictionary<string, object?>? Row => Rows.Count > 0 ? Rows[0] : null;
    }

    private static WmiQueryResult QueryFirst(string scopePath, string wql) => QueryAll(scopePath, wql);

    private static WmiQueryResult QueryAll(string scopePath, string wql)
    {
        try
        {
            var options = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(10) };
            var scope = new ManagementScope(scopePath);
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql), options);
            using var results = searcher.Get();
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            foreach (var obj in results)
            {
                using (obj)
                {
                    var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var prop in obj.Properties)
                    {
                        map[prop.Name] = prop.Value;
                    }

                    rows.Add(map);
                }
            }

            return new WmiQueryResult(true, false, rows, null);
        }
        catch (ManagementException ex)
        {
            var accessDenied = ex.ErrorCode == ManagementStatus.AccessDenied;
            return new WmiQueryResult(false, accessDenied, [], ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new WmiQueryResult(false, true, [], ex.Message);
        }
        catch (SecurityException ex)
        {
            return new WmiQueryResult(false, true, [], ex.Message);
        }
        catch (COMException ex)
        {
            var accessDenied = ex.HResult == unchecked((int)0x80070005);
            return new WmiQueryResult(false, accessDenied, [], ex.Message);
        }
        catch (IOException ex)
        {
            return new WmiQueryResult(false, false, [], ex.Message);
        }
    }

    private static string? GetString(IReadOnlyDictionary<string, object?> row, string key) =>
        row.TryGetValue(key, out var val) ? val as string : null;

    private static int? GetInt(IReadOnlyDictionary<string, object?> row, string key)
    {
        if (!row.TryGetValue(key, out var val) || val is null)
        {
            return null;
        }

        try
        {
            return Convert.ToInt32(val, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string> GetStringArray(IReadOnlyDictionary<string, object?> row, string key)
    {
        if (!row.TryGetValue(key, out var val) || val is null)
        {
            return [];
        }

        if (val is string[] arr)
        {
            return arr.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        }

        if (val is IEnumerable<object?> enumerable)
        {
            return enumerable.Select(o => o?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).Cast<string>().ToList();
        }

        return [];
    }

    private static IReadOnlyList<int> GetIntArray(IReadOnlyDictionary<string, object?> row, string key)
    {
        if (!row.TryGetValue(key, out var val) || val is null)
        {
            return [];
        }

        if (val is Array arr)
        {
            var list = new List<int>(arr.Length);
            foreach (var item in arr)
            {
                if (item is null)
                {
                    continue;
                }

                try
                {
                    list.Add(Convert.ToInt32(item, System.Globalization.CultureInfo.InvariantCulture));
                }
                catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
                {
                }
            }

            return list;
        }

        return [];
    }
}
