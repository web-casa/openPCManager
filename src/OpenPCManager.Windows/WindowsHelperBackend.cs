using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenPCManager.Core;
using OpenPCManager.Core.Helper;
using OpenPCManager.Core.Startup;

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

    private const string PuaBackupFileName = "pua-original.json";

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

            return true;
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
}
