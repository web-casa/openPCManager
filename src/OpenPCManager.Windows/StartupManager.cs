using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using OpenPCManager.Core.Startup;

namespace OpenPCManager.Windows;

/// <summary>
/// Reads startup items across current-user and machine locations, and modifies ONLY current-user
/// entries via reversible Windows mechanisms (<c>StartupApproved</c> or Task <c>Enabled</c>).
/// </summary>
public sealed class StartupManager : IStartupReader, IStartupWriter
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceSubKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string WowRunSubKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedFolderSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    private const int TaskTriggerLogon = 9;
    private const int TaskRunLevelHighest = 1;

    public IReadOnlyList<StartupEntry> ListAll()
    {
        var list = new List<StartupEntry>();
        var approvedRun = ReadApprovedMap(ApprovedRunSubKey);
        var approvedFolder = ReadApprovedMap(ApprovedFolderSubKey);

        ReadRegistryRun(list, Registry.CurrentUser, RunSubKey, StartupSourceKind.RegistryCurrentUserRun, StartupScope.CurrentUser, approvedRun, @"HKCU\" + RunSubKey);
        ReadRegistryRun(list, Registry.CurrentUser, RunOnceSubKey, StartupSourceKind.RegistryCurrentUserRunOnce, StartupScope.CurrentUser, approvedRun, @"HKCU\" + RunOnceSubKey);
        ReadStartupFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupSourceKind.StartupFolderCurrentUser, StartupScope.CurrentUser, approvedFolder);
        ReadScheduledTasks(list);

        // Machine-wide entries are strictly read-only until Helper ships in Stage 4 Milestone 2.
        ReadRegistryRun(list, Registry.LocalMachine, RunSubKey, StartupSourceKind.RegistryMachineRun, StartupScope.Machine, null, @"HKLM\" + RunSubKey);
        ReadRegistryRun(list, Registry.LocalMachine, WowRunSubKey, StartupSourceKind.RegistryMachineRun, StartupScope.Machine, null, @"HKLM\" + WowRunSubKey);
        ReadStartupFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupSourceKind.StartupFolderMachine, StartupScope.Machine, null);

        return list;
    }

    public bool TryReadApprovedBytes(StartupSourceKind source, string valueName, out byte[]? priorBytes)
    {
        priorBytes = null;
        var subKey = ApprovedSubKeyFor(source);
        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        if (key?.GetValue(valueName) is byte[] bytes)
        {
            priorBytes = bytes;
            return true;
        }

        return false;
    }

    public void WriteApprovedBytes(StartupSourceKind source, string valueName, byte[]? bytes)
    {
        var subKey = ApprovedSubKeyFor(source);
        using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true)
            ?? throw new UnauthorizedAccessException($"Cannot open HKCU\\{subKey} for writing.");
        if (bytes is null)
        {
            key.DeleteValue(valueName, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(valueName, bytes, RegistryValueKind.Binary);
        }
    }

    public bool TryReadTaskEnabled(string taskPath, out bool enabled)
    {
        enabled = false;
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

    public void WriteTaskEnabled(string taskPath, bool enabled)
    {
        if (taskPath.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("System scheduled tasks cannot be modified.");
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
                    if (!IsCurrentUserWritableTask(task))
                    {
                        throw new UnauthorizedAccessException("This scheduled task requires administrator rights.");
                    }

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

    private static string ApprovedSubKeyFor(StartupSourceKind source) => source switch
    {
        StartupSourceKind.RegistryCurrentUserRun or StartupSourceKind.RegistryCurrentUserRunOnce => ApprovedRunSubKey,
        StartupSourceKind.StartupFolderCurrentUser => ApprovedFolderSubKey,
        _ => throw new UnauthorizedAccessException("Only current-user startup entries can be modified."),
    };

    private static Dictionary<string, byte[]> ReadApprovedMap(string subKey)
    {
        var map = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            if (key is null)
            {
                return map;
            }

            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is byte[] bytes)
                {
                    map[name] = bytes;
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }

        return map;
    }

    private static void ReadRegistryRun(
        List<StartupEntry> list, RegistryKey root, string subKey, StartupSourceKind source,
        StartupScope scope, Dictionary<string, byte[]>? approved, string location)
    {
        try
        {
            using var key = root.OpenSubKey(subKey, writable: false);
            if (key is null)
            {
                return;
            }

            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var command = key.GetValue(name)?.ToString() ?? "";
                var state = approved is not null && approved.TryGetValue(name, out var bytes)
                    ? StartupPolicy.ParseApprovedState(bytes)
                    : StartupEntryState.Enabled;
                var isProtected = StartupPolicy.IsProtected(source, name, command, null);
                var requiresElevation = scope == StartupScope.Machine;
                var id = StartupPolicy.MakeId(source, location, name);
                list.Add(new(id, name, command, source, scope, state, isProtected, requiresElevation, location, name));
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }
    }

    private static void ReadStartupFolder(
        List<StartupEntry> list, string folder, StartupSourceKind source,
        StartupScope scope, Dictionary<string, byte[]>? approved)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return;
        }

        try
        {
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                var state = approved is not null && approved.TryGetValue(name, out var bytes)
                    ? StartupPolicy.ParseApprovedState(bytes)
                    : StartupEntryState.Enabled;
                var display = Path.GetFileNameWithoutExtension(name);
                var isProtected = StartupPolicy.IsProtected(source, display, file, null);
                var requiresElevation = scope == StartupScope.Machine;
                var id = StartupPolicy.MakeId(source, folder, name);
                list.Add(new(id, display, file, source, scope, state, isProtected, requiresElevation, folder, name));
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
        }
    }

    private static void ReadScheduledTasks(List<StartupEntry> list)
    {
        object? service = null;
        try
        {
            service = ConnectTaskService();
            if (service is null)
            {
                return;
            }

            dynamic root = ((dynamic)service).GetFolder("\\");
            try
            {
                WalkTaskFolder(root, list);
            }
            finally
            {
                ReleaseCom(root);
            }
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException)
        {
        }
        finally
        {
            ReleaseCom(service);
        }
    }

    private static void WalkTaskFolder(dynamic folder, List<StartupEntry> list)
    {
        string folderPath;
        try
        {
            folderPath = (string)folder.Path;
        }
        catch (COMException)
        {
            return;
        }

        if (folderPath.StartsWith(@"\Microsoft\Windows", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        object? tasksObj = null;
        try
        {
            tasksObj = folder.GetTasks(0);
            dynamic tasks = tasksObj;
            var count = (int)tasks.Count;
            for (var i = 1; i <= count; i++)
            {
                object? taskObj = null;
                try
                {
                    taskObj = tasks[i];
                    dynamic task = taskObj;
                    if (!HasLogonTrigger(task))
                    {
                        continue;
                    }

                    var taskPath = (string)task.Path;
                    var taskName = (string)task.Name;
                    var enabled = (bool)task.Enabled;
                    var writableByCurrentUser = IsCurrentUserWritableTask(task);
                    var source = writableByCurrentUser
                        ? StartupSourceKind.ScheduledTaskCurrentUser
                        : StartupSourceKind.ScheduledTaskMachine;
                    var scope = writableByCurrentUser ? StartupScope.CurrentUser : StartupScope.Machine;
                    var isProtected = StartupPolicy.IsProtected(source, taskName, taskPath, taskPath);
                    var id = StartupPolicy.MakeId(source, folderPath, taskName);
                    list.Add(new(
                        id,
                        taskName,
                        taskPath,
                        source,
                        scope,
                        enabled ? StartupEntryState.Enabled : StartupEntryState.Disabled,
                        isProtected,
                        !writableByCurrentUser,
                        folderPath,
                        taskName,
                        taskPath));
                }
                catch (COMException)
                {
                }
                finally
                {
                    ReleaseCom(taskObj);
                }
            }
        }
        catch (COMException)
        {
        }
        finally
        {
            ReleaseCom(tasksObj);
        }

        object? subFoldersObj = null;
        try
        {
            subFoldersObj = folder.GetFolders(0);
            dynamic subFolders = subFoldersObj;
            var count = (int)subFolders.Count;
            for (var i = 1; i <= count; i++)
            {
                object? subObj = null;
                try
                {
                    subObj = subFolders[i];
                    WalkTaskFolder((dynamic)subObj, list);
                }
                catch (COMException)
                {
                }
                finally
                {
                    ReleaseCom(subObj);
                }
            }
        }
        catch (COMException)
        {
        }
        finally
        {
            ReleaseCom(subFoldersObj);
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
                    if ((int)((dynamic)triggerObj).Type == TaskTriggerLogon)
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

    private static bool IsCurrentUserWritableTask(dynamic task)
    {
        object? defObj = null;
        object? principalObj = null;
        try
        {
            defObj = task.Definition;
            principalObj = ((dynamic)defObj).Principal;
            dynamic principal = principalObj;
            var runLevel = (int)principal.RunLevel;
            if (runLevel == TaskRunLevelHighest)
            {
                return false;
            }

            var userId = (string?)principal.UserId ?? "";
            var currentSid = WindowsIdentity.GetCurrent().User?.Value ?? "";
            var currentName = WindowsIdentity.GetCurrent().Name ?? "";
            var shortName = Environment.UserName;
            return userId.Length > 0
                && (userId.Equals(currentSid, StringComparison.OrdinalIgnoreCase)
                    || userId.Equals(currentName, StringComparison.OrdinalIgnoreCase)
                    || userId.Equals(shortName, StringComparison.OrdinalIgnoreCase));
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            ReleaseCom(principalObj);
            ReleaseCom(defObj);
        }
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
