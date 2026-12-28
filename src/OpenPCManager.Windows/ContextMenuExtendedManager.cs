using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using OpenPCManager.Core.ContextMenu;

namespace OpenPCManager.Windows;

/// <summary>
/// Manages extended context-menu operations: Win11 classic/modern toggle with backup-before-write,
/// reversible <c>SendTo</c> quarantine (never hard-deletes), read-only <c>shellex</c> auditing,
/// and read-only <c>ShellNew</c> auditing.
/// </summary>
public sealed class ContextMenuExtendedManager : IContextMenuExtendedManager
{
    private const string ManifestFileName = "manifest.json";
    private const int MaxShellNewPreviewChars = 128;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly string[] ShellNewKnownValues = ["NullFile", "FileName", "Command", "ItemName", "Data"];

    private readonly string _win11BackupPath;
    private readonly string _sendToDirectory;
    private readonly string _sendToQuarantineDirectory;
    private readonly TimeProvider _clock;
    private readonly IWin11MenuRegistry _win11Registry;

    public ContextMenuExtendedManager(
        string? win11BackupPath = null,
        string? sendToDirectory = null,
        string? sendToQuarantineDirectory = null,
        TimeProvider? clock = null)
        : this(win11BackupPath, sendToDirectory, sendToQuarantineDirectory, clock, new HkcuWin11MenuRegistry())
    {
    }

    internal ContextMenuExtendedManager(
        string? win11BackupPath,
        string? sendToDirectory,
        string? sendToQuarantineDirectory,
        TimeProvider? clock,
        IWin11MenuRegistry win11Registry)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _win11BackupPath = string.IsNullOrWhiteSpace(win11BackupPath)
            ? Path.Combine(localAppData, "openPCManager", "win11-context-menu-backup.json")
            : win11BackupPath;
        _sendToDirectory = string.IsNullOrWhiteSpace(sendToDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.SendTo)
            : sendToDirectory;
        _sendToQuarantineDirectory = string.IsNullOrWhiteSpace(sendToQuarantineDirectory)
            ? Path.Combine(localAppData, "openPCManager", "sendto-quarantine")
            : sendToQuarantineDirectory;
        _clock = clock ?? TimeProvider.System;
        _win11Registry = win11Registry;
    }

    public Win11ContextMenuStyle ReadWin11ContextMenuStyle()
    {
        try
        {
            var (clsidExists, inprocExists, defaultValue) = _win11Registry.ReadState();
            if (clsidExists && inprocExists && defaultValue == "")
            {
                return Win11ContextMenuStyle.Classic;
            }

            return Win11ContextMenuStyle.Modern;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
        {
            return Win11ContextMenuStyle.Unknown;
        }
    }

    public Win11ContextMenuResult SetWin11ContextMenuStyle(Win11ContextMenuStyle target)
    {
        if (target is not (Win11ContextMenuStyle.Classic or Win11ContextMenuStyle.Modern))
        {
            return new(false, Win11ContextMenuStyle.Unknown, "Target style must be Classic or Modern.");
        }

        try
        {
            var (clsidExists, inprocExists, defaultValue) = _win11Registry.ReadState();
            if (!File.Exists(_win11BackupPath))
            {
                var backup = new Win11ContextMenuBackup(
                    Existed: clsidExists,
                    PriorDefaultValue: defaultValue,
                    HadInprocServer32Key: inprocExists,
                    RecordedAt: _clock.GetUtcNow());
                if (!WriteAtomicJson(_win11BackupPath, backup))
                {
                    return new(false, ReadWin11ContextMenuStyle(), "Failed to persist backup before modifying registry.");
                }
            }

            if (target == Win11ContextMenuStyle.Classic)
            {
                _win11Registry.SetClassic();
            }
            else
            {
                _win11Registry.SetModern();
            }

            return new(true, ReadWin11ContextMenuStyle());
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
        {
            return new(false, Win11ContextMenuStyle.Unknown, e.Message);
        }
    }

    public Win11ContextMenuResult RestoreWin11ContextMenuStyle()
    {
        var backup = ReadJson<Win11ContextMenuBackup>(_win11BackupPath);
        if (backup is null)
        {
            return new(false, ReadWin11ContextMenuStyle(), "No backup record found.");
        }

        try
        {
            _win11Registry.Restore(backup);
            try
            {
                if (File.Exists(_win11BackupPath))
                {
                    File.Delete(_win11BackupPath);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            return new(true, ReadWin11ContextMenuStyle());
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
        {
            return new(false, Win11ContextMenuStyle.Unknown, e.Message);
        }
    }

    public IReadOnlyList<SendToItem> ListSendToItems()
    {
        if (string.IsNullOrWhiteSpace(_sendToDirectory) || !Directory.Exists(_sendToDirectory))
        {
            return [];
        }

        var items = new List<SendToItem>();
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(_sendToDirectory))
            {
                try
                {
                    var info = new FileInfo(filePath);
                    var isProtected = IsProtectedSendToFile(info.Name) || info.Attributes.HasFlag(FileAttributes.ReparsePoint);
                    items.Add(new SendToItem(
                        info.Name,
                        info.FullName,
                        info.Length,
                        new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                        isProtected));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return items
            .OrderBy(i => i.IsProtected)
            .ThenBy(i => i.FileName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<SendToQuarantineEntry> ListSendToQuarantine() =>
        LoadManifest().Entries;

    public SendToActionResult QuarantineSendToItem(string fileName)
    {
        if (!IsSafeSendToFileName(fileName))
        {
            return new(false, fileName ?? "", Detail: "Invalid SendTo file name.");
        }

        if (IsProtectedSendToFile(fileName))
        {
            return new(false, fileName, Detail: "Protected SendTo file cannot be quarantined.");
        }

        var sourcePath = Path.Combine(_sendToDirectory, fileName);
        if (!IsDirectlyInsideDirectory(sourcePath, _sendToDirectory))
        {
            return new(false, fileName, Detail: "Resolved path is outside the SendTo directory.");
        }

        if (!File.Exists(sourcePath))
        {
            return new(false, fileName, Detail: "SendTo item not found.");
        }

        try
        {
            var attrs = File.GetAttributes(sourcePath);
            if (attrs.HasFlag(FileAttributes.ReparsePoint))
            {
                return new(false, fileName, Detail: "Reparse points are not moved.");
            }

            Directory.CreateDirectory(_sendToQuarantineDirectory);
            var id = "st-" + Guid.NewGuid().ToString("N")[..12];
            var quarantinedPath = Path.Combine(_sendToQuarantineDirectory, id + ".bak");

            File.Move(sourcePath, quarantinedPath, overwrite: false);

            var manifest = LoadManifest();
            var entry = new SendToQuarantineEntry(id, fileName, sourcePath, quarantinedPath, _clock.GetUtcNow());
            var updated = new SendToQuarantineManifest([.. manifest.Entries, entry]);
            if (!SaveManifest(updated))
            {
                // Roll back the move so no item is stranded without a manifest record.
                try { File.Move(quarantinedPath, sourcePath, overwrite: false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return new(false, fileName, Detail: "Failed to persist quarantine manifest.");
            }

            return new(true, fileName, id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(false, fileName, Detail: e.Message);
        }
    }

    public SendToActionResult RestoreSendToItem(string entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return new(false, "", Detail: "Invalid entry ID.");
        }

        var manifest = LoadManifest();
        var entry = manifest.Entries.FirstOrDefault(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
        if (entry is null)
        {
            return new(false, "", entryId, "Quarantine entry not found.");
        }

        if (!IsSafeSendToFileName(entry.OriginalFileName))
        {
            return new(false, entry.OriginalFileName, entryId, "Manifest contains an unsafe file name.");
        }

        var expectedDest = Path.Combine(_sendToDirectory, entry.OriginalFileName);
        if (!IsDirectlyInsideDirectory(entry.QuarantinedPath, _sendToQuarantineDirectory)
            || !IsDirectlyInsideDirectory(expectedDest, _sendToDirectory))
        {
            return new(false, entry.OriginalFileName, entryId, "Manifest path containment check failed.");
        }

        if (!File.Exists(entry.QuarantinedPath))
        {
            return new(false, entry.OriginalFileName, entryId, "Quarantined file is missing.");
        }

        if (File.Exists(expectedDest))
        {
            return new(false, entry.OriginalFileName, entryId, "A file with the same name already exists in SendTo.");
        }

        try
        {
            Directory.CreateDirectory(_sendToDirectory);
            File.Move(entry.QuarantinedPath, expectedDest, overwrite: false);

            var remaining = manifest.Entries.Where(e => !string.Equals(e.Id, entryId, StringComparison.Ordinal)).ToList();
            if (!SaveManifest(new SendToQuarantineManifest(remaining)))
            {
                try { File.Move(expectedDest, entry.QuarantinedPath, overwrite: false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return new(false, entry.OriginalFileName, entryId, "Failed to update quarantine manifest.");
            }

            return new(true, entry.OriginalFileName, entryId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(false, entry.OriginalFileName, entryId, e.Message);
        }
    }

    public IReadOnlyList<ShellExHandlerEntry> AuditShellExHandlers()
    {
        var results = new List<ShellExHandlerEntry>();
        ScanShellExHive(results, Registry.CurrentUser, ContextMenuScope.CurrentUser);
        ScanShellExHive(results, Registry.LocalMachine, ContextMenuScope.Machine);
        return results
            .OrderBy(e => e.IsProtected)
            .ThenBy(e => e.Scope)
            .ThenBy(e => e.Location)
            .ThenBy(e => e.HandlerName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<ShellNewEntry> AuditShellNewEntries()
    {
        var results = new List<ShellNewEntry>();
        ScanShellNewHive(results, Registry.CurrentUser, ContextMenuScope.CurrentUser);
        ScanShellNewHive(results, Registry.LocalMachine, ContextMenuScope.Machine);
        return results
            .OrderBy(e => e.Extension, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Scope)
            .ToList();
    }

    private static void ScanShellExHive(
        List<ShellExHandlerEntry> target,
        RegistryKey hive,
        ContextMenuScope scope)
    {
        foreach (var (location, prefix) in ShellExPolicy.ShellExLocations)
        {
            var parentPath = prefix.TrimEnd('\\');
            try
            {
                using var parent = hive.OpenSubKey(parentPath, writable: false);
                if (parent is null)
                {
                    continue;
                }

                foreach (var handlerName in parent.GetSubKeyNames())
                {
                    try
                    {
                        using var handlerKey = parent.OpenSubKey(handlerName, writable: false);
                        if (handlerKey is null)
                        {
                            continue;
                        }

                        var rawClsid = handlerKey.GetValue(null, null, RegistryValueOptions.None)?.ToString();
                        var normalizedClsid = ShellExPolicy.NormalizeClsid(rawClsid);
                        if (normalizedClsid.Length == 0)
                        {
                            normalizedClsid = ShellExPolicy.NormalizeClsid(handlerName);
                        }

                        var inprocPath = normalizedClsid.Length > 0 ? ResolveInprocServerPath(normalizedClsid) : null;
                        var (isProtected, reason) = ShellExPolicy.EvaluateProtection(normalizedClsid, handlerName, inprocPath);
                        var subKey = prefix + handlerName;
                        var id = ShellExPolicy.MakeId(scope, subKey);

                        target.Add(new ShellExHandlerEntry(
                            id, scope, location, handlerName, normalizedClsid, subKey, inprocPath, isProtected, reason));
                    }
                    catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
                    {
                    }
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
            {
            }
        }
    }

    private static string? ResolveInprocServerPath(string normalizedClsid)
    {
        var keyPath = $@"Software\Classes\CLSID\{normalizedClsid}\InprocServer32";
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(keyPath, writable: false);
                var value = key?.GetValue(null, null, RegistryValueOptions.None)?.ToString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
            {
            }
        }

        return null;
    }

    private static void ScanShellNewHive(
        List<ShellNewEntry> target,
        RegistryKey hive,
        ContextMenuScope scope)
    {
        const string classesPath = @"Software\Classes";
        try
        {
            using var classes = hive.OpenSubKey(classesPath, writable: false);
            if (classes is null)
            {
                return;
            }

            foreach (var ext in classes.GetSubKeyNames())
            {
                if (!ext.StartsWith('.'))
                {
                    continue;
                }

                try
                {
                    var shellNewPath = $@"{classesPath}\{ext}\ShellNew";
                    using var shellNew = hive.OpenSubKey(shellNewPath, writable: false);
                    if (shellNew is null)
                    {
                        continue;
                    }

                    var valueNames = shellNew.GetValueNames();
                    var found = false;
                    foreach (var name in ShellNewKnownValues)
                    {
                        if (!valueNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var raw = shellNew.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        target.Add(new ShellNewEntry(ext, name, FormatShellNewPreview(raw), scope, shellNewPath));
                        found = true;
                        break;
                    }

                    if (!found)
                    {
                        target.Add(new ShellNewEntry(ext, "Other", "", scope, shellNewPath));
                    }
                }
                catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
                {
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
        {
        }
    }

    private static string FormatShellNewPreview(object? value) => value switch
    {
        null => "",
        byte[] bytes => $"<{bytes.Length} bytes>",
        string s when s.Length > MaxShellNewPreviewChars => s[..MaxShellNewPreviewChars] + "...",
        string s => s,
        _ => value.ToString() is { Length: > MaxShellNewPreviewChars } t ? t[..MaxShellNewPreviewChars] + "..." : value.ToString() ?? "",
    };

    private string ManifestPath => Path.Combine(_sendToQuarantineDirectory, ManifestFileName);

    private SendToQuarantineManifest LoadManifest() =>
        ReadJson<SendToQuarantineManifest>(ManifestPath) ?? new SendToQuarantineManifest([]);

    private bool SaveManifest(SendToQuarantineManifest manifest) =>
        WriteAtomicJson(ManifestPath, manifest);

    private static bool IsProtectedSendToFile(string fileName) =>
        string.Equals(fileName, "desktop.ini", StringComparison.OrdinalIgnoreCase);

    private static bool IsSafeSendToFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (fileName is "." or ".."
            || fileName.Contains("..", StringComparison.Ordinal)
            || fileName.IndexOfAny(['\\', '/', ':', '\0']) >= 0
            || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        return true;
    }

    private static bool IsDirectlyInsideDirectory(string candidateFilePath, string parentDirectory)
    {
        try
        {
            var fullFile = Path.GetFullPath(candidateFilePath);
            var fullParent = Path.GetFullPath(parentDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var actualParent = Path.GetDirectoryName(fullFile)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return actualParent is not null && string.Equals(actualParent, fullParent, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static T? ReadJson<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static bool WriteAtomicJson<T>(string path, T value)
    {
        string? temp = null;
        var moved = false;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(dir);
            var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            temp = tempPath;
            File.WriteAllText(tempPath, JsonSerializer.Serialize(value, JsonOptions));
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, path, overwrite: true);
                    moved = true;
                    return true;
                }
                catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (!moved && temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    internal interface IWin11MenuRegistry
    {
        (bool ClsidExists, bool InprocExists, string? DefaultValue) ReadState();
        void SetClassic();
        void SetModern();
        void Restore(Win11ContextMenuBackup backup);
    }

    private sealed class HkcuWin11MenuRegistry : IWin11MenuRegistry
    {
        public (bool ClsidExists, bool InprocExists, string? DefaultValue) ReadState()
        {
            using var clsid = Registry.CurrentUser.OpenSubKey(ShellExPolicy.Win11ClassicMenuSubKey, writable: false);
            if (clsid is null)
            {
                return (false, false, null);
            }

            using var inproc = clsid.OpenSubKey("InprocServer32", writable: false);
            if (inproc is null)
            {
                return (true, false, null);
            }

            var val = inproc.GetValue(null, null, RegistryValueOptions.None)?.ToString();
            return (true, true, val);
        }

        public void SetClassic()
        {
            using var inproc = Registry.CurrentUser.CreateSubKey(ShellExPolicy.Win11ClassicMenuInprocSubKey, writable: true)
                ?? throw new IOException("Unable to create Win11 classic context-menu registry key.");
            inproc.SetValue(null, "", RegistryValueKind.String);
        }

        public void SetModern()
        {
            Registry.CurrentUser.DeleteSubKeyTree(ShellExPolicy.Win11ClassicMenuSubKey, throwOnMissingSubKey: false);
        }

        public void Restore(Win11ContextMenuBackup backup)
        {
            if (!backup.Existed)
            {
                Registry.CurrentUser.DeleteSubKeyTree(ShellExPolicy.Win11ClassicMenuSubKey, throwOnMissingSubKey: false);
                return;
            }

            if (!backup.HadInprocServer32Key)
            {
                using var _ = Registry.CurrentUser.CreateSubKey(ShellExPolicy.Win11ClassicMenuSubKey, writable: true);
                Registry.CurrentUser.DeleteSubKeyTree(ShellExPolicy.Win11ClassicMenuInprocSubKey, throwOnMissingSubKey: false);
                return;
            }

            using var inproc = Registry.CurrentUser.CreateSubKey(ShellExPolicy.Win11ClassicMenuInprocSubKey, writable: true)
                ?? throw new IOException("Unable to restore Win11 context-menu registry key.");
            if (backup.PriorDefaultValue is not null)
            {
                inproc.SetValue(null, backup.PriorDefaultValue, RegistryValueKind.String);
            }
            else
            {
                inproc.DeleteValue("", throwOnMissingValue: false);
            }
        }
    }
}
