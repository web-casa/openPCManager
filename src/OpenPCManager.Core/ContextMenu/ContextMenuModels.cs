using System.Security.Cryptography;
using System.Text;
using OpenPCManager.Core.Leftovers;

namespace OpenPCManager.Core.ContextMenu;

public enum ContextMenuLocation { File, Folder, FolderBackground, DesktopBackground, Drive }

public enum ContextMenuScope { CurrentUser, Machine }

public enum ContextMenuActionStatus
{
    Disabled,
    Enabled,
    AlreadyInState,
    Protected,
    NotFound,
    RequiresInstalledBuild,
    BackupFailed,
    VerifyFailed,
    AccessDenied,
    Failed,
}

public sealed record ContextMenuEntry(
    string Id,
    string Name,
    string VerbName,
    ContextMenuLocation Location,
    ContextMenuScope Scope,
    string RegistrySubKey,
    string Command,
    bool IsDisabled,
    bool IsProtected,
    bool HasBackup);

public sealed record ContextMenuBackupRecord(
    string Id,
    string Name,
    ContextMenuScope Scope,
    string RegistrySubKey,
    bool PriorHadLegacyDisable,
    string? PriorValueKind,
    string? PriorValueBase64,
    DateTimeOffset RecordedAt);

public sealed record ContextMenuChangeRequest(
    string Id,
    ContextMenuScope Scope,
    string RegistrySubKey,
    bool Disable);

public sealed record ContextMenuChangeResult(
    string Id,
    string Name,
    ContextMenuActionStatus Status,
    string? Detail = null);

public static class ContextMenuPolicy
{
    public static readonly (ContextMenuLocation Location, string Prefix)[] AllowedLocations =
    [
        (ContextMenuLocation.File, @"Software\Classes\*\shell\"),
        (ContextMenuLocation.Folder, @"Software\Classes\Directory\shell\"),
        (ContextMenuLocation.FolderBackground, @"Software\Classes\Directory\Background\shell\"),
        (ContextMenuLocation.DesktopBackground, @"Software\Classes\DesktopBackground\Shell\"),
        (ContextMenuLocation.Drive, @"Software\Classes\Drive\shell\"),
    ];

    private static readonly HashSet<string> ProtectedVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "opennewprocess", "opennewwindow", "explore", "find", "print", "printto",
        "properties", "runas", "runasuser", "pintohome", "pintostartscreen", "cmd",
        "powershell", "updateencryptionsettings", "updateencryptionsettingswork",
        "windows.share", "windows.defender", "display", "personalize", "copyaspath",
        "edit", "new", "manage",
    };

    public static string MakeId(ContextMenuScope scope, string subKey)
    {
        var key = $"{scope}|{subKey.Trim().ToLowerInvariant()}";
        return "cm-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
    }

    public static bool IsValidId(string? id) =>
        id is { Length: 19 }
        && id.StartsWith("cm-", StringComparison.Ordinal)
        && id.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") < 0;

    public static bool IsSafeSubKey(string? subKey)
    {
        if (string.IsNullOrWhiteSpace(subKey) || subKey.Contains("..") || subKey.Contains('/'))
        {
            return false;
        }

        foreach (var (_, prefix) in AllowedLocations)
        {
            if (subKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var leaf = subKey[prefix.Length..];
                return leaf.Length > 0 && !leaf.Contains('\\') && !leaf.Any(char.IsControl);
            }
        }

        return false;
    }

    public static bool TryGetLocation(string subKey, out ContextMenuLocation location)
    {
        foreach (var (loc, prefix) in AllowedLocations)
        {
            if (subKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                location = loc;
                return true;
            }
        }

        location = default;
        return false;
    }

    public static bool IsProtected(string verbName, string displayName, string command)
    {
        if (string.IsNullOrWhiteSpace(verbName) || ProtectedVerbs.Contains(verbName.Trim()))
        {
            return true;
        }

        return LeftoverPolicy.IsProtectedTargetOrName(displayName, command, verbName);
    }
}

public interface IContextMenuReader
{
    IReadOnlyList<ContextMenuEntry> ListAll(Func<string, bool> hasUserBackup, Func<string, bool> hasMachineBackup);
}

public interface IUserContextMenuWriter
{
    bool TryReadEntry(
        string subKey,
        out string verbName,
        out string displayName,
        out string command,
        out bool hasLegacyDisable,
        out string? kind,
        out string? base64);

    void WriteLegacyDisable(string subKey, bool setEmpty, string? restoreKind = null, string? restoreBase64 = null);
}
