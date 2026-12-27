using Microsoft.Win32;
using OpenPCManager.Core;
using OpenPCManager.Core.Hardening;

namespace OpenPCManager.Windows;

/// <summary>
/// Reads all curated home-PC hardening items and writes ONLY current-user Explorer items
/// (<c>explorer.extensions</c> and <c>explorer.autorun</c>). Machine items go through the Helper.
/// </summary>
public sealed class HardeningManager : IHardeningReader, IUserHardeningWriter
{
    private const string ExplorerAdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string HideFileExtValue = "HideFileExt";

    private const string ExplorerPoliciesKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    private const string NoDriveTypeAutoRunValue = "NoDriveTypeAutoRun";

    internal const string TerminalServerKey = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
    internal const string DenyTsConnectionsValue = "fDenyTSConnections";

    public IReadOnlyList<HardeningItem> ReadAll(
        bool isInstalledBuild,
        Func<string, bool> hasMachineBackup,
        Func<bool> hasPuaBackup,
        SecurityFacts? preloadedFacts = null)
    {
        var items = new List<HardeningItem>(HardeningCatalog.All.Count);
        var facts = preloadedFacts ?? new SecurityReader().Read();
        var thirdPartyAv = facts.Antivirus?.Any(p => !p.IsDefender && p.State == AntivirusState.On) == true;
        var defenderActive = facts.Defender?.Active == true;

        // Current-user Explorer items
        foreach (var id in new[] { HardeningCatalog.ExplorerExtensions, HardeningCatalog.ExplorerAutoRun })
        {
            var readable = TryReadUserDword(id, out var had, out var val);
            var state = !readable
                ? HardeningState.Unknown
                : HardeningCatalog.IsHardenedRawValue(id, had, val)
                    ? HardeningState.Hardened
                    : HardeningState.Weak;
            items.Add(new HardeningItem(
                id,
                HardeningScope.CurrentUser,
                state,
                CanApply: state == HardeningState.Weak,
                CanRestore: false, // ViewModel sets CanRestore from user backup store
                RequiresInstalledBuild: false,
                HasBackup: false,
                ObservedRawValue: val));
        }

        // Defender PUA (delegates to existing Helper ops 3/4)
        items.Add(BuildDefenderItem(
            HardeningCatalog.DefenderPua,
            defenderActive,
            thirdPartyAv,
            facts.Defender?.Pua is ProtectionMode pua ? (int)pua : null,
            isInstalledBuild,
            hasPuaBackup()));

        // Defender cloud-delivered protection (MAPSReporting)
        items.Add(BuildDefenderItem(
            HardeningCatalog.DefenderMaps,
            defenderActive,
            thirdPartyAv,
            facts.Defender?.MapsReporting,
            isInstalledBuild,
            hasMachineBackup(HardeningCatalog.DefenderMaps)));

        // Defender network protection
        items.Add(BuildDefenderItem(
            HardeningCatalog.DefenderNetwork,
            defenderActive,
            thirdPartyAv,
            facts.Defender?.NetworkProtection is ProtectionMode net ? (int)net : null,
            isInstalledBuild,
            hasMachineBackup(HardeningCatalog.DefenderNetwork)));

        // Remote Desktop disabled
        var rdpHasBackup = hasMachineBackup(HardeningCatalog.RdpDisable);
        var rdpState = facts.RemoteDesktop switch
        {
            false => HardeningState.Hardened,
            true => HardeningState.Weak,
            null => HardeningState.Unknown,
        };
        items.Add(new HardeningItem(
            HardeningCatalog.RdpDisable,
            HardeningScope.Machine,
            rdpState,
            CanApply: isInstalledBuild && rdpState == HardeningState.Weak,
            CanRestore: isInstalledBuild && rdpHasBackup,
            RequiresInstalledBuild: !isInstalledBuild,
            HasBackup: rdpHasBackup,
            ObservedRawValue: facts.RemoteDesktop is bool r ? (r ? 0 : 1) : null));

        return items;
    }

    public bool TryReadUserDword(string id, out bool hadValue, out int? value)
    {
        hadValue = false;
        value = null;
        if (!TryResolveUserTarget(id, out var subKey, out var valueName))
        {
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            if (key is null)
            {
                return true;
            }

            if (!key.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }

            if (key.GetValueKind(valueName) != RegistryValueKind.DWord)
            {
                // Refuse to treat non-DWORD values as absent so they are never overwritten or deleted on restore.
                return false;
            }

            if (key.GetValue(valueName) is int i)
            {
                hadValue = true;
                value = i;
                return true;
            }

            return false;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    public void WriteUserDword(string id, int? value)
    {
        if (!TryResolveUserTarget(id, out var subKey, out var valueName))
        {
            throw new UnauthorizedAccessException("Not a current-user hardening item.");
        }

        if (value is { } dword)
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true)
                ?? throw new IOException($"Cannot open HKCU\\{subKey} for writing.");
            key.SetValue(valueName, dword, RegistryValueKind.DWord);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
            key?.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }

    private static bool TryResolveUserTarget(string id, out string subKey, out string valueName)
    {
        switch (id)
        {
            case HardeningCatalog.ExplorerExtensions:
                subKey = ExplorerAdvancedKey;
                valueName = HideFileExtValue;
                return true;
            case HardeningCatalog.ExplorerAutoRun:
                subKey = ExplorerPoliciesKey;
                valueName = NoDriveTypeAutoRunValue;
                return true;
            default:
                subKey = "";
                valueName = "";
                return false;
        }
    }

    private static HardeningItem BuildDefenderItem(
        string id,
        bool defenderActive,
        bool thirdPartyAv,
        int? rawValue,
        bool isInstalledBuild,
        bool hasBackup)
    {
        if (thirdPartyAv)
        {
            return new HardeningItem(id, HardeningScope.Machine, HardeningState.NotApplicable, false, false, !isInstalledBuild, hasBackup, rawValue);
        }

        if (!defenderActive || rawValue is null)
        {
            return new HardeningItem(id, HardeningScope.Machine, HardeningState.Unknown, false, false, !isInstalledBuild, hasBackup, rawValue);
        }

        var hardened = HardeningCatalog.IsHardenedRawValue(id, hadValue: true, rawValue);
        var state = hardened ? HardeningState.Hardened : HardeningState.Weak;
        return new HardeningItem(
            id,
            HardeningScope.Machine,
            state,
            CanApply: isInstalledBuild && state == HardeningState.Weak,
            CanRestore: isInstalledBuild && hasBackup,
            RequiresInstalledBuild: !isInstalledBuild,
            HasBackup: hasBackup,
            ObservedRawValue: rawValue);
    }
}
