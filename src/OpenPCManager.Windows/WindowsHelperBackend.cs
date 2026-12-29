using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using OpenPCManager.Core;
using OpenPCManager.Core.ContextMenu;
using OpenPCManager.Core.Hardening;
using OpenPCManager.Core.Hardware;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Leftovers;
using OpenPCManager.Core.Repair;
using OpenPCManager.Core.Security;
using OpenPCManager.Core.Services;
using OpenPCManager.Core.Startup;
using OpenPCManager.Core.SystemClean;
using OpenPCManager.Core.Tools;

namespace OpenPCManager.Windows;

/// <summary>
/// Privileged backend executed exclusively inside <c>OpenPCManager.Helper.exe</c>.
/// Touches ONLY machine-wide startup settings (HKLM, CommonStartup, non-Microsoft machine tasks)
/// and Microsoft Defender PUA Protection. Never accesses HKCU or current-user folders.
/// </summary>
public sealed class WindowsHelperBackend : IHelperBackend
{
    public static string TrustedPuaRootDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "openPCManager");

    public static string TrustedPuaBackupDir =>
        Path.Combine(TrustedPuaRootDir, "pua-backup");

    public static string TrustedLeftoverBackupDir =>
        Path.Combine(TrustedPuaRootDir, "leftover-backups");

    public static string TrustedStartupBackupDir =>
        Path.Combine(TrustedPuaRootDir, "startup-backups");

    public static string TrustedHardeningBackupDir =>
        Path.Combine(TrustedPuaRootDir, "hardening-backups");

    public static string TrustedContextMenuBackupDir =>
        Path.Combine(TrustedPuaRootDir, "contextmenu-backups");

    public static string TrustedServiceBackupDir =>
        Path.Combine(TrustedPuaRootDir, "service-backups");

    public static string TrustedEnvPathBackupDir =>
        Path.Combine(TrustedPuaRootDir, "envpath-backups");

    public static string TrustedHostsBackupDir =>
        Path.Combine(TrustedPuaRootDir, "hosts-backups");

    public static string TrustedDefenderBackupDir =>
        Path.Combine(TrustedPuaRootDir, "DefenderBackups");

    public static IReadOnlyList<EnvPathBackupRecord> TryReadTrustedMachineEnvPathBackups()
    {
        var dir = TrustedEnvPathBackupDir;
        var backupFile = Path.Combine(dir, "machine-path-backups.json");
        try
        {
            if (!Directory.Exists(dir) || !File.Exists(backupFile))
            {
                return [];
            }

            EnsureTrustedBackupDirectory(dir, backupFile, forWrite: false);
            var envManager = new EnvPathManager();
            if (!envManager.TryLoadBackups(backupFile, out var records, out _))
            {
                return [];
            }

            return records
                .Where(r => r.Scope == EnvPathScope.Machine)
                .OrderByDescending(r => r.CreatedAtUtc)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static HardeningBackupRecord? TryReadTrustedHardeningBackup(string id)
    {
        if (!HardeningCatalog.IsMachineHelperItem(id))
        {
            return null;
        }

        var root = TrustedPuaRootDir;
        var dir = TrustedHardeningBackupDir;
        var file = Path.Combine(dir, id + ".json");
        if (FileCleaner.HasReparsePointOnPath(dir)
            || !FileCleaner.IsPathAdminProtected(root)
            || !FileCleaner.IsPathAdminProtected(dir)
            || !FileCleaner.IsPathAdminProtected(file, requireProtectedDacl: false))
        {
            return null;
        }

        try
        {
            return new HardeningBackupStore(dir, new FileCleaner()).Load(id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static HashSet<string> TryListTrustedContextMenuBackupIds()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var root = TrustedPuaRootDir;
        var dir = TrustedContextMenuBackupDir;
        if (!Directory.Exists(dir)
            || FileCleaner.HasReparsePointOnPath(dir)
            || !FileCleaner.IsPathAdminProtected(root)
            || !FileCleaner.IsPathAdminProtected(dir))
        {
            return result;
        }

        try
        {
            var store = new ContextMenuBackupStore(dir, new FileCleaner());
            foreach (var id in store.ListBackupIds())
            {
                var file = Path.Combine(dir, id + ".json");
                if (FileCleaner.IsPathAdminProtected(file, requireProtectedDacl: false))
                {
                    result.Add(id);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return result;
    }

    public static ContextMenuBackupRecord? TryReadTrustedContextMenuBackup(string id)
    {
        if (!ContextMenuPolicy.IsValidId(id))
        {
            return null;
        }

        var root = TrustedPuaRootDir;
        var dir = TrustedContextMenuBackupDir;
        var file = Path.Combine(dir, id + ".json");
        if (FileCleaner.HasReparsePointOnPath(dir)
            || !FileCleaner.IsPathAdminProtected(root)
            || !FileCleaner.IsPathAdminProtected(dir)
            || !FileCleaner.IsPathAdminProtected(file, requireProtectedDacl: false))
        {
            return null;
        }

        try
        {
            return new ContextMenuBackupStore(dir, new FileCleaner()).Load(id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private const string PuaBackupFileName = "pua-original.json";

    public static StartupBackupRecord? TryReadTrustedStartupBackup(string entryId)
    {
        if (!StartupPolicy.IsValidEntryId(entryId))
        {
            return null;
        }

        var root = TrustedPuaRootDir;
        var dir = TrustedStartupBackupDir;
        var file = Path.Combine(dir, entryId + ".json");
        if (FileCleaner.HasReparsePointOnPath(dir)
            || !FileCleaner.IsPathAdminProtected(root)
            || !FileCleaner.IsPathAdminProtected(dir)
            || !FileCleaner.IsPathAdminProtected(file, requireProtectedDacl: false))
        {
            return null;
        }

        try
        {
            return new StartupBackupStore(dir, new FileCleaner()).Load(entryId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static IReadOnlyList<LeftoverBackupRecord> TryReadTrustedLeftoverBackups()
    {
        var root = TrustedPuaRootDir;
        var dir = TrustedLeftoverBackupDir;
        if (!Directory.Exists(dir)
            || FileCleaner.HasReparsePointOnPath(dir)
            || !FileCleaner.IsPathAdminProtected(root)
            || !FileCleaner.IsPathAdminProtected(dir))
        {
            return [];
        }

        try
        {
            var store = new LeftoverBackupStore(dir, TimeProvider.System, new FileCleaner());
            var list = new List<LeftoverBackupRecord>();
            foreach (var file in Directory.EnumerateFiles(dir, "lo-*.json"))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (!LeftoverPolicy.IsValidLeftoverId(id)
                    || !FileCleaner.IsPathAdminProtected(file, requireProtectedDacl: false))
                {
                    continue;
                }

                if (store.Load(id) is { } record)
                {
                    list.Add(record);
                }
            }

            return list.OrderByDescending(r => r.BackedUpAt).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static LeftoverBackupRecord? TryReadTrustedLeftoverBackup(string leftoverId)
    {
        if (!LeftoverPolicy.IsValidLeftoverId(leftoverId))
        {
            return null;
        }

        var root = TrustedPuaRootDir;
        var dir = TrustedLeftoverBackupDir;
        var file = Path.Combine(dir, leftoverId + ".json");
        if (FileCleaner.HasReparsePointOnPath(dir)
            || !FileCleaner.IsPathAdminProtected(root)
            || !FileCleaner.IsPathAdminProtected(dir)
            || !FileCleaner.IsPathAdminProtected(file, requireProtectedDacl: false))
        {
            return null;
        }

        try
        {
            return new LeftoverBackupStore(dir, TimeProvider.System, new FileCleaner()).Load(leftoverId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static DefenderPuaBackupRecord? TryReadTrustedPuaBackup()
    {
        var root = TrustedPuaRootDir;
        var dir = TrustedPuaBackupDir;
        var file = Path.Combine(dir, PuaBackupFileName);
        if (FileCleaner.HasReparsePointOnPath(dir)
            || !FileCleaner.IsPathAdminProtected(root)
            || !FileCleaner.IsPathAdminProtected(dir)
            || !FileCleaner.IsPathAdminProtected(file, requireProtectedDacl: false))
        {
            return null;
        }

        try
        {
            return new DefenderPuaBackupStore(dir, new FileCleaner()).Load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool SaveOriginalPuaBackupIfAbsent(ProtectionMode originalMode, DateTimeOffset recordedAt)
    {
        var root = TrustedPuaRootDir;
        var dir = TrustedPuaBackupDir;
        if (FileCleaner.HasReparsePointOnPath(dir))
        {
            throw new IOException("Trusted PUA backup directory cannot be or sit beneath a link.");
        }

        FileCleaner.RestrictDirectoryToAdminsReadByUsers(root);
        FileCleaner.RestrictDirectoryToAdminsReadByUsers(dir);
        var store = new FileCleaner().CreateAdminPuaBackupStore(dir);
        return store.SaveOriginalIfAbsent(new DefenderPuaBackupRecord(originalMode, recordedAt));
    }

    public DefenderPuaBackupRecord? LoadTrustedPuaBackup() => TryReadTrustedPuaBackup();

    public void DeleteTrustedPuaBackup()
    {
        var root = TrustedPuaRootDir;
        var dir = TrustedPuaBackupDir;
        if (FileCleaner.HasReparsePointOnPath(dir)
            || !FileCleaner.IsPathAdminProtected(root)
            || !FileCleaner.IsPathAdminProtected(dir))
        {
            return;
        }

        new DefenderPuaBackupStore(dir, new FileCleaner()).Delete();
    }

    public bool SaveTrustedStartupBackupIfAbsent(StartupBackupRecord record)
    {
        var root = TrustedPuaRootDir;
        var dir = TrustedStartupBackupDir;
        if (FileCleaner.HasReparsePointOnPath(dir))
        {
            throw new IOException("Trusted startup backup directory cannot be or sit beneath a link.");
        }

        FileCleaner.RestrictDirectoryToAdminsReadByUsers(root);
        FileCleaner.RestrictDirectoryToAdminsReadByUsers(dir);
        var store = new FileCleaner().CreateAdminStartupBackupStore(dir);
        return store.SaveOriginalIfAbsent(record);
    }

    public StartupBackupRecord? LoadTrustedStartupBackup(string entryId) =>
        TryReadTrustedStartupBackup(entryId);

    public void DeleteTrustedStartupBackup(string entryId)
    {
        if (!StartupPolicy.IsValidEntryId(entryId))
        {
            return;
        }

        var root = TrustedPuaRootDir;
        var dir = TrustedStartupBackupDir;
        if (FileCleaner.HasReparsePointOnPath(dir)
            || !FileCleaner.IsPathAdminProtected(root)
            || !FileCleaner.IsPathAdminProtected(dir))
        {
            return;
        }

        new StartupBackupStore(dir, new FileCleaner()).Delete(entryId);
    }

    public bool TryFindMachineLeftover(
        LeftoverKind kind, string? registrySubKey, string? valueName, string? taskPath, string? serviceName, out LeftoverItem? item)
    {
        item = null;
        if (kind == LeftoverKind.ContextMenuMachine)
        {
            if (!LeftoverPolicy.IsSafeMachineContextMenuSubKey(registrySubKey))
            {
                return false;
            }

            using var verbKey = Registry.LocalMachine.OpenSubKey(registrySubKey!, writable: false);
            using var cmdKey = verbKey?.OpenSubKey("command", writable: false);
            var rawCmd = cmdKey?.GetValue(null, null, RegistryValueOptions.None) as string;
            if (string.IsNullOrWhiteSpace(rawCmd))
            {
                return false;
            }

            var verb = Path.GetFileName(registrySubKey!);
            var display = (verbKey?.GetValue("MUIVerb") as string)
                ?? (verbKey?.GetValue(null) as string)
                ?? verb;
            if (!LeftoverPolicy.TryExtractExecutableTarget(rawCmd, LeftoverManager.ExpandEnv, out var target) || target is null)
            {
                return false;
            }

            var location = $@"HKLM\{registrySubKey}";
            var id = LeftoverPolicy.MakeId(kind, location, target);
            item = new LeftoverItem(id, display, kind, LeftoverScope.Machine, true, location, target, "target_missing", "HKLM", registrySubKey!);
            return true;
        }

        if (kind == LeftoverKind.StartupRunMachine)
        {
            if (!LeftoverPolicy.IsSafeMachineRunSubKey(registrySubKey) || !StartupPolicy.IsValidValueName(valueName))
            {
                return false;
            }

            using var key = Registry.LocalMachine.OpenSubKey(registrySubKey!, writable: false);
            var rawCmd = key?.GetValue(valueName!, null, RegistryValueOptions.None)?.ToString();
            if (string.IsNullOrWhiteSpace(rawCmd))
            {
                return false;
            }

            if (!LeftoverPolicy.TryExtractExecutableTarget(rawCmd, LeftoverManager.ExpandEnv, out var target) || target is null)
            {
                return false;
            }

            var location = $@"HKLM\{registrySubKey}\{valueName}";
            var id = LeftoverPolicy.MakeId(kind, location, target);
            item = new LeftoverItem(id, valueName!, kind, LeftoverScope.Machine, true, location, target, "target_missing", "HKLM", registrySubKey!, ValueName: valueName);
            return true;
        }

        if (kind == LeftoverKind.ScheduledTaskMachine)
        {
            if (!StartupPolicy.IsValidMachineTaskPath(taskPath))
            {
                return false;
            }

            object? service = null;
            try
            {
                service = ConnectTaskService();
                if (service is null)
                {
                    return false;
                }

                dynamic root = ((dynamic)service).GetFolder("\\");
                object? taskObj = null;
                object? defObj = null;
                object? actionsObj = null;
                object? actionObj = null;
                try
                {
                    taskObj = root.GetTask(taskPath!);
                    dynamic task = taskObj;
                    var actualPath = (string)task.Path;
                    var taskName = (string)task.Name;
                    defObj = task.Definition;
                    actionsObj = ((dynamic)defObj).Actions;
                    dynamic actions = actionsObj;
                    if ((int)actions.Count != 1)
                    {
                        return false;
                    }

                    actionObj = actions[1];
                    dynamic action = actionObj;
                    if ((int)action.Type != 0)
                    {
                        return false;
                    }

                    var rawPath = (string?)action.Path;
                    if (string.IsNullOrWhiteSpace(rawPath)
                        || !LeftoverPolicy.TryExtractExecutableTarget(rawPath, LeftoverManager.ExpandEnv, out var target)
                        || target is null)
                    {
                        return false;
                    }

                    var id = LeftoverPolicy.MakeId(LeftoverKind.ScheduledTaskMachine, actualPath, target);
                    item = new LeftoverItem(
                        id, taskName, LeftoverKind.ScheduledTaskMachine, LeftoverScope.Machine, true,
                        actualPath, target, "target_missing", "TaskScheduler", actualPath, TaskPath: actualPath);
                    return true;
                }
                finally
                {
                    ReleaseCom(actionObj);
                    ReleaseCom(actionsObj);
                    ReleaseCom(defObj);
                    ReleaseCom(taskObj);
                    ReleaseCom(root);
                }
            }
            catch (Exception e) when (e is COMException or FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }
            finally
            {
                ReleaseCom(service);
            }
        }

        if (kind == LeftoverKind.BrokenService)
        {
            if (!LeftoverPolicy.IsSafeServiceName(serviceName))
            {
                return false;
            }

            var subKey = $@"{LeftoverManager.ServicesSubKey}\{serviceName}";
            using var svc = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
            if (svc is null)
            {
                return false;
            }

            var type = svc.GetValue("Type") as int?;
            if (type is not (0x10 or 0x20))
            {
                return false;
            }

            var rawImage = svc.GetValue("ImagePath", null, RegistryValueOptions.None) as string;
            var display = (svc.GetValue("DisplayName") as string) ?? serviceName!;
            if (string.IsNullOrWhiteSpace(rawImage)
                || !LeftoverPolicy.TryExtractExecutableTarget(rawImage, LeftoverManager.ExpandEnv, out var target)
                || target is null)
            {
                return false;
            }

            var location = $@"HKLM\{subKey}";
            var id = LeftoverPolicy.MakeId(LeftoverKind.BrokenService, location, target);
            item = new LeftoverItem(
                id, display, LeftoverKind.BrokenService, LeftoverScope.Machine, true,
                location, target, "service_missing", "HKLM", subKey, ServiceName: serviceName);
            return true;
        }

        return false;
    }

    public TargetCheckOutcome VerifyMachineLeftoverTargetMissing(LeftoverItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return LeftoverPolicy.EvaluateMissingTarget(
            item.MissingTarget,
            LeftoverManager.IsFixedDriveReady,
            LeftoverManager.HasReparsePointOnExistingAncestors,
            LeftoverManager.ProbeFileExistence,
            LeftoverManager.ReadRunningProcessPaths());
    }

    public bool TrySnapshotMachineKey(string subKey, out RegistryKeySnapshot? snapshot)
    {
        snapshot = null;
        if (!LeftoverPolicy.IsSafeMachineContextMenuSubKey(subKey))
        {
            return false;
        }

        using var key = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
        if (key is null)
        {
            return false;
        }

        snapshot = LeftoverManager.SnapshotKeyRecursive(key, "");
        return true;
    }

    public bool TrySnapshotMachineRunValue(string subKey, string valueName, out RegistryValueSnapshot? snapshot)
    {
        snapshot = null;
        if (!LeftoverPolicy.IsSafeMachineRunSubKey(subKey) || !StartupPolicy.IsValidValueName(valueName))
        {
            return false;
        }

        using var key = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
        if (key is null || !key.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var kind = key.GetValueKind(valueName);
        var val = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        snapshot = LeftoverManager.EncodeValue(valueName, kind, val);
        return snapshot is not null;
    }

    public bool MachineKeyExists(string subKey)
    {
        if (!LeftoverPolicy.IsSafeMachineContextMenuSubKey(subKey))
        {
            return false;
        }

        using var key = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
        return key is not null;
    }

    public bool MachineRunValueExists(string subKey, string valueName)
    {
        if (!LeftoverPolicy.IsSafeMachineRunSubKey(subKey) || !StartupPolicy.IsValidValueName(valueName))
        {
            return false;
        }

        using var key = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
        return key is not null && key.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase);
    }

    public void DeleteMachineKeyTree(string subKey)
    {
        if (!LeftoverPolicy.IsSafeMachineContextMenuSubKey(subKey))
        {
            throw new UnauthorizedAccessException("Unsafe machine context-menu registry path.");
        }

        Registry.LocalMachine.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
    }

    public void DeleteMachineRunValue(string subKey, string valueName)
    {
        if (!LeftoverPolicy.IsSafeMachineRunSubKey(subKey) || !StartupPolicy.IsValidValueName(valueName))
        {
            throw new UnauthorizedAccessException("Unsafe machine Run registry path.");
        }

        using var key = Registry.LocalMachine.OpenSubKey(subKey, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }

    public void RestoreMachineKey(string subKey, RegistryKeySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!LeftoverPolicy.IsSafeMachineContextMenuSubKey(subKey))
        {
            throw new UnauthorizedAccessException("Unsafe machine context-menu registry path.");
        }

        using var key = Registry.LocalMachine.CreateSubKey(subKey, writable: true)
            ?? throw new IOException($"Cannot recreate HKLM\\{subKey}.");
        LeftoverManager.RestoreKeyRecursive(key, snapshot);
    }

    public void RestoreMachineRunValue(string subKey, RegistryValueSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!LeftoverPolicy.IsSafeMachineRunSubKey(subKey) || !StartupPolicy.IsValidValueName(snapshot.Name))
        {
            throw new UnauthorizedAccessException("Unsafe machine Run registry path.");
        }

        using var key = Registry.LocalMachine.CreateSubKey(subKey, writable: true)
            ?? throw new IOException($"Cannot open HKLM\\{subKey}.");
        LeftoverManager.WriteDecodedValue(key, snapshot);
    }

    public bool TryReadServiceConfig(string serviceName, out int serviceType, out int startValue, out int? delayedAutoStart)
    {
        serviceType = 0;
        startValue = 0;
        delayedAutoStart = null;
        if (!LeftoverPolicy.IsSafeServiceName(serviceName))
        {
            return false;
        }

        var subKey = $@"{LeftoverManager.ServicesSubKey}\{serviceName}";
        using var svc = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
        if (svc?.GetValue("Type") is not int type || svc.GetValue("Start") is not int start)
        {
            return false;
        }

        serviceType = type;
        startValue = start;
        delayedAutoStart = svc.GetValue("DelayedAutostart") as int?;
        return true;
    }

    public void WriteServiceStartConfig(string serviceName, int startValue, int? delayedAutoStart, bool updateDelayedAutoStart = false)
    {
        if (!LeftoverPolicy.IsSafeServiceName(serviceName) || startValue is < 0 or > 4)
        {
            throw new UnauthorizedAccessException("Invalid service name or start value.");
        }

        var subKey = $@"{LeftoverManager.ServicesSubKey}\{serviceName}";
        using var svc = Registry.LocalMachine.OpenSubKey(subKey, writable: true)
            ?? throw new IOException($"Cannot open HKLM\\{subKey} for writing.");
        if (svc.GetValue("Type") is not int type || type is not (0x10 or 0x20))
        {
            throw new UnauthorizedAccessException("Only Win32 services may be modified; drivers are never touched.");
        }

        svc.SetValue("Start", startValue, RegistryValueKind.DWord);
        if (updateDelayedAutoStart)
        {
            if (delayedAutoStart is { } delayed)
            {
                svc.SetValue("DelayedAutostart", delayed, RegistryValueKind.DWord);
            }
            else
            {
                svc.DeleteValue("DelayedAutostart", throwOnMissingValue: false);
            }
        }
    }

    public bool SaveTrustedLeftoverBackupIfAbsent(LeftoverBackupRecord record)
    {
        var root = TrustedPuaRootDir;
        var dir = TrustedLeftoverBackupDir;
        if (FileCleaner.HasReparsePointOnPath(dir))
        {
            throw new IOException("Trusted leftover backup directory cannot be or sit beneath a link.");
        }

        FileCleaner.RestrictDirectoryToAdminsReadByUsers(root);
        FileCleaner.RestrictDirectoryToAdminsReadByUsers(dir);
        var store = new FileCleaner().CreateAdminLeftoverBackupStore(dir, TimeProvider.System);
        return store.SaveOriginalIfAbsent(record);
    }

    public LeftoverBackupRecord? LoadTrustedLeftoverBackup(string leftoverId) =>
        TryReadTrustedLeftoverBackup(leftoverId);

    public void DeleteTrustedLeftoverBackup(string leftoverId)
    {
        if (!LeftoverPolicy.IsValidLeftoverId(leftoverId))
        {
            return;
        }

        var root = TrustedPuaRootDir;
        var dir = TrustedLeftoverBackupDir;
        if (FileCleaner.HasReparsePointOnPath(dir)
            || !FileCleaner.IsPathAdminProtected(root)
            || !FileCleaner.IsPathAdminProtected(dir))
        {
            return;
        }

        new LeftoverBackupStore(dir, TimeProvider.System, new FileCleaner()).Delete(leftoverId);
    }
    public bool TryFindMachineStartup(StartupSourceKind source, string? valueName, string? taskPath, out StartupEntry? entry)
    {
        entry = null;
        if (!StartupPolicy.IsMachineSource(source))
        {
            return false;
        }

        if (source is StartupSourceKind.RegistryMachineRun or StartupSourceKind.RegistryMachineRun32)
        {
            if (!StartupPolicy.IsValidValueName(valueName))
            {
                return false;
            }

            var subKey = source == StartupSourceKind.RegistryMachineRun
                ? StartupManager.RunSubKey
                : StartupManager.WowRunSubKey;
            using var key = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
            var raw = key?.GetValue(valueName!);
            if (raw is null)
            {
                return false;
            }

            var command = raw.ToString() ?? "";
            var location = @"HKLM\" + subKey;
            TryReadMachineApprovedBytes(source, valueName!, out var approved);
            var state = StartupPolicy.ParseApprovedState(approved);
            var isProtected = StartupPolicy.IsProtected(source, valueName!, command, null);
            var id = StartupPolicy.MakeId(source, location, valueName!);
            entry = new(id, valueName!, command, source, StartupScope.Machine, state, isProtected, true, location, valueName!);
            return true;
        }

        if (source == StartupSourceKind.StartupFolderMachine)
        {
            if (!StartupPolicy.IsValidValueName(valueName) || valueName!.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var folder = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder) || FileCleaner.HasReparsePointOnPath(folder))
            {
                return false;
            }

            var full = Path.Combine(folder, valueName);
            if (!File.Exists(full) || FileCleaner.HasReparsePointOnPath(full))
            {
                return false;
            }

            TryReadMachineApprovedBytes(source, valueName, out var approved);
            var state = StartupPolicy.ParseApprovedState(approved);
            var display = Path.GetFileNameWithoutExtension(valueName);
            var isProtected = StartupPolicy.IsProtected(source, display, full, null);
            var id = StartupPolicy.MakeId(source, folder, valueName);
            entry = new(id, display, full, source, StartupScope.Machine, state, isProtected, true, folder, valueName);
            return true;
        }

        if (source == StartupSourceKind.ScheduledTaskMachine)
        {
            if (!StartupPolicy.IsValidMachineTaskPath(taskPath))
            {
                return false;
            }

            object? service = null;
            try
            {
                service = ConnectTaskService();
                if (service is null)
                {
                    return false;
                }

                dynamic root = ((dynamic)service).GetFolder("\\");
                try
                {
                    dynamic task = root.GetTask(taskPath!);
                    try
                    {
                        if (!HasLogonTrigger(task))
                        {
                            return false;
                        }

                        var actualPath = (string)task.Path;
                        var taskName = (string)task.Name;
                        var enabled = (bool)task.Enabled;
                        var folderPath = Path.GetDirectoryName(actualPath) ?? "\\";
                        if (!folderPath.StartsWith('\\'))
                        {
                            folderPath = "\\" + folderPath;
                        }

                        var isProtected = StartupPolicy.IsProtected(source, taskName, actualPath, actualPath);
                        var id = StartupPolicy.MakeId(source, folderPath, taskName);
                        entry = new(
                            id, taskName, actualPath, source, StartupScope.Machine,
                            enabled ? StartupEntryState.Enabled : StartupEntryState.Disabled,
                            isProtected, true, folderPath, taskName, actualPath);
                        return true;
                    }
                    finally
                    {
                        ReleaseCom(task);
                    }
                }
                finally
                {
                    ReleaseCom(root);
                }
            }
            catch (Exception e) when (e is COMException or FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }
            finally
            {
                ReleaseCom(service);
            }
        }

        return false;
    }

    public bool TryReadMachineApprovedBytes(StartupSourceKind source, string valueName, out byte[]? bytes)
    {
        bytes = null;
        if (!StartupPolicy.IsMachineSource(source)
            || !StartupPolicy.IsMachineRegistryOrFolder(source)
            || !StartupPolicy.IsValidValueName(valueName)
            || (source == StartupSourceKind.StartupFolderMachine && valueName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var subKey = StartupManager.MachineApprovedSubKeyFor(source);
        using var key = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
        if (key?.GetValue(valueName) is byte[] existing)
        {
            bytes = existing;
            return true;
        }

        return false;
    }

    public void WriteMachineApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes)
    {
        if (!StartupPolicy.IsMachineSource(source)
            || !StartupPolicy.IsMachineRegistryOrFolder(source)
            || !StartupPolicy.IsValidValueName(valueName)
            || (source == StartupSourceKind.StartupFolderMachine && valueName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
        {
            throw new UnauthorizedAccessException("Invalid machine startup target.");
        }

        var subKey = StartupManager.MachineApprovedSubKeyFor(source);
        using var key = Registry.LocalMachine.CreateSubKey(subKey, writable: true)
            ?? throw new UnauthorizedAccessException($"Cannot open HKLM\\{subKey} for writing.");
        if (bytes is null)
        {
            key.DeleteValue(valueName, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(valueName, bytes, RegistryValueKind.Binary);
        }
    }

    public bool TryReadMachineTaskEnabled(string taskPath, out bool enabled)
    {
        enabled = false;
        if (!StartupPolicy.IsValidMachineTaskPath(taskPath))
        {
            return false;
        }

        object? service = null;
        try
        {
            service = ConnectTaskService();
            if (service is null)
            {
                return false;
            }

            dynamic root = ((dynamic)service).GetFolder("\\");
            try
            {
                dynamic task = root.GetTask(taskPath);
                try
                {
                    enabled = (bool)task.Enabled;
                    return true;
                }
                finally
                {
                    ReleaseCom(task);
                }
            }
            finally
            {
                ReleaseCom(root);
            }
        }
        catch (Exception e) when (e is COMException or FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        finally
        {
            ReleaseCom(service);
        }
    }

    public void WriteMachineTaskEnabled(string taskPath, bool enabled)
    {
        if (!StartupPolicy.IsValidMachineTaskPath(taskPath))
        {
            throw new UnauthorizedAccessException("System or invalid scheduled task cannot be modified.");
        }

        object? service = null;
        try
        {
            service = ConnectTaskService()
                ?? throw new IOException("Task Scheduler service is unavailable.");
            dynamic root = ((dynamic)service).GetFolder("\\");
            try
            {
                dynamic task = root.GetTask(taskPath);
                try
                {
                    task.Enabled = enabled;
                }
                finally
                {
                    ReleaseCom(task);
                }
            }
            finally
            {
                ReleaseCom(root);
            }
        }
        catch (COMException ex)
        {
            if (ex.HResult == unchecked((int)0x80070005))
            {
                throw new UnauthorizedAccessException("Access denied updating scheduled task.", ex);
            }

            throw new IOException($"Task Scheduler COM error 0x{ex.HResult:X8}.", ex);
        }
        finally
        {
            ReleaseCom(service);
        }
    }

    public DefenderPuaState ReadDefenderPuaState()
    {
        var facts = new SecurityReader().Read();
        var thirdParty = facts.Antivirus?.Any(p => !p.IsDefender && p.State == AntivirusState.On) == true;
        var defenderActive = facts.Defender?.Active == true;
        return new DefenderPuaState(defenderActive, thirdParty, facts.Defender?.TamperProtected, facts.Defender?.Pua);
    }

    public bool TrySetDefenderPua(ProtectionMode target, out int errorCode)
    {
        errorCode = 0;
        byte modeValue = target switch
        {
            ProtectionMode.Off => 0,
            ProtectionMode.On => 1,
            ProtectionMode.Audit => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };

        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Defender");
            scope.Connect();
            using var mpClass = new ManagementClass(scope, new ManagementPath("MSFT_MpPreference"), options: null);
            using var inParams = mpClass.GetMethodParameters("Set");
            inParams["PUAProtection"] = modeValue;
            using var outParams = mpClass.InvokeMethod("Set", inParams, options: null);
            if (outParams?["ReturnValue"] is { } rv)
            {
                var code = Convert.ToInt32(rv);
                errorCode = code;
                return code == 0;
            }

            errorCode = -1;
            return false;
        }
        catch (ManagementException ex)
        {
            errorCode = unchecked((int)ex.ErrorCode);
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            errorCode = ex.HResult;
            return false;
        }
        catch (COMException ex)
        {
            errorCode = ex.HResult;
            return false;
        }
    }

    public bool TryReadMachineHardeningState(
        string id, out bool hadValue, out int? value, out bool defenderActive, out bool thirdPartyAv, out bool? tamperProtected)
    {
        hadValue = false;
        value = null;
        defenderActive = false;
        thirdPartyAv = false;
        tamperProtected = null;

        if (!HardeningCatalog.IsMachineHelperItem(id))
        {
            return false;
        }

        if (id == HardeningCatalog.RdpDisable)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(HardeningManager.TerminalServerKey, writable: false);
                if (key is null)
                {
                    return false;
                }

                if (!key.GetValueNames().Contains(HardeningManager.DenyTsConnectionsValue, StringComparer.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (key.GetValueKind(HardeningManager.DenyTsConnectionsValue) != RegistryValueKind.DWord)
                {
                    return false;
                }

                if (key.GetValue(HardeningManager.DenyTsConnectionsValue) is int dword)
                {
                    hadValue = true;
                    value = dword;
                    return true;
                }

                return false;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }

        var facts = new SecurityReader().Read();
        thirdPartyAv = facts.Antivirus?.Any(p => !p.IsDefender && p.State == AntivirusState.On) == true;
        defenderActive = facts.Defender?.Active == true;
        tamperProtected = facts.Defender?.TamperProtected;
        if (id == HardeningCatalog.DefenderMaps)
        {
            if (facts.Defender?.MapsReporting is int maps)
            {
                hadValue = true;
                value = maps;
            }

            return facts.Defender is not null;
        }

        if (id == HardeningCatalog.DefenderNetwork)
        {
            if (facts.Defender?.NetworkProtection is ProtectionMode net)
            {
                hadValue = true;
                value = (int)net;
            }

            return facts.Defender is not null;
        }

        return false;
    }

    public bool TryWriteMachineHardening(string id, int? value, out int errorCode)
    {
        errorCode = 0;
        if (!HardeningCatalog.IsMachineHelperItem(id))
        {
            errorCode = -1;
            return false;
        }

        if (id == HardeningCatalog.RdpDisable)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(HardeningManager.TerminalServerKey, writable: true)
                    ?? throw new IOException("Cannot open Terminal Server key.");
                if (value is { } dword)
                {
                    key.SetValue(HardeningManager.DenyTsConnectionsValue, dword, RegistryValueKind.DWord);
                }
                else
                {
                    key.DeleteValue(HardeningManager.DenyTsConnectionsValue, throwOnMissingValue: false);
                }

                return true;
            }
            catch (UnauthorizedAccessException ex)
            {
                errorCode = ex.HResult;
                return false;
            }
            catch (IOException ex)
            {
                errorCode = ex.HResult;
                return false;
            }
        }

        if (value is null)
        {
            errorCode = -2;
            return false;
        }

        var paramName = id == HardeningCatalog.DefenderMaps ? "MAPSReporting" : "EnableNetworkProtection";
        byte modeValue = (byte)Math.Clamp(value.Value, 0, 2);
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Defender");
            scope.Connect();
            using var mpClass = new ManagementClass(scope, new ManagementPath("MSFT_MpPreference"), options: null);
            using var inParams = mpClass.GetMethodParameters("Set");
            inParams[paramName] = modeValue;
            using var outParams = mpClass.InvokeMethod("Set", inParams, options: null);
            if (outParams?["ReturnValue"] is { } rv)
            {
                var code = Convert.ToInt32(rv);
                errorCode = code;
                return code == 0;
            }

            errorCode = -1;
            return false;
        }
        catch (ManagementException ex)
        {
            errorCode = unchecked((int)ex.ErrorCode);
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            errorCode = ex.HResult;
            return false;
        }
        catch (COMException ex)
        {
            errorCode = ex.HResult;
            return false;
        }
    }

    public bool SaveTrustedHardeningBackupIfAbsent(HardeningBackupRecord record)
    {
        var root = TrustedPuaRootDir;
        var dir = TrustedHardeningBackupDir;
        if (FileCleaner.HasReparsePointOnPath(dir))
        {
            throw new IOException("Trusted hardening backup directory cannot be or sit beneath a link.");
        }

        FileCleaner.RestrictDirectoryToAdminsReadByUsers(root);
        FileCleaner.RestrictDirectoryToAdminsReadByUsers(dir);
        return new FileCleaner().CreateAdminHardeningBackupStore(dir).SaveOriginalIfAbsent(record);
    }

    public HardeningBackupRecord? LoadTrustedHardeningBackup(string id) => TryReadTrustedHardeningBackup(id);

    public void DeleteTrustedHardeningBackup(string id)
    {
        if (!HardeningCatalog.IsMachineHelperItem(id)) return;
        var root = TrustedPuaRootDir;
        var dir = TrustedHardeningBackupDir;
        if (FileCleaner.HasReparsePointOnPath(dir) || !FileCleaner.IsPathAdminProtected(root) || !FileCleaner.IsPathAdminProtected(dir)) return;
        new HardeningBackupStore(dir, new FileCleaner()).Delete(id);
    }

    public bool TryReadMachineContextMenu(
        string subKey, out string verbName, out string displayName, out string command, out bool hasLegacyDisable, out string? kind, out string? base64) =>
        ContextMenuManager.TryReadFromHive(Registry.LocalMachine, subKey, out verbName, out displayName, out command, out hasLegacyDisable, out kind, out base64);

    public void WriteMachineContextMenuLegacyDisable(string subKey, bool setEmpty, string? restoreKind = null, string? restoreBase64 = null) =>
        ContextMenuManager.WriteLegacyDisableToHive(Registry.LocalMachine, subKey, setEmpty, restoreKind, restoreBase64);

    public bool SaveTrustedContextMenuBackupIfAbsent(ContextMenuBackupRecord record)
    {
        var root = TrustedPuaRootDir;
        var dir = TrustedContextMenuBackupDir;
        if (FileCleaner.HasReparsePointOnPath(dir))
        {
            throw new IOException("Trusted context-menu backup directory cannot be or sit beneath a link.");
        }

        FileCleaner.RestrictDirectoryToAdminsReadByUsers(root);
        FileCleaner.RestrictDirectoryToAdminsReadByUsers(dir);
        return new FileCleaner().CreateAdminContextMenuBackupStore(dir).SaveOriginalIfAbsent(record);
    }

    public ContextMenuBackupRecord? LoadTrustedContextMenuBackup(string id) => TryReadTrustedContextMenuBackup(id);

    public void DeleteTrustedContextMenuBackup(string id)
    {
        if (!ContextMenuPolicy.IsValidId(id)) return;
        var root = TrustedPuaRootDir;
        var dir = TrustedContextMenuBackupDir;
        if (FileCleaner.HasReparsePointOnPath(dir) || !FileCleaner.IsPathAdminProtected(root) || !FileCleaner.IsPathAdminProtected(dir)) return;
        new ContextMenuBackupStore(dir, new FileCleaner()).Delete(id);
    }

    public IReadOnlyList<DiskReliabilityInfo> ReadStorageReliability()
    {
        var byDeviceId = new Dictionary<string, DiskReliabilityInfo>(StringComparer.OrdinalIgnoreCase);

        // 1. Storage WMI MSFT_StorageReliabilityCounter (elevated read-only, zero kernel drivers).
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            using var searcher = new ManagementObjectSearcher(
                scope,
                new ObjectQuery("SELECT DeviceId, Temperature, Wear, PowerOnHours, ReadErrorsTotal, WriteErrorsTotal FROM MSFT_StorageReliabilityCounter"))
            {
                Options = { Timeout = TimeSpan.FromSeconds(5) },
            };
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    var id = obj["DeviceId"]?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    var temp = HardwarePolicy.NormalizeTemperature(TryToInt32(obj["Temperature"]));
                    var wear = HardwarePolicy.NormalizeWearPercent(TryToInt32(obj["Wear"]));
                    var poh = TryToInt64(obj["PowerOnHours"]);
                    var readErr = TryToInt64(obj["ReadErrorsTotal"]);
                    var writeErr = TryToInt64(obj["WriteErrorsTotal"]);
                    byDeviceId[id] = new DiskReliabilityInfo(id, temp, wear, poh, readErr, writeErr, MediaErrors: null, Source: "WMI");
                }
            }
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException or IOException)
        {
        }

        // 2. Direct Win32 IOCTL_STORAGE_QUERY_PROPERTY NVMe Health Info Log (0x02) enrichment/fallback.
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId FROM MSFT_PhysicalDisk"))
            {
                Options = { Timeout = TimeSpan.FromSeconds(5) },
            };
            using var results = searcher.Get();
            var driveIds = new List<string>();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    var id = obj["DeviceId"]?.ToString()?.Trim();
                    if (!string.IsNullOrEmpty(id) && id.All(char.IsDigit) && driveIds.Count < HardwarePolicy.MaxStorageReliabilityEntries)
                    {
                        driveIds.Add(id);
                    }
                }
            }

            foreach (var id in driveIds)
            {
                var nvme = TryReadNvmeHealthLog(id);
                if (nvme is null)
                {
                    continue;
                }

                if (byDeviceId.TryGetValue(id, out var existing))
                {
                    byDeviceId[id] = new DiskReliabilityInfo(
                        id,
                        existing.TemperatureCelsius ?? nvme.TemperatureCelsius,
                        existing.WearPercent ?? nvme.WearPercent,
                        existing.PowerOnHours ?? nvme.PowerOnHours,
                        existing.ReadErrorsTotal,
                        existing.WriteErrorsTotal,
                        nvme.MediaErrors,
                        Source: "WMI+NVMe");
                }
                else
                {
                    byDeviceId[id] = nvme;
                }
            }
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException or IOException)
        {
        }

        return byDeviceId.Values.Take(HardwarePolicy.MaxStorageReliabilityEntries).ToList();
    }

    private static DiskReliabilityInfo? TryReadNvmeHealthLog(string numericDeviceId)
    {
        const uint GenericRead = 0x80000000;
        const uint FileShareReadWrite = 0x00000003;
        const uint OpenExisting = 3;
        const uint IoctlStorageQueryProperty = 0x002D1400;
        const uint StorageAdapterProtocolSpecificProperty = 49;
        const uint StorageDeviceProtocolSpecificProperty = 50;
        const uint ProtocolTypeNvme = 3;
        const uint NvmeDataTypeLogPage = 2;
        const uint NvmeLogPageHealthInfo = 0x02;
        const int DataOffset = 40;
        const int PayloadLength = 512;

        using var handle = CreatePhysicalDriveHandle(
            $@"\\.\PhysicalDrive{numericDeviceId}",
            GenericRead,
            FileShareReadWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }

        foreach (var propertyId in new[] { StorageAdapterProtocolSpecificProperty, StorageDeviceProtocolSpecificProperty })
        {
            var buffer = new byte[8 + DataOffset + PayloadLength];
            // STORAGE_PROPERTY_QUERY
            BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), propertyId);
            BitConverter.TryWriteBytes(buffer.AsSpan(4, 4), 0u); // PropertyStandardQuery
            // STORAGE_PROTOCOL_SPECIFIC_DATA
            BitConverter.TryWriteBytes(buffer.AsSpan(8, 4), ProtocolTypeNvme);
            BitConverter.TryWriteBytes(buffer.AsSpan(12, 4), NvmeDataTypeLogPage);
            BitConverter.TryWriteBytes(buffer.AsSpan(16, 4), NvmeLogPageHealthInfo);
            BitConverter.TryWriteBytes(buffer.AsSpan(20, 4), 0u); // SubValue
            BitConverter.TryWriteBytes(buffer.AsSpan(24, 4), (uint)DataOffset);
            BitConverter.TryWriteBytes(buffer.AsSpan(28, 4), (uint)PayloadLength);

            if (!DeviceIoControlRaw(handle, IoctlStorageQueryProperty, buffer, buffer.Length, buffer, buffer.Length, out var returned, IntPtr.Zero))
            {
                continue;
            }

            const int descriptorSize = 8 + DataOffset;
            if (returned < descriptorSize + 168)
            {
                continue;
            }

            var retLen = BitConverter.ToUInt32(buffer.AsSpan(28, 4));
            var retOff = BitConverter.ToUInt32(buffer.AsSpan(24, 4));
            var logStart = 8 + (int)retOff;
            if (retLen < 168 || logStart < descriptorSize || logStart + 168 > returned)
            {
                continue;
            }

            var log = buffer.AsSpan(logStart, (int)Math.Min(retLen, PayloadLength));
            var tempKelvin = BitConverter.ToUInt16(log.Slice(1, 2));
            var tempC = HardwarePolicy.NormalizeTemperature(tempKelvin > 273 ? tempKelvin - 273 : null);
            var wear = HardwarePolicy.NormalizeWearPercent(log[5]);
            var poh = (long)Math.Min(BitConverter.ToUInt64(log.Slice(128, 8)), long.MaxValue);
            var mediaErrors = (long)Math.Min(BitConverter.ToUInt64(log.Slice(160, 8)), long.MaxValue);

            return new DiskReliabilityInfo(
                numericDeviceId, tempC, wear, poh, ReadErrorsTotal: null, WriteErrorsTotal: null, MediaErrors: mediaErrors, Source: "NVMe");
        }

        return null;
    }

    private static int? TryToInt32(object? value) => value switch
    {
        null => null,
        int i => i,
        uint u => u <= int.MaxValue ? (int)u : null,
        short s => s,
        ushort us => us,
        byte b => b,
        long l => l is >= int.MinValue and <= int.MaxValue ? (int)l : null,
        ulong ul => ul <= int.MaxValue ? (int)ul : null,
        _ => null,
    };

    private static long? TryToInt64(object? value) => value switch
    {
        null => null,
        long l when l >= 0 => l,
        ulong ul => (long)Math.Min(ul, long.MaxValue),
        int i when i >= 0 => i,
        uint u => u,
        _ => null,
    };

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreatePhysicalDriveHandle(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControlRaw(
        SafeFileHandle device, uint ioControlCode,
        byte[] inBuffer, int inBufferSize,
        byte[] outBuffer, int outBufferSize,
        out uint bytesReturned, IntPtr overlapped);

    private static bool HasLogonTrigger(dynamic task)
    {
        object? defObj = null;
        object? triggersObj = null;
        try
        {
            defObj = task.Definition;
            triggersObj = ((dynamic)defObj).Triggers;
            dynamic triggers = triggersObj;
            var count = (int)triggers.Count;
            for (var i = 1; i <= count; i++)
            {
                object? triggerObj = null;
                try
                {
                    triggerObj = triggers[i];
                    if ((int)((dynamic)triggerObj).Type == StartupManager.TaskTriggerLogon)
                    {
                        return true;
                    }
                }
                finally
                {
                    ReleaseCom(triggerObj);
                }
            }
        }
        catch (COMException)
        {
        }
        finally
        {
            ReleaseCom(triggersObj);
            ReleaseCom(defObj);
        }

        return false;
    }

    private static object? ConnectTaskService()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service");
        if (type is null)
        {
            return null;
        }

        var instance = Activator.CreateInstance(type);
        if (instance is null)
        {
            return null;
        }

        ((dynamic)instance).Connect();
        return instance;
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            Marshal.FinalReleaseComObject(obj);
        }
    }

    public SystemCacheCleanResult CleanSystemCache(SystemCacheTargetId target, CancellationToken cancel = default)
    {
        if (!SystemCachePolicy.IsValidTarget(target))
        {
            return new(target, HelperStatus.Rejected, 0, 0, 0, "Invalid system cache target.");
        }

        return target switch
        {
            SystemCacheTargetId.WindowsUpdateDownload => CleanFolderCache(
                target,
                [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download")],
                serviceName: "wuauserv",
                cancel),
            SystemCacheTargetId.DeliveryOptimization => CleanFolderCache(
                target,
                [
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
                ],
                serviceName: "DoSvc",
                cancel),
            SystemCacheTargetId.ComponentStoreCleanup => RunDismComponentCleanup(target, cancel),
            _ => new(target, HelperStatus.Rejected, 0, 0, 0, "Unsupported system cache target."),
        };
    }

    private static SystemCacheCleanResult CleanFolderCache(
        SystemCacheTargetId target,
        IReadOnlyList<string> roots,
        string serviceName,
        CancellationToken cancel)
    {
        foreach (var root in roots)
        {
            if (Directory.Exists(root) && FileCleaner.HasReparsePointOnPath(root))
            {
                return new(target, HelperStatus.Rejected, 0, 0, 0, "Target path contains a reparse point.");
            }
        }

        var stopResult = TryStopServiceVerified(serviceName, TimeSpan.FromSeconds(10));
        if (!stopResult.ReadyToClean)
        {
            var errMsg = stopResult.Error ?? $"Service '{serviceName}' could not be stopped safely.";
            if (stopResult.WasRunning && stopResult.StopRequested)
            {
                var recoveryErr = TryStartServiceVerified(serviceName, TimeSpan.FromSeconds(10));
                if (recoveryErr is not null)
                {
                    errMsg += $" Recovery failed: {recoveryErr}";
                }
            }

            return new(target, HelperStatus.Failed, 0, 0, 0, errMsg);
        }

        long freedBytes = 0;
        var removedFiles = 0;
        var skippedFiles = 0;
        string? restartError = null;
        var cancelled = false;

        try
        {
            foreach (var root in roots)
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                CleanDirectoryContentsSafe(root, ref freedBytes, ref removedFiles, ref skippedFiles, removeSelf: false, cancel);
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            if (stopResult.WasRunning)
            {
                restartError = TryStartServiceVerified(serviceName, TimeSpan.FromSeconds(10));
            }
        }

        if (cancelled)
        {
            var detail = restartError is null ? "Cancelled." : $"Cancelled. {restartError}";
            return new(target, HelperStatus.Cancelled, freedBytes, removedFiles, skippedFiles, detail);
        }

        if (restartError is not null)
        {
            return new(target, HelperStatus.Failed, freedBytes, removedFiles, skippedFiles, restartError);
        }

        return new(target, HelperStatus.Succeeded, freedBytes, removedFiles, skippedFiles);
    }

    private static void CleanDirectoryContentsSafe(
        string directory,
        ref long freedBytes,
        ref int removedFiles,
        ref int skippedFiles,
        bool removeSelf,
        CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();

        try
        {
            var attrs = File.GetAttributes(directory);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                skippedFiles++;
                return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            skippedFiles++;
            return;
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            skippedFiles++;
            files = [];
        }

        foreach (var file in files)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    skippedFiles++;
                    continue;
                }

                var size = Math.Max(0, info.Length);
                if ((info.Attributes & FileAttributes.ReadOnly) != 0)
                {
                    info.Attributes &= ~FileAttributes.ReadOnly;
                }

                File.Delete(file);
                freedBytes += size;
                removedFiles++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                skippedFiles++;
            }
        }

        string[] subDirs;
        try
        {
            subDirs = Directory.GetDirectories(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            skippedFiles++;
            subDirs = [];
        }

        foreach (var sub in subDirs)
        {
            CleanDirectoryContentsSafe(sub, ref freedBytes, ref removedFiles, ref skippedFiles, removeSelf: true, cancel);
        }

        if (removeSelf)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory, recursive: false);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static SystemCacheCleanResult RunDismComponentCleanup(SystemCacheTargetId target, CancellationToken cancel)
    {
        var dismPath = Path.Combine(Environment.SystemDirectory, "Dism.exe");
        if (!File.Exists(dismPath) || FileCleaner.HasReparsePointOnPath(dismPath))
        {
            return new(target, HelperStatus.NotFound, 0, 0, 0, "Dism.exe unavailable.");
        }

        var psi = new ProcessStartInfo(dismPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("/Online");
        psi.ArgumentList.Add("/Cleanup-Image");
        psi.ArgumentList.Add("/StartComponentCleanup");
        psi.ArgumentList.Add("/NoRestart");

        using var process = Process.Start(psi);
        if (process is null)
        {
            return new(target, HelperStatus.Failed, 0, 0, 0, "Failed to start Dism.exe.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            process.WaitForExitAsync(timeoutCts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return cancel.IsCancellationRequested
                ? new(target, HelperStatus.Cancelled, 0, 0, 0, "Cancelled.")
                : new(target, HelperStatus.Failed, 0, 0, 0, "DISM timed out.");
        }

        var code = process.ExitCode;
        return code is 0 or 3010
            ? new(target, HelperStatus.Succeeded, 0, 0, 0, code == 3010 ? "RebootRequired" : null)
            : new(target, HelperStatus.Failed, 0, 0, 0, $"DISM exit code {code}");
    }

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStartAccess = 0x0010;
    private const uint ServiceStopAccess = 0x0020;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceStateStopped = 0x00000001;
    private const uint ServiceStateRunning = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr service, out ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(IntPtr service, uint control, out ServiceStatus status);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartServiceW(IntPtr service, uint numServiceArgs, IntPtr serviceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    private static (bool ReadyToClean, bool WasRunning, bool StopRequested, string? Error) TryStopServiceVerified(string serviceName, TimeSpan timeout)
    {
        var scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            return (false, false, false, $"Cannot open Service Control Manager to inspect '{serviceName}'.");
        }

        try
        {
            var svc = OpenServiceW(scm, serviceName, ServiceQueryStatus | ServiceStopAccess);
            if (svc == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                // 1060 = ERROR_SERVICE_DOES_NOT_EXIST
                return err == 1060
                    ? (true, false, false, null)
                    : (false, false, false, $"Cannot open service '{serviceName}' (error {err}).");
            }

            try
            {
                if (!QueryServiceStatus(svc, out var status))
                {
                    return (false, false, false, $"Cannot query status of service '{serviceName}'.");
                }

                if (status.CurrentState == ServiceStateStopped)
                {
                    return (true, false, false, null);
                }

                var wasRunning = status.CurrentState == ServiceStateRunning;
                var stopRequested = false;
                if (wasRunning)
                {
                    if (!ControlService(svc, ServiceControlStop, out _))
                    {
                        return (false, true, false, $"Failed to send stop control to service '{serviceName}'.");
                    }

                    stopRequested = true;
                }

                var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
                while (Environment.TickCount64 < deadline)
                {
                    if (!QueryServiceStatus(svc, out status))
                    {
                        return (false, wasRunning, stopRequested, $"Lost status while stopping service '{serviceName}'.");
                    }

                    if (status.CurrentState == ServiceStateStopped)
                    {
                        return (true, wasRunning, stopRequested, null);
                    }

                    Thread.Sleep(200);
                }

                return (false, wasRunning, stopRequested, $"Timed out waiting for service '{serviceName}' to stop.");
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

    private static string? TryStartServiceVerified(string serviceName, TimeSpan timeout)
    {
        var scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            return $"Failed to open SCM to restart service '{serviceName}'.";
        }

        try
        {
            var svc = OpenServiceW(scm, serviceName, ServiceQueryStatus | ServiceStartAccess);
            if (svc == IntPtr.Zero)
            {
                return $"Failed to open service '{serviceName}' for restart.";
            }

            try
            {
                // If still transitioning out of StopPending, wait briefly before requesting start.
                var waitStopDeadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
                while (Environment.TickCount64 < waitStopDeadline)
                {
                    if (!QueryServiceStatus(svc, out var cur))
                    {
                        break;
                    }

                    if (cur.CurrentState is ServiceStateRunning or ServiceStateStartPending)
                    {
                        return null;
                    }

                    if (cur.CurrentState == ServiceStateStopped)
                    {
                        break;
                    }

                    Thread.Sleep(200);
                }

                if (!StartServiceW(svc, 0, IntPtr.Zero))
                {
                    var err = Marshal.GetLastWin32Error();
                    // 1056 = ERROR_SERVICE_ALREADY_RUNNING
                    if (err == 1056)
                    {
                        return null;
                    }

                    return $"Failed to restart service '{serviceName}' (error {err}).";
                }

                var startDeadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
                while (Environment.TickCount64 < startDeadline)
                {
                    if (QueryServiceStatus(svc, out var status)
                        && status.CurrentState is ServiceStateRunning or ServiceStateStartPending)
                    {
                        return null;
                    }

                    Thread.Sleep(200);
                }

                return $"Service '{serviceName}' did not return to running state after cleanup.";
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

    private const uint ServiceStateStartPending = 0x00000002;

    private static ThirdPartyServiceManager CreateElevatedServiceManager(bool forWrite)
    {
        var root = TrustedPuaRootDir;
        var dir = TrustedServiceBackupDir;
        var backupPath = Path.Combine(dir, "service-backups.json");

        if (FileCleaner.HasReparsePointOnPath(root)
            || FileCleaner.HasReparsePointOnPath(dir)
            || FileCleaner.HasReparsePointOnPath(backupPath))
        {
            throw new IOException("Trusted service backup path cannot be or sit beneath a link.");
        }

        if (forWrite)
        {
            FileCleaner.RestrictDirectoryToAdminsReadByUsers(root);
            FileCleaner.RestrictDirectoryToAdminsReadByUsers(dir);
            if (!FileCleaner.IsPathAdminProtected(root) || !FileCleaner.IsPathAdminProtected(dir))
            {
                throw new UnauthorizedAccessException("Trusted service backup directory is not admin-protected.");
            }
        }
        else
        {
            if (!FileCleaner.IsPathAdminProtected(root)
                || !FileCleaner.IsPathAdminProtected(dir)
                || (File.Exists(backupPath) && !FileCleaner.IsPathAdminProtected(backupPath, requireProtectedDacl: false)))
            {
                throw new UnauthorizedAccessException("Trusted service backup file or directory failed admin ACL validation.");
            }
        }

        return new ThirdPartyServiceManager(new ServiceBackupStore(backupPath));
    }

    public ServiceActionResult DisableThirdPartyService(string serviceName, CancellationToken cancel = default)
    {
        try
        {
            return CreateElevatedServiceManager(forWrite: true).DisableService(serviceName, cancel);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(false, serviceName, null, null, $"Backup store rejected: {e.Message}");
        }
    }

    public ServiceActionResult RestoreThirdPartyService(string serviceName, CancellationToken cancel = default)
    {
        try
        {
            return CreateElevatedServiceManager(forWrite: false).RestoreService(serviceName, cancel);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(false, serviceName, null, null, $"Backup store rejected: {e.Message}");
        }
    }

    public RepairExecutionResult RunRepairAction(RepairActionId actionId, CancellationToken cancel = default)
    {
        if (!RepairBoxCatalog.IsValidAction(actionId))
        {
            return new(actionId, RepairExecutionStatus.Rejected, -1, "Invalid repair action.", "", Error: "Rejected.");
        }

        return new WindowsRepairExecutor().ExecuteAsync(actionId, cancel).GetAwaiter().GetResult();
    }

    private const string MachineEnvironmentSubKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string PathValueName = "Path";

    private static void EnsureTrustedBackupDirectory(string dir, string? filePath, bool forWrite)
    {
        var root = TrustedPuaRootDir;
        if (FileCleaner.HasReparsePointOnPath(root)
            || FileCleaner.HasReparsePointOnPath(dir)
            || (filePath is not null && FileCleaner.HasReparsePointOnPath(filePath)))
        {
            throw new IOException("Trusted backup path cannot be or sit beneath a reparse point.");
        }

        if (forWrite)
        {
            FileCleaner.RestrictDirectoryToAdminsReadByUsers(root);
            FileCleaner.RestrictDirectoryToAdminsReadByUsers(dir);
        }

        if (!FileCleaner.IsPathAdminProtected(root) || !FileCleaner.IsPathAdminProtected(dir))
        {
            throw new UnauthorizedAccessException("Trusted backup directory failed admin ACL validation.");
        }

        // Individual backup files inherit the protected DACL from their parent directory.
        if (filePath is not null
            && File.Exists(filePath)
            && !FileCleaner.IsPathAdminProtected(filePath, requireProtectedDacl: false))
        {
            throw new UnauthorizedAccessException("Trusted backup file failed admin ACL validation.");
        }
    }

    private static string? ReadMachinePathRaw()
    {
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(MachineEnvironmentSubKey, writable: false);
        return key?.GetValue(PathValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    private static void WriteMachinePathRaw(string rawPath)
    {
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(MachineEnvironmentSubKey, writable: true)
            ?? throw new IOException($"Registry key '{MachineEnvironmentSubKey}' could not be opened for write.");
        var kind = rawPath.Contains('%', StringComparison.Ordinal)
            ? RegistryValueKind.ExpandString
            : RegistryValueKind.String;
        key.SetValue(PathValueName, rawPath, kind);
    }

    public (HelperStatus Status, EnvPathRollbackResult Result, string? BackupId) ApplyMachineEnvPath(string newRawPath) =>
        ApplyMachineEnvPath(newRawPath, expectedOriginalHash: null);

    public (HelperStatus Status, EnvPathRollbackResult Result, string? BackupId) ApplyMachineEnvPath(string newRawPath, string? expectedOriginalHash)
    {
        if (!HelperRequest.IsValidEnvPathValue(newRawPath))
        {
            return (HelperStatus.Rejected, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, "Invalid machine PATH value."), null);
        }

        if (expectedOriginalHash is not null)
        {
            var currentRaw = ReadMachinePathRaw() ?? string.Empty;
            var actualHash = UserEnvPathEngine.ComputeRawHash(currentRaw);
            if (!string.Equals(actualHash, expectedOriginalHash, StringComparison.OrdinalIgnoreCase))
            {
                return (HelperStatus.VerifyFailed, new EnvPathRollbackResult(false, EnvPathScope.Machine, currentRaw, "Machine PATH changed externally since approval."), null);
            }
        }

        var dir = TrustedEnvPathBackupDir;
        var backupFile = Path.Combine(dir, "machine-path-backups.json");
        try
        {
            EnsureTrustedBackupDirectory(dir, backupFile, forWrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (HelperStatus.Failed, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, $"Backup store rejected: {e.Message}"), null);
        }

        var envManager = new EnvPathManager(
            readPath: scope => scope == EnvPathScope.Machine ? ReadMachinePathRaw() : null,
            writePath: (scope, value) =>
            {
                if (scope != EnvPathScope.Machine)
                {
                    throw new UnauthorizedAccessException("Helper may modify only Machine PATH.");
                }

                WriteMachinePathRaw(value);
            });

        var backup = envManager.CreateBackup(EnvPathScope.Machine, backupFile, "Before ApplyMachineEnvPath");
        if (!backup.Succeeded || backup.Record is null)
        {
            return (HelperStatus.Failed, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, $"Backup failed: {backup.Error}"), null);
        }

        try
        {
            WriteMachinePathRaw(newRawPath);
            var readBack = ReadMachinePathRaw() ?? string.Empty;
            if (!string.Equals(readBack, newRawPath, StringComparison.Ordinal))
            {
                return (HelperStatus.VerifyFailed, new EnvPathRollbackResult(false, EnvPathScope.Machine, readBack, "Machine PATH read-back mismatch."), backup.Record.BackupId);
            }

            return (HelperStatus.Succeeded, new EnvPathRollbackResult(true, EnvPathScope.Machine, readBack), backup.Record.BackupId);
        }
        catch (UnauthorizedAccessException ex)
        {
            return (HelperStatus.AccessDenied, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, ex.Message), backup.Record.BackupId);
        }
        catch (Exception ex) when (ex is IOException or System.Security.SecurityException)
        {
            return (HelperStatus.Failed, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, ex.Message), backup.Record.BackupId);
        }
    }

    public (HelperStatus Status, EnvPathRollbackResult Result) RestoreMachineEnvPath(string backupId)
    {
        if (!HelperRequest.IsSafeBackupId(backupId))
        {
            return (HelperStatus.Rejected, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, "Invalid backup identifier."));
        }

        var dir = TrustedEnvPathBackupDir;
        var backupFile = Path.Combine(dir, "machine-path-backups.json");
        try
        {
            EnsureTrustedBackupDirectory(dir, backupFile, forWrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (HelperStatus.Failed, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, $"Backup store rejected: {e.Message}"));
        }

        if (!File.Exists(backupFile))
        {
            return (HelperStatus.NotFound, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, "Machine PATH backup store does not exist."));
        }

        var envManager = new EnvPathManager(
            readPath: scope => scope == EnvPathScope.Machine ? ReadMachinePathRaw() : null,
            writePath: (scope, value) =>
            {
                if (scope != EnvPathScope.Machine)
                {
                    throw new UnauthorizedAccessException("Helper may restore only Machine PATH.");
                }

                WriteMachinePathRaw(value);
            });

        if (!envManager.TryLoadBackups(backupFile, out var records, out var loadError))
        {
            return (HelperStatus.Failed, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, $"Invalid backup store: {loadError}"));
        }

        var match = records.FirstOrDefault(r => string.Equals(r.BackupId, backupId, StringComparison.Ordinal));
        if (match is null)
        {
            return (HelperStatus.NotFound, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, $"Backup ID '{backupId}' was not found."));
        }

        if (match.Scope != EnvPathScope.Machine)
        {
            return (HelperStatus.Rejected, new EnvPathRollbackResult(false, EnvPathScope.Machine, null, "Backup record scope is not Machine."));
        }

        var rollback = envManager.Rollback(backupFile, backupId);
        if (!rollback.Succeeded)
        {
            return (HelperStatus.Failed, rollback);
        }

        var readBack = ReadMachinePathRaw() ?? string.Empty;
        if (!string.Equals(readBack, rollback.RestoredRawPath, StringComparison.Ordinal))
        {
            return (HelperStatus.VerifyFailed, new EnvPathRollbackResult(false, EnvPathScope.Machine, readBack, "Machine PATH restore read-back mismatch."));
        }

        return (HelperStatus.Succeeded, new EnvPathRollbackResult(true, EnvPathScope.Machine, readBack));
    }

    public (HelperStatus Status, HostsSaveResult Result) SaveHostsFile(string content, bool allowCriticalDomains)
    {
        if (content is null || content.Length > HelperRequest.MaxHostsContentChars || content.Contains('\0'))
        {
            return (HelperStatus.Rejected, new HostsSaveResult(false, null, [], "Invalid hosts file content."));
        }

        var dir = TrustedHostsBackupDir;
        var hostsPath = HostsEditorManager.DefaultHostsFilePath;
        if (FileCleaner.HasReparsePointOnPath(hostsPath))
        {
            return (HelperStatus.Rejected, new HostsSaveResult(false, null, [], "Hosts file path contains a reparse point."));
        }

        try
        {
            EnsureTrustedBackupDirectory(dir, null, forWrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (HelperStatus.Failed, new HostsSaveResult(false, null, [], $"Hosts backup store rejected: {e.Message}"));
        }

        var manager = new HostsEditorManager(hostsPath, dir);
        var parsed = HostsEditorManager.Parse(content);
        var result = manager.Save(parsed, createBackupFirst: true, allowCriticalDomains: allowCriticalDomains);
        if (result.Succeeded)
        {
            return (HelperStatus.Succeeded, result);
        }

        var status = result.Error is not null && result.Error.Contains("blocked", StringComparison.OrdinalIgnoreCase)
            ? HelperStatus.Rejected
            : HelperStatus.Failed;
        return (status, result);
    }

    public (HelperStatus Status, HostsSaveResult Result) RestoreHostsSnapshot(string snapshotId, bool allowCriticalDomains)
    {
        if (!HelperRequest.IsSafeBackupId(snapshotId))
        {
            return (HelperStatus.Rejected, new HostsSaveResult(false, null, [], "Invalid hosts snapshot identifier."));
        }

        var dir = TrustedHostsBackupDir;
        var hostsPath = HostsEditorManager.DefaultHostsFilePath;
        if (FileCleaner.HasReparsePointOnPath(hostsPath))
        {
            return (HelperStatus.Rejected, new HostsSaveResult(false, null, [], "Hosts file path contains a reparse point."));
        }

        string snapshotPath;
        try
        {
            var fullDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            snapshotPath = Path.GetFullPath(Path.Combine(fullDir, snapshotId + ".bak"));
            if (!snapshotPath.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return (HelperStatus.Rejected, new HostsSaveResult(false, null, [], "Snapshot path escapes the trusted backup directory."));
            }

            EnsureTrustedBackupDirectory(dir, snapshotPath, forWrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (HelperStatus.Failed, new HostsSaveResult(false, null, [], $"Hosts backup store rejected: {e.Message}"));
        }

        if (!File.Exists(snapshotPath))
        {
            return (HelperStatus.NotFound, new HostsSaveResult(false, null, [], $"Snapshot '{snapshotId}' was not found."));
        }

        var manager = new HostsEditorManager(hostsPath, dir);
        var result = manager.RestoreSnapshot(snapshotId, createBackupBeforeRestore: true, allowCriticalDomains: allowCriticalDomains);
        if (result.Succeeded)
        {
            return (HelperStatus.Succeeded, result);
        }

        var status = result.Error is not null && result.Error.Contains("blocked", StringComparison.OrdinalIgnoreCase)
            ? HelperStatus.Rejected
            : HelperStatus.Failed;
        return (status, result);
    }

    public DefenderPolicyChangeResult ApplyDefenderPolicy(
        DefenderPolicyActionKind action,
        string? target,
        int? modeValue,
        DefenderExclusionKind? exclusionKind,
        string? backupId,
        CancellationToken cancel = default)
    {
        var dir = TrustedDefenderBackupDir;
        string? resolvedBackupPath = null;

        try
        {
            if (action == DefenderPolicyActionKind.RollbackBackup)
            {
                if (!HelperRequest.IsSafeBackupId(backupId))
                {
                    return new(DefenderPolicyChangeStatus.InvalidInput, backupId ?? "", ErrorMessage: "Invalid Defender backup identifier.");
                }

                var fullDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                resolvedBackupPath = Path.GetFullPath(Path.Combine(fullDir, backupId!));
                if (!resolvedBackupPath.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return new(DefenderPolicyChangeStatus.InvalidInput, backupId!, ErrorMessage: "Backup path escapes DefenderBackups.");
                }

                EnsureTrustedBackupDirectory(dir, resolvedBackupPath, forWrite: false);
                if (!File.Exists(resolvedBackupPath))
                {
                    return new(DefenderPolicyChangeStatus.InvalidInput, backupId!, ErrorMessage: "Defender backup file was not found.");
                }
            }
            else
            {
                EnsureTrustedBackupDirectory(dir, null, forWrite: true);
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            return new(DefenderPolicyChangeStatus.AccessDenied, target ?? backupId ?? action.ToString(), ErrorMessage: ex.Message);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return new(DefenderPolicyChangeStatus.BackupFailed, target ?? backupId ?? action.ToString(), ErrorMessage: ex.Message);
        }

        var manager = new DefenderPolicyManager(dir);
        return action switch
        {
            DefenderPolicyActionKind.SetAsrRule => manager.SetAsrRuleModeAsync(target!, AsrCatalog.ParseMode(modeValue), cancel).GetAwaiter().GetResult(),
            DefenderPolicyActionKind.SetCfaMode => manager.SetCfaModeAsync(CfaPolicy.ParseMode(modeValue), cancel).GetAwaiter().GetResult(),
            DefenderPolicyActionKind.AddCfaProtectedFolder => manager.AddCfaProtectedFolderAsync(target!, cancel).GetAwaiter().GetResult(),
            DefenderPolicyActionKind.RemoveCfaProtectedFolder => manager.RemoveCfaProtectedFolderAsync(target!, cancel).GetAwaiter().GetResult(),
            DefenderPolicyActionKind.AddCfaAllowedApp => manager.AddCfaAllowedAppAsync(target!, cancel).GetAwaiter().GetResult(),
            DefenderPolicyActionKind.RemoveCfaAllowedApp => manager.RemoveCfaAllowedAppAsync(target!, cancel).GetAwaiter().GetResult(),
            DefenderPolicyActionKind.RemoveExclusion => manager.RemoveExclusionAsync(exclusionKind!.Value, target!, cancel).GetAwaiter().GetResult(),
            DefenderPolicyActionKind.RollbackBackup => manager.RollbackFromBackupAsync(resolvedBackupPath!, cancel).GetAwaiter().GetResult(),
            _ => new(DefenderPolicyChangeStatus.InvalidInput, action.ToString(), ErrorMessage: "Unsupported Defender policy action."),
        };
    }
}
