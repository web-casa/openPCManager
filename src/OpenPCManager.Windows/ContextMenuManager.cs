using Microsoft.Win32;
using OpenPCManager.Core.ContextMenu;

namespace OpenPCManager.Windows;

/// <summary>
/// Enumerates shell context-menu verbs across 5 Explorer locations (HKCU and HKLM) and toggles
/// <c>LegacyDisable</c> strictly for current-user entries via <see cref="IUserContextMenuWriter"/>.
/// </summary>
public sealed class ContextMenuManager : IContextMenuReader, IUserContextMenuWriter
{
    private const string LegacyDisableValue = "LegacyDisable";

    public IReadOnlyList<ContextMenuEntry> ListAll(Func<string, bool> hasUserBackup, Func<string, bool> hasMachineBackup)
    {
        var list = new List<ContextMenuEntry>();
        ScanHive(list, Registry.CurrentUser, ContextMenuScope.CurrentUser, hasUserBackup);
        ScanHive(list, Registry.LocalMachine, ContextMenuScope.Machine, hasMachineBackup);

        return list
            .OrderBy(e => e.IsProtected)
            .ThenBy(e => e.Scope)
            .ThenBy(e => e.Location)
            .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public bool TryReadEntry(
        string subKey,
        out string verbName,
        out string displayName,
        out string command,
        out bool hasLegacyDisable,
        out string? kind,
        out string? base64) =>
        TryReadFromHive(Registry.CurrentUser, subKey, out verbName, out displayName, out command, out hasLegacyDisable, out kind, out base64);

    public void WriteLegacyDisable(string subKey, bool setEmpty, string? restoreKind = null, string? restoreBase64 = null) =>
        WriteLegacyDisableToHive(Registry.CurrentUser, subKey, setEmpty, restoreKind, restoreBase64);

    internal static bool TryReadFromHive(
        RegistryKey hive,
        string subKey,
        out string verbName,
        out string displayName,
        out string command,
        out bool hasLegacyDisable,
        out string? kind,
        out string? base64)
    {
        verbName = "";
        displayName = "";
        command = "";
        hasLegacyDisable = false;
        kind = null;
        base64 = null;
        if (!ContextMenuPolicy.IsSafeSubKey(subKey))
        {
            return false;
        }

        try
        {
            using var verbKey = hive.OpenSubKey(subKey, writable: false);
            if (verbKey is null)
            {
                return false;
            }

            verbName = Path.GetFileName(subKey);
            displayName = ResolveDisplayName(verbKey, verbName);
            using var cmdKey = verbKey.OpenSubKey("command", writable: false);
            command = cmdKey?.GetValue(null, null, RegistryValueOptions.None)?.ToString() ?? "";

            if (verbKey.GetValueNames().Contains(LegacyDisableValue, StringComparer.OrdinalIgnoreCase))
            {
                hasLegacyDisable = true;
                var valKind = verbKey.GetValueKind(LegacyDisableValue);
                var raw = verbKey.GetValue(LegacyDisableValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                var snap = LeftoverManager.EncodeValue(LegacyDisableValue, valKind, raw);
                if (snap is not null)
                {
                    kind = snap.Kind;
                    base64 = snap.DataBase64;
                }
            }

            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    internal static void WriteLegacyDisableToHive(
        RegistryKey hive, string subKey, bool setEmpty, string? restoreKind = null, string? restoreBase64 = null)
    {
        if (!ContextMenuPolicy.IsSafeSubKey(subKey))
        {
            throw new UnauthorizedAccessException("Unsafe context-menu registry subkey.");
        }

        using var verbKey = hive.OpenSubKey(subKey, writable: true)
            ?? throw new IOException($"Cannot open context-menu key '{subKey}' for writing.");
        if (setEmpty)
        {
            verbKey.SetValue(LegacyDisableValue, "", RegistryValueKind.String);
        }
        else if (!string.IsNullOrEmpty(restoreKind) && restoreBase64 is not null)
        {
            LeftoverManager.WriteDecodedValue(verbKey, new Core.Leftovers.RegistryValueSnapshot(LegacyDisableValue, restoreKind, restoreBase64));
        }
        else
        {
            verbKey.DeleteValue(LegacyDisableValue, throwOnMissingValue: false);
        }
    }

    private static void ScanHive(
        List<ContextMenuEntry> target,
        RegistryKey hive,
        ContextMenuScope scope,
        Func<string, bool> hasBackup)
    {
        foreach (var (location, prefix) in ContextMenuPolicy.AllowedLocations)
        {
            var parentPath = prefix.TrimEnd('\\');
            try
            {
                using var parent = hive.OpenSubKey(parentPath, writable: false);
                if (parent is null)
                {
                    continue;
                }

                foreach (var verbName in parent.GetSubKeyNames())
                {
                    try
                    {
                        var subKey = prefix + verbName;
                        if (!ContextMenuPolicy.IsSafeSubKey(subKey))
                        {
                            continue;
                        }

                        using var verbKey = parent.OpenSubKey(verbName, writable: false);
                        if (verbKey is null)
                        {
                            continue;
                        }

                        var displayName = ResolveDisplayName(verbKey, verbName);
                        using var cmdKey = verbKey.OpenSubKey("command", writable: false);
                        var command = cmdKey?.GetValue(null, null, RegistryValueOptions.None)?.ToString() ?? "";
                        var isDisabled = verbKey.GetValueNames().Contains(LegacyDisableValue, StringComparer.OrdinalIgnoreCase);
                        var isProtected = ContextMenuPolicy.IsProtected(verbName, displayName, command);
                        var id = ContextMenuPolicy.MakeId(scope, subKey);

                        target.Add(new ContextMenuEntry(
                            id, displayName, verbName, location, scope, subKey, command, isDisabled, isProtected, hasBackup(id)));
                    }
                    catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                    {
                    }
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
            }
        }
    }

    private static string ResolveDisplayName(RegistryKey verbKey, string fallbackVerb)
    {
        var mui = verbKey.GetValue("MUIVerb") as string;
        if (!string.IsNullOrWhiteSpace(mui) && !mui.StartsWith('@'))
        {
            return mui.Replace("&", "", StringComparison.Ordinal).Trim();
        }

        var def = verbKey.GetValue(null) as string;
        if (!string.IsNullOrWhiteSpace(def) && !def.StartsWith('@'))
        {
            return def.Replace("&", "", StringComparison.Ordinal).Trim();
        }

        return fallbackVerb;
    }
}
