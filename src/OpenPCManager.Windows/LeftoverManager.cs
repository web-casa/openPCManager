using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using OpenPCManager.Core.Leftovers;

namespace OpenPCManager.Windows;

/// <summary>
/// Scans broken context-menu items, Run entries, non-Microsoft Scheduled Tasks and non-svchost
/// Win32 Services whose target executables are confirmed missing on fixed local drives.
/// Writes ONLY current-user registry keys/values via <see cref="IUserLeftoverWriter"/>.
/// </summary>
public sealed class LeftoverManager : ILeftoverReader, IUserLeftoverWriter
{
    private static readonly string[] ContextMenuShellPaths =
    [
        @"Software\Classes\*\shell",
        @"Software\Classes\Directory\shell",
        @"Software\Classes\Directory\Background\shell",
    ];

    private static readonly string[] RunSubKeys =
    [
        @"Software\Microsoft\Windows\CurrentVersion\Run",
        @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
    ];

    private const string WowRunSubKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    internal const string ServicesSubKey = @"SYSTEM\CurrentControlSet\Services";

    public IReadOnlyList<LeftoverItem> ListAll()
    {
        var list = new List<LeftoverItem>();
        var runningPaths = ReadRunningProcessPaths();

        // Current-user leftovers (eligible for default selection & direct reversible removal)
        ScanContextMenus(list, Registry.CurrentUser, "HKCU", LeftoverKind.ContextMenuCurrentUser, LeftoverScope.CurrentUser, requiresElevation: false, runningPaths);
        foreach (var subKey in RunSubKeys)
        {
            ScanRunKey(list, Registry.CurrentUser, "HKCU", subKey, LeftoverKind.StartupRunCurrentUser, LeftoverScope.CurrentUser, requiresElevation: false, runningPaths);
        }

        // Machine-wide leftovers (managed via OpenPCManager.Helper on installed builds; read-only on portable builds)
        ScanContextMenus(list, Registry.LocalMachine, "HKLM", LeftoverKind.ContextMenuMachine, LeftoverScope.Machine, requiresElevation: true, runningPaths);
        ScanRunKey(list, Registry.LocalMachine, "HKLM", RunSubKeys[0], LeftoverKind.StartupRunMachine, LeftoverScope.Machine, requiresElevation: true, runningPaths);
        ScanRunKey(list, Registry.LocalMachine, "HKLM", WowRunSubKey, LeftoverKind.StartupRunMachine, LeftoverScope.Machine, requiresElevation: true, runningPaths);
        ScanBrokenScheduledTasks(list, runningPaths);
        ScanBrokenServices(list, runningPaths);

        return list
            .OrderBy(i => i.RequiresElevation)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public TargetCheckOutcome VerifyTargetStillMissing(LeftoverItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return LeftoverPolicy.EvaluateMissingTarget(
            item.MissingTarget,
            IsFixedDriveReady,
            HasReparsePointOnExistingAncestors,
            ProbeFileExistence,
            ReadRunningProcessPaths());
    }

    public bool TrySnapshotKey(string subKey, out RegistryKeySnapshot? snapshot)
    {
        snapshot = null;
        if (!LeftoverPolicy.IsSafeUserContextMenuSubKey(subKey))
        {
            return false;
        }

        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        if (key is null)
        {
            return false;
        }

        snapshot = SnapshotKeyRecursive(key, "");
        return true;
    }

    public bool TrySnapshotRunValue(string subKey, string valueName, out RegistryValueSnapshot? snapshot)
    {
        snapshot = null;
        if (!LeftoverPolicy.IsSafeUserRunSubKey(subKey) || string.IsNullOrEmpty(valueName))
        {
            return false;
        }

        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        if (key is null || !key.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var kind = key.GetValueKind(valueName);
        var val = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        snapshot = EncodeValue(valueName, kind, val);
        return snapshot is not null;
    }

    public bool KeyExists(string subKey)
    {
        if (!LeftoverPolicy.IsSafeUserContextMenuSubKey(subKey))
        {
            return false;
        }

        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        return key is not null;
    }

    public bool RunValueExists(string subKey, string valueName)
    {
        if (!LeftoverPolicy.IsSafeUserRunSubKey(subKey) || string.IsNullOrEmpty(valueName))
        {
            return false;
        }

        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        return key is not null && key.GetValueNames().Contains(valueName, StringComparer.OrdinalIgnoreCase);
    }

    public void DeleteKeyTree(string subKey)
    {
        if (!LeftoverPolicy.IsSafeUserContextMenuSubKey(subKey))
        {
            throw new UnauthorizedAccessException("Unsafe registry path.");
        }

        Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
    }

    public void DeleteRunValue(string subKey, string valueName)
    {
        if (!LeftoverPolicy.IsSafeUserRunSubKey(subKey) || string.IsNullOrEmpty(valueName))
        {
            throw new UnauthorizedAccessException("Unsafe registry Run path.");
        }

        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }

    public void RestoreKey(string subKey, RegistryKeySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!LeftoverPolicy.IsSafeUserContextMenuSubKey(subKey))
        {
            throw new UnauthorizedAccessException("Unsafe registry path.");
        }

        using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true)
            ?? throw new IOException($"Cannot recreate HKCU\\{subKey}.");
        RestoreKeyRecursive(key, snapshot);
    }

    public void RestoreRunValue(string subKey, RegistryValueSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!LeftoverPolicy.IsSafeUserRunSubKey(subKey) || string.IsNullOrEmpty(snapshot.Name))
        {
            throw new UnauthorizedAccessException("Unsafe registry Run path.");
        }

        using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true)
            ?? throw new IOException($"Cannot open HKCU\\{subKey}.");
        WriteDecodedValue(key, snapshot);
    }

    private static void ScanContextMenus(
        List<LeftoverItem> list, RegistryKey root, string rootName,
        LeftoverKind kind, LeftoverScope scope, bool requiresElevation, HashSet<string> runningPaths)
    {
        foreach (var shellPath in ContextMenuShellPaths)
        {
            try
            {
                using var shell = root.OpenSubKey(shellPath, writable: false);
                if (shell is null)
                {
                    continue;
                }

                foreach (var verb in shell.GetSubKeyNames())
                {
                    var fullSubKey = $@"{shellPath}\{verb}";
                    try
                    {
                        using var verbKey = shell.OpenSubKey(verb, writable: false);
                        using var cmdKey = verbKey?.OpenSubKey("command", writable: false);
                        var rawCmd = cmdKey?.GetValue(null, null, RegistryValueOptions.None) as string;
                        if (string.IsNullOrWhiteSpace(rawCmd))
                        {
                            continue;
                        }

                        var display = (verbKey?.GetValue("MUIVerb") as string)
                            ?? (verbKey?.GetValue(null) as string)
                            ?? verb;
                        if (LeftoverPolicy.IsProtectedTargetOrName(verb, rawCmd)
                            || LeftoverPolicy.IsProtectedTargetOrName(display, rawCmd))
                        {
                            continue;
                        }

                        if (!LeftoverPolicy.TryExtractExecutableTarget(rawCmd, ExpandEnv, out var target) || target is null)
                        {
                            continue;
                        }

                        if (LeftoverPolicy.EvaluateMissingTarget(target, IsFixedDriveReady, HasReparsePointOnExistingAncestors, ProbeFileExistence, runningPaths)
                            != TargetCheckOutcome.ConfirmedMissing)
                        {
                            continue;
                        }

                        var location = $@"{rootName}\{fullSubKey}";
                        var id = LeftoverPolicy.MakeId(kind, location, target);
                        list.Add(new LeftoverItem(
                            id, display, kind, scope, requiresElevation,
                            location, target, "target_missing", rootName, fullSubKey));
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

    private static void ScanRunKey(
        List<LeftoverItem> list, RegistryKey root, string rootName, string subKey,
        LeftoverKind kind, LeftoverScope scope, bool requiresElevation, HashSet<string> runningPaths)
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

                var rawCmd = key.GetValue(name, null, RegistryValueOptions.None)?.ToString();
                if (string.IsNullOrWhiteSpace(rawCmd) || LeftoverPolicy.IsProtectedTargetOrName(name, rawCmd))
                {
                    continue;
                }

                if (!LeftoverPolicy.TryExtractExecutableTarget(rawCmd, ExpandEnv, out var target) || target is null)
                {
                    continue;
                }

                if (LeftoverPolicy.EvaluateMissingTarget(target, IsFixedDriveReady, HasReparsePointOnExistingAncestors, ProbeFileExistence, runningPaths)
                    != TargetCheckOutcome.ConfirmedMissing)
                {
                    continue;
                }

                var location = $@"{rootName}\{subKey}\{name}";
                var id = LeftoverPolicy.MakeId(kind, location, target);
                list.Add(new LeftoverItem(
                    id, name, kind, scope, requiresElevation,
                    location, target, "target_missing", rootName, subKey, ValueName: name));
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }
    }

    private static void ScanBrokenScheduledTasks(List<LeftoverItem> list, HashSet<string> runningPaths)
    {
        object? service = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null)
            {
                return;
            }

            service = Activator.CreateInstance(type);
            if (service is null)
            {
                return;
            }

            ((dynamic)service).Connect();
            dynamic root = ((dynamic)service).GetFolder("\\");
            try
            {
                WalkTasks(root, list, runningPaths);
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

    private static void WalkTasks(dynamic folder, List<LeftoverItem> list, HashSet<string> runningPaths)
    {
        string folderPath;
        try { folderPath = (string)folder.Path; }
        catch (COMException) { return; }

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
                object? defObj = null;
                object? actionsObj = null;
                try
                {
                    taskObj = tasks[i];
                    dynamic task = taskObj;
                    if (!(bool)task.Enabled)
                    {
                        continue;
                    }

                    var taskPath = (string)task.Path;
                    var taskName = (string)task.Name;
                    defObj = task.Definition;
                    actionsObj = ((dynamic)defObj).Actions;
                    dynamic actions = actionsObj;
                    if ((int)actions.Count != 1)
                    {
                        continue;
                    }

                    object? actionObj = null;
                    try
                    {
                        actionObj = actions[1];
                        dynamic action = actionObj;
                        if ((int)action.Type != 0) // TASK_ACTION_EXEC
                        {
                            continue;
                        }

                        var rawPath = (string?)action.Path;
                        if (string.IsNullOrWhiteSpace(rawPath) || LeftoverPolicy.IsProtectedTargetOrName(taskName, rawPath, taskPath))
                        {
                            continue;
                        }

                        if (!LeftoverPolicy.TryExtractExecutableTarget(rawPath, ExpandEnv, out var target) || target is null)
                        {
                            continue;
                        }

                        if (LeftoverPolicy.EvaluateMissingTarget(target, IsFixedDriveReady, HasReparsePointOnExistingAncestors, ProbeFileExistence, runningPaths)
                            != TargetCheckOutcome.ConfirmedMissing)
                        {
                            continue;
                        }

                        var id = LeftoverPolicy.MakeId(LeftoverKind.ScheduledTaskMachine, taskPath, target);
                        list.Add(new LeftoverItem(
                            id, taskName, LeftoverKind.ScheduledTaskMachine, LeftoverScope.Machine,
                            RequiresElevation: true, taskPath, target, "target_missing",
                            "TaskScheduler", taskPath, TaskPath: taskPath));
                    }
                    finally
                    {
                        ReleaseCom(actionObj);
                    }
                }
                catch (COMException)
                {
                }
                finally
                {
                    ReleaseCom(actionsObj);
                    ReleaseCom(defObj);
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

        object? subsObj = null;
        try
        {
            subsObj = folder.GetFolders(0);
            dynamic subs = subsObj;
            var count = (int)subs.Count;
            for (var i = 1; i <= count; i++)
            {
                object? subObj = null;
                try
                {
                    subObj = subs[i];
                    WalkTasks((dynamic)subObj, list, runningPaths);
                }
                catch (COMException) { }
                finally { ReleaseCom(subObj); }
            }
        }
        catch (COMException) { }
        finally { ReleaseCom(subsObj); }
    }

    private static void ScanBrokenServices(List<LeftoverItem> list, HashSet<string> runningPaths)
    {
        try
        {
            using var services = Registry.LocalMachine.OpenSubKey(ServicesSubKey, writable: false);
            if (services is null)
            {
                return;
            }

            foreach (var serviceName in services.GetSubKeyNames())
            {
                try
                {
                    using var svc = services.OpenSubKey(serviceName, writable: false);
                    if (svc is null)
                    {
                        continue;
                    }

                    // Only Win32 own/share services (never drivers). Already-disabled services (Start == 4) are skipped.
                    var type = svc.GetValue("Type") as int?;
                    var start = svc.GetValue("Start") as int?;
                    if (type is not (0x10 or 0x20) || start is null or 4)
                    {
                        continue;
                    }

                    var rawImage = svc.GetValue("ImagePath", null, RegistryValueOptions.None) as string;
                    var display = (svc.GetValue("DisplayName") as string) ?? serviceName;
                    if (string.IsNullOrWhiteSpace(rawImage)
                        || LeftoverPolicy.IsProtectedTargetOrName(display, rawImage, serviceName))
                    {
                        continue;
                    }

                    if (!LeftoverPolicy.TryExtractExecutableTarget(rawImage, ExpandEnv, out var target) || target is null)
                    {
                        continue;
                    }

                    if (LeftoverPolicy.EvaluateMissingTarget(target, IsFixedDriveReady, HasReparsePointOnExistingAncestors, ProbeFileExistence, runningPaths)
                        != TargetCheckOutcome.ConfirmedMissing)
                    {
                        continue;
                    }

                    var subKey = $@"{ServicesSubKey}\{serviceName}";
                    var location = $@"HKLM\{subKey}";
                    var id = LeftoverPolicy.MakeId(LeftoverKind.BrokenService, location, target);
                    list.Add(new LeftoverItem(
                        id, display, LeftoverKind.BrokenService, LeftoverScope.Machine,
                        RequiresElevation: true, location, target, "service_missing",
                        "HKLM", subKey, ServiceName: serviceName));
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

    internal static string? ExpandEnv(string input)
    {
        try { return Environment.ExpandEnvironmentVariables(input); }
        catch (ArgumentException) { return null; }
    }

    internal static bool IsFixedDriveReady(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root))
            {
                return false;
            }

            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Fixed && drive.IsReady;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    internal static bool HasReparsePointOnExistingAncestors(string path)
    {
        var current = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(current))
        {
            try
            {
                var probe = current.Length == 2 && current[1] == ':' ? current + "\\" : current;
                var extended = NativeFiles.Extended(probe);
                if (Directory.Exists(extended))
                {
                    if (File.GetAttributes(extended).HasFlag(FileAttributes.ReparsePoint))
                    {
                        return true;
                    }
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                return true;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }

        return false;
    }

    internal static TargetCheckOutcome ProbeFileExistence(string path)
    {
        try
        {
            if (File.Exists(NativeFiles.Extended(path)))
            {
                return TargetCheckOutcome.Exists;
            }

            // Check alternate x86 Program Files mapping just in case of 32-bit registry paths.
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(pf) && !string.IsNullOrEmpty(pf86)
                && !string.Equals(pf, pf86, StringComparison.OrdinalIgnoreCase)
                && path.StartsWith(pf + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                var alt = pf86 + path[pf.Length..];
                if (File.Exists(NativeFiles.Extended(alt)))
                {
                    return TargetCheckOutcome.Exists;
                }
            }

            // Distinguish missing file from unreadable parent directory (fail-closed Indeterminate).
            var parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent))
            {
                var extParent = NativeFiles.Extended(parent);
                if (Directory.Exists(extParent))
                {
                    _ = Directory.EnumerateFileSystemEntries(extParent).Take(1).ToList();
                }
            }

            return TargetCheckOutcome.ConfirmedMissing;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return TargetCheckOutcome.Indeterminate;
        }
    }

    internal static HashSet<string> ReadRunningProcessPaths()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var path = HelperClient.TryGetProcessImagePath((uint)proc.Id);
                if (!string.IsNullOrEmpty(path))
                {
                    set.Add(path);
                }
            }
            catch
            {
            }
            finally
            {
                proc.Dispose();
            }
        }

        return set;
    }

    internal static RegistryKeySnapshot SnapshotKeyRecursive(RegistryKey key, string relativePath)
    {
        var values = new List<RegistryValueSnapshot>();
        foreach (var name in key.GetValueNames())
        {
            var kind = key.GetValueKind(name);
            var val = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (EncodeValue(name, kind, val) is { } snap)
            {
                values.Add(snap);
            }
        }

        var subKeys = new List<RegistryKeySnapshot>();
        foreach (var childName in key.GetSubKeyNames())
        {
            using var child = key.OpenSubKey(childName, writable: false);
            if (child is not null)
            {
                var rel = relativePath.Length == 0 ? childName : $@"{relativePath}\{childName}";
                subKeys.Add(SnapshotKeyRecursive(child, rel));
            }
        }

        return new RegistryKeySnapshot(relativePath, values, subKeys);
    }

    internal static void RestoreKeyRecursive(RegistryKey target, RegistryKeySnapshot snapshot) =>
        RestoreKeyRecursive(target, snapshot, depth: 0, remainingNodes: new NodeBudget(256));

    private sealed class NodeBudget(int max)
    {
        public int Remaining { get; set; } = max;
    }

    private static void RestoreKeyRecursive(RegistryKey target, RegistryKeySnapshot snapshot, int depth, NodeBudget remainingNodes)
    {
        if (depth > 16 || remainingNodes.Remaining <= 0)
        {
            throw new IOException("Registry backup snapshot exceeds safe nesting or node limits.");
        }

        remainingNodes.Remaining--;
        foreach (var value in snapshot.Values)
        {
            WriteDecodedValue(target, value);
        }

        foreach (var sub in snapshot.SubKeys)
        {
            var leaf = Path.GetFileName(sub.RelativePath);
            if (string.IsNullOrWhiteSpace(leaf) || leaf is "." or ".." || leaf.Contains('/') || leaf.Contains('\\') || leaf.Any(char.IsControl))
            {
                throw new IOException("Registry backup snapshot contains an invalid subkey name.");
            }

            using var child = target.CreateSubKey(leaf, writable: true);
            if (child is not null)
            {
                RestoreKeyRecursive(child, sub, depth + 1, remainingNodes);
            }
        }
    }

    internal static RegistryValueSnapshot? EncodeValue(string name, RegistryValueKind kind, object? value)
    {
        if (value is null)
        {
            return null;
        }

        var bytes = kind switch
        {
            RegistryValueKind.String or RegistryValueKind.ExpandString => Encoding.Unicode.GetBytes((string)value),
            RegistryValueKind.MultiString => Encoding.Unicode.GetBytes(string.Join('\0', (string[])value)),
            RegistryValueKind.Binary => (byte[])value,
            RegistryValueKind.DWord => BitConverter.GetBytes((int)value),
            RegistryValueKind.QWord => BitConverter.GetBytes((long)value),
            RegistryValueKind.None => (byte[])value,
            _ => null,
        };
        return bytes is null ? null : new RegistryValueSnapshot(name, kind.ToString(), Convert.ToBase64String(bytes));
    }

    internal static void WriteDecodedValue(RegistryKey key, RegistryValueSnapshot snapshot)
    {
        if (!Enum.TryParse<RegistryValueKind>(snapshot.Kind, ignoreCase: false, out var kind) || !Enum.IsDefined(kind))
        {
            throw new ArgumentException($"Unsupported registry value kind: {snapshot.Kind}");
        }

        var bytes = Convert.FromBase64String(snapshot.DataBase64);
        object value = kind switch
        {
            RegistryValueKind.String or RegistryValueKind.ExpandString => Encoding.Unicode.GetString(bytes),
            RegistryValueKind.MultiString => bytes.Length == 0 ? Array.Empty<string>() : Encoding.Unicode.GetString(bytes).Split('\0'),
            RegistryValueKind.Binary or RegistryValueKind.None => bytes,
            RegistryValueKind.DWord when bytes.Length == 4 => BitConverter.ToInt32(bytes),
            RegistryValueKind.QWord when bytes.Length == 8 => BitConverter.ToInt64(bytes),
            RegistryValueKind.DWord or RegistryValueKind.QWord => throw new ArgumentException($"Invalid byte length for {kind}: {bytes.Length}"),
            _ => throw new ArgumentException($"Unsupported registry value kind: {kind}"),
        };
        key.SetValue(snapshot.Name, value, kind);
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            Marshal.FinalReleaseComObject(obj);
        }
    }
}
