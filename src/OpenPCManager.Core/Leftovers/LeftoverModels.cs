using System.Security.Cryptography;
using System.Text;

namespace OpenPCManager.Core.Leftovers;

public enum LeftoverKind
{
    ContextMenuCurrentUser,
    StartupRunCurrentUser,
    ContextMenuMachine,
    StartupRunMachine,
    ScheduledTaskMachine,
    BrokenService,
}

public enum LeftoverScope { CurrentUser, Machine }

public enum LeftoverActionStatus
{
    Removed,
    Disabled,
    Restored,
    AlreadyHandled,
    Protected,
    RequiresElevation,
    TargetExistsNow,
    NotFound,
    BackupFailed,
    AccessDenied,
    VerifyFailed,
    Failed,
}

public enum TargetCheckOutcome { ConfirmedMissing, Exists, Indeterminate }

public sealed record LeftoverItem(
    string Id,
    string Name,
    LeftoverKind Kind,
    LeftoverScope Scope,
    bool RequiresElevation,
    string Location,
    string MissingTarget,
    string EvidenceDetail,
    string RegistryRoot,
    string RegistrySubKey,
    string? ValueName = null,
    string? TaskPath = null,
    string? ServiceName = null);

public sealed record RegistryValueSnapshot(string Name, string Kind, string DataBase64);

public sealed record RegistryKeySnapshot(
    string RelativePath,
    IReadOnlyList<RegistryValueSnapshot> Values,
    IReadOnlyList<RegistryKeySnapshot> SubKeys);

public sealed record LeftoverBackupRecord(
    string Id,
    string Name,
    LeftoverKind Kind,
    LeftoverScope Scope,
    string Location,
    string MissingTarget,
    string RegistryRoot,
    string RegistrySubKey,
    string? ValueName,
    RegistryKeySnapshot? KeySnapshot,
    RegistryValueSnapshot? ValueSnapshot,
    string? TaskPath,
    bool? PriorTaskEnabled,
    string? ServiceName,
    int? PriorServiceStart,
    int? PriorServiceDelayedAutoStart,
    DateTimeOffset BackedUpAt,
    DateTimeOffset ExpiresAt);

public sealed record LeftoverChangeItemResult(string Id, string Name, LeftoverActionStatus Status);

public sealed record LeftoverChangeSummary(
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    int SucceededCount,
    int SkippedCount,
    int FailedCount,
    IReadOnlyList<LeftoverChangeItemResult> Results);

public interface ILeftoverReader
{
    IReadOnlyList<LeftoverItem> ListAll();
}

/// <summary>
/// Reads, snapshots, removes and restores strictly current-user leftover registry entries.
/// Machine-wide items and services are never modified through this interface.
/// </summary>
public interface IUserLeftoverWriter
{
    TargetCheckOutcome VerifyTargetStillMissing(LeftoverItem item);
    bool TrySnapshotKey(string subKey, out RegistryKeySnapshot? snapshot);
    bool TrySnapshotRunValue(string subKey, string valueName, out RegistryValueSnapshot? snapshot);
    bool KeyExists(string subKey);
    bool RunValueExists(string subKey, string valueName);
    void DeleteKeyTree(string subKey);
    void DeleteRunValue(string subKey, string valueName);
    void RestoreKey(string subKey, RegistryKeySnapshot snapshot);
    void RestoreRunValue(string subKey, RegistryValueSnapshot snapshot);
}

public static class LeftoverPolicy
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private static readonly string[] ExecutableExtensions =
    [
        ".exe", ".dll", ".bat", ".cmd", ".com", ".msc", ".scr",
    ];

    private static readonly string[] ProtectedPathFragments =
    [
        @"\windows\",
        @"\system32\",
        @"\syswow64\",
        @"\winsxs\",
        @"\systemapps\",
        @"\program files\windows defender\",
        @"\program files\windowsapps\",
        @"\program files (x86)\windows defender\",
    ];

    private static readonly string[] ProtectedTokens =
    [
        "windows", "microsoft", "defender", "windefend", "securityhealth", "msmpeng",
        "intel", "nvidia", "amd", "realtek", "qualcomm",
        "parallels", "vmware", "qemu", "virtio", "openpcmanager",
    ];

    private static readonly HashSet<string> ProtectedCoreServiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "windefend", "wdnissvc", "wdfilter", "wdboot", "securityhealthservice", "sense",
        "mpssvc", "bfe", "wscsvc", "rpcss", "rpceptmapper", "dcomlaunch", "lsm", "samss",
        "eventlog", "winmgmt", "trustedinstaller", "wuauserv", "usosvc", "bits", "cryptsvc",
        "plugplay", "power", "schedule", "dhcp", "dnscache", "nsi", "netprofm", "nlasvc",
        "lanmanworkstation", "lanmanserver", "lmhosts", "netlogon", "gpsvc", "profsvc",
        "sppsvc", "themes", "audiosrv", "audioendpointbuilder", "termservice", "umrdpservice",
        "sessionenv", "appinfo", "seclogon", "wininit", "csrss", "smss", "services",
        "w32time", "vss", "swprv", "wbengine", "defragsvc", "wsearch", "spooler", "iphlpsvc",
        "ikeext", "policyagent", "keyiso", "vaultsvc", "ngcsvc", "ngcctnrsvc", "clipsvc",
        "staterepository", "appxsvc", "coremessagingregistrar", "systemeventsbroker",
        "timebrokersvc", "brokerinfrastructure", "userprofile", "wlidsvc", "cbdhsvc",
        "dispbrokerdesktopsvc", "fontcache", "uxsms", "hidserv", "sysmain",
    };

    private static readonly string[] ProtectedHostBinaries =
    [
        "svchost.exe", "rundll32.exe", "regsvr32.exe", "cmd.exe",
        "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe",
        "mshta.exe", "msiexec.exe", "explorer.exe", "conhost.exe",
        "dllhost.exe", "taskhostw.exe", "sihost.exe", "ctfmon.exe", "spoolsv.exe",
    ];

    private static readonly string[] SafeUserContextMenuPrefixes =
    [
        @"Software\Classes\*\shell\",
        @"Software\Classes\Directory\shell\",
        @"Software\Classes\Directory\Background\shell\",
    ];

    private static readonly string[] SafeUserRunSubKeys =
    [
        @"Software\Microsoft\Windows\CurrentVersion\Run",
        @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
    ];

    private static readonly string[] SafeMachineRunSubKeys =
    [
        @"Software\Microsoft\Windows\CurrentVersion\Run",
        @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
    ];

    private static readonly char[] InvalidServiceNameChars =
    [
        '\\', '/', '*', '?', ':', ';', '"', '<', '>', '|',
    ];

    public static string MakeId(LeftoverKind kind, string location, string targetOrName)
    {
        var key = $"{kind}\n{location.ToLowerInvariant()}\n{targetOrName.ToLowerInvariant()}";
        return "lo-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
    }

    public static bool IsValidLeftoverId(string? id) =>
        id is { Length: 19 }
        && id.StartsWith("lo-", StringComparison.Ordinal)
        && id.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") < 0;

    /// <summary>Only確定 current-user leftovers that do not require elevation are selected by default.</summary>
    public static bool IsDefaultSelected(LeftoverItem item) =>
        item.Scope == LeftoverScope.CurrentUser && !item.RequiresElevation;

    public static bool IsProtectedTargetOrName(string name, string commandOrPath, string? serviceOrTaskName = null)
    {
        var pathLower = commandOrPath.ToLowerInvariant();
        if (ProtectedPathFragments.Any(f => pathLower.Contains(f, StringComparison.Ordinal)))
        {
            return true;
        }

        var fileName = ExtractFileNameSafe(commandOrPath);
        if (fileName is not null && ProtectedHostBinaries.Any(b => fileName.Equals(b, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (serviceOrTaskName is not null && ProtectedCoreServiceNames.Contains(serviceOrTaskName.Trim()))
        {
            return true;
        }

        var combined = $"{name} {commandOrPath} {serviceOrTaskName}".ToLowerInvariant();
        return ProtectedTokens.Any(token => combined.Contains(token, StringComparison.Ordinal));
    }

    public static bool TryExtractExecutableTarget(
        string? rawCommand, Func<string, string?> expandEnv, out string? targetPath)
    {
        ArgumentNullException.ThrowIfNull(expandEnv);
        targetPath = null;

        if (string.IsNullOrWhiteSpace(rawCommand))
        {
            return false;
        }

        var trimmed = rawCommand.Trim();
        if (trimmed.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }

        if (trimmed.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        string candidate;
        if (trimmed.StartsWith('"'))
        {
            var close = trimmed.IndexOf('"', 1);
            if (close <= 1)
            {
                return false;
            }

            candidate = trimmed[1..close].Trim();
        }
        else
        {
            var extIdx = FindFirstExecutableExtension(trimmed);
            if (extIdx >= 0)
            {
                candidate = trimmed[..extIdx].Trim();
            }
            else
            {
                // Some commands omit the executable extension if there are no arguments or arguments start with '/' or '-'.
                var switchIdx = trimmed.IndexOfAny([' ', '\t']);
                candidate = switchIdx > 0 ? trimmed[..switchIdx] : trimmed;
                if (candidate.Length >= 3 && candidate[1] == ':' && candidate[2] == '\\' && !Path.HasExtension(candidate))
                {
                    candidate += ".exe";
                }
            }
        }

        var expanded = expandEnv(candidate);
        if (string.IsNullOrWhiteSpace(expanded) || expanded.Contains('%'))
        {
            return false;
        }

        if (expanded.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(expanded))
        {
            return false;
        }

        if (expanded.Length < 4 || expanded[1] != ':' || expanded[2] != '\\')
        {
            return false;
        }

        var ext = Path.GetExtension(expanded);
        if (!ExecutableExtensions.Any(e => ext.Equals(e, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (IsProtectedTargetOrName("", expanded))
        {
            return false;
        }

        targetPath = expanded;
        return true;
    }

    public static TargetCheckOutcome EvaluateMissingTarget(
        string targetPath,
        Func<string, bool> isFixedDriveReady,
        Func<string, bool> hasReparsePointOnAncestors,
        Func<string, TargetCheckOutcome> probeFileExistence,
        IReadOnlySet<string>? runningProcessPaths = null)
    {
        ArgumentNullException.ThrowIfNull(isFixedDriveReady);
        ArgumentNullException.ThrowIfNull(hasReparsePointOnAncestors);
        ArgumentNullException.ThrowIfNull(probeFileExistence);

        if (string.IsNullOrWhiteSpace(targetPath) || !Path.IsPathFullyQualified(targetPath))
        {
            return TargetCheckOutcome.Indeterminate;
        }

        if (runningProcessPaths is not null && runningProcessPaths.Contains(targetPath))
        {
            return TargetCheckOutcome.Exists;
        }

        if (!isFixedDriveReady(targetPath))
        {
            return TargetCheckOutcome.Indeterminate;
        }

        if (hasReparsePointOnAncestors(targetPath))
        {
            return TargetCheckOutcome.Indeterminate;
        }

        return probeFileExistence(targetPath);
    }

    public static bool IsSafeUserContextMenuSubKey(string? subKey) =>
        IsSafeContextMenuSubKey(subKey);

    public static bool IsSafeMachineContextMenuSubKey(string? subKey) =>
        IsSafeContextMenuSubKey(subKey);

    private static bool IsSafeContextMenuSubKey(string? subKey)
    {
        if (string.IsNullOrWhiteSpace(subKey) || subKey.Contains("..") || subKey.Contains('/'))
        {
            return false;
        }

        foreach (var prefix in SafeUserContextMenuPrefixes)
        {
            if (subKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var leaf = subKey[prefix.Length..];
                return leaf.Length > 0 && !leaf.Contains('\\') && !leaf.Any(char.IsControl);
            }
        }

        return false;
    }

    public static bool IsSafeUserRunSubKey(string? subKey) =>
        subKey is not null && SafeUserRunSubKeys.Any(k => subKey.Equals(k, StringComparison.OrdinalIgnoreCase));

    public static bool IsSafeMachineRunSubKey(string? subKey) =>
        subKey is not null && SafeMachineRunSubKeys.Any(k => subKey.Equals(k, StringComparison.OrdinalIgnoreCase));

    public static bool IsSafeServiceName(string? serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName) || serviceName.Length > 256)
        {
            return false;
        }

        if (serviceName is "." or ".." || serviceName.Contains(".."))
        {
            return false;
        }

        if (!string.Equals(serviceName, serviceName.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        return serviceName.IndexOfAny(InvalidServiceNameChars) < 0 && !serviceName.Any(char.IsControl);
    }

    private static int FindFirstExecutableExtension(string input)
    {
        var best = -1;
        foreach (var ext in ExecutableExtensions)
        {
            var idx = 0;
            while (idx < input.Length)
            {
                var pos = input.IndexOf(ext, idx, StringComparison.OrdinalIgnoreCase);
                if (pos < 0)
                {
                    break;
                }

                var end = pos + ext.Length;
                if (end == input.Length || char.IsWhiteSpace(input[end]) || input[end] is ',' or '"')
                {
                    if (best < 0 || end < best)
                    {
                        best = end;
                    }

                    break;
                }

                idx = end;
            }
        }

        return best;
    }

    private static string? ExtractFileNameSafe(string commandOrPath)
    {
        try
        {
            var s = commandOrPath.Trim();
            if (s.StartsWith('"'))
            {
                var close = s.IndexOf('"', 1);
                if (close > 1)
                {
                    s = s[1..close];
                }
            }
            else
            {
                var commaOrSpace = s.IndexOfAny([' ', '\t', ',']);
                if (commaOrSpace > 0)
                {
                    s = s[..commaOrSpace];
                }
            }

            return Path.GetFileName(s);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
